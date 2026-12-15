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
		public const float MinHologramSize = 0.5f, MaxHologramSize = 2.5f;

		// The box, in the model's metres at size 1 (the model's x runs along the arm, y out of the screen, z away from the wearer)
		const float HoloWidth = 0.17f, HoloHeight = 0.15f;
		const float HoloUnit = 0.0005f;                    // metres per unit of the game's menu canvas
		static readonly Vector3 HoloOrigin = new Vector3(-0.008f, 0.0628f + 0.035f, 0.045f); // middle of the box's bottom edge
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
		float m_holoFxSize = -1;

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
				if (m_holoPicture == null)
				{
					m_holoPicture = new RenderTexture(Mathf.RoundToInt(ViewW * HoloPicturePixels), Mathf.RoundToInt(ViewH * HoloPicturePixels), 24, RenderTextureFormat.ARGB32); // 24: with stencil, for the menu's own masks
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
		}
		Transform m_holoDot;
		Material m_scanMaterial;
		float m_holoStarted;

		static void LoadHologram(ConfigNode node)
		{
			node.TryGetValue(nameof(vrWristHologram), ref vrWristHologram);
			node.TryGetValue(nameof(vrHologramCloseOnLower), ref vrHologramCloseOnLower);
			node.TryGetValue(nameof(vrHologramPicture), ref vrHologramPicture);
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
			return hand != null && hand.handType == SteamVR_Input_Sources.RightHand && (Fresh(s_overScreenFrame) || Fresh(s_overHologramFrame));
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
		static float ViewW => HoloWidth / HoloUnit;
		static float ViewH => HoloHeight / HoloUnit;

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
			bool want = vrWristHologram && s_menuOnLeft && s_menuAnchor != null && canvas != null &&
				s_menuAnchor.gameObject.activeInHierarchy && s_menuAnchor.parent == leftHand.transform &&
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
				m_holoStarted = Time.unscaledTime;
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

			// Stand the canvas up above the far edge of the screen, facing the wearer.  It stays a child of the hand,
			// like the device, so the two move together.
			float canvasScale = Mathf.Max(canvas.transform.localScale.x, 1e-6f);
			float size = vrHologramSize * vrWristScale;
			s_menuAnchor.localRotation = m_root.transform.localRotation;
			s_menuAnchor.localPosition = m_root.transform.localPosition + m_root.transform.localRotation * (HoloOrigin * vrWristScale);
			s_menuAnchor.localScale = Vector3.one * (HoloUnit * size / canvasScale);

			// only the box is drawn; the canvas's own origin is the middle of the box's bottom edge
			RectTransform canvasRect = canvas.GetComponent<RectTransform>();
			canvasRect.pivot = new Vector2(0.5f, 0.0f);
			canvasRect.sizeDelta = new Vector2(ViewW, ViewH);
			canvas.transform.localPosition = Vector3.zero;
			canvas.transform.localRotation = Quaternion.identity;
			m_holoMask.enabled = true;

			// kept subtle: the menu stays steady and nearly solid so small words are easy to read
			float fadeIn = Mathf.Clamp01((Time.unscaledTime - m_holoStarted) / 0.25f);
			m_holoGroup.alpha = PictureMode ? 1.0f : fadeIn * 0.96f;

			bool over = false;
			Vector3 point = Vector3.zero;
			float depth = -1;
			if (rightHand != null) over = FingerOnHologram(rightHand, out point, out depth);
			if (over) s_overHologramFrame = Time.frameCount;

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
			if (vrHologramCloseOnLower && LoweredWrist()) CloseMenus();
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
			if (count != m_holoWindowCount)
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

			m_moreAbove = m_holoScroll.y > 1.0f;
			m_moreBelow = m_holoScroll.y < maxY - 1.0f;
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
		bool m_moreAbove, m_moreBelow;
		GameObject m_fadeTop, m_fadeBottom;
		Material m_fadeMaterial;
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
			if (m_holoFx != null) m_holoFx.SetActive(false);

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
		void BackPlate(Transform parent, Vector3 centre, float width, float height)
		{
			if (m_plateMaterial == null)
			{
				Shader solid = Shader.Find("KSP/Diffuse");
				if (solid == null) return;
				m_plateMaterial = new Material(solid);
				m_plateMaterial.mainTexture = Pixel(new Color32(0, 0, 0, 255));
			}
			FxQuad(parent, centre + new Vector3(0, 0, 0.001f), width, height, m_plateMaterial);
		}

		static Color32 Alpha(Color32 colour, byte alpha)
		{
			return new Color32(colour.r, colour.g, colour.b, alpha);
		}

		void BuildHologramFx()
		{
			if (m_holoFx != null) Destroy(m_holoFx);
			m_holoFxSize = vrHologramSize;
			m_holoFxPicture = PictureMode;
			m_holoFx = new GameObject("Hologram");
			m_holoFx.transform.SetParent(m_root.transform, false);

			float w = HoloWidth * vrHologramSize, h = HoloHeight * vrHologramSize;
			Vector3 centre = HoloOrigin + new Vector3(0, h * 0.5f, 0);

			// a faint sheet of light behind the menu, and a frame around the box
			FxQuad(m_holoFx.transform, centre + new Vector3(0, 0, 0.0015f), w, h, FlatAt(Alpha(HOLO, 26), Order(2990, 2455)));
			if (PictureMode && s_flatShader != null)
			{
				// the menu's picture, where the menu itself stands
				if (m_holoPictureMaterial == null)
				{
					m_holoPictureMaterial = new Material(s_flatShader);
					m_holoPictureMaterial.renderQueue = Late(2462);
				}
				m_holoPictureMaterial.mainTexture = m_holoPicture;
				FxQuad(m_holoFx.transform, centre, w, h, m_holoPictureMaterial);
				BackPlate(m_holoFx.transform, centre + new Vector3(0, 0, 0.0015f), w + 0.0012f, h + 0.0012f);
			}
			Material edge = FlatAt(Alpha(HOLO, 170), Order(3012, 2470));
			float t = 0.0012f;
			FxQuad(m_holoFx.transform, centre + new Vector3(0, h * 0.5f, -0.0005f), w + t, t, edge);
			FxQuad(m_holoFx.transform, centre + new Vector3(0, -h * 0.5f, -0.0005f), w + t, t, edge);
			FxQuad(m_holoFx.transform, centre + new Vector3(-w * 0.5f, 0, -0.0005f), t, h, edge);
			FxQuad(m_holoFx.transform, centre + new Vector3(w * 0.5f, 0, -0.0005f), t, h, edge);

			// thin lines that drift down over the picture
			if (m_scanMaterial == null && s_flatShader != null)
			{
				var lines = new Texture2D(1, 8, TextureFormat.RGBA32, false);
				for (int i = 0; i < 8; i++) lines.SetPixel(0, i, new Color32(HOLO.r, HOLO.g, HOLO.b, (byte)(i < 2 ? 20 : 0)));
				lines.wrapMode = TextureWrapMode.Repeat;
				lines.filterMode = FilterMode.Bilinear;
				lines.Apply();
				m_scanMaterial = new Material(s_flatShader);
				m_scanMaterial.mainTexture = lines;
				m_scanMaterial.renderQueue = 3010;
			}
			if (m_scanMaterial != null)
			{
				m_scanMaterial.renderQueue = Order(3010, 2466);
			}
			if (m_scanMaterial != null)
			{
				m_scanMaterial.mainTextureScale = new Vector2(1, h / 0.004f);
				FxQuad(m_holoFx.transform, centre + new Vector3(0, 0, -0.0010f), w, h, m_scanMaterial);
			}

			// the light spreading from the device up to the bottom of the box
			var beam = new GameObject("Beam");
			beam.transform.SetParent(m_holoFx.transform, false);
			var mesh = new Mesh { name = "KVR_HoloBeam" };
			mesh.vertices = new[] { HoloEmitter, HoloOrigin + new Vector3(-w * 0.5f, 0, 0), HoloOrigin + new Vector3(w * 0.5f, 0, 0) };
			mesh.uv = new[] { new Vector2(0.5f, 0), new Vector2(0, 1), new Vector2(1, 1) };
			mesh.triangles = new[] { 0, 1, 2, 0, 2, 1 };
			mesh.RecalculateBounds();
			beam.AddComponent<MeshFilter>().sharedMesh = mesh;
			var beamRenderer = beam.AddComponent<MeshRenderer>();
			beamRenderer.sharedMaterial = FlatAt(Alpha(HOLO, 40), Order(2991, 2456));
			beamRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			beamRenderer.receiveShadows = false;

			// a soft glow along the top or bottom edge when there is more menu that way
			if (m_fadeMaterial == null && s_flatShader != null)
			{
				var fade = new Texture2D(1, 8, TextureFormat.RGBA32, false);
				for (int i = 0; i < 8; i++) fade.SetPixel(0, i, new Color32(HOLO.r, HOLO.g, HOLO.b, (byte)(i * i * 2)));
				fade.wrapMode = TextureWrapMode.Clamp;
				fade.Apply();
				m_fadeMaterial = new Material(s_flatShader);
				m_fadeMaterial.mainTexture = fade;
				m_fadeMaterial.renderQueue = 3011;
			}
			if (m_fadeMaterial != null)
			{
				m_fadeMaterial.renderQueue = Order(3011, 2468);
			}
			if (m_fadeMaterial != null)
			{
				float band = 0.014f * vrHologramSize;
				m_fadeTop = FxQuad(m_holoFx.transform, centre + new Vector3(0, h * 0.5f - band * 0.5f, -0.0012f), w, band, m_fadeMaterial);
				// the same band upside down
				m_fadeBottom = FxQuad(m_holoFx.transform, centre + new Vector3(0, -h * 0.5f + band * 0.5f, -0.0012f), w, -band, m_fadeMaterial);
			}

			// where the finger points, and how far down the menu the box is
			m_holoDot = FxQuad(m_holoFx.transform, centre, 0.005f, 0.005f, FlatAt(HOLO, Order(3020, 2480))).transform;
			m_scrollThumb = FxQuad(m_holoFx.transform, centre, 0.0025f, h, FlatAt(Alpha(HOLO, 200), Order(3013, 2472))).transform;

			if (m_layer >= 0) Utils.SetLayer(m_holoFx, m_layer);
		}

		void UpdateHologramFx(bool over, Vector3 point, bool pressing)
		{
			if (m_holoFx == null || !Mathf.Approximately(m_holoFxSize, vrHologramSize) || m_holoFxPicture != PictureMode) BuildHologramFx();
			if (!m_holoFx.activeSelf) m_holoFx.SetActive(true);

			if (m_scanMaterial != null) m_scanMaterial.mainTextureOffset = new Vector2(0, Mathf.Repeat(Time.unscaledTime * 0.35f, 1.0f));

			if (m_holoDot.gameObject.activeSelf != over) m_holoDot.gameObject.SetActive(over);
			if (over)
			{
				Vector3 local = m_holoFx.transform.InverseTransformPoint(point);
				local.z = HoloOrigin.z - 0.002f;
				m_holoDot.localPosition = local;
				m_holoDot.localScale = Vector3.one * (pressing ? 0.0075f : 0.005f);
			}

			if (m_fadeTop != null && m_fadeTop.activeSelf != m_moreAbove) m_fadeTop.SetActive(m_moreAbove);
			if (m_fadeBottom != null && m_fadeBottom.activeSelf != m_moreBelow) m_fadeBottom.SetActive(m_moreBelow);

			// the scroll bar at the right edge, only when there is more menu than box
			bool scrollable = m_scrollFraction >= 0;
			if (m_scrollThumb.gameObject.activeSelf != scrollable) m_scrollThumb.gameObject.SetActive(scrollable);
			if (scrollable)
			{
				float w = HoloWidth * vrHologramSize, h = HoloHeight * vrHologramSize;
				float length = Mathf.Max(h * m_viewFraction, 0.01f);
				float topOfThumb = h - (h - length) * m_scrollFraction;
				m_scrollThumb.localScale = new Vector3(0.0025f, length, 1);
				m_scrollThumb.localPosition = HoloOrigin + new Vector3(w * 0.5f + 0.004f, topOfThumb - length * 0.5f, -0.0005f);
			}
		}

		#endregion
	}
}
