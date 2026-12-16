using System;
using UnityEngine;
using Valve.VR;

namespace KerbalVR
{
	/// <summary>
	/// Taking hold of the wrist computer itself.  A grip close to it takes it off the arm.  Let go near the forearm,
	/// it locks on there in exactly the place and at exactly the angle it was let go, and that becomes its saved
	/// place.  Let go anywhere else, it falls to the ground (or the ship) and lies there until it is picked up.
	/// </summary>
	public partial class KerbalVR_WristComputer
	{
		// KerbalVRConfig node in settings.cfg
		public static bool vrWristGrab = true;

		const float DeviceGrabReach = 0.09f; // metres from the device's middle within which a grip takes it
		const float ArmLockReach = 0.20f;    // metres from the forearm within which letting go locks it on
		const float LooseTooFar = 30.0f;     // metres from the head at which a dropped device comes back by itself

		// where Place() would have it, in the play space; kept so a hand-set pose can be turned into the settings
		Vector3 m_placeWrist, m_placeToward = Vector3.forward;
		Quaternion m_placeBase = Quaternion.identity; // the device's turn on the arm before the settings' own angles
		bool m_placeKnown;

		Hand m_deviceHand;        // the hand that holds it
		Vector3 m_takenPlace;     // where and how it was on the arm when it was taken, in the play space
		Quaternion m_takenTurn;
		float m_takenAt = -1;     // when; below 0 = not taken from the arm
		readonly bool[] m_deviceGripWas = new bool[2];

		// Off the arm and in no hand it hangs on a holder of its own, put every frame where the thing it lies on is.  It is
		// never made a child of that thing: the game's menu canvas can hang beside the device, and would be destroyed with it.
		Transform m_deviceHolder;
		bool m_deviceLoose, m_deviceFalling;
		float m_deviceFallSpeed;
		Transform m_looseOn;              // the part or the cabin; none = the ground
		Vector3 m_looseAt, m_looseRest;   // where it is and where it comes to rest, in that thing's own measure
		Quaternion m_looseTurn = Quaternion.identity, m_looseRestTurn = Quaternion.identity;

		// On the ground the place is a latitude, longitude and height: the planet's own middle is too far away to measure
		// centimetres from.
		double m_groundLatitude, m_groundLongitude, m_groundAltitude;
		CelestialBody m_groundBody;

		static readonly RaycastHit[] s_fallHits = new RaycastHit[32];

		/// <summary>The wrist computer is in a hand or lying somewhere, not on the arm.</summary>
		bool DeviceOffArm => m_deviceHand != null || m_deviceLoose;

		static void LoadGrab(ConfigNode node)
		{
			node.TryGetValue(nameof(vrWristGrab), ref vrWristGrab);
		}

		// Place() hangs it on the arm again.
		void DeviceBackOnArm(string why)
		{
			m_deviceHand = null;
			m_deviceLoose = false;
			m_deviceFalling = false;
			m_looseOn = null;
			m_groundBody = null;
			if (why != null) Utils.Log("Wrist computer back on the arm: " + why);
		}

		void DestroyDeviceHolder()
		{
			if (m_deviceHolder == null) return;
			// the game's menus must not go with it
			if (s_menuAnchor != null && s_menuAnchor.IsChildOf(m_deviceHolder)) s_menuAnchor.SetParent(null, false);
			Destroy(m_deviceHolder.gameObject);
			m_deviceHolder = null;
			m_deviceLoose = false;
		}

		// from the measure of the thing it lies on to the world, and back
		Vector3 LooseToWorld(Vector3 local)
		{
			if (m_looseOn != null) return m_looseOn.TransformPoint(local);
			return (Vector3)m_groundBody.GetWorldSurfacePosition(m_groundLatitude, m_groundLongitude, m_groundAltitude) + (Quaternion)m_groundBody.bodyTransform.rotation * local;
		}

		Vector3 WorldToLoose(Vector3 world)
		{
			if (m_looseOn != null) return m_looseOn.InverseTransformPoint(world);
			Vector3 spot = m_groundBody.GetWorldSurfacePosition(m_groundLatitude, m_groundLongitude, m_groundAltitude);
			return Quaternion.Inverse(m_groundBody.bodyTransform.rotation) * (world - spot);
		}

		Quaternion LooseRotation => m_looseOn != null ? m_looseOn.rotation : m_groundBody.bodyTransform.rotation;

		// The hand is close enough to the device to take it, and closer to it than to a box docked above it.
		bool NearDevice(Hand hand)
		{
			// a grip that holds a ladder or something in the cabin is that thing's
			if (hand == null || hand.heldObject != null) return false;
			Transform root = m_root.transform;
			Vector3 middle = root.TransformPoint(new Vector3(0, 0.02f, 0));
			float reach = DeviceGrabReach * Mathf.Max(hand.transform.lossyScale.x, 1e-6f) * Mathf.Max(1.0f, vrWristScale);
			float distance = Mathf.Min(Vector3.Distance(hand.transform.position, middle), Vector3.Distance(hand.FingertipPosition, middle));
			if (distance > reach) return false;
			bool boxAbove = (m_hologramOn && !MenuOffArm) || Docked() != null;
			if (boxAbove && Vector3.Distance(hand.transform.position, root.TransformPoint(DockPoint())) < distance) return false;
			return true;
		}

		// Called every frame after Place().  True while the device is off the arm.
		void UpdateDeviceGrab(Hand leftHand, Hand rightHand)
		{
			bool rightGrip = GripHeld(rightHand), leftGrip = GripHeld(leftHand);
			bool rightPressed = rightGrip && !m_deviceGripWas[0], leftPressed = leftGrip && !m_deviceGripWas[1];
			m_deviceGripWas[0] = rightGrip;
			m_deviceGripWas[1] = leftGrip;
			if (!vrWristGrab)
			{
				if (DeviceOffArm) DeviceBackOnArm("grabbing is switched off");
				return;
			}

			if (m_deviceHand == null)
			{
				// lying somewhere: it falls, rests, and comes back by itself when it is left far behind
				if (m_deviceLoose)
				{
					if (m_looseOn == null && m_groundBody == null) { DeviceBackOnArm("what it lay on is gone"); return; }
					if (m_looseOn == null && m_groundBody != FlightGlobals.currentMainBody) { DeviceBackOnArm("another world"); return; }
					Vector3 at = LooseToWorld(m_looseAt);
					if (m_deviceFalling)
					{
						m_deviceFallSpeed += (float)FlightGlobals.getGeeForceAtPosition(at).magnitude * Time.deltaTime;
						Vector3 rest = LooseToWorld(m_looseRest);
						at = Vector3.MoveTowards(at, rest, m_deviceFallSpeed * Time.deltaTime);
						m_looseAt = WorldToLoose(at);
						m_looseTurn = Quaternion.RotateTowards(m_looseTurn, m_looseRestTurn, 360.0f * Time.deltaTime);
						if ((at - rest).sqrMagnitude < 1e-8f)
						{
							m_looseAt = m_looseRest;
							m_looseTurn = m_looseRestTurn;
							m_deviceFalling = false;
						}
					}
					m_deviceHolder.position = at;
					m_deviceHolder.rotation = LooseRotation * m_looseTurn;
					Camera head = HeadCamera();
					if (head != null && Vector3.Distance(head.transform.position, at) > LooseTooFar * Mathf.Max(leftHand.transform.lossyScale.x, 1e-6f)) { DeviceBackOnArm("left far behind"); return; }
				}

				if (m_grabPanel != null || m_holoGrabHand != null) return; // the hands are busy with a box
				// on the arm it rides the left hand, so only the right hand can take it; lying loose, either hand
				Hand taker = null;
				if (rightPressed && NearDevice(rightHand)) taker = rightHand;
				else if (leftPressed && m_deviceLoose && NearDevice(leftHand)) taker = leftHand;
				if (taker == null) return;

				Transform room = leftHand.transform.parent;
				m_takenAt = !m_deviceLoose && room != null ? Time.unscaledTime : -1;
				if (m_takenAt >= 0)
				{
					m_takenPlace = room.InverseTransformPoint(m_root.transform.position) - m_placeWrist;
					m_takenTurn = Quaternion.Inverse(room.rotation) * m_root.transform.rotation;
				}
				DeviceBackOnArm(null); // no longer lying anywhere
				m_deviceHand = taker;
				m_root.transform.SetParent(taker.transform, true);
				HapticUtils.Light(taker.handType);
				return;
			}

			if (!m_deviceHand.gameObject.activeInHierarchy) { DeviceBackOnArm("the hand that held it is gone"); return; }
			if (m_deviceHand == rightHand ? rightGrip : leftGrip) return;

			// let go
			Hand was = m_deviceHand;
			m_deviceHand = null;
			Transform space = leftHand.transform.parent;
			if (space == null || !m_placeKnown) { DeviceBackOnArm("no play space"); return; }

			Vector3 place = space.InverseTransformPoint(m_root.transform.position);
			Quaternion turn = Quaternion.Inverse(space.rotation) * m_root.transform.rotation;
			// Pointing at the screen is often done with the other fingers closed on the grip: a short squeeze that didn't
			// move it must not spoil the place it was set to.
			if (m_takenAt >= 0 && Time.unscaledTime - m_takenAt < 0.35f && Vector3.Distance(place - m_placeWrist, m_takenPlace) < 0.03f && Quaternion.Angle(turn, m_takenTurn) < 15.0f)
			{
				DeviceBackOnArm("only a short squeeze, its place is kept");
				return;
			}
			if (was == leftHand)
			{
				// put on with the hand that wears it: it goes back where it was set
				DeviceBackOnArm("put back with the left hand");
				return;
			}

			// how far from the forearm: the line from the wrist back toward the elbow
			Vector3 along = -m_placeToward.normalized;
			float t = Mathf.Clamp(Vector3.Dot(place - m_placeWrist, along), -0.05f, 0.25f);
			float offArm = Vector3.Distance(place, m_placeWrist + along * t);
			if (offArm <= ArmLockReach)
			{
				LockOnArm(place, turn);
				DeviceBackOnArm("locked on where it was let go");
				HapticUtils.Light(SteamVR_Input_Sources.LeftHand);
				return;
			}
			LetFall();
		}

		// The pose it was let go in becomes the settings: three distances and three angles, the same ones the sliders set.
		void LockOnArm(Vector3 place, Quaternion turn)
		{
			// the settings' angles are applied as twist (about x), then swing (about y), then tip (about z)
			Matrix4x4 m = Matrix4x4.Rotate(Quaternion.Inverse(m_placeBase) * turn);
			float swing = Mathf.Asin(Mathf.Clamp(m.m02, -1.0f, 1.0f)) * Mathf.Rad2Deg;
			float twist = Mathf.Atan2(-m.m12, m.m22) * Mathf.Rad2Deg;
			float tip = Mathf.Atan2(-m.m01, m.m00) * Mathf.Rad2Deg;
			if (Mathf.Abs(m.m02) > 0.9998f)
			{
				// swung square across the arm, twist and tip turn it about the same line: all of it goes into the twist
				twist = Mathf.Atan2(m.m21, m.m11) * Mathf.Rad2Deg;
				tip = 0;
			}
			vrWristTwist = Mathf.Clamp(Mathf.Round(twist), MinTwist, MaxTwist);
			vrWristYaw = Mathf.Clamp(Mathf.Round(swing), MinWristTilt, MaxWristTilt);
			vrWristPitch = Mathf.Clamp(Mathf.Round(tip), MinWristTilt, MaxWristTilt);

			Quaternion set = m_placeBase * Quaternion.AngleAxis(vrWristTwist, Vector3.right) * Quaternion.AngleAxis(vrWristYaw, Vector3.up) * Quaternion.AngleAxis(vrWristPitch, Vector3.forward);
			Vector3 offset = Quaternion.Inverse(set) * (place - m_placeWrist);
			vrWristUpArm = Mathf.Clamp(Mathf.Round(-offset.x * 1000.0f) / 1000.0f, MinAlongArm, MaxAlongArm);
			vrWristLift = Mathf.Clamp(Mathf.Round(offset.y * 1000.0f) / 1000.0f, MinWristOffset, MaxWristOffset);
			vrWristSide = Mathf.Clamp(Mathf.Round(offset.z * 1000.0f) / 1000.0f, MinWristOffset, MaxWristOffset);
			Utils.Log("Wrist computer set by hand: up the arm " + vrWristUpArm.ToString("F3") + ", lift " + vrWristLift.ToString("F3") + ", side " + vrWristSide.ToString("F3")
				+ ", twist " + vrWristTwist.ToString("F0") + ", swing " + vrWristYaw.ToString("F0") + ", tip " + vrWristPitch.ToString("F0"));
			try { SettingsWindow.SaveNow(); }
			catch (Exception e) { Utils.LogWarning("Wrist computer's new place could not be saved: " + e.Message); }
		}

		// Nothing falls in orbit.  A kerbal beside a ship on an airless world counts as "sub-orbital" when it jumps or
		// climbs, so the height above the ground is looked at too.
		static bool ThingsFall()
		{
			Vessel vessel = FlightGlobals.ActiveVessel;
			if (vessel == null) return false;
			if (vessel.LandedOrSplashed || vessel.situation == Vessel.Situations.PRELAUNCH || vessel.situation == Vessel.Situations.FLYING) return true;
			return vessel.heightFromTerrain >= 0 && vessel.heightFromTerrain < 500;
		}

		// Let go away from the arm: it drops to whatever is below and stays there, on the ship or the ground.
		void LetFall()
		{
			Transform root = m_root.transform;
			Vector3 from = root.position;
			Vector3 handScale = root.parent != null ? root.parent.lossyScale : Vector3.one;
			bool inside = Scene.IsInIVA();
			bool falls = ThingsFall();
			Transform on = null;
			CelestialBody ground = null;
			Vector3 rest = from, normal = root.up;

			if (falls)
			{
				Vector3 down = ((Vector3)FlightGlobals.getGeeForceAtPosition(inside ? FlightGlobals.ActiveVessel.GetWorldPos3D() : (Vector3d)from)).normalized;
				// the cabin is a place of its own, turned its own way
				if (inside) down = (InternalSpace.WorldToInternal(Quaternion.identity) * down).normalized;
				normal = -down;

				// inside: the cabin; outside: parts, the ground and buildings, loose parts
				int solid = inside ? 1 << 20 : (1 << 0) | (1 << 15) | (1 << 19);
				int count = Physics.RaycastNonAlloc(from, down, s_fallHits, 60.0f, solid, QueryTriggerInteraction.Ignore);
				float nearest = float.MaxValue;
				Part part = null;
				for (int i = 0; i < count; i++)
				{
					if (s_fallHits[i].distance >= nearest) continue;
					Part below = inside ? null : s_fallHits[i].collider.GetComponentInParent<Part>();
					if (below != null && below.vessel != null && below.vessel.isEVA) continue; // through a kerbal, not onto one
					nearest = s_fallHits[i].distance;
					part = below;
					rest = s_fallHits[i].point;
					normal = s_fallHits[i].normal;
				}
				bool found = nearest < float.MaxValue;
				if (inside)
				{
					on = PinAnchor();
					if (!found)
					{
						// many cabins have no floor to hit: about where a seated kerbal's floor is
						Camera head = HeadCamera();
						float drop = head != null ? 0.9f * Mathf.Max(handScale.x, 1e-6f) - Vector3.Dot(from - head.transform.position, down) : 0;
						rest = from + down * Mathf.Max(drop, 0);
					}
				}
				else if (found)
				{
					if (part != null) on = part.transform;
					else ground = FlightGlobals.currentMainBody;
				}
				rest += normal * (0.015f * Mathf.Max(root.lossyScale.x, 1e-6f));
			}
			else
			{
				// in space it stays by the nearest ship
				on = PinAnchor();
				if (FlightGlobals.currentMainBody != null && on == FlightGlobals.currentMainBody.transform) on = null;
			}
			if (on == null && ground == null)
			{
				DeviceBackOnArm("nothing to leave it on here");
				return;
			}

			m_looseOn = on;
			m_groundBody = ground;
			if (ground != null) ground.GetLatLonAlt(rest, out m_groundLatitude, out m_groundLongitude, out m_groundAltitude);
			m_looseAt = WorldToLoose(from);
			m_looseRest = WorldToLoose(rest);
			Quaternion back = Quaternion.Inverse(LooseRotation);
			m_looseTurn = back * root.rotation;
			m_looseRestTurn = back * (Quaternion.FromToRotation(root.up, normal) * root.rotation); // it comes to lie on its back, screen up
			m_deviceFalling = falls;
			m_deviceFallSpeed = 0;
			m_deviceLoose = true;

			if (m_deviceHolder == null)
			{
				m_deviceHolder = new GameObject("KVR_WristLoose").transform;
				DontDestroyOnLoad(m_deviceHolder.gameObject); // like the hands it otherwise hangs on
			}
			m_deviceHolder.position = from;
			m_deviceHolder.rotation = root.rotation;
			m_deviceHolder.localScale = handScale; // the same metres as the hand
			root.SetParent(m_deviceHolder, false);
			root.localPosition = Vector3.zero;
			root.localRotation = Quaternion.identity;
			root.localScale = Vector3.one * vrWristScale;
			Utils.Log("Wrist computer let go off the arm, " + (falls ? "falling onto " : "left by ") + (on != null ? on.name : "the ground"));
		}
	}
}
