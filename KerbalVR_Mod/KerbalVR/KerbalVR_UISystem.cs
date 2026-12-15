using HarmonyLib;
using KSP.UI;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Valve.VR;

namespace KerbalVR
{
	internal class UISystem : MonoBehaviour
	{
		internal static UISystem Instance { get; private set; }

		Transform m_pdaCanvasAnchor;
		public Transform PdaCanvasAnchor => m_pdaCanvasAnchor;

		void Awake()
		{
			Instance = this;

			if (!Core.IsVrEnabled)
			{
				enabled = false;
				return;
			}

			EventSystem.current.gameObject.AddComponent<VRLaserInputModule>();
			EventSystem.current.gameObject.AddComponent<VRFingerTipInputModule>();

			GameEvents.onPartActionUIShown.Add(OnPartActionUIShown);
			GameEvents.onPartActionUIDismiss.Add(OnPartActionUIDismiss);

			m_pdaCanvasAnchor = new GameObject("VR PDA Canvas Anchor").transform;
			m_pdaCanvasAnchor.localRotation = pdaRotation;
			m_pdaCanvasAnchor.localScale = Vector3.one * pdaScale;
			DontDestroyOnLoad(this);
			DontDestroyOnLoad(m_pdaCanvasAnchor);

			VRLaserInputModule.Instance.UsePinchAsMouseButton = Mouse.Buttons.Left; // not sure if this is correct, in flight mode we might want to make it *both* buttons
			VRFingerTipInputModule.Instance.UsePinchAsMouseButton = Mouse.Buttons.Right;
		}

		private void OnPartActionUIDismiss(Part data)
		{
			// this event fires before the window is taken off the list, so the last one is still on it
			if (UIPartActionController.Instance.windows.Count <= 1)
			{
				VRFingerTipInputModule.Instance.RemoveCanvas(UIMasterController.Instance.actionCanvas);
			}
		}

		private void OnPartActionUIShown(UIPartActionWindow window, Part part)
		{
			if (Core.IsVrRunning)
			{
				window.gameObject.SetLayerRecursive(0);
				window.rectTransform.anchoredPosition3D = Vector3.zero;
				// items can be added after the window was first built
				UIPartActionWindow_CreatePartList_Patch.FixMaterials(window);

				VRFingerTipInputModule.Instance.PushCanvas(UIMasterController.Instance.actionCanvas);

				float x = 0.0f;
				for (int i = 0; i < UIPartActionController.Instance.windows.Count; i++)
				{
					var paw = UIPartActionController.Instance.windows[i];
					paw.transform.localPosition = new Vector3(x, 0.0f, 0.0f);
					x += paw.windowDimensions.x + 5;
				}
			}
			else
			{
				window.gameObject.SetLayerRecursive(5);

				// for some reason, changing the shader back to this will break the rendering of the UI in non-vr mode
				//var graphic = window.GetComponentInChildren<Graphic>();
				//graphic.material.shader = Shader.Find("UI/KSP/Color Overlay");
			}
		}

		internal void VRRunningChanged(bool running)
		{
			if (!Core.IsVrEnabled) return;

			running = running && !Scene.IsInIVA();

			ConfigureCanvas(UIMasterController.Instance.actionCanvas, running);
			// with the headset off the head, the pause menu and other dialogs go back to the monitor
			bool dialogsInHand = running && !m_headsetOff;
			ConfigureCanvas(UIMasterController.Instance.dialogCanvas, dialogsInHand);
			ConfigureCanvas(UIMasterController.Instance.screenMessageCanvas, running);

#if GUI_ENABLED

			UIMasterController.Instance.uiCamera.stereoTargetEye = running ? StereoTargetEyeMask.Both : StereoTargetEyeMask.None;
			UIMasterController.Instance.uiCamera.farClipPlane = running ? 2000.0f : 1100.0f;
			UIMasterController.Instance.uiCamera.nearClipPlane = running ? .03f : -300.0f;
			UIMasterController.Instance.uiCamera.orthographic = !running;

			ConfigureCanvas(UIMasterController.Instance.mainCanvas, running);
			ConfigureCanvas(UIMasterController.Instance.appCanvas, running);
#endif
			ConfigureHand(InteractionSystem.Instance.LeftHand, running);
			ConfigureHand(InteractionSystem.Instance.RightHand, running);

			StartCoroutine(ConfigureHandheldCanvases(new Canvas[] { UIMasterController.Instance.actionCanvas }, running));
			StartCoroutine(ConfigureHandheldCanvases(new Canvas[] { UIMasterController.Instance.dialogCanvas }, dialogsInHand));
			StartCoroutine(ConfigureHeadsUpCanvas(UIMasterController.Instance.screenMessageCanvas, running));
		}

		internal void ModeChanged()
		{
			VRRunningChanged(Core.IsVrRunning);
		}

		// KerbalVRConfig node in settings.cfg
		public static bool vrMenusOnMonitorHeadsetOff = true; // headset taken off: pause menu and dialogs show on the monitor, for the mouse
		const float HeadsetOffDelay = 3.0f;
		bool m_headsetOff;
		float m_lastWorn;
		public static bool vrEscMenuOnMonitor = true; // the keyboard's Esc key also sends what it opens to the monitor, headset on or off
		bool m_escapeUsed;
		float m_escapeTime;
		bool m_dialogsActive;
		internal static bool MenusOnMonitor => Instance != null && Instance.m_headsetOff;

		// SteamVR's own idea of whether the headset is in use (it goes idle a few seconds after it stops moving or leaves the head)
		void UpdateHeadsetOff()
		{
			bool off = false;
			if (vrMenusOnMonitorHeadsetOff && Core.IsVrRunning)
			{
				try
				{
					var system = OpenVR.System;
					if (system == null || system.GetTrackedDeviceActivityLevel(OpenVR.k_unTrackedDeviceIndex_Hmd) == EDeviceActivityLevel.k_EDeviceActivityLevel_UserInteraction)
					{
						m_lastWorn = Time.unscaledTime;
					}
				}
				catch (Exception)
				{
					m_lastWorn = Time.unscaledTime;
				}
				off = Time.unscaledTime - m_lastWorn > HeadsetOffDelay;

				// SteamVR doesn't always notice that the headset is off.  The Esc key on the keyboard is pressed by somebody
				// at the monitor, so what it opens goes there too, at once, and stays there until it is closed.
				if (vrEscMenuOnMonitor && Input.GetKeyDown(KeyCode.Escape))
				{
					m_escapeUsed = true;
					m_escapeTime = Time.unscaledTime;
				}
				else if (m_escapeUsed && !m_dialogsActive && Time.unscaledTime - m_escapeTime > 0.5f)
				{
					m_escapeUsed = false;
				}
				off = off || m_escapeUsed;
			}
			else
			{
				m_lastWorn = Time.unscaledTime;
				m_escapeUsed = false;
			}

			if (off != m_headsetOff)
			{
				m_headsetOff = off;
				Utils.Log(off ? "Pause menu and dialogs go to the monitor: " + (m_escapeUsed ? "Esc key pressed" : "headset is not being worn") : "Pause menu and dialogs go back to the hand");
				VRRunningChanged(Core.IsVrRunning);
			}
		}

		// The flat screen clicks with the real mouse.  In the cockpit the game also hands such a click to whatever
		// switch or button lies behind that spot of the monitor's picture, so it flipped things in the ship.
		Camera m_mutedCamera;
		int m_mutedMask;
		void UpdatePropMouse()
		{
			bool mute = Core.IsVrRunning && InternalModules.VRSwitch.vrSwitchGuard && KerbalVR_WristComputer.FlatScreenPressing;
			if (mute && m_mutedCamera == null && InternalCamera.Instance != null)
			{
				Camera camera = InternalCamera.Instance.GetComponent<Camera>();
				if (camera == null) return;
				m_mutedCamera = camera;
				m_mutedMask = camera.eventMask;
				camera.eventMask = 0;
			}
			else if (!mute && m_mutedCamera != null)
			{
				m_mutedCamera.eventMask = m_mutedMask;
				m_mutedCamera = null;
			}
		}

		void LateUpdate()
		{
			UpdatePropMouse();
			VRFingerTipInputModule.Instance.HideMenuIfDone();
			UpdateHeadsetOff();

			bool anydialogsActive = false;
			for (int i = 0; i < UIMasterController.Instance.dialogCanvas.gameObject.transform.childCount; ++i)
			{
				if (UIMasterController.Instance.dialogCanvas.gameObject.transform.GetChild(i).gameObject.activeInHierarchy)
				{
					anydialogsActive = true;
					break;
				}
			}

			m_dialogsActive = anydialogsActive;

			// on the monitor the real mouse works them, and the fingertip module must not hold on to the input
			if (anydialogsActive && !m_headsetOff)
			{
				VRFingerTipInputModule.Instance.PushCanvas(UIMasterController.Instance.dialogCanvas);
			}
			else
			{
				VRFingerTipInputModule.Instance.RemoveCanvas(UIMasterController.Instance.dialogCanvas);
			}
		}

		public void ActivatePDACanvas(Hand hand)
		{
			m_pdaCanvasAnchor.gameObject.SetActive(true);
			m_pdaCanvasAnchor.SetParent(hand.transform, false);
			m_pdaCanvasAnchor.localPosition = hand.handType == SteamVR_Input_Sources.LeftHand ? pdaPosition_Left : pdaPosition_Right;
			m_pdaCanvasAnchor.localRotation = pdaRotation;
			m_pdaCanvasAnchor.localScale = Vector3.one * pdaScale;
			// on the left hand the wrist computer may take it from here and show it as a hologram
			KerbalVR_WristComputer.OnMenuCarried(hand, m_pdaCanvasAnchor);
		}

		IEnumerator ConfigureHandheldCanvases(Canvas[] canvases, bool running)
		{
			yield return null; // wait a frame so that ThroughTheEyes knows whether we are in first person or not
			bool pdaMode = running;

			foreach (var canvas in canvases)
			{
				if (pdaMode)
				{
					canvas.transform.SetParent(m_pdaCanvasAnchor, false);
					canvas.transform.localPosition = Vector3.zero;
					canvas.gameObject.layer = 0;
					canvas.worldCamera = FlightCamera.fetch.mainCamera;
				}
				else
				{
					canvas.transform.SetParent(UIMasterController.Instance.transform, false);
					canvas.transform.localPosition = new Vector3(0, 0, 500); // 500 is the value for the PAW, this might not be correct for other canvases
					canvas.gameObject.layer = 5;
					canvas.worldCamera = UIMasterController.Instance.uiCamera;
				}
			}
		}

		static Vector3 pdaPosition_Left = new Vector3(0.025f, -0.03f, 0.1f);
		static Vector3 pdaPosition_Right = new Vector3(-0.18f, -0.03f, 0.1f);
		static Quaternion pdaRotation = Quaternion.Euler(90.0f, 0.0f, 0.0f);
		static float pdaScale = 0.0015f; // arbitrary

		static Quaternion hudRotation = Quaternion.identity;
		static Vector3 hudPosition = new Vector3(0, 0.0f, 0.3f);
		static float hudScale = 0.0003f;

		private IEnumerator ConfigureHeadsUpCanvas(Canvas canvas, bool running)
		{
			yield return null; // wait a frame so that ThroughTheEyes knows whether we are in first person or not
			bool hudMode = running;

			if (canvas == null) yield break;

			if (hudMode)
			{
				// TODO: this doesn't actually attach it to the skeleton, so it doesn't move with the helmet.  I tried attaching to the bone, but that didn't work:
				// eva.helmetTransform
				// For now, just use the flightcamera transform so that the canvas doesn't get deleted along with the kerbal when boarding
				canvas.transform.SetParent(FlightCamera.fetch.transform, false);
				canvas.transform.localPosition = hudPosition;
				canvas.transform.localRotation = hudRotation;
				canvas.transform.localScale = Vector3.one * hudScale;
				canvas.gameObject.layer = 0;
				canvas.worldCamera = FlightCamera.fetch.mainCamera;
			}
			else
			{
				canvas.transform.SetParent(UIMasterController.Instance.transform, false);
				canvas.transform.localPosition = new Vector3(0, 0, 500); // 500 is the value for the PAW, this might not be correct for other canvases
				canvas.transform.localRotation = Quaternion.identity;
				canvas.transform.localScale = Vector3.one;
				canvas.gameObject.layer = 5;
				canvas.worldCamera = UIMasterController.Instance.uiCamera;
			}
		}

		static void ConfigureCanvas(Canvas canvas, bool running)
		{
			if (canvas == null) return;

			canvas.renderMode = running ? RenderMode.WorldSpace : RenderMode.ScreenSpaceCamera;

			float scaleFactor = running ? 0.5f : 1.0f;

			canvas.transform.localScale = Vector3.one * scaleFactor;

		}

		static void ConfigureHand(Hand hand, bool running)
		{
			hand.UIHand.VRRunningChanged(running);
		}
	}

	internal class VRUIHand : MonoBehaviour
	{
		Hand m_hand;
		LineRenderer m_lineRenderer;
		SteamVR_Action_Boolean_Source m_interactAction;
		SteamVR_Action_Boolean_Source m_rightClickAction;

		bool m_wasPinching;
		bool m_isPinching;

		static readonly Vector3 rayDirection = Vector3.Normalize(Vector3.forward - Vector3.up);
		static readonly float rayDistance = 1000.0f; // this probably needs to be customized per scene.  This is crazy far for flight scene, but not far enough in KSC
		static readonly int raycastMask =
			1 |
			(1 << 5) | // unity UI
			(1 << 11) | // UI Dialog
			(1 << 12) | // UI Vectors
			(1 << 13) | // UI Mask
			(1 << 14) | // Screens
			(1 << 15) | // KSC buildings
			(1 << 17) | // EVA kerbals
			(1 << 21); // Part triggers

		LineRenderer m_uiLineRenderer;

		public SteamVR_Action_Boolean_Source ClickAction => m_interactAction;
		public SteamVR_Action_Boolean_Source RightClickAction => m_rightClickAction;
		public bool PinchDown => !m_wasPinching && m_isPinching;
		public bool PinchState => m_isPinching;
		public bool PinchUp => m_wasPinching && !m_isPinching;

		public bool LaserEnabled
		{
			get { return m_lineRenderer.enabled; }
			set { m_lineRenderer.enabled = value; }
		}

		void SetupLineRenderer(LineRenderer lineRenderer)
		{
			lineRenderer.useWorldSpace = false;
			lineRenderer.SetPositions(new[] { rayDirection * 0.5f, rayDirection * rayDistance });
			lineRenderer.startWidth = 0.01f;
			lineRenderer.endWidth = 0.0002f * rayDistance;
			lineRenderer.endColor = new Color(1, 1, 1, 0.8f);
			lineRenderer.startColor = new Color(1, 1, 1, 0.05f);
			lineRenderer.material.shader = Shader.Find("Legacy Shaders/Particles/Alpha Blended Premultiply");
			lineRenderer.material.SetColor("_Color", Color.white);
		}

		void Awake()
		{
			m_hand = GetComponent<Hand>();
			m_lineRenderer = gameObject.AddComponent<LineRenderer>();

			SetupLineRenderer(m_lineRenderer);

			LaserEnabled = false;

			m_interactAction = SteamVR_Input.GetAction<SteamVR_Action_Boolean>("InteractUI")[m_hand.handType];
			m_rightClickAction = SteamVR_Input.GetAction<SteamVR_Action_Boolean>("RightClick")[m_hand.handType];

#if false
			var uiLineObject = new GameObject();
			m_uiLineRenderer = uiLineObject.AddComponent<LineRenderer>();
			SetupLineRenderer(m_uiLineRenderer);
			m_uiLineRenderer.startColor = Color.magenta;
			uiLineObject.layer = 5;
			GameObject.DontDestroyOnLoad(uiLineObject);
#endif
		}

		public void Update()
		{
			m_wasPinching = m_isPinching;
			m_isPinching = m_hand.IsFingerTrackingPinching();
		}

		public void LateUpdate()
		{
			if (m_uiLineRenderer)
			{
				var uiCameraTransform = UIMasterController.Instance.uiCamera.transform.parent;

				Vector3 cameraPosition = InteractionSystem.Instance.transform.InverseTransformPoint(m_lineRenderer.transform.position);
				Quaternion cameraDirection = InteractionSystem.Instance.transform.rotation.Inverse() * m_lineRenderer.transform.rotation;

				m_uiLineRenderer.transform.position = uiCameraTransform.TransformPoint(cameraPosition);
				m_uiLineRenderer.transform.rotation = uiCameraTransform.rotation * cameraDirection;
			}
		}

		public void VRRunningChanged(bool running)
		{
			enabled = running;
			if (!running)
			{
				LaserEnabled = false;
			}
		}

		public bool CastRay(out RaycastHit hit)
		{
			if (LaserEnabled)
			{
				Vector3 dir = transform.TransformDirection(rayDirection);
				bool isHit = Physics.Raycast(
					transform.position,
					dir,
					out hit,
					rayDistance,
					raycastMask);

				float hitDistance = isHit ? hit.distance : rayDistance;
				// the line is drawn in the hand's own space, which is scaled along with the VR world size setting
				float handScale = transform.lossyScale.x;
				float lineDistance = handScale > 0.0001f ? hitDistance / handScale : hitDistance;
				m_lineRenderer.SetPosition(1, lineDistance * rayDirection);
				m_lineRenderer.endWidth = 0.0002f * lineDistance;

				if (!isHit)
				{
					hit.point = transform.position + dir * rayDistance;
				}

				return isHit;
			}
			else
			{
				hit = default(RaycastHit);
				return false;
			}
		}
	}

	// This class derived from https://github.com/Raicuparta/two-forks-vr/blob/main/TwoForksVr/src/LaserPointer/LaserInputModule.cs under MIT license
	internal abstract class VRBaseInputModule : BaseInputModule
	{
		static internal VRBaseInputModule ActiveInstance;

		// The real mouse on the monitor.  Unity runs one input module at a time, and while the hand laser's module
		// runs, the game's own mouse module does not, so nothing on the monitor's flight screen reacts to the mouse
		// (the view and EVA buttons on the crew portraits never appear).  While the mouse is being moved or pressed,
		// and for a short while after, the laser module steps aside and the game's own module takes over.
		public static bool vrMouseTakesOver = true;
		const float MouseHoldSeconds = 2.0f;
		// While the mouse rests on something on the monitor's screen (reading a button before clicking it) it stays in
		// charge for longer.  The change of module happens in the frame of a press, and Unity does not process that
		// frame, so a click after the laser had taken over again would be lost and the buttons would already be hidden.
		// Not without limit: a mouse left lying on a panel must not keep the laser switched off for good.
		const float MouseOverUiHoldSeconds = 20.0f;
		static Vector3 s_lastMousePosition;
		static float s_lastMouseUse = -100.0f;
		static int s_mouseFrame = -1;
		static float s_lastOwnMouseUse = -100.0f;

		/// <summary>A person is using the mouse itself, as opposed to the flat screen moving the pointer.</summary>
		protected static bool PersonAtMouse => RealMouseInUse &&
			(UISystem.MenusOnMonitor || Time.unscaledTime - s_lastOwnMouseUse < MouseHoldSeconds);

		internal static bool RealMouseInUse
		{
			get
			{
				if (!vrMouseTakesOver) return false;
				if (UISystem.MenusOnMonitor) return true; // the menu is on the monitor: the laser must not take the first click away
				if (s_mouseFrame != Time.frameCount)
				{
					s_mouseFrame = Time.frameCount;
					Vector3 position = Input.mousePosition;
					bool moved = (position - s_lastMousePosition).sqrMagnitude > 4.0f; // more than two pixels: not sensor jitter
					s_lastMousePosition = position;
					if (moved || Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2))
					{
						s_lastMouseUse = Time.unscaledTime;
						if (!KerbalVR_WristComputer.MoveStickCaptured && !KerbalVR_WristComputer.FlatScreenPressing) s_lastOwnMouseUse = Time.unscaledTime;
					}
				}
				float idle = Time.unscaledTime - s_lastMouseUse;
				if (idle < MouseHoldSeconds) return true;
				// ActiveInstance is null while the game's own mouse module runs, so this asks about the real mouse
				return idle < MouseOverUiHoldSeconds && ActiveInstance == null &&
					EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
			}
		}

		protected PointerEventData pointerData;
		protected Collider m_lastHitCollider = null;
		IVRMouseTarget m_mouseTarget;

		protected SteamVR_Input_Sources m_handType = SteamVR_Input_Sources.RightHand; // TODO: switch this when a button is pressed on the other hand
		protected Hand m_hand => InteractionSystem.Instance.GetHand(m_handType); // making this a property instead of a direct reference because the actual hand objects change when going iva/eva
		internal VRUIHand VRUIHand => m_hand.UIHand;

		public Mouse.Buttons UsePinchAsMouseButton = Mouse.Buttons.None;

		protected override void Awake()
		{
			base.Awake();

			pointerData = new PointerEventData(eventSystem);
		}

		public override void ActivateModule()
		{
			base.ActivateModule();
			ActiveInstance = this;
		}

		public override void DeactivateModule()
		{
			base.DeactivateModule();
			ActiveInstance = null;

			// don't carry a half-finished press over to the next time this module is used
			if (pointerData != null && pointerData.eligibleForClick)
			{
				ExecuteEvents.Execute(pointerData.pointerPress, pointerData, ExecuteEvents.pointerUpHandler);
				if (pointerData.pointerDrag != null && pointerData.dragging)
				{
					ExecuteEvents.Execute(pointerData.pointerDrag, pointerData, ExecuteEvents.endDragHandler);
				}
				pointerData.pointerPress = null;
				pointerData.rawPointerPress = null;
				pointerData.eligibleForClick = false;
				pointerData.clickCount = 0;
				pointerData.pointerDrag = null;
				pointerData.dragging = false;
			}
		}

		/// <summary>The part the laser is on, or null.</summary>
		protected Part LaserPart
		{
			get
			{
				if (m_lastHitCollider == null) return null;
				return m_lastHitCollider.gameObject.GetComponentUpwards<Part>();
			}
		}

		protected virtual void GetClickStates(Mouse.Buttons button, out bool clickDown, out bool isClicking, out bool clickUp)
		{
			if (button == Mouse.Buttons.Left)
			{
				clickDown = m_hand.UIHand.ClickAction.stateDown;
				isClicking = m_hand.UIHand.ClickAction.state;
				clickUp = m_hand.UIHand.ClickAction.stateUp;
			}
			else if (button == Mouse.Buttons.Right)
			{
				clickDown = m_hand.UIHand.RightClickAction.stateDown;
				isClicking = m_hand.UIHand.RightClickAction.state;
				clickUp = m_hand.UIHand.RightClickAction.stateUp;
			}
			else if (button == UsePinchAsMouseButton)
			{
				clickDown = m_hand.UIHand.PinchDown;
				isClicking = m_hand.UIHand.PinchState;
				clickUp = m_hand.UIHand.PinchUp;
			}
			else
			{
				clickDown = false;
				isClicking = false;
				clickUp = false;
			}
		}

		public override void Process()
		{
			CastRay(out var hitCollider, ref pointerData);
			UpdateCurrentObject(hitCollider);

			GetClickStates(Mouse.Buttons.Left, out var clickDown, out var isClicking, out var clickUp);

			if (!clickDown && isClicking)
				HandleDrag();
			else if (!pointerData.eligibleForClick && clickDown)
				HandleTrigger();
			else if (clickUp)
				HandlePendingClick();

			if (m_lastHitCollider)
			{
				if (clickDown)
				{
					m_lastHitCollider.gameObject.SendMessage("OnMouseDown", SendMessageOptions.DontRequireReceiver);
				}
				else if (isClicking)
				{
					m_lastHitCollider.gameObject.SendMessage("OnMouseDrag", SendMessageOptions.DontRequireReceiver);
				}
				else if (clickUp)
				{
					m_lastHitCollider.gameObject.SendMessage("OnMouseUp", SendMessageOptions.DontRequireReceiver);
				}
			}

			if (m_mouseTarget != null)
			{
				GetClickStates(Mouse.Buttons.Right, out clickDown, out isClicking, out clickUp);

				if (clickDown)
				{
					m_mouseTarget.OnRightMouseButtonDown();
				}
				else if (isClicking)
				{
					m_mouseTarget.OnRightMouseButtonDrag();
				}
				else if (clickUp)
				{
					m_mouseTarget.OnRightMouseButtonUp();
				}
			}
		}

		protected abstract void CastRay(out Collider hitCollider, ref PointerEventData pointerData);

		private void UpdateCurrentObject(Collider hitCollider)
		{
			if (hitCollider != m_lastHitCollider)
			{
				if (m_lastHitCollider)
				{
					m_lastHitCollider.gameObject.SendMessage("OnMouseExit", SendMessageOptions.DontRequireReceiver);
				}
				if (hitCollider)
				{
					hitCollider.gameObject.SendMessage("OnMouseEnter", SendMessageOptions.DontRequireReceiver);
				}

				m_lastHitCollider = hitCollider;
				m_mouseTarget = m_lastHitCollider?.GetComponent<IVRMouseTarget>();
			}

			if (m_lastHitCollider)
			{
				m_lastHitCollider.gameObject.SendMessage("OnMouseOver", SendMessageOptions.DontRequireReceiver);
			}

			// Send enter events and update the highlight.
			var go = pointerData.pointerCurrentRaycast.gameObject;
			HandlePointerExitAndEnter(pointerData, go);
			// Update the current selection, or clear if it is no longer the current object.
			var selected = ExecuteEvents.GetEventHandler<ISelectHandler>(go);
			if (selected == eventSystem.currentSelectedGameObject)
				ExecuteEvents.Execute(eventSystem.currentSelectedGameObject, GetBaseEventData(),
					ExecuteEvents.updateSelectedHandler);
			else
				eventSystem.SetSelectedGameObject(null, pointerData);
		}

		private void HandleDrag()
		{
			var moving = pointerData.IsPointerMoving();

			if (moving && pointerData.pointerDrag != null && !pointerData.dragging)
			{
				ExecuteEvents.Execute(pointerData.pointerDrag, pointerData,
					ExecuteEvents.beginDragHandler);
				pointerData.dragging = true;
			}

			if (!pointerData.dragging || !moving || pointerData.pointerDrag == null) return;

			ExecuteEvents.Execute(pointerData.pointerDrag, pointerData, ExecuteEvents.dragHandler);
		}

		private void HandlePendingClick()
		{
			if (!pointerData.eligibleForClick) return;

			var go = pointerData.pointerCurrentRaycast.gameObject;

			// Send pointer up and click events.
			ExecuteEvents.Execute(pointerData.pointerPress, pointerData, ExecuteEvents.pointerUpHandler);
			ExecuteEvents.Execute(pointerData.pointerPress, pointerData, ExecuteEvents.pointerClickHandler);

			if (pointerData.pointerDrag != null)
				ExecuteEvents.ExecuteHierarchy(go, pointerData, ExecuteEvents.dropHandler);

			if (pointerData.pointerDrag != null && pointerData.dragging)
				ExecuteEvents.Execute(pointerData.pointerDrag, pointerData, ExecuteEvents.endDragHandler);

			// Clear the click state.
			pointerData.pointerPress = null;
			pointerData.rawPointerPress = null;
			pointerData.eligibleForClick = false;
			pointerData.clickCount = 0;
			pointerData.pointerDrag = null;
			pointerData.dragging = false;
		}

		private void HandleTrigger()
		{
			var go = pointerData.pointerCurrentRaycast.gameObject;

			// Send pointer down event.
			pointerData.pressPosition = pointerData.position;
			pointerData.pointerPressRaycast = pointerData.pointerCurrentRaycast;
			pointerData.pointerPress =
				ExecuteEvents.ExecuteHierarchy(go, pointerData, ExecuteEvents.pointerDownHandler)
				?? ExecuteEvents.GetEventHandler<IPointerClickHandler>(go);

			// Save the drag handler as well
			pointerData.pointerDrag = ExecuteEvents.GetEventHandler<IDragHandler>(go);
			if (pointerData.pointerDrag != null)
				ExecuteEvents.Execute(pointerData.pointerDrag, pointerData, ExecuteEvents.initializePotentialDrag);

			// Save the pending click state.
			pointerData.rawPointerPress = go;
			pointerData.eligibleForClick = true;
			pointerData.delta = Vector2.zero;
			pointerData.dragging = false;
			pointerData.useDragThreshold = true;
			pointerData.clickCount = 1;
			pointerData.clickTime = Time.unscaledTime;
		}

		// fake some inputs from the VR controllers and store them in the KSP Mouse class
		internal void UpdateMouse()
		{
			UpdateMouseButton(Mouse.Left, m_hand.UIHand.ClickAction);
			UpdateMouseButton(Mouse.Right, m_hand.UIHand.RightClickAction);

			var pinchButton = GetMouseButton(UsePinchAsMouseButton);
			if (pinchButton != null)
			{
				pinchButton.up = m_hand.UIHand.PinchUp;
				pinchButton.down = m_hand.UIHand.PinchDown;
				pinchButton.button = m_hand.UIHand.PinchState;
			}

			// While the laser is on it decides which part is hovered.  Otherwise the game's own answer stands, which
			// comes from the desktop mouse cursor (and must keep working for the mouse on the monitor).
			if (m_hand.UIHand.LaserEnabled)
			{
				Mouse.HoveredPart = LaserPart;
			}
		}

		private Mouse.MouseButton GetMouseButton(Mouse.Buttons button)
		{
			switch (button)
			{
				case Mouse.Buttons.Left: return Mouse.Left;
				case Mouse.Buttons.Right: return Mouse.Right;
				case Mouse.Buttons.Middle: return Mouse.Middle;
				default: return null;
			}
		}

		private void UpdateMouseButton(Mouse.MouseButton button, SteamVR_Action_Boolean_Source action)
		{
			button.up = action.stateUp;
			button.down = action.stateDown;
			button.button = action.state;
		}
	}

	// processes pointer events based on the fingertip vs a canvas
	internal class VRFingerTipInputModule : VRBaseInputModule
	{
		internal static VRFingerTipInputModule Instance;

		List<Canvas> m_canvasStack = new List<Canvas>();

		bool m_lastPAWFingertipState;
		bool m_PAWFingertipState;
		bool m_PAWFingertipLatched;

		// The menu button (RightClick action) is held to aim the laser and released to choose.  The module then stays
		// active for as long as a part menu is open, so the menu doesn't need a button held to stay visible.
		const float ReleaseGraceSeconds = 0.3f;
		float m_lastHeldTime = -100.0f;
		bool m_openedOwnMenu;
		bool m_keptShown;

		// Letting go of the button moves the hand a little, and the laser can slip off the part just then
		const float AimGraceSeconds = 0.4f;
		Part m_aimedPart;
		float m_aimedTime = -100.0f;

		/// <summary>
		/// The hands are working a part menu.  Unity asks the game's own mouse module first, and that one says yes in
		/// every frame the pointer moved, also when the flat screen moved it.  It then took over for single frames,
		/// and the menu blinked, forgot which press had opened it and lost clicks.
		/// </summary>
		internal bool HoldsInput => ShouldActivateModule() && !UISystem.MenusOnMonitor && (AnyMenuHeld() || (AnyPartMenuOpen() && !PersonAtMouse));

		static bool AnyMenuHeld()
		{
			return MenuHeld(InteractionSystem.Instance.LeftHand.UIHand) || MenuHeld(InteractionSystem.Instance.RightHand.UIHand);
		}

		// the part under the laser; the kerbal's own body in front of the hand doesn't count
		Part AimedPart
		{
			get
			{
				Part part = m_hand.UIHand.LaserEnabled ? LaserPart : null;
				KerbalEVA eva = Scene.GetKerbalEVA();
				return part != null && eva != null && part == eva.part ? null : part;
			}
		}

		// with no menu open, the press shows the kerbal's own
		void OpenOwnMenu(bool byButton)
		{
			var eva = Scene.GetKerbalEVA();
			if (eva == null) return;
			UIPartActionController.Instance.SelectPart(eva.part, false, false);
			// releasing the button on nothing would normally close the menus; not the one this press opened
			m_openedOwnMenu = byButton;
		}

		/// <summary>The menu stays in view while the real mouse has the input; this puts it away once it is closed.</summary>
		internal void HideMenuIfDone()
		{
			if (!m_keptShown || ActiveInstance == this) return;
			if (Core.IsVrRunning && HighLogic.LoadedSceneIsFlight && !Scene.IsInIVA() && AnyPartMenuOpen()) return;
			m_keptShown = false;
			UISystem.Instance.PdaCanvasAnchor.gameObject.SetActive(false);
		}

		// The X on the part menu box is pressed with the trigger, which finger tracking can also report as a pinch.
		// Once the menu is gone that pinch would count as a call for the menu and open the kerbal's own, so after an
		// X close no pinch counts until both hands have let go once.
		static int s_seenXCloseFrame = -10;
		static bool s_pinchIgnored;

		static bool PinchCounts()
		{
			if (KerbalVR_WristComputer.MenuClosedByXFrame != s_seenXCloseFrame)
			{
				s_seenXCloseFrame = KerbalVR_WristComputer.MenuClosedByXFrame;
				if (Time.frameCount - s_seenXCloseFrame < 5) s_pinchIgnored = true;
			}
			if (s_pinchIgnored && !Pinching(InteractionSystem.Instance.LeftHand.UIHand) && !Pinching(InteractionSystem.Instance.RightHand.UIHand))
			{
				s_pinchIgnored = false;
			}
			return !s_pinchIgnored;
		}

		// held, or let go in this very frame
		static bool Pinching(VRUIHand hand) => hand.PinchState || hand.PinchUp;

		static bool MenuHeld(VRUIHand hand)
		{
			bool pinchCounts = PinchCounts(); // asked every time, also with no pinch: that is when it notices that both hands have let go
			// a trigger pulled while pointing at the wrist computer or its hologram is a click there, not a call for the menu
			return hand.RightClickAction.state || (hand.PinchState && pinchCounts && !KerbalVR_WristComputer.OwnsTrigger(hand.GetComponent<Hand>()));
		}

		static bool AnyPartMenuOpen()
		{
			var controller = UIPartActionController.Instance;
			if (controller == null) return false;
			for (int i = 0; i < controller.windows.Count; i++)
			{
				var window = controller.windows[i];
				if (window != null && window.Display != UIPartActionWindow.DisplayType.ResourceOnly) return true;
			}
			return false;
		}

		static bool HasMenu(UIPartActionController controller, Part part)
		{
			for (int i = 0; i < controller.windows.Count; i++)
			{
				if (controller.windows[i] != null && controller.windows[i].part == part) return true;
			}
			return false;
		}

		// the game asks this before treating a click as a click on the world
		public override bool IsPointerOverGameObject(int pointerId)
		{
			return pointerData != null && pointerData.pointerCurrentRaycast.gameObject != null;
		}

		/// <summary>
		/// Called every frame from the part menu controller.  Releasing the menu button opens the menu of the part
		/// the laser is on; releasing it on nothing closes the open menus.
		/// </summary>
		internal void HandlePartSelection(UIPartActionController controller)
		{
			var uiHand = m_hand.UIHand;
			bool released = uiHand.RightClickAction.stateUp || (UsePinchAsMouseButton == Mouse.Buttons.Right && uiHand.PinchUp && PinchCounts());
			if (!released) return;
			if (KerbalVR_WristComputer.OwnsTrigger(m_hand)) return;

			bool openedOwnMenu = m_openedOwnMenu;
			m_openedOwnMenu = false;

			// the finger is on the menu itself
			if (IsPointerOverGameObject(-1)) return;

			Part part = AimedPart;
			if (part == null && m_aimedPart != null && Time.unscaledTime - m_aimedTime < AimGraceSeconds) part = m_aimedPart;
			m_aimedPart = null;
			Utils.Log($"Part menu button released on {(part != null ? part.name : "nothing")}, {controller.windows.Count} open, this press opened the kerbal's own: {openedOwnMenu}");
			if (part != null)
			{
				controller.SelectPart(part, false, false);
				if (!HasMenu(controller, part))
				{
					string title = part.partInfo != null ? part.partInfo.title : part.name;
					ScreenMessages.PostScreenMessage($"{title}: nothing to use from here (too far away?)", 3.0f, ScreenMessageStyle.UPPER_CENTER);
				}
			}
			else if (!openedOwnMenu && uiHand.RightClickAction.stateUp)
			{
				controller.Deselect(false);
			}
		}

		protected override void Awake()
		{
			base.Awake();
			Instance = this;
		}

		public void PushCanvas(Canvas canvas)
		{
			canvas.enabled = true;
			m_canvasStack.Remove(canvas);
			m_canvasStack.Add(canvas);
		}

		public void RemoveCanvas(Canvas canvas)
		{
			m_canvasStack.Remove(canvas);
		}

		public override bool ShouldActivateModule()
		{
			if (!Core.IsVrRunning) return false;
			// the wrist's flat screen is clicking with the real mouse: the game's own mouse module has to take it
			if (KerbalVR_WristComputer.FlatScreenPressing) return false;

			// temporary - we might eventually want to use fingertips for UI interactions in other scenes or even in IVA (maybe AppCanvas?)
			if (HighLogic.LoadedSceneIsFlight && !Scene.IsInIVA())
			{
				var left = InteractionSystem.Instance.LeftHand.UIHand;
				var right = InteractionSystem.Instance.RightHand.UIHand;

				if (MenuHeld(left) || MenuHeld(right))
				{
					m_lastHeldTime = Time.unscaledTime;
					return true;
				}

				// stay active through the release (that is when the part is chosen) and while a menu is open
				return Time.unscaledTime - m_lastHeldTime < ReleaseGraceSeconds || AnyPartMenuOpen();
			}

			return false;
		}

		public override void ActivateModule()
		{
			base.ActivateModule();

			// the hand that presses the menu button is the one that points; the menu sits on the other hand.
			// With no button held (a menu was already open) the hands stay as they were.
			bool rightHeld = MenuHeld(InteractionSystem.Instance.RightHand.UIHand);
			bool leftHeld = MenuHeld(InteractionSystem.Instance.LeftHand.UIHand);
			if (rightHeld) m_handType = SteamVR_Input_Sources.RightHand;
			else if (leftHeld) m_handType = SteamVR_Input_Sources.LeftHand;

			m_hand.otherHand.UIHand.LaserEnabled = false;
			m_hand.UIHand.LaserEnabled = true;

			bool wasShown = m_keptShown && UISystem.Instance.PdaCanvasAnchor.gameObject.activeInHierarchy;
			m_keptShown = false;
			UISystem.Instance.ActivatePDACanvas(m_hand.otherHand);

			// the rest of this feels like a hack; maybe should be in a derived class somewhere
			// most of this class is game and situation agnostic, but this code isn't

			// force a refresh because the PAWs won't look correct if they were created while the canvas was deactivated
			if (!wasShown)
			{
				foreach (var window in UISystem.Instance.PdaCanvasAnchor.GetComponentsInChildren<UIPartActionWindow>())
				{
					window.CreatePartList(false);
				}
			}

			// if there are no PAWs open, activate the one for the kerbal
			if (UIPartActionController.Instance && UIPartActionController.Instance.windows.Count == 0)
			{
				OpenOwnMenu(rightHeld || leftHeld);
			}
		}

		public override void DeactivateModule()
		{
			base.DeactivateModule();
			m_keptShown = true;
			HideMenuIfDone();
			m_hand.UIHand.LaserEnabled = false;
			if (m_keptShown) Utils.Log("Part menu: the mouse has the input, the menu stays in view");
			else m_openedOwnMenu = false;
		}

		public override void Process()
		{
			// pressing the menu button on the hand that carries the menu swaps the hands over
			var other = m_hand.otherHand.UIHand;
			if (other.RightClickAction.stateDown && !m_hand.UIHand.RightClickAction.state)
			{
				m_hand.UIHand.LaserEnabled = false;
				m_handType = m_hand.otherHand.handType;
				m_hand.UIHand.LaserEnabled = true;
				UISystem.Instance.ActivatePDACanvas(m_hand.otherHand);
				m_PAWFingertipLatched = false;
			}

			// A press while this module was already running.  The press that started it was dealt with in ActivateModule.
			if (m_hand.UIHand.RightClickAction.stateDown && UIPartActionController.Instance)
			{
				m_openedOwnMenu = false;
				m_aimedPart = null;
				if (UIPartActionController.Instance.windows.Count == 0) OpenOwnMenu(true);
			}

			base.Process();
			m_lastPAWFingertipState = m_PAWFingertipState;

			if (MenuHeld(m_hand.UIHand))
			{
				Part aimed = AimedPart;
				if (aimed != null)
				{
					m_aimedPart = aimed;
					m_aimedTime = Time.unscaledTime;
				}
			}
		}

		protected override void GetClickStates(Mouse.Buttons button, out bool clickDown, out bool isClicking, out bool clickUp)
		{
			base.GetClickStates(button, out clickDown, out isClicking, out clickUp);

			if (button == Mouse.Buttons.Left)
			{
				clickDown = clickDown || (m_PAWFingertipState && !m_lastPAWFingertipState);
				isClicking = isClicking || m_PAWFingertipState;
				clickUp = clickUp || (!m_PAWFingertipState && m_lastPAWFingertipState);
			}
		}

		protected override void CastRay(out Collider hitCollider, ref PointerEventData pointerData)
		{
			m_PAWFingertipState = false;

			if (m_canvasStack.Count > 0)
			{
				var canvas = m_canvasStack.Last();
				var raycaster = canvas.GetComponent<BaseRaycaster>();

				pointerData.Reset();
				// as a hologram on the wrist computer the menu has a cursor and is clicked with the trigger
				bool hologram = KerbalVR_WristComputer.HologramPointer(m_hand, out Vector3 hologramPoint, out bool hologramPressed);
				pointerData.position = raycaster.eventCamera.WorldToScreenPoint(hologram ? hologramPoint : m_hand.FingertipPosition);
				raycaster.Raycast(pointerData, m_RaycastResultCache);

				Vector3 toFinger = m_hand.FingertipPosition - canvas.transform.position;
				float distance = Vector3.Dot(toFinger, -canvas.transform.forward);

				if (hologram)
				{
					m_PAWFingertipState = hologramPressed;
					m_PAWFingertipLatched = false;
				}
				else if (!m_PAWFingertipLatched && distance < m_hand.FingertipRadius && distance > -m_hand.FingertipRadius)
				{
					m_PAWFingertipState = distance < 0;
					if (m_PAWFingertipState)
					{
						m_PAWFingertipLatched = true;

						HapticUtils.Light(m_hand.otherHand.handType);
					}
				}
				else if (m_PAWFingertipLatched && distance > m_hand.FingertipRadius)
				{
					m_PAWFingertipLatched = false;
				}
			}

			pointerData.pointerCurrentRaycast = FindFirstRaycast(m_RaycastResultCache);
			m_RaycastResultCache.Clear();

			// if we're not over the canvas, use the normal laser raycast to find colliders
			if (pointerData.pointerCurrentRaycast.isValid)
			{
				hitCollider = null;
				m_hand.UIHand.LaserEnabled = false;
			}
			else
			{
				m_hand.UIHand.LaserEnabled = true;
				m_hand.UIHand.CastRay(out var hit);
				hitCollider = hit.collider;
			}
		}

	}

	internal class VRLaserInputModule : VRBaseInputModule
	{
		internal static VRLaserInputModule Instance;

		Camera EventCamera;

		protected override void Awake()
		{
			base.Awake();

			EventCamera = UIMasterController.Instance.uiCamera;

			Instance = this;
		}

		public override bool ShouldActivateModule()
		{
			return Core.IsVrRunning && m_hand.UIHand.enabled && !RealMouseInUse && !KerbalVR_WristComputer.FlatScreenPressing && !VRFingerTipInputModule.Instance.ShouldActivateModule() && !Scene.IsInIVA();
		}

		protected override void CastRay(out Collider hitCollider, ref PointerEventData pointerData)
		{
			// I'm not sure it makes sense to do this raycast first, because I don't think it hits canvases.  If there was a collider on the canvas, this would help get a point right on its surface so that the projection from the eventcamera is more precise
			// as it is right now, I think the canvas raycast is always using the endpoint of this ray
			bool isHit = m_hand.UIHand.CastRay(out var hit);

			Vector3 interactionRelativeHit = InteractionSystem.Instance.transform.InverseTransformPoint(hit.point);
			Vector3 cameraRelativeHit = EventCamera.transform.parent.TransformPoint(interactionRelativeHit);

			var pointerPosition = EventCamera.WorldToScreenPoint(cameraRelativeHit);

			// Cast a ray into the scene
			pointerData.Reset();
			pointerData.position = pointerPosition;
			eventSystem.RaycastAll(pointerData, m_RaycastResultCache);
			pointerData.pointerCurrentRaycast = FindFirstRaycast(m_RaycastResultCache);
			m_RaycastResultCache.Clear();

			// TODO: reimplement dragging
			// pointerData.delta = pointerPosition - lastHeadPose;

			// handle colliders in the world that are listening to mouse events
			// If we hit anything on a canvas, ignore this.
			hitCollider = pointerData.pointerCurrentRaycast.isValid ? null : hit.collider;
		}
	}

	// Unity takes the first input module that wants to be active, and the game's own comes before ours
	[HarmonyPatch(typeof(StandaloneInputModule), nameof(StandaloneInputModule.ShouldActivateModule))]
	class StandaloneInputModule_ShouldActivateModule_Patch
	{
		public static void Postfix(ref bool __result)
		{
			if (__result && Core.IsVrRunning && VRFingerTipInputModule.Instance != null && VRFingerTipInputModule.Instance.HoldsInput) __result = false;
		}
	}

	// This interface can be added to things that need to listen for right-click actions
	// Now that the UI System is pushing data into the KSP Mouse class, this is less useful but if we find anything that needs it
	// This isn't used by anything currently, but leaving it in until I'm more certain that we don't need it
	interface IVRMouseTarget
	{
		void OnRightMouseButtonDown();
		void OnRightMouseButtonUp();
		void OnRightMouseButtonDrag();
	}

	[HarmonyPatch(typeof(Mouse), nameof(Mouse.Update))]
	class Mouse_Update_Patch
	{
		public static void Postfix()
		{
			if (VRBaseInputModule.ActiveInstance)
			{
				VRBaseInputModule.ActiveInstance.UpdateMouse();
			}
		}
	}

	[HarmonyPatch(typeof(Mouse), nameof(Mouse.GetAllMouseButtons))]
	class Mouse_GetAllMouseButtons_Patch
	{
		public static void Postfix(ref Mouse.Buttons __result)
		{
			if (VRBaseInputModule.ActiveInstance)
			{
				var hand = VRBaseInputModule.ActiveInstance.VRUIHand;
				if (hand.ClickAction.state) __result |= Mouse.Buttons.Left;
				if (hand.RightClickAction.state) __result |= Mouse.Buttons.Right;
				if (hand.PinchState) __result |= VRBaseInputModule.ActiveInstance.UsePinchAsMouseButton;
			}
		}
	}

	[HarmonyPatch(typeof(Mouse), nameof(Mouse.GetAllMouseButtonsDown))]
	class Mouse_GetAllMouseButtonsDown_Patch
	{
		public static void Postfix(ref Mouse.Buttons __result)
		{
			if (VRBaseInputModule.ActiveInstance)
			{
				var hand = VRBaseInputModule.ActiveInstance.VRUIHand;
				if (hand.ClickAction.stateDown) __result |= Mouse.Buttons.Left;
				if (hand.RightClickAction.stateDown) __result |= Mouse.Buttons.Right;
				if (hand.PinchDown) __result |= VRBaseInputModule.ActiveInstance.UsePinchAsMouseButton;
			}
		}
	}

	[HarmonyPatch(typeof(Mouse), nameof(Mouse.GetAllMouseButtonsUp))]
	class Mouse_GetAllMouseButtonsUp_Patch
	{
		public static void Postfix(ref Mouse.Buttons __result)
		{
			if (VRBaseInputModule.ActiveInstance)
			{
				var hand = VRBaseInputModule.ActiveInstance.VRUIHand;
				if (hand.ClickAction.stateUp) __result |= Mouse.Buttons.Left;
				if (hand.RightClickAction.stateUp) __result |= Mouse.Buttons.Right;
				if (hand.PinchUp) __result |= VRBaseInputModule.ActiveInstance.UsePinchAsMouseButton;
			}
		}
	}

	[HarmonyPatch(typeof(UIPartActionController), nameof(UIPartActionController.TrySelect))]
	class UIPartActionController_TrySelect_Patch
	{
		public static void Postfix(UIPartActionController __instance)
		{
			// The game's own TrySelect only looks at the real mouse.  In VR the part is chosen by the laser when the
			// menu button is released (see VRFingerTipInputModule).
			if (VRBaseInputModule.ActiveInstance is VRFingerTipInputModule fingertips)
			{
				fingertips.HandlePartSelection(__instance);
			}
			else if (!HighLogic.LoadedSceneIsFlight)
			{
				// other scenes (the editor) keep the old behaviour: the button acts as a right click on the hovered part
				var hand = VRBaseInputModule.ActiveInstance?.VRUIHand;
				if (hand && hand.RightClickAction.stateDown)
				{
					__instance.HandleMouseClick(null, false);
				}
			}
		}
	}

	[HarmonyPatch(typeof(UIPartActionGroup), nameof(UIPartActionGroup.AddItemToContent))]
	class UIPartActionGroup_AddItemToContent_Patch
	{
		public static void Postfix(UIPartActionGroup __instance, Transform t)
		{
			__instance.transform.localRotation = Quaternion.identity;
			t.transform.localRotation = Quaternion.identity;
		}
	}

	[HarmonyPatch(typeof(UIPartActionWindow), nameof(UIPartActionWindow.CreatePartList))]
	class UIPartActionWindow_CreatePartList_Patch
	{
		public static void Postfix(UIPartActionWindow __instance)
		{
			if (Core.IsVrRunning)
			{
				FixMaterials(__instance);
			}
		}

		static readonly HashSet<Material> s_fixedMaterials = new HashSet<Material>();
		static readonly HashSet<string> s_loggedShaders = new HashSet<string>();
		static Shader s_uiDefault;

		// "UI/KSP/Color Overlay" has z-write on, which causes z-fighting (black jagged marks) when the menu is drawn in
		// the world.  The window's pieces don't all share one material (the sliders have their own), so every one is checked.
		internal static void FixMaterials(UIPartActionWindow window)
		{
			if (s_uiDefault == null) s_uiDefault = Shader.Find("UI/Default");
			if (s_uiDefault == null) return;

			foreach (Graphic graphic in window.GetComponentsInChildren<Graphic>(true))
			{
				// Text is left alone: it has its own shaders, and asking a text sub-mesh that has no material yet for
				// its material throws (every frame, because the menu is then set up again on the next frame).
				if (graphic == null || graphic is TMPro.TMP_Text || graphic is TMPro.TMP_SubMeshUI) continue;

				Material material;
				try { material = graphic.material; }
				catch (Exception) { continue; }
				if (material == null || material.shader == null || !s_fixedMaterials.Add(material)) continue;

				string shaderName = material.shader.name;
				if (s_loggedShaders.Add(shaderName)) Utils.Log("Part menu in VR uses shader: " + shaderName);
				if (shaderName == "UI/KSP/Color Overlay")
				{
					material.shader = s_uiDefault;
				}
			}
		}
	}
}
