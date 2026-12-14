using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using Valve.VR;

namespace KerbalVR
{
	static class UnityObjectExtensions
	{
		// if an object reference isn't actually null but pointing to a destroyed object, then obj?.name will throw a NullReferenceException.  Use this instead.
		public static string SafeName(this UnityEngine.Object obj)
		{
			return obj == null ? null : obj.name;
		}
	}

	// This component gets added to each hand, and represents the ladder that hand is grabbing (both IVA and EVA)
	public class VRLadder : InteractableBehaviour
	{
		public Transform LadderTransform;

		Vector3 m_grabbedPosition;
		Vector3 velocity;

		public static readonly string COLLIDER_TAG = "Ladder";

		void Start()
		{
			SkeletonPoser = Utils.GetOrAddComponent<SteamVR_Skeleton_Poser>(gameObject);
			SkeletonPoser.skeletonMainPose = SkeletonPose_HandleRailGrabPose.GetInstance();
			SkeletonPoser.Initialize();

			OnGrab += OnGrabbed;
			OnRelease += OnReleased;
		}

		// True while this grip started the game's own ladder climbing: the hand then neither moves the kerbal nor lets
		// go of the ladder when the grip is released (the stick climbs, the jump button lets go).
		bool m_stockClimb;

		private void OnReleased(Hand hand)
		{
			Utils.Log($"VRLadder.OnReleased: {hand.handType} - LadderTransform {LadderTransform.SafeName()}");

			if (m_stockClimb)
			{
				m_stockClimb = false;
				return;
			}

			if (hand.otherHand.heldObject is VRLadder otherLadder && otherLadder.GrabbedHand == hand.otherHand)
			{
				Utils.Log($"VRLadder.OnReleased: other hand is holding ladder {otherLadder.LadderTransform?.name}");
				return;
			}

			var kerbalEVA = FlightGlobals.ActiveVessel.evaController;

			if (kerbalEVA != null)
			{
				var evafsm = kerbalEVA.GetComponent<KerbalVR_EVAFSM>();
				// TODO: we probably don't want to let go on the first release after grabbing the ladder,
				// but that state should probably also be in some kind of EVA controller class
				// and have this class just send it notifications
				if (kerbalEVA.OnALadder)
				{
					//kerbalEVA.fsm.RunEvent(kerbalEVA.On_ladderLetGo);
				}

				kerbalEVA.fsm.RunEvent(evafsm.m_vrReleaseLadderEvent);
				kerbalEVA.vessel.gravityMultiplier = 1;
				kerbalEVA._rigidbody.detectCollisions = true;
			}
			else
			{
				FreeIva.KerbalIvaAddon.Instance.KerbalIva.FreezeUpdates = false;
				FreeIva.KerbalIvaAddon.Instance.KerbalIva.KerbalRigidbody.interpolation = RigidbodyInterpolation.Interpolate;
				FreeIva.KerbalIvaAddon.Instance.KerbalIva.KerbalRigidbody.velocity = velocity;
				FreeIva.KerbalIvaAddon.Instance.KerbalIva.KerbalRigidbody.WakeUp();
				velocity = Vector3.zero;
			}
		}

		private void OnGrabbed(Hand hand)
		{
			m_grabbedPosition = LadderTransform.InverseTransformPoint(hand.GripPosition);
			Utils.Log($"VRLadder.OnGrabbed: {hand.handType} - LadderTransform {LadderTransform.SafeName()}; LadderTransform {LadderTransform.position}; grabbedPosition {m_grabbedPosition}");
			HapticUtils.Heavy(hand.handType);

			// VRLadder is weird because the interactable is on the hand, not the ladder - so the normal OnOtherHandGrab even won't be used
			// if the other hand was already holding a ladder, detach it because only one hand can control the kerbal's motion at once (for now)
			if (hand.otherHand.heldObject is VRLadder otherLadder)
			{
				otherLadder.GrabbedHand = null;
			}

			var kerbalEVA = FlightGlobals.ActiveVessel.evaController;

			if (kerbalEVA != null)
			{
				var ladderTriggers = AccessTools.FieldRefAccess<KerbalEVA, List<Collider>>(kerbalEVA, "currentLadderTriggers");
				var evafsm = kerbalEVA.GetComponent<KerbalVR_EVAFSM>();

				// Grip as the "grab ladder" button: start the game's own ladder climbing, as the F key does on a keyboard
				m_stockClimb = false;

				// Already climbing the game's way: another grip changes nothing.  (Without this the grip would pull the
				// kerbal off the game's ladder into the hand-over-hand hold, and letting go would drop it.)
				if (KerbalVR_EvaBody.vrLadderGripStock && Core.IsVrRunning && (kerbalEVA.OnALadder || kerbalEVA.fsm.CurrentState == kerbalEVA.st_ladder_acquire))
				{
					m_stockClimb = true;
					return;
				}
				if (KerbalVR_EvaBody.vrLadderGripStock && Core.IsVrRunning && !kerbalEVA.OnALadder && !(evafsm != null && evafsm.HoldingOn) &&
					kerbalEVA.VesselUnderControl && !EVAConstructionModeController.MovementRestricted)
				{
					Collider ladderCollider = LadderTransform.GetComponent<Collider>();
					if (ladderCollider != null && !ladderTriggers.Contains(ladderCollider)) ladderTriggers.Add(ladderCollider);

					KFSMState before = kerbalEVA.fsm.CurrentState;
					kerbalEVA.fsm.RunEvent(kerbalEVA.On_ladderGrabStart);
					if (kerbalEVA.fsm.CurrentState != before || kerbalEVA.OnALadder)
					{
						m_stockClimb = true;
						Utils.Log("VRLadder: grip started the stock ladder climb");
						return;
					}
					// the game would not start its climb from the state the kerbal is in: fall back to holding on by hand
				}

				ladderTriggers.Clear();
				ladderTriggers.Add(LadderTransform.GetComponent<Collider>());

				//kerbalEVA.fsm.RunEvent(kerbalEVA.On_ladderGrabStart);
				kerbalEVA.fsm.RunEvent(evafsm.m_vrGrabLadderEvent);
			}
			else if (FreeIva.KerbalIvaAddon.Instance.buckled)
			{
				FreeIva.KerbalIvaAddon.Instance.Unbuckle();
				FreeIva.KerbalIvaAddon.Instance.KerbalIva.FreezeUpdates = true;
			}
		}

		static float x_gain = 10f;
		static float x_maxOffset = 0.1f;

		void FixedUpdate()
		{
			if (IsGrabbed)
			{
				var kerbalEVA = FlightGlobals.ActiveVessel.evaController;

				if (LadderTransform == null)
				{
					GrabbedHand = null;
					return;
				}
				if (m_stockClimb) return;

				Vector3 offset = GrabbedHand.GripPosition - LadderTransform.TransformPoint(m_grabbedPosition);
				Rigidbody rigidBody;

				if (kerbalEVA != null)
				{
					rigidBody = kerbalEVA._rigidbody;

					// Only move the kerbal when it is really hanging from the hand.  In any other state (ragdoll, getting
					// up, a seat...) the game is still moving it, with gravity and collisions on, and the two fight.
					var evafsm = kerbalEVA.GetComponent<KerbalVR_EVAFSM>();
					if (evafsm != null && !evafsm.HoldingOn)
					{
						kerbalEVA.fsm.RunEvent(evafsm.m_vrGrabLadderEvent);
						if (!evafsm.HoldingOn) return;
					}

					var ladderRigidBody = LadderTransform.GetComponent<Collider>()?.attachedRigidbody;

					Vector3 Vtgt = (ladderRigidBody 
						? (ladderRigidBody.velocity + Vector3.Cross(ladderRigidBody.angularVelocity, rigidBody.worldCenterOfMass - ladderRigidBody.worldCenterOfMass)) 
						: Vector3.zero);

					rigidBody.velocity = -offset / Time.fixedDeltaTime + Vtgt;

					// The hand hangs off the kerbal, so any spin the kerbal still has (from the ladder it just left, a
					// bump, or the jetpack) moves the hand, and the line above then swings the whole kerbal around the
					// handhold to compensate: it ends up whirling around its own hand.  Nothing else stops that spin in
					// this state, so while holding on the kerbal turns exactly as the thing it holds does.
					rigidBody.angularVelocity = ladderRigidBody ? ladderRigidBody.angularVelocity : Vector3.zero;
				}
				else
				{
					float offsetMag = offset.magnitude;
					if (offsetMag > x_maxOffset)
					{
						offset = offset.normalized * x_maxOffset;
					}

					rigidBody = FreeIva.KerbalIvaAddon.Instance.KerbalIva.KerbalRigidbody;
					//rigidBody.MovePosition(rigidBody.position - offset);
					// rigidBody.AddForce(-offset / Time.fixedDeltaTime, ForceMode.VelocityChange);
					rigidBody.velocity = -offset / Time.fixedDeltaTime;

					// Debug.Log($"KerbalVR ladder: Offset {offset.magnitude}; Floating Origin: {FloatingOrigin.Offset.magnitude}; thisFrame: {FloatingOrigin.fetch.SetOffsetThisFrame}");
				}

				velocity = (x_gain * -offset / Time.fixedDeltaTime + velocity) / (1 + x_gain);
			}
		}
	}
}
