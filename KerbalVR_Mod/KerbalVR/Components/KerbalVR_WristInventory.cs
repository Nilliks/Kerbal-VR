using System;
using System.Globalization;
using HarmonyLib;
using KSP.UI.Screens;
using UnityEngine;
using Valve.VR;

namespace KerbalVR
{
	/// <summary>
	/// Taking an item out of an inventory by hand.
	///
	/// The game's own inventory (in a part menu, so in the box above the wrist) picks an item up with a click on its
	/// slot: the item is then "held on the mouse".  Here, while an item is held like that, a copy of its shape rides
	/// the right hand, and pulling the trigger away from the menus puts the real item into the world where the hand
	/// holds it, as a loose part.  A click on a slot instead puts it back, as the game does it.
	/// </summary>
	public partial class KerbalVR_WristComputer
	{
		// KerbalVRConfig node in settings.cfg
		public static bool vrWristInventoryHand = true;

		const float HeldReach = 0.22f; // metres in front of the hand at which the item is held (a real arm's measure)

		static int s_holdingItemFrame = -10;
		Part m_heldItem;
		GameObject m_heldShape;
		Bounds m_heldBounds; // of the shape, in its own directions
		bool m_heldArmed, m_heldTriggerWas, m_heldPressedAway;
		float m_heldTold = -100;

		// Where the held item came from.  The game only remembers the slot's button, which is gone once the part menu
		// is closed, so this is kept to be able to put the item back.
		static Part s_held;
		static ModuleInventoryPart s_heldFrom;
		static int s_heldSlot = -1;

		/// <summary>An inventory item rides the right hand: its trigger places the item and calls no menu.</summary>
		internal static bool HoldingItem => Fresh(s_holdingItemFrame);

		static void LoadInventoryHand(ConfigNode node)
		{
			node.TryGetValue(nameof(vrWristInventoryHand), ref vrWristInventoryHand);
		}

		void DropHeldShape()
		{
			if (m_heldShape != null) Destroy(m_heldShape);
			m_heldShape = null;
			m_heldItem = null;
		}

		void TellHeld(string words)
		{
			if (Time.unscaledTime - m_heldTold < 2.0f) return;
			m_heldTold = Time.unscaledTime;
			ScreenMessages.PostScreenMessage(words, 4.0f, ScreenMessageStyle.UPPER_CENTER);
		}

		// Construction mode moves the held part itself and places it its own way.
		static bool InConstruction()
		{
			EVAConstructionModeController construction = EVAConstructionModeController.Instance;
			return construction != null && construction.IsOpen && construction.panelMode == EVAConstructionModeController.PanelMode.Construction;
		}

		void UpdateHeldItem(Hand rightHand)
		{
			UIPartActionControllerInventory cargo = UIPartActionControllerInventory.Instance;
			Part held = cargo != null ? cargo.CurrentCargoPart : null;
			if (held != null && Scene.IsInIVA())
			{
				ReturnHeld();
				held = cargo.CurrentCargoPart;
			}
			if (held == null || !vrWristInventoryHand || rightHand == null || Scene.IsInIVA() || InConstruction())
			{
				if (m_heldShape != null || m_heldItem != null) DropHeldShape();
				return;
			}

			bool trigger = TriggerHeld();
			if (held != m_heldItem)
			{
				DropHeldShape();
				m_heldItem = held;
				m_heldArmed = false;
				m_heldPressedAway = false;
				m_heldTriggerWas = trigger;
				m_heldShape = HeldShape(held, out m_heldBounds);
				if (held != s_held)
				{
					s_held = held;
					s_heldFrom = cargo.CurrentInventory;
					s_heldSlot = cargo.CurrentInventorySlotClicked != null ? cargo.CurrentInventorySlotClicked.slotIndex : -1;
				}
				Utils.Log("Wrist inventory: " + (held.partInfo != null ? held.partInfo.name : held.name) + " taken out, in the right hand");
			}
			s_holdingItemFrame = Time.frameCount;

			// in front of the hand, turning with it
			Transform hand = rightHand.transform;
			float size = Mathf.Max(hand.lossyScale.x, 1e-6f);
			Vector3 position = hand.position + hand.TransformDirection(PointDirection) * (HeldReach * size);
			Quaternion rotation = hand.rotation;
			if (m_heldShape != null)
			{
				m_heldShape.transform.position = position;
				m_heldShape.transform.rotation = rotation;
			}

			// The trigger, pulled and let go away from the menus, puts the item down.  It has to be seen let go once
			// first, so the click that took the item out doesn't also put it down, and a press that touched a menu at
			// any moment belongs to the menu.
			bool onMenus = Fresh(s_overScreenFrame) || Fresh(s_overHologramFrame);
			if (trigger && !m_heldTriggerWas) m_heldPressedAway = true;
			if (onMenus) m_heldPressedAway = false;
			bool released = m_heldTriggerWas && !trigger;
			m_heldTriggerWas = trigger;
			if (!trigger && !m_heldArmed) { m_heldArmed = true; return; }
			if (!m_heldArmed || !released || !m_heldPressedAway) return;

			if (UIPartActionControllerInventory.heldPartIsStack && UIPartActionControllerInventory.stackSize > 1)
			{
				TellHeld("A whole stack is held: put it back in a slot and take the items out one at a time");
				return;
			}
			if (!held.IsUnderConstructionWeightLimit())
			{
				TellHeld("That is too heavy to put down by hand here");
				return;
			}
			if (m_heldShape != null && !RoomFor(m_heldBounds, position, rotation))
			{
				TellHeld("Something is in the way there");
				return;
			}

			bool placed;
			try
			{
				placed = PlaceInWorld(held, position, rotation);
			}
			catch (Exception e)
			{
				// nothing may be lost: the item stays held, and can be clicked back into a slot
				Utils.LogWarning("Wrist inventory: the item could not be put into the world: " + e);
				TellHeld("That could not be put down; click a slot to put it back");
				return;
			}
			if (!placed)
			{
				TellHeld("That can't be put down here");
				return;
			}

			// the item is in the world now: the one "on the mouse" goes
			DropHeldShape();
			LetGo(cargo);
			HapticUtils.Light(SteamVR_Input_Sources.RightHand);
		}

		// Ends the game's "held on the mouse" state and removes the held part, its icon and the lock on other dragging.
		static void LetGo(UIPartActionControllerInventory cargo)
		{
			s_held = null;
			s_heldFrom = null;
			s_heldSlot = -1;
			UIPartActionInventorySlot slot = cargo.CurrentInventorySlotClicked;
			if (slot != null) slot.UpdateCurrentSelectedSlot(false);
			cargo.CurrentInventorySlotEmptied = null;
			UIPartActionControllerInventory.heldPartIsStack = false;
			UIPartActionControllerInventory.stackSize = 0;
			InputLockManager.RemoveControlLock("CargoPartHeld");
			cargo.ResetInventoryCacheValues();
		}

		/// <summary>
		/// Puts an item that was taken out with the hand back into the inventory it came from, also when its part menu is
		/// closed.  The slot is already empty while an item is held, so a game saved then, or a kerbal going aboard,
		/// would lose it.  Does nothing when no such item is held.
		/// </summary>
		internal static void ReturnHeld()
		{
			try
			{
				UIPartActionControllerInventory cargo = UIPartActionControllerInventory.Instance;
				Part held = cargo != null ? cargo.CurrentCargoPart : null;
				if (held == null || held != s_held || s_heldFrom == null || held.partInfo == null) return;

				ProtoPartSnapshot snapshot = held.protoPartSnapshot ?? new ProtoPartSnapshot(held, null);
				string variant = snapshot.moduleVariantName ?? "";
				int count = UIPartActionControllerInventory.heldPartIsStack ? Mathf.Max(1, UIPartActionControllerInventory.stackSize) : 1;
				ModuleInventoryPart inventory = s_heldFrom;

				int slot = s_heldSlot;
				if (slot >= 0 && !inventory.IsSlotEmpty(slot) && inventory.CanStackInSlot(held.partInfo, variant, slot) &&
					inventory.GetStackAmountAtSlot(slot) + count <= inventory.GetStackCapacityAtSlot(slot))
				{
					inventory.UpdateStackAmountAtSlot(slot, inventory.GetStackAmountAtSlot(slot) + count);
				}
				else
				{
					// never into a full slot: the game would replace what is in it
					if (slot < 0 || !inventory.IsSlotEmpty(slot)) slot = inventory.FirstEmptySlot();
					if (slot < 0 || !inventory.StoreCargoPartAtSlot(snapshot, slot))
					{
						Utils.LogWarning("Wrist inventory: no slot to put " + held.partInfo.name + " back into");
						return;
					}
					if (count > 1) inventory.UpdateStackAmountAtSlot(slot, count);
				}
				Utils.Log("Wrist inventory: " + held.partInfo.name + " put back into slot " + slot);
				LetGo(cargo);
			}
			catch (Exception e)
			{
				Utils.LogWarning("Wrist inventory: the held item could not be put back: " + e);
			}
		}

		// The kerbal's inventory is written down at the start of going aboard, before the game lets go of a held item.
		[HarmonyPatch(typeof(KerbalEVA), nameof(KerbalEVA.BoardPart))]
		static class ReturnHeldBeforeBoarding
		{
			static void Prefix() { ReturnHeld(); }
		}

		// Every save of a flight, also the one when leaving it, starts here.
		[HarmonyPatch(typeof(Game), nameof(Game.Updated), new[] { typeof(GameScenes) })]
		static class ReturnHeldBeforeSaving
		{
			static void Prefix() { if (HighLogic.LoadedSceneIsFlight) ReturnHeld(); }
		}

		// A copy of the item's shape, with nothing that collides or runs.  While an item is held the game shrinks the part
		// itself to an icon on its menu layer and switches it off, so the size is taken from the model inside the part.
		static GameObject HeldShape(Part held, out Bounds bounds)
		{
			bounds = new Bounds();
			GameObject shape = null;
			try
			{
				Transform model = held.transform.Find("model");
				if (model == null) return null;
				shape = new GameObject("KVR_HeldItem");
				shape.SetActive(false); // so that nothing in the copy starts before it is stripped
				GameObject copy = Instantiate(model.gameObject, shape.transform, false);
				copy.transform.localPosition = model.localPosition;
				copy.transform.localRotation = model.localRotation;
				copy.transform.localScale = model.localScale;
				foreach (Collider collider in copy.GetComponentsInChildren<Collider>(true)) DestroyImmediate(collider);
				foreach (MonoBehaviour behaviour in copy.GetComponentsInChildren<MonoBehaviour>(true)) if (behaviour != null) DestroyImmediate(behaviour);
				foreach (ParticleSystem particles in copy.GetComponentsInChildren<ParticleSystem>(true)) if (particles != null) particles.gameObject.SetActive(false);
				foreach (Light light in copy.GetComponentsInChildren<Light>(true)) light.enabled = false;
				foreach (Transform child in copy.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 0;
				shape.SetActive(true);

				// made at the world's middle and unturned, so these are the shape's own directions
				bool any = false;
				foreach (Renderer renderer in copy.GetComponentsInChildren<Renderer>())
				{
					if (!renderer.enabled || renderer is ParticleSystemRenderer) continue;
					if (any) bounds.Encapsulate(renderer.bounds); else bounds = renderer.bounds;
					any = true;
				}
				return shape;
			}
			catch (Exception e)
			{
				if (shape != null) Destroy(shape);
				Utils.LogWarning("Wrist inventory: no shape for the held item: " + e.Message);
				return null;
			}
		}

		static readonly Collider[] s_inTheWay = new Collider[64];

		// A part that appears inside another one is thrown out of it, and can break both.  The kerbal's own body doesn't
		// count: the item is in their hand.
		static bool RoomFor(Bounds bounds, Vector3 position, Quaternion rotation)
		{
			const int PartsAndGround = (1 << 0) | (1 << 15);
			int count = Physics.OverlapBoxNonAlloc(position + rotation * bounds.center, bounds.extents * 0.8f, s_inTheWay, rotation, PartsAndGround, QueryTriggerInteraction.Ignore);
			for (int i = 0; i < count; i++)
			{
				Collider collider = s_inTheWay[i];
				if (collider.gameObject.layer == 15) return false;
				Part part = collider.GetComponentInParent<Part>();
				if (part != null && part.vessel != null && part.vessel != FlightGlobals.ActiveVessel) return false;
			}
			return true;
		}

		static string Number(double value)
		{
			return value.ToString("R", CultureInfo.InvariantCulture);
		}

		// The held item becomes a loose part of its own at that place, the way the game's construction mode drops one:
		// a one-part vessel is written down and handed to the game.  True when the game took it.
		static bool PlaceInWorld(Part held, Vector3 position, Quaternion rotation)
		{
			Game game = HighLogic.CurrentGame;
			Vessel kerbal = FlightGlobals.ActiveVessel;
			CelestialBody body = FlightGlobals.currentMainBody;
			if (game == null || kerbal == null || body == null || held == null || held.partInfo == null) return false;

			Vessel.Situations situation = kerbal.situation;
			bool landed = situation == Vessel.Situations.LANDED || situation == Vessel.Situations.PRELAUNCH;
			// the game's own way of dropping a part has no answer for a swimming kerbal
			if (situation == Vessel.Situations.SPLASHED || kerbal.orbit == null) return false;

			// the record the held part was made from: the item as it lay in the inventory, with its resources and settings
			ProtoPartSnapshot snapshot = held.protoPartSnapshot ?? new ProtoPartSnapshot(held, null);
			string flightId = ShipConstruction.GetUniqueFlightID(game.flightState).ToString(CultureInfo.InvariantCulture);
			var partNode = new ConfigNode("PART");
			snapshot.Save(partNode);
			partNode.SetValue("uid", flightId, true);
			partNode.SetValue("mid", flightId, true);
			partNode.SetValue("persistentId", FlightGlobals.GetUniquepersistentId().ToString(CultureInfo.InvariantCulture), true);
			partNode.SetValue("state", "0", true);
			// it was part of nothing, and is the root of its own vessel now
			partNode.SetValue("parent", "0", true);
			partNode.SetValue("position", KSPUtil.WriteVector(Vector3.zero), true);
			partNode.SetValue("rotation", KSPUtil.WriteQuaternion(Quaternion.identity), true);
			partNode.SetValue("srfN", "None, -1", true);
			partNode.SetValue("attached", "True", true);
			partNode.RemoveValues("sym");
			// a record made on a ship still names the neighbours it had there, by their number in that ship
			string[] nodes = partNode.GetValues("attN");
			partNode.RemoveValues("attN");
			foreach (string node in nodes) partNode.AddValue("attN", node.Split(',')[0].Trim() + ", -1");
			if (!string.IsNullOrEmpty(kerbal.rootPart != null ? kerbal.rootPart.flagURL : null)) partNode.SetValue("flag", kerbal.rootPart.flagURL, true);
			foreach (ConfigNode module in partNode.GetNodes("MODULE"))
			{
				// on the ground the game lets a dropped cargo part settle before it can roll away
				if (module.HasValue("beingSettled")) module.SetValue("beingSettled", landed ? "True" : "False");
				if (module.HasValue("beingAttached")) module.SetValue("beingAttached", "False");
			}

			// the kerbal's own path, moved over to where the hand is
			double time = Planetarium.GetUniversalTime();
			Vector3d fromKerbal = (Vector3d)position - kerbal.GetWorldPos3D();
			var orbit = new Orbit();
			orbit.UpdateFromStateVectors(kerbal.orbit.pos + fromKerbal.xzy, kerbal.orbit.vel, body, time);
			orbit.Init();
			orbit.UpdateFromUT(time);

			ConfigNode vesselNode = ProtoVessel.CreateVesselNode(held.partInfo.title, VesselType.DroppedPart, orbit, 0, new[] { partNode });
			Quaternion planetRotation = Quaternion.Inverse(body.bodyTransform.rotation) * rotation;
			vesselNode.SetValue("rot", KSPUtil.WriteQuaternion(planetRotation), true);
			vesselNode.SetValue("splashed", "False", true);
			vesselNode.SetValue("vesselSpawning", "True", true);
			vesselNode.SetValue("prst", "True", true);
			vesselNode.SetValue("skipGroundPositioning", "True", true);
			body.GetLatLonAlt(position, out double latitude, out double longitude, out double altitude);
			vesselNode.SetValue("lat", Number(latitude), true);
			vesselNode.SetValue("lon", Number(longitude), true);
			vesselNode.SetValue("alt", Number(altitude), true);
			if (landed)
			{
				// It is where the hand holds it, not set down on the ground by the game: it falls from there.  The game
				// marks a part placed above the ground the same way.
				vesselNode.SetValue("sit", Vessel.Situations.SUB_ORBITAL.ToString(), true);
				vesselNode.SetValue("landed", "True", true);
				vesselNode.SetValue("skipGroundPositioningForDroppedPart", "True", true);
			}
			else
			{
				vesselNode.SetValue("sit", Vessel.Situations.ORBITING.ToString(), true);
				vesselNode.SetValue("landed", "False", true);
			}

			ProtoVessel placed = game.AddVessel(vesselNode);
			if (placed == null) return false;
			if (placed.vesselRef != null) placed.vesselRef.SetPhysicsHoldExpiryOverride();
			Utils.Log("Wrist inventory: " + held.partInfo.name + " put into the world as a loose part, " + (landed ? "landed" : "in flight"));
			return true;
		}
	}
}
