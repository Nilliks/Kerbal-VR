using System;
using System.Globalization;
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
		bool m_heldArmed, m_heldTriggerWas;
		float m_heldTold = -100;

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

		void UpdateHeldItem(Hand rightHand)
		{
			UIPartActionControllerInventory cargo = UIPartActionControllerInventory.Instance;
			Part held = cargo != null ? cargo.CurrentCargoPart : null;
			if (held == null || !vrWristInventoryHand || rightHand == null || Scene.IsInIVA())
			{
				if (m_heldShape != null || m_heldItem != null) DropHeldShape();
				return;
			}

			if (held != m_heldItem)
			{
				DropHeldShape();
				m_heldItem = held;
				m_heldArmed = false;
				m_heldShape = HeldShape(held);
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
			// first, so the click that took the item out doesn't also put it down.
			bool onMenus = Fresh(s_overScreenFrame) || Fresh(s_overHologramFrame);
			bool trigger = TriggerHeld();
			bool released = m_heldTriggerWas && !trigger;
			m_heldTriggerWas = trigger;
			if (!trigger && !m_heldArmed) { m_heldArmed = true; return; }
			if (!m_heldArmed || !released || onMenus) return;

			if (UIPartActionControllerInventory.heldPartIsStack && UIPartActionControllerInventory.stackSize > 1)
			{
				TellHeld("A whole stack is held: put it back in a slot and take the items out one at a time");
				return;
			}

			try
			{
				if (PlaceInWorld(held, position, rotation))
				{
					// the item is in the world now: the one "on the mouse" goes
					cargo.CurrentCargoPart = null;
					if (held != null) Destroy(held.gameObject);
					DropHeldShape();
					HapticUtils.Light(SteamVR_Input_Sources.RightHand);
					return;
				}
				TellHeld("That can't be put down here");
			}
			catch (Exception e)
			{
				// nothing may be lost: the item stays held, and can be clicked back into a slot
				Utils.LogWarning("Wrist inventory: the item could not be put into the world: " + e);
				TellHeld("That could not be put down; click a slot to put it back");
			}
		}

		// A copy of the item's shape, with nothing that collides or runs.
		GameObject HeldShape(Part held)
		{
			try
			{
				Transform model = held.transform.Find("model");
				if (model == null) return null;
				GameObject shape = Instantiate(model.gameObject);
				shape.name = "KVR_HeldItem";
				foreach (Collider collider in shape.GetComponentsInChildren<Collider>(true)) Destroy(collider);
				foreach (MonoBehaviour behaviour in shape.GetComponentsInChildren<MonoBehaviour>(true)) behaviour.enabled = false;
				foreach (ParticleSystem particles in shape.GetComponentsInChildren<ParticleSystem>(true)) Destroy(particles.gameObject);
				foreach (Light light in shape.GetComponentsInChildren<Light>(true)) light.enabled = false;
				shape.transform.SetParent(null, false);
				shape.transform.localScale = model.lossyScale;
				shape.SetActive(true);
				return shape;
			}
			catch (Exception e)
			{
				Utils.LogWarning("Wrist inventory: no shape for the held item: " + e.Message);
				return null;
			}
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

			ProtoPartSnapshot snapshot = held.protoPartSnapshot ?? new ProtoPartSnapshot(held, null);
			uint flightId = ShipConstruction.GetUniqueFlightID(game.flightState);
			var partNode = new ConfigNode("PART");
			snapshot.Save(partNode);
			partNode.SetValue("uid", flightId.ToString(CultureInfo.InvariantCulture), true);
			partNode.SetValue("mid", ((uint)Guid.NewGuid().GetHashCode()).ToString(CultureInfo.InvariantCulture), true);
			partNode.SetValue("state", "0", true);
			if (!string.IsNullOrEmpty(kerbal.rootPart != null ? kerbal.rootPart.flagURL : null)) partNode.SetValue("flag", kerbal.rootPart.flagURL, true);

			bool landed = kerbal.LandedOrSplashed;
			double time = Planetarium.GetUniversalTime();
			var orbit = new Orbit();
			Vector3d fromBody = (Vector3d)position - body.position;
			orbit.UpdateFromStateVectors(fromBody.xzy, kerbal.obt_velocity.xzy, body, time);

			ConfigNode vesselNode = ProtoVessel.CreateVesselNode(held.partInfo.title, VesselType.DroppedPart, orbit, 0, new[] { partNode });
			Quaternion planetRotation = Quaternion.Inverse(body.bodyTransform.rotation) * rotation;
			vesselNode.SetValue("rot", KSPUtil.WriteQuaternion(planetRotation), true);
			if (landed)
			{
				body.GetLatLonAlt(position, out double latitude, out double longitude, out double altitude);
				vesselNode.SetValue("sit", Vessel.Situations.LANDED.ToString(), true);
				vesselNode.SetValue("landed", "True", true);
				vesselNode.SetValue("splashed", "False", true);
				vesselNode.SetValue("lat", Number(latitude), true);
				vesselNode.SetValue("lon", Number(longitude), true);
				vesselNode.SetValue("alt", Number(altitude), true);
				vesselNode.SetValue("vesselSpawning", "True", true);
				vesselNode.SetValue("prst", "True", true);
				// it is where the hand holds it, not set down on the ground by the game: it falls from there
				vesselNode.SetValue("skipGroundPositioning", "True", true);
				vesselNode.SetValue("skipGroundPositioningForDroppedPart", "True", true);
			}
			else
			{
				vesselNode.SetValue("sit", Vessel.Situations.ORBITING.ToString(), true);
				vesselNode.SetValue("landed", "False", true);
				vesselNode.SetValue("splashed", "False", true);
			}

			ProtoVessel placed = game.AddVessel(vesselNode);
			if (placed == null) return false;
			if (placed.vesselRef != null) placed.vesselRef.SetPhysicsHoldExpiryOverride();
			Utils.Log("Wrist inventory: " + held.partInfo.name + " put into the world as a loose part, " + (landed ? "landed" : "in flight"));
			return true;
		}
	}
}
