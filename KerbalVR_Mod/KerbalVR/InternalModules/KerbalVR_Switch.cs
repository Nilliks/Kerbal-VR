using KerbalVR.IVAAdaptors;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using Valve.VR;
using Valve.VR.InteractionSystem;

namespace KerbalVR.InternalModules
{
	public class VRSwitch : InternalModule
	{
		// KerbalVRConfig node in settings.cfg
		public static bool vrSwitchGuard = true; // a hand that only passes by or through the panel doesn't flip switches
		const float MaxTouchSpeed = 1.0f;     // faster than this the hand is on its way somewhere else
		const float FlipAgainSeconds = 0.5f;  // a finger still lying there after a flip doesn't flip it straight back

		[KSPField]
		public string switchTransformName = string.Empty;

		[KSPField]
		public Vector3 rotationAxis = Vector3.right;

		[KSPField]
		public Vector3 zeroVector = Vector3.up;

		[KSPField]
		public float minAngle = -40;

		[KSPField]
		public float maxAngle = 40;

		/// <summary>
		/// If has a cover, whether the cover turns off the switch when closed
		/// </summary>
		[KSPField]
		public bool coverTurnsOffSwitch = true;

		[KSPField]
		public bool triState = false;

		VRSwitchInteractionListener interactionListener = null;
		VRCover cover = null;
		internal float currentAngle = 0;
		internal float middleAngle = 0;

		internal IVASwitch m_ivaSwitch;

#if PROP_GIZMOS
		GameObject gizmo;
		GameObject arrow;
#endif
		private void Start()
		{
			middleAngle = (maxAngle + minAngle) / 2f;

			var switchTransform = internalProp.FindModelTransform(switchTransformName);
			m_ivaSwitch = IVASwitch.ConstructSwitch(this, switchTransform);

			if (interactionListener == null)
			{
				interactionListener = Util.FindOrAddComponent<VRSwitchInteractionListener>(switchTransform.gameObject);
				interactionListener.switchModule = this;
				interactionListener.enabled = true;
				interactionListener.SetAngleToSwitchState();

#if PROP_GIZMOS
				if (arrow == null)
				{
					arrow = Utils.CreateArrow(Color.cyan, 0.2f);
					arrow.transform.SetParent(switchTransform.parent, false);
					arrow.transform.localRotation = Quaternion.LookRotation(rotationAxis);
					Utils.SetLayer(arrow, 20);
				}

				if (gizmo == null)
				{
					gizmo = Utils.CreateGizmo();
					gizmo.transform.SetParent(switchTransform, false);
					Utils.SetLayer(gizmo, 20);
				}
#endif
			}

			cover = gameObject.GetComponent<VRCover>();
			if (cover && coverTurnsOffSwitch)
			{
				cover.OnCoverClose += Cover_OnCoverClose;

				// initialize cover state, since switch might be on when vehicle spawns (like gears)
				cover.SetState(m_ivaSwitch.CurrentState);
			}
		}

		void OnDestroy()
		{
			if (cover && coverTurnsOffSwitch)
			{
				cover.OnCoverClose -= Cover_OnCoverClose;
			}	
		}

		/// <summary>
		/// Event callback when cover is closed
		/// </summary>
		private void Cover_OnCoverClose()
		{
			m_ivaSwitch.SetState(false);
			interactionListener.SetAngle(maxAngle);
		}

		class VRSwitchInteractionListener : MonoBehaviour, IFingertipInteractable
		{
			public VRSwitch switchModule;

			Hand m_hand;
			float m_contactedAngle;
			bool m_interactable = false;
			/// <summary>
			/// Use to prevent sticky switch after toggle
			/// </summary>
			bool m_stateChanged = false;
			float m_flipTime = -10.0f;
			float m_ignoredLogTime = -10.0f;

			// Why a touch is not meant for this switch, or null.  The pods are small and the hands reach right through
			// their panels, so an arm raised to look at the wrist computer sweeps its fingertip across the switches.
			string NotMeant(Hand hand)
			{
				if (!vrSwitchGuard) return null;
				if (Time.unscaledTime - m_flipTime < FlipAgainSeconds) return "just flipped";
				if (hand.FingertipSpeed > MaxTouchSpeed) return "hand passing by";
				Vector3 outOfPanel = transform.parent.TransformDirection(switchModule.zeroVector);
				if (Vector3.Dot(hand.GripPosition - transform.position, outOfPanel) < 0.0f) return "hand is behind the panel";
				if (SteamVR_Actions.default_GrabGrip[hand.handType].state) return "hand is gripping";
				// the right hand is working the wrist computer or a flat screen: neither hand means the panel
				if (KerbalVR_WristComputer.OwnsTrigger(InteractionSystem.Instance.RightHand)) return "wrist computer in use";
				return null;
			}

			void LogTouch(Hand hand, string what)
			{
				Utils.Log($"Switch {switchModule.internalProp.propName}: {what} ({hand.handType}, fingertip {hand.FingertipSpeed:0.00} m/s)");
			}

			float GetFingertipAngle(Vector3 fingertipCenter)
			{
				Vector3 vec = fingertipCenter - transform.position;
				vec = transform.parent.InverseTransformDirection(vec);
				vec -= vec * Vector3.Dot(vec, switchModule.rotationAxis);
				vec = Vector3.Normalize(vec);

				Vector3 yaxis = Vector3.Cross(switchModule.rotationAxis, switchModule.zeroVector);

				float x = Vector3.Dot(vec, switchModule.zeroVector);
				float y = Vector3.Dot(vec, yaxis);

				return Mathf.Atan2(y, x) * Mathf.Rad2Deg;
			}

			public void OnEnter(Hand hand, Collider buttonCollider)
			{
				m_interactable = !switchModule.cover || switchModule.cover.IsOpen;

				string notMeant = m_interactable ? NotMeant(hand) : null;
				if (notMeant != null)
				{
					m_interactable = false;
					if (Time.unscaledTime - m_ignoredLogTime > 5.0f)
					{
						m_ignoredLogTime = Time.unscaledTime;
						LogTouch(hand, "touch ignored, " + notMeant);
					}
				}

				if (m_interactable)
				{
					m_hand = hand;
					enabled = true;
					m_contactedAngle = GetFingertipAngle(m_hand.FingertipPosition);
					m_stateChanged = false;

					HapticUtils.Light(hand.handType);
				}

				switchModule.m_ivaSwitch.SetAnimationsEnabled(false);
			}

			public void OnStay(Hand hand, Collider buttonCollider)
			{
				if (!m_stateChanged && m_interactable)
				{
					float newAngle = GetFingertipAngle(m_hand.FingertipPosition);
					float delta = newAngle - m_contactedAngle;

					if (delta > 180) delta -= 360;
					if (delta < -180) delta += 360;

					float angle = switchModule.currentAngle + delta;
					float clampedAngle = Mathf.Clamp(angle, switchModule.minAngle, switchModule.maxAngle);

					bool canSwitchOn, canSwitchOff;
					float switchOnThreshold, switchOffThreshold;
					if (switchModule.triState)
					{
						canSwitchOn = canSwitchOff = true;
						switchOnThreshold = (switchModule.minAngle + switchModule.middleAngle) / 2;
						switchOffThreshold = (switchModule.maxAngle + switchModule.middleAngle) / 2;
					}
					else
					{
						canSwitchOff = switchModule.m_ivaSwitch.CurrentState;
						canSwitchOn = !canSwitchOff;
						switchOnThreshold = switchOffThreshold = switchModule.middleAngle;
					}

					if (canSwitchOff && clampedAngle > switchOffThreshold)
					{
						// snap off
						switchModule.m_ivaSwitch.SetState(false);
						clampedAngle = switchModule.maxAngle;
						m_stateChanged = true;
						m_flipTime = Time.unscaledTime;
						LogTouch(hand, "off");
						HapticUtils.Snap(hand.handType);
					}
					else if (canSwitchOn && clampedAngle < switchOnThreshold)
					{
						// snap on
						switchModule.m_ivaSwitch.SetState(true);
						clampedAngle = switchModule.minAngle;
						m_stateChanged = true;
						m_flipTime = Time.unscaledTime;
						LogTouch(hand, "on");
						HapticUtils.Snap(hand.handType);
					}

					SetAngle(clampedAngle);
					m_contactedAngle = newAngle;
				}
			}

			public void OnExit(Hand hand, Collider buttonCollider)
			{
				StartCoroutine(OnExitDeferred());
			}

			IEnumerator OnExitDeferred()
			{
				yield return null; // wait a frame so that RPM can update
				SetAngleToSwitchState();
				switchModule.m_ivaSwitch.SetAnimationsEnabled(true);
			}

			internal void SetAngleToSwitchState()
			{
				if (switchModule.triState)
				{
					SetAngle(switchModule.middleAngle);
				}
				else
				{
					SetAngle(switchModule.m_ivaSwitch.CurrentState ? switchModule.minAngle : switchModule.maxAngle);
				}
			}

			internal void SetAngle(float angle)
			{
				switchModule.currentAngle = angle;
				transform.localRotation = Quaternion.AngleAxis(switchModule.currentAngle, switchModule.rotationAxis);
			}
		}
	}
}
