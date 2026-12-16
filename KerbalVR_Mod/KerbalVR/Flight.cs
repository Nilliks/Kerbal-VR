
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.XR;
using Valve.VR;
using HarmonyLib;
using KSP.UI;
using System.Reflection;
using System.Reflection.Emit;
using System.Collections;

namespace KerbalVR
{
	[KSPAddon(KSPAddon.Startup.Flight, false)]
	public class FirstPersonKerbalFlight : MonoBehaviour
	{
		public static FirstPersonKerbalFlight Instance { get; private set; }

		Kerbal m_lastKerbal= null;
		HeadUpDisplay m_headUpDisplay = null;

		static readonly float EVA_PRECISION_MODE_SCALE = 0.5f;
		static float EVA_FLOATING_ROTATION_SCALE = 0.25f;

		bool m_jetpackPrecisionMode = true;
		bool JetpackPrecisionMode
		{
			get { return m_jetpackPrecisionMode; }
			set
			{
				m_jetpackPrecisionMode = value;
				FirstPerson.FirstPersonEVA.instance.state.eva_throttle = m_jetpackPrecisionMode ? EVA_PRECISION_MODE_SCALE : 1.0f;
			}
		}

		bool m_isSprinting = false;
		bool m_lookStickIsRoll = false;

		SteamVR_Action_Vector2 m_moveStickAction;
		SteamVR_Action_Vector2 m_lookStickAction;
		SteamVR_Action_Single m_rcsUpAction;
		SteamVR_Action_Single m_rcsDownAction;
		SteamVR_Action_Boolean m_toggleRCSAction;
		SteamVR_Action_Boolean m_toggleLightAction;
		SteamVR_Action_Boolean m_jumpAction;
		SteamVR_Action_Boolean m_sprintAction;
		SteamVR_Action_Boolean m_swapRollYawAction;
		SteamVR_Action_Boolean m_plantFlagAction;

		public void Awake()
		{
			Utils.Log("Flight.Awake");

			Instance = this;

			GameEvents.OnCameraChange.Add(OnCameraChange);
			GameEvents.onVesselChange.Add(OnVesselChange);

			m_headUpDisplay = new GameObject("HUDCanvas").AddComponent<HeadUpDisplay>();

			if (Core.IsVrEnabled)
			{
				m_moveStickAction = SteamVR_Input.GetVector2Action("MoveStick");
				m_lookStickAction = SteamVR_Input.GetVector2Action("LookStick");
				m_rcsUpAction = SteamVR_Input.GetSingleAction("RCSUp");
				m_rcsDownAction = SteamVR_Input.GetSingleAction("RCSDown");
				m_toggleRCSAction = SteamVR_Input.GetBooleanAction("ToggleRCS");
				m_toggleLightAction = SteamVR_Input.GetBooleanAction("ToggleLight");
				m_jumpAction = SteamVR_Input.GetBooleanAction("Jump");
				m_sprintAction = SteamVR_Input.GetBooleanAction("Sprint");
				m_swapRollYawAction = SteamVR_Input.GetBooleanAction("SwapRollYaw");
				m_plantFlagAction = SteamVR_Input.GetBooleanAction("PlantFlag");

				m_toggleRCSAction.onStateDown += ToggleRCS_OnStateDown;
				m_toggleLightAction.onStateDown += ToggleLight_OnStateDown;
				m_sprintAction.onStateDown += Sprint_OnStateDown;
				m_swapRollYawAction.onStateDown += SwapRollYaw_OnStateDown;
				m_jumpAction.onStateDown += Jump_OnStateDown;
				m_plantFlagAction.onStateDown += PlantFlag_OnStateDown;
			}
		}

		private void OnVesselChange(Vessel data)
		{
			OnCameraChange(CameraManager.Instance.currentCameraMode);
		}

		public void LateUpdate()
		{
			if (GameSettings.CAMERA_MODE.GetKeyDown())
			{
				KerbalVR.Core.ResetVRPosition();
			}
		}

		public void OnDestroy()
		{
			Utils.Log("Flight.OnDestroy");
			GameEvents.OnCameraChange.Remove(OnCameraChange);
			GameEvents.onVesselChange.Remove(OnVesselChange);

			if (KerbalVR.InteractionSystem.Instance != null)
			{
				KerbalVR.InteractionSystem.Instance.transform.parent = null;
			}

			Destroy(m_headUpDisplay);

			Instance = null;

			if (Core.IsVrEnabled)
			{
				m_toggleRCSAction.onStateDown -= ToggleRCS_OnStateDown;
				m_toggleLightAction.onStateDown -= ToggleLight_OnStateDown;
				m_sprintAction.onStateDown -= Sprint_OnStateDown;
				m_swapRollYawAction.onStateDown -= SwapRollYaw_OnStateDown;
				m_jumpAction.onStateDown -= Jump_OnStateDown;
				m_plantFlagAction.onStateDown -= PlantFlag_OnStateDown;
			}
		}

		// Note, jumping in EVA isn't handled here; it's hooked into the kerbal FSM.  This is just for exiting an external seat or getting off a ladder
		private void Jump_OnStateDown(SteamVR_Action_Boolean fromAction, SteamVR_Input_Sources fromSource)
		{
			var kerbalEVA = KerbalVR.Scene.GetKerbalEVA();

			if (kerbalEVA != null)
			{
				if (kerbalEVA.IsSeated())
				{
					kerbalEVA.OnDeboardSeat();
					KerbalVR.Scene.EnterFirstPerson();
				}
				else if (kerbalEVA.OnALadder)
				{
					kerbalEVA.fsm.RunEvent(kerbalEVA.On_ladderLetGo);
				}
			}
		}

		private void PlantFlag_OnStateDown(SteamVR_Action_Boolean fromAction, SteamVR_Input_Sources fromSource)
		{
			var kerbalEVA = KerbalVR.Scene.GetKerbalEVA();

			if (kerbalEVA != null && kerbalEVA.CanPlantFlag())
			{
				kerbalEVA.PlantFlag();
			}
		}

		public void OnSeatBoarded()
		{
			OnCameraChange(CameraManager.Instance.currentCameraMode);
		}

		void RestoreLastKerbal()
		{
			// restore kerbal arms
			if (m_lastKerbal != null)
			{
				SetArmBoneScale(m_lastKerbal.transform, Vector3.one);
				m_lastKerbal.headTransform.gameObject.SetActive(true);
				m_lastKerbal = null;
				UpdateBodyVisibility();
			}
		}

		public void OnIVACameraKerbalChange()
		{
			RestoreLastKerbal();

			FixIVACamera();
		}

		private void OnCameraChange(CameraManager.CameraMode mode)
		{
			RestoreLastKerbal();
			UISystem.Instance.ModeChanged();
			m_headUpDisplay.enabled = false;

			var kerbalEVA = KerbalVR.Scene.GetKerbalEVA();

			if (KerbalVR.Core.IsVrRunning)
			{
				KerbalVR.Core.SetVrRunningDesired(mode != CameraManager.CameraMode.Map);
			}
			KerbalVR.Core.SetActionSetActive("EVA", kerbalEVA != null);

			if (kerbalEVA != null)
			{
				FixEVACamera(kerbalEVA);
			}
			else if (mode == CameraManager.CameraMode.IVA)
			{
				// no longer resetting position between camera swaps because the camera changes orientation between iva/eva
				// e.g. you turn 180 to reach a hatch behind you; you don't want that becoming the new base position
				//ResetVRPosition();
				FixIVACamera();
			}
			else if (mode == CameraManager.CameraMode.Internal)
			{
				// this is mainly for ProbeControlRoom
				FixInternalCamera();
			}
			else if (mode == CameraManager.CameraMode.Flight)
			{
				FixFlightCamera();
			}

			InteractionSystem.Instance.UseIVAProfile = Scene.IsInIVA();
		}
		
		private void FixFlightCamera()
		{
			KerbalVR.InteractionSystem.Instance.transform.SetParent(FlightCamera.fetch.transform, false);
			KerbalVR.InteractionSystem.Instance.transform.localPosition = Vector3.zero;
			KerbalVR.InteractionSystem.Instance.transform.localRotation = Quaternion.identity;
			VrScale.Apply();
		}

		internal void FixInternalCamera()
		{
			Utils.Log("Flight.FixInternalCamera");

			if (KerbalVR.InteractionSystem.Instance == null) return;

			var eyeTransform = CameraUtils.CreateVRAnchor(InternalCamera.Instance._camera).transform;

			// counter-scale whatever might be on the parent
			Vector3 eyeScale = eyeTransform.lossyScale;
			eyeTransform.localScale = new Vector3(1.0f / eyeScale.x, 1.0f / eyeScale.y, 1.0f / eyeScale.z);

			InternalCamera.Instance.transform.localScale = Vector3.one;
			KerbalVR.InteractionSystem.Instance.transform.localScale = Vector3.one;

			KerbalVR.InteractionSystem.Instance.transform.SetParent(InternalCamera.Instance.transform.parent, false);
			KerbalVR.InteractionSystem.Instance.transform.localPosition = Vector3.zero;
			KerbalVR.InteractionSystem.Instance.transform.localRotation = Quaternion.identity;
			VrScale.Apply();
		}

		static readonly string[] ArmBones = { "bn_l_arm01", "bn_r_arm01" };

		readonly List<Renderer> m_hiddenBodyRenderers = new List<Renderer>();

		/// <summary>
		/// Hides or shows the body of the kerbal you are looking out of, according to the hideIvaBody setting.
		/// </summary>
		internal void UpdateBodyVisibility()
		{
			// put back anything we hid before
			foreach (Renderer renderer in m_hiddenBodyRenderers)
			{
				if (renderer != null) renderer.enabled = true;
			}
			m_hiddenBodyRenderers.Clear();

			if (FirstPersonKerbalAddon.hideIvaBody && m_lastKerbal != null)
			{
				// the VR hands hang off the kerbal's eye transform in the cockpit, so they are children of the kerbal too:
				// they are not part of the body and must stay visible
				Transform hands = KerbalVR.InteractionSystem.Instance != null ? KerbalVR.InteractionSystem.Instance.transform : null;
				foreach (Renderer renderer in m_lastKerbal.GetComponentsInChildren<Renderer>())
				{
					if (hands != null && renderer.transform.IsChildOf(hands)) continue;
					if (renderer.GetComponentInParent<KerbalVR.Hand>() != null) continue;
					if (renderer.enabled)
					{
						renderer.enabled = false;
						m_hiddenBodyRenderers.Add(renderer);
					}
				}
			}
		}

		void SetArmBoneScale(Transform kerbalTransform, Vector3 scale)
		{
			if (kerbalTransform != null)
			{
				foreach (var meshRenderer in kerbalTransform.gameObject.GetComponentsInChildren<SkinnedMeshRenderer>())
				{
					if (meshRenderer.name.Contains("body"))
					{
						foreach (var b in meshRenderer.bones)
						{
							if (ArmBones.Contains(b.name))
							{
								b.localScale = scale;
							}
						}
					}
				}
			}
		}

		internal void FixIVACamera()
		{
			Utils.Log("Flight.FixIVACamera");

			if (KerbalVR.InteractionSystem.Instance == null) return;

			// The IVA seats have a scale on them and VR camera doesn't seem to respect local scale on the camera's transform itself
			// if (InternalCamera.Instance.transform.parent == CameraManager.Instance.IVACameraActiveKerbal.eyeTransform)
			{
				// TODO: how does this work with PCR?

				// Don't really know why, but sometimes the eye transform has a nonzero scale on it
				// this messes with the camera projection and the size/movement of the hands.
				// does this mess with our external view of the rocket...?
				var anchorTransform = CameraUtils.CreateVRAnchor(InternalCamera.Instance._camera).transform;
				var eyeTransform = CameraManager.Instance.IVACameraActiveKerbal.eyeTransform;
				eyeTransform.localScale = Vector3.one;
				
				// for some reason, the kerbal scale is sometimes 2.03, which makes the interaction system operate at a larger scale and makes the world appear smaller
				// try to invert the scale here - but maybe it would be better if we just attached the VRAnchor to the internal model directly instead of the kerbal?
				Vector3 eyeScale = eyeTransform.lossyScale;
				anchorTransform.localScale = new Vector3(1.0f / eyeScale.x, 1.0f / eyeScale.y, 1.0f / eyeScale.z);

				InternalCamera.Instance.transform.localScale = Vector3.one;
				KerbalVR.InteractionSystem.Instance.transform.localScale = Vector3.one;

				KerbalVR.InteractionSystem.Instance.transform.SetParent(InternalCamera.Instance.transform.parent, false);

				if (KerbalVR.InteractionSystem.Instance.transform.lossyScale != Vector3.one)
				{
					Utils.LogError($"Interaction system is at non-identity scale!!  Scale {KerbalVR.InteractionSystem.Instance.transform.lossyScale} Internal {CameraManager.Instance.IVACameraActiveKerbal.InPart.internalModel.internalName}");

					for (var t = KerbalVR.InteractionSystem.Instance.transform; t != null; t = t.parent)
					{
						Utils.Log($"{t.name} local scale: {t.localScale.x}, {t.localScale.y}, {t.localScale.z}");
					}
				}

				if (InternalCamera.Instance.transform.lossyScale != Vector3.one)
				{
					Utils.LogError($"Internal camera is at non-identity scale!!  Scale {InternalCamera.Instance.transform.lossyScale} Internal {CameraManager.Instance.IVACameraActiveKerbal.InPart.internalModel.internalName}");
				}

				m_lastKerbal = CameraManager.Instance.IVACameraActiveKerbal;

				SetArmBoneScale(m_lastKerbal.transform, Vector3.zero);
				m_lastKerbal.headTransform.gameObject.SetActive(false);
				UpdateBodyVisibility();
				VrScale.Apply();
			}
		}

		private void FixEVACamera(KerbalEVA kerbalEVA)
		{
			Utils.Log("Flight.FixEVACamera");

			StartCoroutine(SetupHeadsUpDisplay());

			if (!Core.IsVrEnabled) return;

			KerbalVR.InteractionSystem.Instance.transform.SetParent(FlightCamera.fetch.transform, false);

			Utils.GetOrAddComponent<KerbalVR_ArmScaler>(kerbalEVA.gameObject);
			Utils.GetOrAddComponent<KerbalVR_EvaBody>(kerbalEVA.gameObject).enabled = true;

			if (!kerbalEVA.IsSeated())
			{
				// force ThroughTheEyes to run its modifications on the kerbal's FSM.  These should be safe to run more than once
				FirstPerson.FirstPersonEVA.instance.fpStateWalkRun.evt_OnEnterFirstPerson(kerbalEVA);
				FirstPerson.FirstPersonEVA.instance.fpStateFloating.evt_OnEnterFirstPerson(kerbalEVA);

				kerbalEVA.On_jump_start.OnCheckCondition = (KFSMState currentState) => kerbalEVA.VesselUnderControl && (m_jumpAction.state || GameSettings.EVA_Jump.GetKeyDown()) && !kerbalEVA.PartPlacementMode && !EVAConstructionModeController.MovementRestricted;

				// The game's own ladder climbing is started with the F key, which a headset doesn't have: the sprint
				// button does it too while a ladder is in reach.  Everything but the key is what the game checks.
				// (Not offered while a hand holds a ladder the VR way: that is a state of its own without this event.)
				if (s_ladderGrabWrapped.Add(kerbalEVA.GetInstanceID()))
				{
					KFSMEventCondition stockLadderGrab = kerbalEVA.On_ladderGrabStart.OnCheckCondition;
					kerbalEVA.On_ladderGrabStart.OnCheckCondition = (KFSMState currentState) =>
						(stockLadderGrab != null && stockLadderGrab(currentState)) ||
						(KerbalVR_EvaBody.vrStockLadderGrab && Core.IsVrRunning && LadderInReach(kerbalEVA) && m_sprintAction != null && m_sprintAction.stateDown);
				}

				kerbalEVA.On_startRun.OnCheckCondition = (KFSMState currentState) => kerbalEVA.VesselUnderControl && (m_isSprinting || GameSettings.EVA_Run.GetKeyDown());
				kerbalEVA.On_endRun.OnCheckCondition = (KFSMState currentState) => kerbalEVA.VesselUnderControl && !m_isSprinting && !GameSettings.EVA_Run.GetKeyDown();

				Utils.GetOrAddComponent<KerbalVR_EVAFSM>(kerbalEVA.gameObject);

				JetpackPrecisionMode = true;
				m_isSprinting = false;
			}
		}

		IEnumerator SetupHeadsUpDisplay()
		{
			yield return null; // wait a frame so that ThroughTheEyes can update
			m_headUpDisplay.enabled = Scene.IsFirstPersonEVA();
		}

		internal Vector3 GetKerbalMovementThrottle()
		{
			Vector2 moveStick = m_moveStickAction.GetAxis(SteamVR_Input_Sources.Any);
			if (KerbalVR_WristComputer.MoveStickCaptured) moveStick = Vector2.zero; // the stick is zooming the wrist's flat screen
			return new Vector3(
				moveStick.x,
				m_rcsUpAction.GetAxis(SteamVR_Input_Sources.Any) - m_rcsDownAction.GetAxis(SteamVR_Input_Sources.Any),
				moveStick.y);
		}

		internal bool GetJumpState()
		{
			return m_jumpAction.state;
		}

		internal bool GetCrouchState()
		{
			// crouching is IVA-only and sprinting is EVA-only, so we'll just put them on the same action for now
			// crouching as a button is intended to only be a temporary solution
			return m_sprintAction.state;
		}

		static readonly HashSet<int> s_ladderGrabWrapped = new HashSet<int>();

		static bool LadderInReach(KerbalEVA kerbalEVA)
		{
			return kerbalEVA.currentLadderTriggers != null && kerbalEVA.currentLadderTriggers.Count > 0 &&
				kerbalEVA.VesselUnderControl && !EVAConstructionModeController.MovementRestricted;
		}

		public void HandleMovementInput_Prefix(KerbalEVA kerbalEVA)
		{
			if (!kerbalEVA.VesselUnderControl || !Core.IsVrRunning)
			{
				return;
			}

			// this enables "FPS" controls so the character will strafe instead of turning and walking
			kerbalEVA.CharacterFrameModeToggle = true;

			Vector3 movementThrottle = GetKerbalMovementThrottle();

			// The game treats any stick movement at all as full speed, so a stick that rests a little off centre, or
			// is still springing back, keeps the kerbal walking.  Ignore small deflections.
			if (movementThrottle.x * movementThrottle.x + movementThrottle.z * movementThrottle.z < 0.15f * 0.15f)
			{
				movementThrottle.x = 0.0f;
				movementThrottle.z = 0.0f;
			}

			// next to a ladder the sprint button grabs it instead
			if (m_sprintAction.state && movementThrottle.z > 0.5f && !(KerbalVR_EvaBody.vrStockLadderGrab && LadderInReach(kerbalEVA)))
			{
				m_isSprinting = true;
			}

			if (m_isSprinting && movementThrottle.z < 0.5f || kerbalEVA.JetpackDeployed)
			{
				m_isSprinting = false;
			}

			Vector3 tgtRpos =
				movementThrottle.z * kerbalEVA.transform.forward +
				movementThrottle.x * kerbalEVA.transform.right;

			Vector3 packTgtRpos = tgtRpos + movementThrottle.y * kerbalEVA.transform.up;

			kerbalEVA.tgtRpos = tgtRpos;
			kerbalEVA.packTgtRPos = packTgtRpos;
			// on the game's own ladder the stick climbs: forward is up, back is down (the up/down buttons work too)
			kerbalEVA.ladderTgtRPos = kerbalEVA.OnALadder ? packTgtRpos + movementThrottle.z * kerbalEVA.transform.up : packTgtRpos;
		}

		public void HandleMovementInput_Postfix(KerbalEVA kerbalEVA)
		{
			if (!kerbalEVA.VesselUnderControl || !Core.IsVrRunning)
			{
				return;
			}

			// rotation needs to be done after the main method or else it will get overwritten
			Vector2 lookStickInput = m_lookStickAction.GetAxis(SteamVR_Input_Sources.Any);
			if (KerbalVR_WristComputer.StickCaptured) lookStickInput = Vector2.zero; // the stick is scrolling the wrist hologram
			Vector2 moveStickInput = m_moveStickAction.GetAxis(SteamVR_Input_Sources.Any);
			if (KerbalVR_WristComputer.MoveStickCaptured) moveStickInput = Vector2.zero; // the stick is zooming the wrist's flat screen

			float yaw = lookStickInput.x;

			// TODO: pitch/roll for space

			const float YAW_SCALE = 0.5f;

			float yawDelta = YAW_SCALE * yaw * kerbalEVA.turnRate * Time.fixedDeltaTime * Mathf.Rad2Deg;
			FirstPerson.FirstPersonEVA.instance.fpStateWalkRun.current_turn += yawDelta;

			if (FirstPerson.FirstPersonEVA.instance.fpStateWalkRun.current_turn < 0)
			{
				FirstPerson.FirstPersonEVA.instance.fpStateWalkRun.current_turn += 360.0f;
			}
			if (FirstPerson.FirstPersonEVA.instance.fpStateWalkRun.current_turn > 360.0f)
			{
				FirstPerson.FirstPersonEVA.instance.fpStateWalkRun.current_turn -= 360.0f;
			}

			// parachuteInput gets cleared in handleMovementInput, so we need to set it in postfix
			// use both sticks the same for now
			kerbalEVA.parachuteInput.x = Mathf.Clamp(lookStickInput.y + moveStickInput.y, -1.0f, 1.0f);
			kerbalEVA.parachuteInput.y = Mathf.Clamp(lookStickInput.x + moveStickInput.x, -1.0f, 1.0f);

			// the movement code will not try to turn in place if tgtRPos is zero
			if (kerbalEVA.tgtRpos == Vector3.zero && yawDelta != 0 && kerbalEVA.SurfaceOrSplashed())
			{
				Vector3 newFwd = Quaternion.AngleAxis(yawDelta, kerbalEVA.fUp) * kerbalEVA.transform.forward;

				kerbalEVA.tgtRpos = newFwd * 0.0001f;
			}
		}

		internal void GetKerbalRotationInput(out float yaw, out float pitch, out float roll)
		{
			Vector2 lookStickInput = m_lookStickAction.GetAxis(SteamVR_Input_Sources.Any);
			if (KerbalVR_WristComputer.StickCaptured) lookStickInput = Vector2.zero; // the stick is scrolling the wrist hologram

			yaw = m_lookStickIsRoll ? 0.0f : lookStickInput.x; // rotation around up
			pitch = lookStickInput.y; // rotation around right
			roll = m_lookStickIsRoll ? -lookStickInput.x : 0.0f; // rotation around forward
		}

		public void FPStateFloating_PreOnFixedUpdate_Postfix(KerbalEVA kerbalEVA)
		{
			if (!kerbalEVA.VesselUnderControl ||
				!kerbalEVA.JetpackDeployed ||
				kerbalEVA.SurfaceOrSplashed() ||
				!Core.IsVrRunning)
			{
				return;
			}

			// ----- rotation

			GetKerbalRotationInput(out float yaw, out float pitch, out float roll);

			Vector3 cmdRot =
				yaw * kerbalEVA.transform.up +
				pitch * kerbalEVA.transform.right +
				roll * kerbalEVA.transform.forward;

			// we want rotation strength to be the same regardless of precision mode, so scale this up to make it consistent
			if (m_jetpackPrecisionMode)
			{
				cmdRot /= EVA_PRECISION_MODE_SCALE;
			}

			cmdRot *= EVA_FLOATING_ROTATION_SCALE;

			if (cmdRot != Vector3.zero)
			{
				kerbalEVA.cmdRot = cmdRot;
				FirstPerson.FirstPersonEVA.instance.state.rotationpid_previouserror = Vector3.zero;
				FirstPerson.FirstPersonEVA.instance.state.rotationpid_integral = Vector3.zero;
			}

			// ----- translation

			Vector2 moveStickInput = m_moveStickAction.GetAxis(SteamVR_Input_Sources.Any);
			if (KerbalVR_WristComputer.MoveStickCaptured) moveStickInput = Vector2.zero; // the stick is zooming the wrist's flat screen
			float verticalInput = m_rcsUpAction.GetAxis(SteamVR_Input_Sources.Any) - m_rcsDownAction.GetAxis(SteamVR_Input_Sources.Any);

			// TODO: deadzone/exponent? builtin response seems OK

			Vector3 tgtRpos =
				moveStickInput.y * kerbalEVA.transform.forward +
				moveStickInput.x * kerbalEVA.transform.right;

			Vector3 packTgtRpos = tgtRpos + verticalInput * kerbalEVA.transform.up;

			packTgtRpos.Normalize();

			kerbalEVA.packTgtRPos = packTgtRpos;
		}

		private void ToggleLight_OnStateDown(SteamVR_Action_Boolean fromAction, SteamVR_Input_Sources fromSource)
		{
			var eva = KerbalVR.Scene.GetKerbalEVA();
			if (eva != null)
			{
				eva.ToggleLamp();
			}
		}

		private void ToggleRCS_OnStateDown(SteamVR_Action_Boolean fromAction, SteamVR_Input_Sources fromSource)
		{
			var eva = KerbalVR.Scene.GetKerbalEVA();
			if (eva != null)
			{
				eva.ToggleJetpack();
			}
		}
		/// <summary>
		/// At a hatch, boards the ship as the B key does on a keyboard.  The game itself keeps track of the hatch in reach.
		/// Returns true if boarding was started.
		/// </summary>
		internal static bool TryBoardAtHatch(string button)
		{
			KerbalEVA kerbalEVA = FlightGlobals.ActiveVessel != null ? FlightGlobals.ActiveVessel.evaController : null;
			if (!kerbalEVA || !Core.IsVrRunning || !kerbalEVA.VesselUnderControl || kerbalEVA.IsSeated()) return false;
			if (kerbalEVA.currentAirlockTrigger == null || kerbalEVA.currentAirlockPart == null) return false;

			// The game boards through its own "Boarding Part" event, only from standing, floating, swimming or resting on
			// a ladder; run that same event, so everything the B key does happens here too: the "no free seat" message,
			// the kerbal's inventory being stored, the question about carried science, and Free IVA putting you in the seat.
			if (EVAConstructionModeController.MovementRestricted || kerbalEVA.fsm == null || !kerbalEVA.fsm.Started ||
				kerbalEVA.fsm.CurrentState == null || !kerbalEVA.fsm.CurrentState.StateEvents.Contains(kerbalEVA.On_boardPart))
			{
				return false;
			}

			try
			{
				Utils.Log("Boarding " + kerbalEVA.currentAirlockPart.partInfo.title + " with the " + button);
				kerbalEVA.fsm.RunEvent(kerbalEVA.On_boardPart);
				return true;
			}
			catch (Exception e)
			{
				Utils.LogError("Boarding with the " + button + " failed: " + e);
				return false;
			}
		}

		private void Sprint_OnStateDown(SteamVR_Action_Boolean fromAction, SteamVR_Input_Sources fromSource)
		{
			KerbalEVA kerbalEVA = FlightGlobals.ActiveVessel.evaController;

			if (!kerbalEVA) return;

			if (KerbalVR_EvaBody.vrBoardWithSprint && TryBoardAtHatch("sprint button")) return;

			if (kerbalEVA.vessel.situation == Vessel.Situations.SPLASHED ||
				kerbalEVA.vessel.situation == Vessel.Situations.LANDED ||
				!kerbalEVA.JetpackDeployed)
			{
				// TODO: actual sprint support
				return;
			}

			// maybe this should be a separate action?
			JetpackPrecisionMode = !JetpackPrecisionMode;
		}

		private void SwapRollYaw_OnStateDown(SteamVR_Action_Boolean fromAction, SteamVR_Input_Sources fromSource)
		{
			m_lookStickIsRoll = !m_lookStickIsRoll;
		}
	}

	[HarmonyPatch(typeof(KerbalEVA), "HandleMovementInput")]
	class KerbalEVAPatch
	{
		
		static void Prefix(KerbalEVA __instance)
		{
			FirstPersonKerbalFlight.Instance.HandleMovementInput_Prefix(__instance);
		}

		static void Postfix(KerbalEVA __instance)
		{
			FirstPersonKerbalFlight.Instance.HandleMovementInput_Postfix(__instance);
		}
	}

	[HarmonyPatch(typeof(FirstPerson.FPStateFloating), "evtHook_PreOnFixedUpdate")]
	class FPStateFloatingPatch
	{
		static void Postfix(FirstPerson.FPStateFloating __instance, KerbalEVA eva)
		{
			FirstPersonKerbalFlight.Instance.FPStateFloating_PreOnFixedUpdate_Postfix(eva);
		}
	}

	[HarmonyPatch(typeof(InternalSeat), nameof(InternalSeat.DespawnCrew))]
	class InternalSeatPatch
	{
		static void Prefix(InternalSeat __instance)
		{
			if (KerbalVR.InteractionSystem.Instance != null)
			{
				if (__instance.kerbalRef != null && CameraManager.Instance.IVACameraActiveKerbal == __instance.kerbalRef)
				{
					KerbalVR.InteractionSystem.Instance.transform.SetParent(null, false);
					GameObject.DontDestroyOnLoad(KerbalVR.InteractionSystem.Instance);
				}
			}
		}
	}

	[HarmonyPatch(typeof(CameraManager), nameof(CameraManager.SetCameraIVA), new Type[] {typeof(Kerbal), typeof(bool)})]
	class CameraManagerPatch
	{
		static void Prefix()
		{
			// disconnect the interaction system early, so that JSI doesn't disable it during the event callbacks
			KerbalVR.InteractionSystem.Instance.transform.SetParent(null, false);
			GameObject.DontDestroyOnLoad(KerbalVR.InteractionSystem.Instance);
		}

		static void Postfix(Kerbal kerbal)
		{
			if (KerbalVR.Core.IsVrRunning)
			{
				kerbal.eyeTransform.localPosition = FirstPersonKerbalAddon.kerbalEyePosition;
			}

			FirstPersonKerbalFlight.Instance.OnIVACameraKerbalChange();
		}
	}

	[HarmonyPatch(typeof(FlagSite), nameof(FlagSite.OnPlacementComplete))]
	class FlagSitePatch
	{
		static void Postfix(FlagSite __instance)
		{
			__instance.DismissSiteRename();
		}
	}

	// support for deploying inventory items in EVA
	// this function checks the EVA_Jump key directly
	[HarmonyPatch(typeof(ModuleInventoryPart), nameof(ModuleInventoryPart.OnUpdate))]
	class ModuleInventoryPart_Update_Patch
	{
		static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
		{
			bool replaceNextKeyDown = false;
			bool replacementSuccessful = false;
			FieldInfo EVA_Jump_fieldInfo = AccessTools.DeclaredField(typeof(GameSettings), nameof(GameSettings.EVA_Jump));
			MethodInfo KeyDown_methodInfo = AccessTools.DeclaredMethod(typeof(KeyBinding), nameof(KeyBinding.GetKeyDown));
			MethodInfo replacement_methodInfo = AccessTools.DeclaredMethod(typeof(ModuleInventoryPart_Update_Patch), nameof(ShouldDeployPart));

			foreach (var code in instructions)
			{
				if (code.LoadsField(EVA_Jump_fieldInfo))
				{
					replaceNextKeyDown = true;
				}

				if (replaceNextKeyDown && code.Calls(KeyDown_methodInfo))
				{
					code.opcode = OpCodes.Call;
					code.operand = replacement_methodInfo;
					replaceNextKeyDown = false;
					replacementSuccessful = true;
				}

				yield return code;
			}

			if (!replacementSuccessful)
			{
				throw new Exception("[KerbalVR]: failed to patch ModuleInventoryPart.OnUpdate");
			}
		}

		static bool ShouldDeployPart(KeyBinding keyBinding, bool ignoreInputLock)
		{
			// TODO: extend this to check for VR inputs
			if (keyBinding.GetKeyDown(ignoreInputLock))
			{
				return true;
			}

			if (Core.IsVrRunning && SteamVR_Actions.eVA_Jump.stateDown)
			{
				return true;
			}

			return false;
		}
	}
}