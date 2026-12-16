using KSP.UI;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Valve.VR;

namespace KerbalVR
{
	/// <summary>
	/// The part menu as a hologram projected by the wrist computer.
	///
	/// The menu is the game's own part menu, on the game's own canvas, so everything any mod puts in a part menu is
	/// there and works.  Only where the canvas is and how much of it shows are changed: it stands at a right angle
	/// above the far edge of the wrist screen, only a box of it is drawn, the right stick scrolls it, the right
	/// fingertip is a cursor on it and the trigger clicks.
	///
	/// This applies when the menu is carried by the left hand (the menu button was pressed on the right hand).
	/// </summary>
	public partial class KerbalVR_WristComputer
	{
		// KerbalVRConfig node in settings.cfg
		public static bool vrWristHologram = true;
		public static float vrHologramSize = 1.0f;
		public static bool vrHologramCloseOnLower = false; // lowering the wrist closes the part menu (off: it stays until closed)
		public static bool vrHologramPicture = true;  // the menu is drawn into a picture first, so it shows close to the eye
		public static bool vrHologramFlatDepth = true; // the picture is painted in the menu's own order, nothing in it hides anything else by depth
		public const float MinHologramSize = 0.5f, MaxHologramSize = 2.5f;

		// The box, in the model's metres at size 1 (the model's x runs along the arm, y out of the screen, z away from the wearer)
		const float HoloWidth = 0.17f, HoloHeight = 0.15f;
		const float HoloUnit = 0.0005f;                    // metres per unit of the game's menu canvas
		static readonly Vector3 HoloOrigin = new Vector3(-0.008f, 0.0628f + 0.012f, 0.045f); // middle of the box's bottom edge
		static readonly Vector3 HoloEmitter = new Vector3(-0.008f, 0.064f, 0.034f);          // where the light comes out of the device
		const float HoloMargin = 6.0f;                     // canvas units between the box's edge and the menu
		const float HoloTouch = 0.004f;                    // metres in front of the hologram at which a fingertip counts as touching it
		const float HoloReach = 0.15f;                     // metres in front of the hologram from which the fingertip points at it
		const float HoloScrollSpeed = 600.0f;              // canvas units per second at full stick

		static readonly Color32 HOLO = new Color32(90, 220, 255, 255);

		// set by the menu code (UISystem.ActivatePDACanvas)
		static Transform s_menuAnchor;
		static bool s_menuOnLeft;

		// what the right fingertip is doing; read by the menu code, which runs at another time in the frame
		static KerbalVR_WristComputer s_current;
		static int s_overScreenFrame = -10, s_overHologramFrame = -10;
		static SteamVR_Action_Boolean_Source s_triggerAction;
		static SteamVR_Action_Vector2 s_stickAction;
		static bool s_inputFailed;

		bool m_hologramOn;
		Canvas m_holoCanvas;
		RectMask2D m_holoMask;
		CanvasGroup m_holoGroup;
		Vector2 m_savedCanvasSize, m_savedCanvasPivot;
		bool m_canvasSaved;
		Vector2 m_holoScroll;
		int m_holoWindowCount;
		GameObject m_holoFx;

		// The box the menu shows in.  On the arm it stands above the screen; a grip takes it off the arm, both grips
		// pull it wider or taller, and letting go of it at the arm puts it back.
		Transform m_holoFrame;
		Vector2 m_holoBox = new Vector2(HoloWidth, HoloHeight); // metres, at hologram size 1
		bool m_holoDetached;
		Hand m_holoGrabHand;
		bool m_holoGrabTwo;
		Vector2 m_holoGrabSpan, m_holoGrabBox;
		readonly bool[] m_holoGripWas = new bool[2];
		const float MinHoloBox = 0.06f, MaxHoloBox = 0.9f;

		/// <summary>The part menu is off the arm (or in a hand), so the place above the screen is free.</summary>
		bool MenuOffArm => m_holoDetached || m_holoGrabHand != null;

		// The menu as a picture.  The game draws its menus with the see-through things, and on a deferred camera those
		// are not drawn at all closer than about 20 cm to the eye.  So the menu goes on a layer no eye draws, a small
		// camera of its own draws it into a picture, and the picture is shown in the box before the see-through
		// things.  The menu itself stays where it was, so pointing and clicking work as before.
		Camera m_holoCamera;
		RenderTexture m_holoPicture;
		Material m_holoPictureMaterial;
		int m_holoPictureLayer = -1, m_holoCanvasLayer = -1;
		bool m_holoPictureFailed, m_holoFxPicture;
		float m_holoNextLayerSweep;
		const int HoloPicturePixels = 4; // picture pixels per menu unit

		bool PictureMode => vrHologramPicture && !m_holoPictureFailed;

		// a place in the drawing order: after the see-through things as before, or before them in picture mode
		int Order(int late, int early) { return PictureMode ? Late(early) : late; }

		static int FreeLayer()
		{
			int used = 0;
			foreach (Camera camera in Camera.allCameras) used |= camera.cullingMask;
			foreach (int layer in new[] { 7, 6, 3 })
			{
				if ((used & (1 << layer)) == 0) return layer;
			}
			return -1;
		}

		void UpdateHologramPicture(Canvas canvas)
		{
			if (!PictureMode) return;
			try
			{
				if (m_holoPictureLayer < 0)
				{
					m_holoPictureLayer = FreeLayer();
					if (m_holoPictureLayer < 0) throw new InvalidOperationException("no drawing layer is free");
				}
				int wantW = Mathf.Clamp(Mathf.RoundToInt(ViewW * HoloPicturePixels), 64, 4096);
				int wantH = Mathf.Clamp(Mathf.RoundToInt(ViewH * HoloPicturePixels), 64, 4096);
				// the box was pulled into another shape: a picture of that shape, once the hands have let go
				if (m_holoPicture != null && !m_holoGrabTwo && (Mathf.Abs(m_holoPicture.width - wantW) > 2 || Mathf.Abs(m_holoPicture.height - wantH) > 2))
				{
					if (m_holoCamera != null) m_holoCamera.targetTexture = null;
					m_holoPicture.Release();
					Destroy(m_holoPicture);
					m_holoPicture = null;
				}
				if (m_holoPicture == null)
				{
					m_holoPicture = new RenderTexture(wantW, wantH, 24, RenderTextureFormat.ARGB32); // 24: with stencil, for the menu's own masks
					m_holoPicture.filterMode = FilterMode.Bilinear;
					m_holoPicture.Create();
				}
				if (m_holoCamera == null)
				{
					var go = new GameObject("KVR_WristMenuCamera");
					m_holoCamera = go.AddComponent<Camera>();
					m_holoCamera.orthographic = true;
					m_holoCamera.clearFlags = CameraClearFlags.SolidColor;
					// a dark solid background: the picture doesn't depend on what the menu's shaders leave in the see-through channel
					m_holoCamera.backgroundColor = new Color(0.03f, 0.08f, 0.13f, 1.0f);
					m_holoCamera.renderingPath = RenderingPath.Forward;
					m_holoCamera.allowHDR = false;
					m_holoCamera.allowMSAA = false;
					m_holoCamera.useOcclusionCulling = false;
					m_holoCamera.stereoTargetEye = StereoTargetEyeMask.None;
					m_holoCamera.depth = -50;
					Utils.Log("Wrist hologram draws the menu as a picture, " + m_holoPicture.width + "x" + m_holoPicture.height + ", on layer " + m_holoPictureLayer);
				}
				m_holoCamera.cullingMask = 1 << m_holoPictureLayer;
				m_holoCamera.targetTexture = m_holoPicture;
				if (!m_holoCamera.enabled) m_holoCamera.enabled = true;

				// straight in front of the box, on the wearer's side, looking at it
				Transform menu = canvas.transform;
				float unit = Mathf.Max(Mathf.Abs(menu.lossyScale.y), 1e-7f);
				m_holoCamera.transform.rotation = Quaternion.LookRotation(menu.forward, menu.up);
				m_holoCamera.transform.position = menu.TransformPoint(new Vector3(0, ViewH * 0.5f, 0)) - menu.forward * (unit * 400);
				m_holoCamera.orthographicSize = ViewH * 0.5f * unit;
				m_holoCamera.aspect = ViewW / ViewH;
				m_holoCamera.nearClipPlane = unit * 20;
				m_holoCamera.farClipPlane = unit * 800;

				// Some of the menu's pieces (the green bars) lie in the same plane as what is behind them and were
				// speckled where the two fought over which is in front.  Everything is given one and the same depth,
				// so the pieces are simply painted in the menu's own order.
				m_holoCamera.ResetProjectionMatrix();
				m_holoCamera.ResetCullingMatrix();
				if (vrHologramFlatDepth)
				{
					Matrix4x4 projection = m_holoCamera.projectionMatrix;
					m_holoCamera.cullingMatrix = projection * m_holoCamera.worldToCameraMatrix;
					projection.m22 = 0;
					projection.m23 = 0;
					m_holoCamera.projectionMatrix = projection;
				}

				// new rows and windows arrive on the usual layer, so the menu is swept onto ours now and then
				if (m_holoCanvasLayer < 0) m_holoCanvasLayer = canvas.gameObject.layer == m_holoPictureLayer ? 0 : canvas.gameObject.layer;
				if (Time.unscaledTime >= m_holoNextLayerSweep || canvas.gameObject.layer != m_holoPictureLayer)
				{
					m_holoNextLayerSweep = Time.unscaledTime + 0.2f;
					Utils.SetLayer(canvas.gameObject, m_holoPictureLayer);
				}

				if (m_holoPictureMaterial != null && m_holoPictureMaterial.mainTexture != m_holoPicture) m_holoPictureMaterial.mainTexture = m_holoPicture;
			}
			catch (Exception e)
			{
				m_holoPictureFailed = true;
				Utils.LogWarning("Wrist hologram can't draw the menu as a picture, showing it directly: " + e.Message);
				StopHologramPicture(canvas);
			}
		}

		// the menu back on its own layer, drawn by the eyes again
		void StopHologramPicture(Canvas canvas)
		{
			if (m_holoCamera != null) m_holoCamera.enabled = false;
			if (canvas != null && m_holoCanvasLayer >= 0 && m_holoPictureLayer >= 0)
			{
				// the menu code may already have moved the canvas itself; everything still on our layer follows it
				int layer = canvas.gameObject.layer == m_holoPictureLayer ? m_holoCanvasLayer : canvas.gameObject.layer;
				foreach (Transform item in canvas.GetComponentsInChildren<Transform>(true))
				{
					if (item.gameObject.layer == m_holoPictureLayer) item.gameObject.layer = layer;
				}
			}
			m_holoCanvasLayer = -1;
		}

		void DestroyHologramPicture()
		{
			if (m_holoCamera != null) Destroy(m_holoCamera.gameObject);
			if (m_holoPicture != null) { m_holoPicture.Release(); Destroy(m_holoPicture); }
			if (m_holoPictureMaterial != null) Destroy(m_holoPictureMaterial);
			if (m_plateMaterial != null) Destroy(m_plateMaterial);
			if (m_holoFrame != null) Destroy(m_holoFrame.gameObject);
		}
		Transform m_holoDot;

		static void LoadHologram(ConfigNode node)
		{
			node.TryGetValue(nameof(vrWristHologram), ref vrWristHologram);
			node.TryGetValue(nameof(vrHologramCloseOnLower), ref vrHologramCloseOnLower);
			node.TryGetValue(nameof(vrHologramPicture), ref vrHologramPicture);
			node.TryGetValue(nameof(vrHologramFlatDepth), ref vrHologramFlatDepth);
			node.TryGetValue(nameof(vrHologramSize), ref vrHologramSize);
			vrHologramSize = Mathf.Clamp(vrHologramSize, MinHologramSize, MaxHologramSize);
		}

		#region Called by the menu code

		/// <summary>The menu canvas was just given to this hand to carry.</summary>
		internal static void OnMenuCarried(Hand hand, Transform anchor)
		{
			s_menuAnchor = anchor;
			s_menuOnLeft = hand != null && hand.handType == SteamVR_Input_Sources.LeftHand;
		}

		static bool Fresh(int frame) { return Time.frameCount - frame <= 2; }

		/// <summary>The right fingertip is pointing at the wrist screen or the hologram: the trigger belongs to them.</summary>
		internal static bool OwnsTrigger(Hand hand)
		{
			return hand != null && hand.handType == SteamVR_Input_Sources.RightHand && (Fresh(s_overScreenFrame) || Fresh(s_overHologramFrame) || HoldingItem);
		}

		/// <summary>The right stick is scrolling the hologram, so it shouldn't also turn the kerbal.</summary>
		internal static bool StickCaptured => Fresh(s_overHologramFrame);

		/// <summary>
		/// While the hologram shows, where the pointing hand's cursor is on it and whether it is pressing.
		/// False when the menu isn't a hologram, and the menu code then uses its own fingertip touch.
		/// </summary>
		internal static bool HologramPointer(Hand hand, out Vector3 worldPoint, out bool pressed)
		{
			worldPoint = Vector3.zero;
			pressed = false;
			KerbalVR_WristComputer wrist = s_current;
			if (wrist == null || !wrist.m_hologramOn || wrist.m_holoCanvas == null || hand == null || hand.handType != SteamVR_Input_Sources.RightHand) return false;

			if (wrist.m_deviceHand == hand) return true; // carrying the device, not pointing
			bool over = wrist.FingerOnHologram(hand, out worldPoint, out float depth);
			// the trigger clicks from a distance; pushing the fingertip into the hologram clicks too
			pressed = over && (TriggerHeld() || depth > -HoloTouch);
			return true;
		}

		#endregion

		// The way the hand points: the same line the menu laser is drawn along.
		static readonly Vector3 PointDirection = Vector3.Normalize(Vector3.forward - Vector3.up);
		const float PointTouchRange = 0.03f; // metres in front of a face within which the fingertip itself is the pointer
		const float PointRange = 3.0f;       // metres the pointing line reaches

		/// <summary>
		/// Where the hand points on a flat thing that is seen from its -z side.  Close to the face the fingertip itself
		/// is the pointer; further away it is where the line from the hand, along the way the hand points, meets the
		/// face, so turning the wrist moves it as well as moving the arm.
		/// local: the spot in the thing's own coordinates.  tipDepth: the fingertip's distance from the face in
		/// metres, negative in front.  byLine: the spot came from the pointing line.
		/// </summary>
		static bool PointAt(Hand hand, Transform face, out Vector3 local, out float tipDepth, out bool byLine)
		{
			Vector3 tip = face.InverseTransformPoint(hand.FingertipPosition);
			tipDepth = tip.z * Mathf.Max(Mathf.Abs(face.lossyScale.z), 1e-7f);
			local = new Vector3(tip.x, tip.y, 0);
			byLine = false;
			bool tipNear = tipDepth > -PointTouchRange && tipDepth < 0.04f;
			if (tipNear) return true;

			Vector3 direction = hand.transform.TransformDirection(PointDirection);
			Vector3 from = face.InverseTransformPoint(hand.transform.position);
			Vector3 along = face.InverseTransformPoint(hand.transform.position + direction) - from; // one metre of the line
			if (from.z >= 0 || along.z <= 1e-6f) return false; // behind the face, or pointing away from it
			float metres = -from.z / along.z;
			if (metres > PointRange * Mathf.Max(hand.transform.lossyScale.x, 1e-6f)) return false;
			Vector3 onLine = from + along * metres;
			onLine.z = 0;
			// between 3 and 6 cm the spot slides from the fingertip to the line, so it doesn't jump
			float blend = tipDepth < 0.04f ? Mathf.Clamp01((-tipDepth - PointTouchRange) / PointTouchRange) : 1.0f;
			local = Vector3.Lerp(local, onLine, blend);
			byLine = true;
			return true;
		}

		static bool TriggerHeld()
		{
			if (s_inputFailed) return false;
			try
			{
				if (s_triggerAction == null) s_triggerAction = SteamVR_Input.GetBooleanAction("default", "PinchIndex")[SteamVR_Input_Sources.RightHand];
				return s_triggerAction.state;
			}
			catch (Exception e)
			{
				s_inputFailed = true;
				Utils.LogWarning("Wrist hologram can't read the controller: " + e.Message);
				return false;
			}
		}

		static Vector2 Stick()
		{
			if (s_inputFailed) return Vector2.zero;
			try
			{
				if (s_stickAction == null) s_stickAction = SteamVR_Input.GetVector2Action("LookStick");
				return s_stickAction.GetAxis(SteamVR_Input_Sources.Any);
			}
			catch (Exception e)
			{
				s_inputFailed = true;
				Utils.LogWarning("Wrist hologram can't read the controller: " + e.Message);
				return Vector2.zero;
			}
		}

		// size of the box in canvas units
		float ViewW => m_holoBox.x / HoloUnit;
		float ViewH => m_holoBox.y / HoloUnit;

		// The fingertip, dropped straight onto the hologram.  True when it is over the box and close in front of it.
		// depth: metres from the hologram along its normal, negative in front of it (the wearer's side).
		bool FingerOnHologram(Hand hand, out Vector3 worldPoint, out float depth)
		{
			Transform canvas = m_holoCanvas.transform;
			worldPoint = Vector3.zero;
			if (!PointAt(hand, canvas, out Vector3 local, out depth, out bool byLine)) return false;
			worldPoint = canvas.TransformPoint(local);
			// the canvas is seen from its -z side
			return Mathf.Abs(local.x) <= ViewW * 0.5f && local.y >= 0 && local.y <= ViewH && (byLine || depth > -HoloReach);
		}

		void UpdateHologram(Hand leftHand, Hand rightHand)
		{
			s_current = this;

			Canvas canvas = UIMasterController.Instance != null ? UIMasterController.Instance.actionCanvas : null;
			// no box while the menu button is held to aim and no menu is open yet
			var partMenus = UIPartActionController.Instance;
			bool want = partMenus != null && partMenus.windows.Count > 0 && vrWristHologram && s_menuOnLeft && s_menuAnchor != null && canvas != null &&
				s_menuAnchor.gameObject.activeInHierarchy &&
				(s_menuAnchor.parent == leftHand.transform || (m_hologramOn && m_holoFrame != null && s_menuAnchor.parent == m_holoFrame.parent)) &&
				canvas.transform.parent == s_menuAnchor && canvas.renderMode == RenderMode.WorldSpace;

			if (!want)
			{
				if (m_hologramOn) StopHologram(leftHand);
				return;
			}

			if (!m_hologramOn)
			{
				m_hologramOn = true;
				m_holoCanvas = canvas;
				m_holoScroll = Vector2.zero;
				m_holoWindowCount = -1;
				m_wristWasRaised = false;
				m_wristLoweredSince = -1;
				RectTransform rect = canvas.GetComponent<RectTransform>();
				if (!m_canvasSaved)
				{
					m_canvasSaved = true;
					m_savedCanvasSize = rect.sizeDelta;
					m_savedCanvasPivot = rect.pivot;
				}
				m_holoMask = Utils.GetOrAddComponent<RectMask2D>(canvas.gameObject);
				m_holoGroup = Utils.GetOrAddComponent<CanvasGroup>(canvas.gameObject);
				Utils.Log("Wrist hologram on");
			}

			// The box: above the far edge of the screen, facing the wearer, moving with the arm like the device; or
			// wherever it was left, or in the hand that holds it.
			if (m_holoFrame == null)
			{
				m_holoFrame = new GameObject("KVR_MenuBox").transform;
				m_holoFrame.SetParent(m_root.transform.parent, false);
			}
			if (!m_holoFrame.gameObject.activeSelf) m_holoFrame.gameObject.SetActive(true);
			UpdateHologramGrab(leftHand, rightHand);
			Transform room = leftHand.transform.parent;
			if (m_holoDetached && m_holoGrabHand == null && (room == null || m_holoFrame.parent != room)) m_holoDetached = false; // lost its place
			if (!MenuOffArm)
			{
				if (m_holoFrame.parent != m_root.transform.parent) m_holoFrame.SetParent(m_root.transform.parent, false);
				m_holoFrame.localRotation = m_root.transform.localRotation;
				m_holoFrame.localPosition = m_root.transform.localPosition + m_root.transform.localRotation * (HoloOrigin * vrWristScale);
				m_holoFrame.localScale = Vector3.one * (vrHologramSize * vrWristScale);
			}

			// the game's menu stands exactly where the box is
			float canvasScale = Mathf.Max(canvas.transform.localScale.x, 1e-6f);
			if (s_menuAnchor.parent != m_holoFrame.parent) s_menuAnchor.SetParent(m_holoFrame.parent, false);
			s_menuAnchor.localRotation = m_holoFrame.localRotation;
			s_menuAnchor.localPosition = m_holoFrame.localPosition;
			s_menuAnchor.localScale = Vector3.one * (HoloUnit * m_holoFrame.localScale.x / canvasScale);

			// only the box is drawn; the canvas's own origin is the middle of the box's bottom edge
			RectTransform canvasRect = canvas.GetComponent<RectTransform>();
			canvasRect.pivot = new Vector2(0.5f, 0.0f);
			canvasRect.sizeDelta = new Vector2(ViewW, ViewH);
			canvas.transform.localPosition = Vector3.zero;
			canvas.transform.localRotation = Quaternion.identity;
			m_holoMask.enabled = true;

			m_holoGroup.alpha = 1.0f;

			bool over = false;
			Vector3 point = Vector3.zero;
			float depth = -1;
			bool free = rightHand != null && m_deviceHand != rightHand; // not carrying the device
			if (free) over = FingerOnHologram(rightHand, out point, out depth);
			if (over) s_overHologramFrame = Time.frameCount;

			// the X beside the top right corner closes the menu; the press has to start on the X
			bool closePress = false;
			bool onClose = !over && free && m_holoGrabHand == null && OnMenuClose(rightHand, out closePress);
			if (!onClose) m_holoCloseArmed = false;
			else
			{
				s_overHologramFrame = Time.frameCount; // the trigger is ours here too
				if (!closePress) m_holoCloseArmed = true;
				else if (m_holoCloseArmed)
				{
					m_holoCloseArmed = false;
					HapticUtils.Light(SteamVR_Input_Sources.RightHand);
					var menus = UIPartActionController.Instance;
					if (menus != null)
					{
						UnpinMenus(menus);
						menus.Deselect(false);
					}
					MenuClosedByXFrame = Time.frameCount;
					Utils.Log("Wrist part menu closed with its X");
				}
			}
			m_holoOnClose = onClose;

			// the right stick scrolls while the finger points at the hologram
			if (over)
			{
				Vector2 stick = Stick();
				if (Mathf.Abs(stick.x) < 0.2f) stick.x = 0;
				if (Mathf.Abs(stick.y) < 0.2f) stick.y = 0;
				m_holoScroll.y -= stick.y * HoloScrollSpeed * Time.unscaledDeltaTime;
				m_holoScroll.x += stick.x * HoloScrollSpeed * Time.unscaledDeltaTime;
			}

			LayOutMenus();
			UpdateHologramPicture(canvas);
			UpdateHologramFx(over, point, over && (TriggerHeld() || depth > -HoloTouch));
			if (vrHologramCloseOnLower && !DeviceOffArm && LoweredWrist()) CloseMenus();
		}

		// The menus side by side from the box's top left corner, moved by the scroll.
		void LayOutMenus()
		{
			var controller = UIPartActionController.Instance;
			if (controller == null) return;

			int count = 0;
			float across = 0, tallest = 0;
			for (int i = 0; i < controller.windows.Count; i++)
			{
				UIPartActionWindow window = controller.windows[i];
				if (window == null || window.rectTransform == null) continue;
				count++;
				Rect rect = window.rectTransform.rect;
				across += rect.width + (across > 0 ? 8 : 0);
				tallest = Mathf.Max(tallest, rect.height);
			}

			// a new menu starts at its top
			bool newMenu = count != m_holoWindowCount;
			if (newMenu)
			{
				m_holoWindowCount = count;
				m_holoScroll = Vector2.zero;
			}

			if (m_scrollToInventory > 0 && m_eva != null)
			{
				if (Time.unscaledTime > m_scrollToInventory) m_scrollToInventory = -1;
				for (int i = 0; i < controller.windows.Count; i++)
				{
					UIPartActionWindow window = controller.windows[i];
					if (window == null || window.part != m_eva.part) continue;
					float offset = InventoryOffset(window);
					if (offset >= 0)
					{
						m_holoScroll.y = Mathf.Max(0, offset - 20);
						m_scrollToInventory = -1;
					}
					break;
				}
			}

			// with several menus open the box starts on the newest one, which is the last in the row
			if (newMenu && count > 1)
			{
				UIPartActionWindow last = null;
				for (int i = 0; i < controller.windows.Count; i++)
				{
					if (controller.windows[i] != null && controller.windows[i].rectTransform != null) last = controller.windows[i];
				}
				if (last != null) m_holoScroll.x = across - last.rectTransform.rect.width;
			}

			float maxX = Mathf.Max(0, across + 2 * HoloMargin - ViewW), maxY = Mathf.Max(0, tallest + 2 * HoloMargin - ViewH);
			m_holoScroll.x = Mathf.Clamp(m_holoScroll.x, 0, maxX);
			m_holoScroll.y = Mathf.Clamp(m_holoScroll.y, 0, maxY);

			float x = -ViewW * 0.5f + HoloMargin - m_holoScroll.x;
			// a narrow menu sits in the middle of the box
			if (across + 2 * HoloMargin < ViewW) x = -across * 0.5f;
			float top = ViewH - HoloMargin + m_holoScroll.y;
			for (int i = 0; i < controller.windows.Count; i++)
			{
				UIPartActionWindow window = controller.windows[i];
				if (window == null || window.rectTransform == null) continue;
				Rect rect = window.rectTransform.rect;
				window.transform.localPosition = new Vector3(x - rect.xMin, top - rect.yMax, 0);
				window.transform.localRotation = Quaternion.identity;
				x += rect.width + 8;
			}

			m_scrollFraction = maxY > 0 ? m_holoScroll.y / maxY : -1;
			m_viewFraction = tallest > 0 ? Mathf.Clamp01(ViewH / (tallest + 2 * HoloMargin)) : 1;
		}

		float m_scrollFraction = -1, m_viewFraction = 1;
		float m_scrollToInventory = -1; // until this time, the box is moved to the inventory part of the kerbal's menu

		// How far down its menu the inventory is, in canvas units from the menu's top; negative when it has none.
		static float InventoryOffset(UIPartActionWindow window)
		{
			foreach (MonoBehaviour item in window.GetComponentsInChildren<MonoBehaviour>(false))
			{
				if (item == null || item.GetType().Name.IndexOf("Inventory", StringComparison.OrdinalIgnoreCase) < 0) continue;
				RectTransform itemRect = item.transform as RectTransform;
				if (itemRect == null) continue;
				var corners = new Vector3[4];
				itemRect.GetWorldCorners(corners); // 1 is the top left
				float itemTop = window.transform.InverseTransformPoint(corners[1]).y;
				return Mathf.Max(0, window.rectTransform.rect.yMax - itemTop);
			}
			return -1;
		}
		Transform m_scrollThumb;
		bool m_wristWasRaised;
		float m_wristLoweredSince = -1;

		// Lowering the wrist puts the menu away.  It only counts once the wrist has been held up to look at the
		// hologram, so a menu opened with the arm hanging down waits to be looked at.
		bool LoweredWrist()
		{
			Camera head = HeadCamera();
			if (head == null) return false;
			Vector3 toHead = (head.transform.position - m_root.transform.position).normalized;
			// the hologram faces the wearer along the device's -z
			float facing = Vector3.Dot(-m_root.transform.forward, toHead);
			float screenUp = Vector3.Dot(m_root.transform.up, toHead);
			// Dropped well below the eyes and out of sight counts as lowered whichever way the screen points.
			Vector3 toWrist = m_root.transform.position - head.transform.position;
			float size = Mathf.Max(0.01f, head.transform.lossyScale.y);
			float drop = -Vector3.Dot(toWrist, head.transform.up) / size;
			bool outOfSight = Vector3.Dot(toWrist.normalized, head.transform.forward) < 0.5f;
			bool dropped = drop > 0.45f && outOfSight;
			bool raised = !dropped && (facing > 0.35f || screenUp > 0.6f);
			if (raised)
			{
				m_wristWasRaised = true;
				m_wristLoweredSince = -1;
				return false;
			}
			if (!m_wristWasRaised) return false;
			bool lowered = dropped || (facing < 0.0f && screenUp < 0.3f);
			if (!lowered)
			{
				m_wristLoweredSince = -1;
				return false;
			}
			if (m_wristLoweredSince < 0) m_wristLoweredSince = Time.unscaledTime;
			return Time.unscaledTime - m_wristLoweredSince > 0.7f;
		}

		void CloseMenus()
		{
			m_wristWasRaised = false;
			m_wristLoweredSince = -1;
			var controller = UIPartActionController.Instance;
			if (controller != null) controller.Deselect(false);
			Utils.Log("Wrist hologram closed by lowering the wrist");
		}

		void StopHologram(Hand leftHand)
		{
			m_hologramOn = false;
			if (m_holoMask != null) m_holoMask.enabled = false;
			if (m_holoGroup != null) m_holoGroup.alpha = 1.0f;
			if (m_holoGrabHand != null)
			{
				// it was in a hand: it stays where that hand had it
				Transform room = leftHand != null ? leftHand.transform.parent : null;
				m_holoGrabHand = null;
				m_holoGrabTwo = false;
				m_holoDetached = room != null && m_holoFrame != null;
				if (m_holoDetached) m_holoFrame.SetParent(room, true);
			}
			if (m_holoFrame != null) m_holoFrame.gameObject.SetActive(false);

			Canvas canvas = m_holoCanvas;
			m_holoCanvas = null;
			StopHologramPicture(canvas);
			if (canvas != null && m_canvasSaved)
			{
				RectTransform rect = canvas.GetComponent<RectTransform>();
				rect.pivot = m_savedCanvasPivot;
				if (canvas.renderMode == RenderMode.WorldSpace) rect.sizeDelta = m_savedCanvasSize;
			}

			// the menus back in a row, as the menu code lays them out
			var controller = UIPartActionController.Instance;
			if (controller != null)
			{
				float x = 0;
				for (int i = 0; i < controller.windows.Count; i++)
				{
					UIPartActionWindow window = controller.windows[i];
					if (window == null) continue;
					window.transform.localPosition = new Vector3(x, 0, 0);
					x += window.windowDimensions.x + 5;
				}
			}

			// and the canvas back where a hand carries it
			if (s_menuAnchor != null && s_menuOnLeft && leftHand != null && UISystem.Instance != null && s_menuAnchor.gameObject.activeInHierarchy)
			{
				UISystem.Instance.ActivatePDACanvas(leftHand);
			}
			Utils.Log("Wrist hologram off");
		}

		#region The look

		GameObject FxQuad(Transform parent, Vector3 centre, float width, float height, Material material)
		{
			var quad = new GameObject("HoloQuad");
			quad.transform.SetParent(parent, false);
			quad.transform.localPosition = centre;
			quad.transform.localScale = new Vector3(width, height, 1);
			quad.AddComponent<MeshFilter>().sharedMesh = QuadMesh();
			var renderer = quad.AddComponent<MeshRenderer>();
			renderer.sharedMaterial = material;
			renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			renderer.receiveShadows = false;
			return quad;
		}

		// A solid black plate just behind a picture.  The pictures themselves leave no depth, so without it the things
		// drawn later (haze, sea, clouds, engine plumes) would be drawn over them as if they weren't there.
		Material m_plateMaterial;
		GameObject BackPlate(Transform parent, Vector3 centre, float width, float height)
		{
			if (m_plateMaterial == null)
			{
				Shader solid = Shader.Find("KSP/Diffuse");
				if (solid == null) return null;
				m_plateMaterial = new Material(solid);
				m_plateMaterial.mainTexture = Pixel(new Color32(0, 0, 0, 255));
			}
			return FxQuad(parent, centre + new Vector3(0, 0, 0.001f), width, height, m_plateMaterial);
		}

		static Color32 Alpha(Color32 colour, byte alpha)
		{
			return new Color32(colour.r, colour.g, colour.b, alpha);
		}

		Transform m_fxPicture, m_fxPlate, m_fxSheet, m_fxClose;
		readonly Transform[] m_fxEdges = new Transform[4];

		// A plain box: the menu's picture on a dark plate, a thin frame, the pointer's dot and the scroll bar.
		// The pieces are made once and shaped every frame, so pulling the box into another shape costs nothing.
		void BuildHologramFx()
		{
			if (m_holoFx != null) Destroy(m_holoFx);
			m_holoFxPicture = PictureMode;
			m_holoFx = new GameObject("MenuBox");
			m_holoFx.transform.SetParent(m_holoFrame, false);
			Transform fx = m_holoFx.transform;

			m_fxPicture = null;
			m_fxPlate = null;
			m_fxSheet = null;
			if (PictureMode && s_flatShader != null)
			{
				// the menu's picture, where the menu itself stands
				if (m_holoPictureMaterial == null)
				{
					m_holoPictureMaterial = new Material(s_flatShader);
					m_holoPictureMaterial.renderQueue = Late(2462);
				}
				m_holoPictureMaterial.mainTexture = m_holoPicture;
				m_fxPicture = FxQuad(fx, Vector3.zero, 1, 1, m_holoPictureMaterial).transform;
				GameObject plate = BackPlate(fx, Vector3.zero, 1, 1);
				if (plate != null) m_fxPlate = plate.transform;
			}
			else
			{
				// drawn directly: a dark sheet behind the menu so it can be read against the sky
				m_fxSheet = FxQuad(fx, Vector3.zero, 1, 1, FlatAt(Alpha(DARK, 235), 2990)).transform;
			}

			Material edge = FlatAt(LINE, Order(3012, 2470));
			for (int i = 0; i < 4; i++) m_fxEdges[i] = FxQuad(fx, Vector3.zero, 1, 1, edge).transform;

			// a little X just outside the top right corner, to close the menu
			float c = HoloCloseSize, line = 0.0012f;
			m_fxClose = new GameObject("Close").transform;
			m_fxClose.SetParent(fx, false);
			BackPlate(m_fxClose, Vector3.zero, c, c);
			FxQuad(m_fxClose, new Vector3(0, c * 0.5f, 0), c + line, line, edge);
			FxQuad(m_fxClose, new Vector3(0, -c * 0.5f, 0), c + line, line, edge);
			FxQuad(m_fxClose, new Vector3(-c * 0.5f, 0, 0), line, c, edge);
			FxQuad(m_fxClose, new Vector3(c * 0.5f, 0, 0), line, c, edge);
			Material cross = FlatAt(ORANGE, Order(3014, 2472));
			FxQuad(m_fxClose, new Vector3(0, 0, -0.0003f), c * 0.85f, line * 1.8f, cross).transform.localRotation = Quaternion.Euler(0, 0, 45);
			FxQuad(m_fxClose, new Vector3(0, 0, -0.0003f), c * 0.85f, line * 1.8f, cross).transform.localRotation = Quaternion.Euler(0, 0, -45);

			// where the hand points, and how far down the menu the box is
			m_holoDot = FxQuad(fx, Vector3.zero, 0.005f, 0.005f, FlatAt(HOLO, Order(3020, 2480))).transform;
			m_scrollThumb = FxQuad(fx, Vector3.zero, 0.0025f, 1, FlatAt(CYAN, Order(3013, 2472))).transform;

			if (m_layer >= 0) Utils.SetLayer(m_holoFrame.gameObject, m_layer);
		}

		/// <summary>The frame in which the X last closed the part menus (the trigger may still be held then).</summary>
		internal static int MenuClosedByXFrame = -10;

		// The game leaves pinned menus open when asked to close them all; the X closes those too.
		static void UnpinMenus(UIPartActionController controller)
		{
			try
			{
				for (int i = 0; i < controller.windows.Count; i++)
				{
					UIPartActionWindow window = controller.windows[i];
					if (window == null) continue;
					// the game keeps a closed window and shows the same one again later, so its pin button has to go up too
					if (window.togglePinned != null) window.togglePinned.isOn = false;
					if (window.Pinned) window.OnPin(false);
				}
			}
			catch (Exception e) { Utils.LogWarning("Wrist part menu can't unpin a menu: " + e.Message); }
		}

		const float HoloCloseSize = 0.02f; // metres, at hologram size 1
		bool m_holoCloseArmed, m_holoOnClose;

		// The hand points at the X.  pressed: the trigger is held, or the fingertip is pushed into it.
		bool OnMenuClose(Hand hand, out bool pressed)
		{
			pressed = false;
			if (!PointAt(hand, m_holoCanvas.transform, out Vector3 local, out float depth, out bool byLine)) return false;
			if (!byLine && depth <= -HoloReach) return false;
			float c = HoloCloseSize / HoloUnit; // in the menu's own units
			if (Mathf.Abs(local.x - (ViewW * 0.5f + c * 0.8f)) > c * 0.75f || Mathf.Abs(local.y - (ViewH - c * 0.5f)) > c * 0.7f) return false;
			pressed = TriggerHeld() || (!byLine && depth > -HoloTouch);
			return true;
		}

		static void Shape(Transform piece, Vector3 centre, float width, float height)
		{
			if (piece == null) return;
			piece.localPosition = centre;
			piece.localScale = new Vector3(width, height, 1);
		}

		void UpdateHologramFx(bool over, Vector3 point, bool pressing)
		{
			if (m_holoFx == null || m_holoFxPicture != PictureMode) BuildHologramFx();
			if (!m_holoFx.activeSelf) m_holoFx.SetActive(true);
			if (m_layer >= 0 && m_holoFrame.gameObject.layer != m_layer) Utils.SetLayer(m_holoFrame.gameObject, m_layer);

			// the box's origin is the middle of its bottom edge; it is seen from its -z side
			float w = m_holoBox.x, h = m_holoBox.y, t = 0.0012f;
			Vector3 centre = new Vector3(0, h * 0.5f, 0);
			Shape(m_fxPicture, centre, w, h);
			Shape(m_fxPlate, centre + new Vector3(0, 0, 0.0025f), w + t, h + t);
			Shape(m_fxSheet, centre + new Vector3(0, 0, 0.0015f), w, h);
			Shape(m_fxEdges[0], centre + new Vector3(0, h * 0.5f, -0.0005f), w + t, t);
			Shape(m_fxEdges[1], centre + new Vector3(0, -h * 0.5f, -0.0005f), w + t, t);
			Shape(m_fxEdges[2], centre + new Vector3(-w * 0.5f, 0, -0.0005f), t, h);
			Shape(m_fxEdges[3], centre + new Vector3(w * 0.5f, 0, -0.0005f), t, h);

			m_fxClose.localPosition = new Vector3(w * 0.5f + HoloCloseSize * 0.8f, h - HoloCloseSize * 0.5f, 0);
			m_fxClose.localScale = Vector3.one * (m_holoOnClose ? 1.25f : 1.0f);

			if (m_holoDot.gameObject.activeSelf != over) m_holoDot.gameObject.SetActive(over);
			if (over)
			{
				Vector3 local = m_holoFrame.InverseTransformPoint(point);
				local.z = -0.002f;
				m_holoDot.localPosition = local;
				m_holoDot.localScale = Vector3.one * (pressing ? 0.0075f : 0.005f);
			}

			// the scroll bar at the right edge, only when there is more menu than box
			bool scrollable = m_scrollFraction >= 0;
			if (m_scrollThumb.gameObject.activeSelf != scrollable) m_scrollThumb.gameObject.SetActive(scrollable);
			if (scrollable)
			{
				float length = Mathf.Max(h * m_viewFraction, 0.01f);
				float topOfThumb = h - (h - length) * m_scrollFraction;
				m_scrollThumb.localScale = new Vector3(0.0025f, length, 1);
				m_scrollThumb.localPosition = new Vector3(w * 0.5f + 0.004f, topOfThumb - length * 0.5f, -0.0005f);
			}
		}

		// Taking the menu off the arm, pulling it into shape, and putting it back: the same moves as for a flat screen.
		void UpdateHologramGrab(Hand leftHand, Hand rightHand)
		{
			bool rightGrip = GripHeld(rightHand), leftGrip = GripHeld(leftHand);
			bool rightPressed = rightGrip && !m_holoGripWas[0], leftPressed = leftGrip && !m_holoGripWas[1];
			m_holoGripWas[0] = rightGrip;
			m_holoGripWas[1] = leftGrip;
			Transform frame = m_holoFrame;

			if (m_holoGrabHand == null)
			{
				if (m_grabPanel != null || m_deviceHand != null) return; // the hands are busy with a flat screen or the device itself
				// on the arm it rides the left hand, so only the right hand can take it; off the arm, either hand
				Hand taker = null;
				if (rightPressed && NearMenuBox(rightHand)) taker = rightHand;
				else if (leftPressed && m_holoDetached && NearMenuBox(leftHand)) taker = leftHand;
				if (taker == null) return;
				m_holoGrabHand = taker;
				m_holoGrabTwo = false;
				frame.SetParent(taker.transform, true);
				HapticUtils.Light(taker.handType);
				return;
			}

			Hand other = m_holoGrabHand == rightHand ? leftHand : rightHand;
			bool grabberGrip = m_holoGrabHand == rightHand ? rightGrip : leftGrip;
			bool otherGrip = m_holoGrabHand == rightHand ? leftGrip : rightGrip;

			if (!grabberGrip || !m_holoGrabHand.gameObject.activeInHierarchy)
			{
				// let go: back on the arm when it is close to its place there, otherwise it stays where it is
				m_holoGrabHand = null;
				m_holoGrabTwo = false;
				Transform room = leftHand != null ? leftHand.transform.parent : null;
				Vector3 dock = m_root.transform.TransformPoint(HoloOrigin);
				float reach = MirrorDockReach * Mathf.Max(m_root.transform.lossyScale.x, 1e-6f);
				if (room == null || Vector3.Distance(frame.position, dock) < reach)
				{
					m_holoDetached = false;
					HapticUtils.Light(SteamVR_Input_Sources.LeftHand);
					Utils.Log("Wrist part menu back on the arm");
				}
				else
				{
					m_holoDetached = true;
					frame.SetParent(room, true);
					Utils.Log("Wrist part menu left off the arm, box " + (m_holoBox.x * 100).ToString("F0") + " x " + (m_holoBox.y * 100).ToString("F0") + " cm");
				}
				return;
			}

			// Both grips: how far apart the hands are across the box sets its width, and up and down it its height.
			// The menu's words keep their size, the box just shows more or less of the menu.
			if (otherGrip && other != null)
			{
				Vector3 between = other.transform.position - m_holoGrabHand.transform.position;
				Vector2 span = new Vector2(Mathf.Abs(Vector3.Dot(between, frame.right)), Mathf.Abs(Vector3.Dot(between, frame.up)));
				if (!m_holoGrabTwo)
				{
					m_holoGrabTwo = true;
					m_holoGrabSpan = span;
					m_holoGrabBox = m_holoBox;
				}
				else
				{
					float least = 0.08f * Mathf.Max(m_holoGrabHand.transform.lossyScale.x, 1e-6f); // hands closer than this along a side leave it alone
					if (m_holoGrabSpan.x > least) m_holoBox.x = Mathf.Clamp(m_holoGrabBox.x * span.x / m_holoGrabSpan.x, MinHoloBox, MaxHoloBox);
					if (m_holoGrabSpan.y > least) m_holoBox.y = Mathf.Clamp(m_holoGrabBox.y * span.y / m_holoGrabSpan.y, MinHoloBox, MaxHoloBox);
				}
			}
			else m_holoGrabTwo = false;
		}

		// The hand is within 10 cm of the menu's box.
		bool NearMenuBox(Hand hand)
		{
			if (hand == null || m_holoFrame == null) return false;
			Vector3 local = m_holoFrame.InverseTransformPoint(hand.transform.position);
			Vector3 nearest = new Vector3(Mathf.Clamp(local.x, -m_holoBox.x * 0.5f, m_holoBox.x * 0.5f), Mathf.Clamp(local.y, 0, m_holoBox.y), 0);
			float reach = 0.10f * Mathf.Max(hand.transform.lossyScale.x, 1e-6f);
			return Vector3.Distance(hand.transform.position, m_holoFrame.TransformPoint(nearest)) < reach;
		}

		#endregion
	}
}
