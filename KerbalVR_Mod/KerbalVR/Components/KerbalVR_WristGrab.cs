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
		Transform m_deviceHolder; // what it hangs on while it is off the arm and not in a hand
		Vector3 m_deviceRest;     // where it comes to rest, in the holder's parent
		bool m_deviceFalling;
		float m_deviceFallSpeed;
		readonly bool[] m_deviceGripWas = new bool[2];

		// Lying on the ground it hangs on a spot of its own, put back every frame from its latitude, longitude and
		// height: the planet's own middle is too far away to measure centimetres from.
		Transform m_groundSpot;
		double m_groundLatitude, m_groundLongitude, m_groundAltitude;
		Quaternion m_groundTurn = Quaternion.identity;
		CelestialBody m_groundBody;

		void DropGroundSpot()
		{
			if (m_groundSpot != null) Destroy(m_groundSpot.gameObject);
			m_groundSpot = null;
			m_groundBody = null;
		}

		/// <summary>The wrist computer is in a hand or lying somewhere, not on the arm.</summary>
		bool DeviceOffArm => m_deviceHand != null || m_deviceHolder != null;

		static void LoadGrab(ConfigNode node)
		{
			node.TryGetValue(nameof(vrWristGrab), ref vrWristGrab);
		}

		void DeviceBackOnArm(string why)
		{
			m_deviceHand = null;
			m_deviceFalling = false;
			if (m_deviceHolder != null)
			{
				if (m_root != null && m_root.transform.parent == m_deviceHolder) m_root.transform.SetParent(null, true);
				Destroy(m_deviceHolder.gameObject);
				m_deviceHolder = null;
			}
			DropGroundSpot();
			if (why != null) Utils.Log("Wrist computer back on the arm: " + why);
		}

		// The hand is close enough to the device to take it, and closer to it than to a box docked above it.
		bool NearDevice(Hand hand)
		{
			if (hand == null) return false;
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
				if (m_deviceHolder != null)
				{
					Camera head = HeadCamera();
					float metre = Mathf.Max(leftHand.transform.lossyScale.x, 1e-6f);
					if (m_deviceHolder.parent == null) { DeviceBackOnArm("what it lay on is gone"); return; }
					if (m_groundSpot != null)
					{
						if (m_groundBody == null || m_groundBody != FlightGlobals.currentMainBody) { DeviceBackOnArm("another world"); return; }
						m_groundSpot.position = m_groundBody.GetWorldSurfacePosition(m_groundLatitude, m_groundLongitude, m_groundAltitude);
						m_groundSpot.rotation = m_groundBody.bodyTransform.rotation * m_groundTurn;
					}
					if (head != null && Vector3.Distance(head.transform.position, m_root.transform.position) > LooseTooFar * metre) { DeviceBackOnArm("left far behind"); return; }
					if (m_deviceFalling)
					{
						Vector3 gee = FlightGlobals.getGeeForceAtPosition(m_deviceHolder.position);
						m_deviceFallSpeed += (float)gee.magnitude * Time.deltaTime;
						float unit = Mathf.Max(m_deviceHolder.parent.lossyScale.x, 1e-6f);
						m_deviceHolder.localPosition = Vector3.MoveTowards(m_deviceHolder.localPosition, m_deviceRest, m_deviceFallSpeed * Time.deltaTime / unit);
						if ((m_deviceHolder.localPosition - m_deviceRest).sqrMagnitude < 1e-8f) m_deviceFalling = false;
					}
				}

				if (m_grabPanel != null || m_holoGrabHand != null) return; // the hands are busy with a box
				// on the arm it rides the left hand, so only the right hand can take it; lying loose, either hand
				Hand taker = null;
				if (rightPressed && NearDevice(rightHand)) taker = rightHand;
				else if (leftPressed && m_deviceHolder != null && NearDevice(leftHand)) taker = leftHand;
				if (taker == null) return;

				m_deviceHand = taker;
				m_deviceFalling = false;
				m_root.transform.SetParent(taker.transform, true);
				if (m_deviceHolder != null) { Destroy(m_deviceHolder.gameObject); m_deviceHolder = null; }
				DropGroundSpot();
				HapticUtils.Light(taker.handType);
				return;
			}

			bool held = m_deviceHand == rightHand ? rightGrip : leftGrip;
			if (held && m_deviceHand.gameObject.activeInHierarchy) return;

			// let go
			Hand was = m_deviceHand;
			m_deviceHand = null;
			Transform space = leftHand.transform.parent;
			if (space == null || !m_placeKnown) { DeviceBackOnArm("no play space"); return; }

			Vector3 place = space.InverseTransformPoint(m_root.transform.position);
			Quaternion turn = Quaternion.Inverse(space.rotation) * m_root.transform.rotation;
			if (was == leftHand)
			{
				// put on with the hand that wears it: it goes back where it was set
				DeviceBackOnArm("put back with the left hand");
				return;
			}

			// how far from the forearm: the line from the wrist back toward the elbow
			Vector3 along = -m_placeToward.normalized;
			float t = Mathf.Clamp(Vector3.Dot(place - m_placeWrist, along), -0.05f, 0.32f);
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

		// Let go away from the arm: it drops to whatever is below and stays there, on the ship or the ground.
		void LetFall()
		{
			Transform root = m_root.transform;
			Vector3 from = root.position;
			Vector3 gee = FlightGlobals.getGeeForceAtPosition(from);
			Transform on = null;
			Vector3 rest = from;
			bool falls = false;
			if (gee.magnitude > 0.05)
			{
				const int solid = (1 << 0) | (1 << 15) | (1 << 19); // parts, the ground and buildings, loose parts
				if (Physics.Raycast(from, ((Vector3)gee).normalized, out RaycastHit hit, 60.0f, solid, QueryTriggerInteraction.Ignore))
				{
					Part part = hit.collider.GetComponentInParent<Part>();
					bool ownBody = part != null && FlightGlobals.ActiveVessel != null && part.vessel == FlightGlobals.ActiveVessel && part.vessel.isEVA;
					if (!ownBody)
					{
						rest = hit.point + hit.normal * (0.015f * Mathf.Max(root.lossyScale.x, 1e-6f));
						falls = true;
						if (part != null) on = part.transform;
						else if (FlightGlobals.currentMainBody != null)
						{
							// the ground: a spot of its own, kept in place by latitude, longitude and height
							DropGroundSpot();
							m_groundBody = FlightGlobals.currentMainBody;
							m_groundBody.GetLatLonAlt(rest, out m_groundLatitude, out m_groundLongitude, out m_groundAltitude);
							m_groundSpot = new GameObject("KVR_WristGroundSpot").transform;
							m_groundSpot.position = rest;
							m_groundSpot.rotation = Quaternion.identity;
							m_groundTurn = Quaternion.Inverse(m_groundBody.bodyTransform.rotation);
							on = m_groundSpot;
						}
					}
				}
			}
			// nothing to fall onto (in space, or held over the kerbal's own body): it stays by the nearest ship
			if (on == null) on = PinAnchor();
			if (on == null || (FlightGlobals.currentMainBody != null && on == FlightGlobals.currentMainBody.transform))
			{
				DeviceBackOnArm("nothing to leave it on here");
				return;
			}

			var holder = new GameObject("KVR_WristLoose");
			m_deviceHolder = holder.transform;
			m_deviceHolder.SetParent(on, false);
			m_deviceHolder.position = from;
			m_deviceHolder.rotation = root.rotation;
			// the holder measures in the same metres the hand does, whatever the thing it lies on measures in
			Vector3 parentScale = on.lossyScale, handScale = root.parent != null ? root.parent.lossyScale : Vector3.one;
			m_deviceHolder.localScale = new Vector3(handScale.x / Mathf.Max(Mathf.Abs(parentScale.x), 1e-6f), handScale.y / Mathf.Max(Mathf.Abs(parentScale.y), 1e-6f), handScale.z / Mathf.Max(Mathf.Abs(parentScale.z), 1e-6f));
			root.SetParent(m_deviceHolder, true);
			root.localPosition = Vector3.zero;
			root.localRotation = Quaternion.identity;
			root.localScale = Vector3.one * vrWristScale;
			m_deviceRest = on.InverseTransformPoint(rest);
			m_deviceFalling = falls;
			m_deviceFallSpeed = 0;
			Utils.Log("Wrist computer let go off the arm, " + (falls ? "falling onto " : "left by ") + on.name);
		}
	}
}
