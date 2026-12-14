using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using KSP.UI;
using KSP.UI.Screens;
using System.Runtime.InteropServices;
using TMPro;
using UnityEngine;
using UnityEngine.XR;
using Valve.VR;

namespace KerbalVR
{
	/// <summary>
	/// The game's flat screen as a hologram above the wrist computer.
	///
	/// The toolbar and most mod windows (MechJeb and the like) are drawn straight onto the monitor and can't be put
	/// in the world.  So the monitor's picture itself is shown: while this is on, the monitor shows only the flat
	/// interface (not the copy of the headset view), that picture is copied every frame, and a part of it is shown in
	/// a box above the wrist screen.  The right fingertip is the mouse: it moves the real mouse pointer to the spot it
	/// points at, the trigger (or a touch) is the left mouse button, and the right stick moves the box over the screen.
	/// Every window then works as it does with a mouse, whatever mod it is from.
	/// </summary>
	public partial class KerbalVR_WristComputer
	{
		// KerbalVRConfig node in settings.cfg
		public static bool vrWristInCockpit = true;   // the wrist computer also shows inside the ship
		public static float vrMirrorPixels = 1000;    // how many of the monitor's pixels fit across the box (fewer = bigger picture)
		public const float MinMirrorPixels = 500, MaxMirrorPixels = 4000;
		public static int vrMirrorFlip = -1;          // -1 = work it out, 0 = as copied, 1 = upside down

		const float MirrorWidth = 0.26f, MirrorHeight = 0.18f; // the box, in the model's metres at hologram size 1
		const int MirrorTextureWidth = 1280;

		bool m_mirrorWanted;
		bool m_mirrorShowing;
		RenderTexture m_mirrorFull, m_mirrorView;
		Material m_mirrorMaterial;
		GameObject m_mirrorFx;
		float m_mirrorFxSize = -1;
		Transform m_mirrorQuad, m_mirrorDot;
		Camera m_clearCamera;
		bool m_savedDeviceView;
		Vector2 m_mirrorCentre = new Vector2(1.0f, 1.0f);   // middle of the shown part, 0..1 across and up the monitor
		Vector2 m_mirrorOrigin, m_mirrorSize;             // the shown part, 0..1, from the bottom left
		bool m_mouseDown;
		float m_mouseDownAt;
		bool m_pressPending, m_wasPressing;
		Vector2 m_mouseDownSpot;
		const float ClickStill = 0.25f; // the pointer holds still this long after a press, so a click is a click and not a drag
		const float ClickHold = 0.12f;  // and the button stays down at least this long, so every kind of window notices it
		Coroutine m_mirrorCopy;
		bool m_mirrorLogged;

		static void LoadMirror(ConfigNode node)
		{
			node.TryGetValue(nameof(vrWristInCockpit), ref vrWristInCockpit);
			node.TryGetValue(nameof(vrMirrorPixels), ref vrMirrorPixels);
			vrMirrorPixels = Mathf.Clamp(vrMirrorPixels, MinMirrorPixels, MaxMirrorPixels);
			node.TryGetValue(nameof(vrMirrorFlip), ref vrMirrorFlip);
		}

		#region The real mouse

		[StructLayout(LayoutKind.Sequential)]
		struct ScreenPoint { public int x, y; }

		[DllImport("user32.dll")] static extern bool GetCursorPos(out ScreenPoint point);
		[DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
		[DllImport("user32.dll")] static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
		const uint MouseLeftDown = 0x0002, MouseLeftUp = 0x0004;
		static bool s_mouseFailed;

		// Moves the real mouse pointer to a spot in the game's window (pixels from the bottom left).
		static void MoveMouse(Vector2 target)
		{
			if (s_mouseFailed || !MouseIsSafe(target)) return;
			try
			{
				// Where the pointer is on the desktop and in the game are both known, so the difference is all it takes;
				// the window's own place on the desktop doesn't need to be.
				Vector3 now = Input.mousePosition;
				int dx = Mathf.RoundToInt(target.x - now.x), dy = Mathf.RoundToInt(target.y - now.y);
				if (dx == 0 && dy == 0) return;
				if (!GetCursorPos(out ScreenPoint point)) return;
				SetCursorPos(point.x + dx, point.y - dy); // the desktop counts down the screen, the game up
			}
			catch (Exception e)
			{
				s_mouseFailed = true;
				Utils.LogWarning("Wrist flat screen can't move the mouse: " + e.Message);
			}
		}

		// The real mouse is only touched while the game is the focused window and the spot is inside it,
		// so a click made in the headset can never land on another program or the desktop.
		static bool MouseIsSafe(Vector2 spot)
		{
			return Application.isFocused
				&& spot.x >= 0f && spot.y >= 0f && spot.x <= Screen.width - 1 && spot.y <= Screen.height - 1;
		}

		static void MouseButton(bool down)
		{
			if (s_mouseFailed) return;
			// Letting go is always allowed, so a held button can't get stuck; pressing needs the pointer over the game.
			if (down && !MouseIsSafe(Input.mousePosition)) return;
			try
			{
				mouse_event(down ? MouseLeftDown : MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
			}
			catch (Exception e)
			{
				s_mouseFailed = true;
				Utils.LogWarning("Wrist flat screen can't click the mouse: " + e.Message);
			}
		}

		#endregion

		void UpdateMirror(Hand rightHand)
		{
			// the part menu's hologram uses the same place and goes first
			bool active = m_mirrorWanted && !m_hologramOn;
			if (!active)
			{
				if (m_mirrorShowing) HideMirror();
				return;
			}

			if (!m_mirrorShowing)
			{
				m_mirrorShowing = true;
				// the monitor shows the flat interface alone while it is being copied
				m_savedDeviceView = XRSettings.showDeviceView;
				XRSettings.showDeviceView = false;
				if (m_clearCamera == null)
				{
					var go = new GameObject("KVR_WristMirrorClear");
					m_clearCamera = go.AddComponent<Camera>();
					m_clearCamera.clearFlags = CameraClearFlags.SolidColor;
					m_clearCamera.backgroundColor = new Color(0.02f, 0.04f, 0.07f, 1.0f);
					m_clearCamera.cullingMask = 0;
					m_clearCamera.depth = -100;
					m_clearCamera.stereoTargetEye = StereoTargetEyeMask.None;
					m_clearCamera.useOcclusionCulling = false;
				}
				m_clearCamera.enabled = true;
				m_mirrorCopy = StartCoroutine(CopyScreen());
				Utils.Log("Wrist flat screen on");
			}

			if (m_mirrorFx == null || !Mathf.Approximately(m_mirrorFxSize, vrHologramSize)) BuildMirrorFx();
			if (!m_mirrorFx.activeSelf) m_mirrorFx.SetActive(true);
			if (m_mirrorMaterial != null && m_mirrorView != null && m_mirrorMaterial.mainTexture != m_mirrorView) m_mirrorMaterial.mainTexture = m_mirrorView;

			// which part of the monitor shows
			float aspect = MirrorHeight / MirrorWidth;
			float across = Mathf.Min(vrMirrorPixels / Mathf.Max(Screen.width, 1), 1.0f);
			float up = Mathf.Min(vrMirrorPixels * aspect / Mathf.Max(Screen.height, 1), 1.0f);
			m_mirrorSize = new Vector2(across, up);

			bool over = false, pressing = false;
			Vector3 local = Vector3.zero;
			if (rightHand != null)
			{
				local = m_mirrorQuad.InverseTransformPoint(rightHand.FingertipPosition);
				float depth = local.z * Mathf.Max(m_mirrorQuad.lossyScale.z, 1e-6f); // metres, negative in front
				over = Mathf.Abs(local.x) <= 0.5f && Mathf.Abs(local.y) <= 0.5f && depth > -HoloReach && depth < 0.04f;
				pressing = over && (TriggerHeld() || depth > -HoloTouch);
			}

			if (over)
			{
				s_overHologramFrame = Time.frameCount;

				// the right stick moves the box over the monitor
				Vector2 stick = Stick();
				if (Mathf.Abs(stick.x) < 0.2f) stick.x = 0;
				if (Mathf.Abs(stick.y) < 0.2f) stick.y = 0;
				m_mirrorCentre += new Vector2(stick.x * across, stick.y * up) * (0.9f * Time.unscaledDeltaTime);
			}
			m_mirrorCentre.x = Mathf.Clamp(m_mirrorCentre.x, across * 0.5f, 1.0f - across * 0.5f);
			m_mirrorCentre.y = Mathf.Clamp(m_mirrorCentre.y, up * 0.5f, 1.0f - up * 0.5f);
			m_mirrorOrigin = m_mirrorCentre - m_mirrorSize * 0.5f;

			if (m_mirrorDot.gameObject.activeSelf != over) m_mirrorDot.gameObject.SetActive(over);
			if (over)
			{
				m_mirrorDot.localPosition = m_mirrorQuad.localPosition + new Vector3(local.x * m_mirrorQuad.localScale.x, local.y * m_mirrorQuad.localScale.y, -0.002f);
				m_mirrorDot.localScale = Vector3.one * (pressing ? 0.0075f : 0.005f);

				// the fingertip is the mouse
				Vector2 spot = new Vector2(
					(m_mirrorOrigin.x + (local.x + 0.5f) * across) * Screen.width,
					(m_mirrorOrigin.y + (local.y + 0.5f) * up) * Screen.height);
				// A press: the pointer is sent to the spot and held there, the button goes down once it has arrived
				// (a frame later), and it stays still for a moment so a click is a click and not a drag.
				if (pressing && !m_wasPressing && !m_mouseDown)
				{
					m_pressPending = true;
					m_mouseDownAt = Time.unscaledTime;
					m_mouseDownSpot = spot;
				}
				float held = Time.unscaledTime - m_mouseDownAt;
				if (m_pressPending)
				{
					MoveMouse(m_mouseDownSpot);
					if (Vector2.Distance(Input.mousePosition, m_mouseDownSpot) < 2.5f || held > 0.3f)
					{
						m_pressPending = false;
						m_mouseDown = true;
						m_mouseDownAt = Time.unscaledTime;
						MouseButton(true);
						HapticUtils.Light(SteamVR_Input_Sources.RightHand);
					}
				}
				else if (!m_mouseDown || held > ClickStill) MoveMouse(spot); // pointing, or a drag
				else MoveMouse(m_mouseDownSpot + new Vector2(held > ClickHold * 0.5f ? 1 : 0, 0)); // one pixel of movement while down
			}
			else m_pressPending = false;
			m_wasPressing = pressing;

			if (m_mouseDown && !pressing && Time.unscaledTime - m_mouseDownAt >= ClickHold)
			{
				m_mouseDown = false;
				MouseButton(false);
				Utils.Log("Wrist flat screen click at " + m_mouseDownSpot.x.ToString("F0") + "," + m_mouseDownSpot.y.ToString("F0")
					+ " of " + Screen.width + "x" + Screen.height + ", held " + (Time.unscaledTime - m_mouseDownAt).ToString("F2") + " s");
			}
		}

		void HideMirror()
		{
			m_mirrorShowing = false;
			if (m_mouseDown)
			{
				m_mouseDown = false;
				MouseButton(false);
			}
			if (m_mirrorCopy != null) StopCoroutine(m_mirrorCopy);
			m_mirrorCopy = null;
			if (m_mirrorFx != null) m_mirrorFx.SetActive(false);
			if (m_clearCamera != null) m_clearCamera.enabled = false;
			XRSettings.showDeviceView = m_savedDeviceView;
			Utils.Log("Wrist flat screen off");
		}

		void DestroyMirror()
		{
			if (m_mirrorShowing) HideMirror();
			if (m_clearCamera != null) Destroy(m_clearCamera.gameObject);
			if (m_mirrorFull != null) { m_mirrorFull.Release(); Destroy(m_mirrorFull); }
			if (m_mirrorView != null) { m_mirrorView.Release(); Destroy(m_mirrorView); }
			if (m_mirrorMaterial != null) Destroy(m_mirrorMaterial);
		}

		// Copies the monitor's finished picture every frame, and from it the part that shows.
		IEnumerator CopyScreen()
		{
			var endOfFrame = new WaitForEndOfFrame();
			while (true)
			{
				yield return endOfFrame;

				int width = Screen.width, height = Screen.height;
				if (width <= 0 || height <= 0) continue;
				if (m_mirrorFull == null || m_mirrorFull.width != width || m_mirrorFull.height != height)
				{
					if (m_mirrorFull != null) { m_mirrorFull.Release(); Destroy(m_mirrorFull); }
					m_mirrorFull = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32);
					m_mirrorFull.Create();
				}
				if (m_mirrorView == null)
				{
					// A picture with no see-through channel: what the monitor leaves in that channel is anyone's guess,
					// and the hologram's material would use it.
					RenderTextureFormat format = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float)
						? RenderTextureFormat.RGB111110Float : RenderTextureFormat.RGB565;
					m_mirrorView = new RenderTexture(MirrorTextureWidth, Mathf.RoundToInt(MirrorTextureWidth * MirrorHeight / MirrorWidth), 0, format);
					m_mirrorView.filterMode = FilterMode.Bilinear;
					m_mirrorView.Create();
				}

				ScreenCapture.CaptureScreenshotIntoRenderTexture(m_mirrorFull);

				// on some graphics systems the copy comes out upside down
				bool flip = vrMirrorFlip < 0 ? SystemInfo.graphicsUVStartsAtTop : vrMirrorFlip == 1;
				Vector2 scale = m_mirrorSize, offset = m_mirrorOrigin;
				if (flip)
				{
					scale.y = -m_mirrorSize.y;
					offset.y = 1.0f - m_mirrorOrigin.y;
				}
				Graphics.Blit(m_mirrorFull, m_mirrorView, scale, offset);

				if (!m_mirrorLogged)
				{
					m_mirrorLogged = true;
					Utils.Log($"Wrist flat screen copies a {width}x{height} monitor picture, upside down: {flip}");
				}
			}
		}

		void BuildMirrorFx()
		{
			if (m_mirrorFx != null) Destroy(m_mirrorFx);
			m_mirrorFxSize = vrHologramSize;
			m_mirrorFx = new GameObject("FlatScreen");
			m_mirrorFx.transform.SetParent(m_root.transform, false);

			float w = MirrorWidth * vrHologramSize, h = MirrorHeight * vrHologramSize;
			Vector3 centre = HoloOrigin + new Vector3(0, h * 0.5f, 0);

			if (m_mirrorMaterial == null)
			{
				FlatAt(HOLO, 3020); // makes sure the shader has been looked up
				m_mirrorMaterial = new Material(s_flatShader);
				m_mirrorMaterial.renderQueue = 3005;
			}
			m_mirrorMaterial.mainTexture = m_mirrorView;
			m_mirrorQuad = FxQuad(m_mirrorFx.transform, centre, w, h, m_mirrorMaterial).transform;

			Material edge = FlatAt(Alpha(HOLO, 170), 3012);
			float t = 0.0012f;
			FxQuad(m_mirrorFx.transform, centre + new Vector3(0, h * 0.5f, -0.0005f), w + t, t, edge);
			FxQuad(m_mirrorFx.transform, centre + new Vector3(0, -h * 0.5f, -0.0005f), w + t, t, edge);
			FxQuad(m_mirrorFx.transform, centre + new Vector3(-w * 0.5f, 0, -0.0005f), t, h, edge);
			FxQuad(m_mirrorFx.transform, centre + new Vector3(w * 0.5f, 0, -0.0005f), t, h, edge);

			var beam = new GameObject("Beam");
			beam.transform.SetParent(m_mirrorFx.transform, false);
			var mesh = new Mesh { name = "KVR_MirrorBeam" };
			mesh.vertices = new[] { HoloEmitter, HoloOrigin + new Vector3(-w * 0.5f, 0, 0), HoloOrigin + new Vector3(w * 0.5f, 0, 0) };
			mesh.uv = new[] { new Vector2(0.5f, 0), new Vector2(0, 1), new Vector2(1, 1) };
			mesh.triangles = new[] { 0, 1, 2, 0, 2, 1 };
			mesh.RecalculateBounds();
			beam.AddComponent<MeshFilter>().sharedMesh = mesh;
			var beamRenderer = beam.AddComponent<MeshRenderer>();
			beamRenderer.sharedMaterial = FlatAt(Alpha(HOLO, 40), 2991);
			beamRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			beamRenderer.receiveShadows = false;

			m_mirrorDot = FxQuad(m_mirrorFx.transform, centre, 0.005f, 0.005f, FlatAt(HOLO, 3020)).transform;
			m_mirrorDot.gameObject.SetActive(false);

			if (m_layer >= 0) Utils.SetLayer(m_mirrorFx, m_layer);
		}

		// The SCREEN page: the flat screen on and off, how much of the monitor fits in the box, and where to look.
		void BuildScreenPage()
		{
			Button(22, 82, 448, 150, "FLAT SCREEN", m_mirrorWanted ? "ON" : "OFF", m_mirrorWanted ? CYAN : DIM, m_mirrorWanted, true, () => m_mirrorWanted = !m_mirrorWanted);
			Label(m_content, 22, 240, 448, 22, "Toolbar and mod windows, above the wrist", DIM, TextAlignmentOptions.Center, 4);

			Button(22, 274, 218, 110, "SMALLER", "see more", DIM, false, true, () => vrMirrorPixels = Mathf.Clamp(vrMirrorPixels * 1.25f, MinMirrorPixels, MaxMirrorPixels));
			Button(252, 274, 218, 110, "BIGGER", "see less", DIM, false, true, () => vrMirrorPixels = Mathf.Clamp(vrMirrorPixels / 1.25f, MinMirrorPixels, MaxMirrorPixels));
			Button(22, 396, 448, 80, "TURN PICTURE OVER", "", DIM, false, true, () =>
			{
				bool flipped = vrMirrorFlip < 0 ? SystemInfo.graphicsUVStartsAtTop : vrMirrorFlip == 1;
				vrMirrorFlip = flipped ? 0 : 1;
			});
			Label(m_content, 22, 490, 448, 22, "Point: mouse.  Trigger: click.  Right stick: move.", DIM, TextAlignmentOptions.Center, 4);

			// jump the box to a part of the monitor
			string[] names = { "TOP LEFT", "TOP", "TOP RIGHT", "LEFT", "MIDDLE", "RIGHT", "BOTTOM LEFT", "BOTTOM", "BOTTOM RIGHT" };
			const float bx = 494, by = 82, bw = 162, bh = 148, gap = 11;
			for (int i = 0; i < 9; i++)
			{
				int column = i % 3, row = i / 3;
				Vector2 centre = new Vector2(column * 0.5f, 1.0f - row * 0.5f);
				Button(bx + column * (bw + gap), by + row * (bh + gap), bw, bh, names[i], "", DIM, false, true, () =>
				{
					m_mirrorCentre = centre;
					m_mirrorWanted = true;
				});
			}
		}

		#region The APPS page

		readonly List<ApplicationLauncherButton> m_apps = new List<ApplicationLauncherButton>();
		static readonly Dictionary<Texture, Material> s_iconMaterials = new Dictionary<Texture, Material>();

		// The toolbar's buttons that show in this scene: the ones mods added first, then the game's own.
		List<ApplicationLauncherButton> Apps()
		{
			m_apps.Clear();
			ApplicationLauncher launcher = ApplicationLauncher.Instance;
			if (launcher == null) return m_apps;
			AddApps(launcher.appListMod);
			AddApps(launcher.appList);
			return m_apps;
		}

		void AddApps(List<ApplicationLauncherButton> list)
		{
			if (list == null) return;
			foreach (ApplicationLauncherButton button in list)
			{
				if (button != null && button.gameObject.activeInHierarchy && !m_apps.Contains(button)) m_apps.Add(button);
			}
		}

		static bool AppOn(ApplicationLauncherButton button)
		{
			return button.toggleButton != null && button.toggleButton.CurrentState == UIRadioButton.State.True;
		}

		static Texture AppIcon(ApplicationLauncherButton button)
		{
			return button.sprite != null ? button.sprite.texture : null;
		}

		void AppendApps(StringBuilder s)
		{
			foreach (ApplicationLauncherButton button in Apps())
			{
				Texture icon = AppIcon(button);
				s.Append(button.GetInstanceID()).Append(AppOn(button) ? '+' : '-').Append(icon != null ? icon.GetInstanceID() : 0).Append(';');
			}
		}

		// Every toolbar button with its icon.  Pressing one is the same as clicking it on the toolbar; what it opens
		// is a flat window, so the flat screen comes on to show it.
		void BuildAppsPage()
		{
			List<ApplicationLauncherButton> apps = Apps();
			if (apps.Count == 0)
			{
				Label(m_content, 22, 280, 980, 40, "No toolbar buttons here", DIM, TextAlignmentOptions.Center, 4);
				return;
			}

			const int columns = 8, rows = 3, slots = columns * rows;
			const float left = 22, top = 82, gap = 10, cellH = 150;
			float cellW = (980 - gap * (columns - 1)) / columns;
			bool paged = apps.Count > slots;
			int perPage = paged ? slots - 1 : slots;
			if (m_listOffset >= apps.Count) m_listOffset = 0;

			for (int i = 0; i < perPage && m_listOffset + i < apps.Count; i++)
			{
				ApplicationLauncherButton app = apps[m_listOffset + i];
				float x = left + (i % columns) * (cellW + gap), y = top + (i / columns) * (cellH + gap);
				bool on = AppOn(app);
				Frame(m_content, x, y, cellW, cellH, on ? ACTIVE : PANEL, on ? CYAN : LINE, on ? 4 : 2, 2);

				Texture icon = AppIcon(app);
				const float iconSize = 92;
				if (icon != null && s_flatShader != null)
				{
					if (!s_iconMaterials.TryGetValue(icon, out Material material) || material == null)
					{
						material = new Material(s_flatShader);
						material.mainTexture = icon;
						material.renderQueue = 2404;
						s_iconMaterials[icon] = material;
					}
					GameObject picture = Quad(m_content, x + (cellW - iconSize) * 0.5f, y + 10, iconSize, iconSize, TXT, 4);
					picture.GetComponent<MeshRenderer>().sharedMaterial = material;
				}
				string name = icon != null && !string.IsNullOrEmpty(icon.name) ? icon.name : "app";
				if (name.Length > 14) name = name.Substring(0, 14);
				Label(m_content, x + 6, y + cellH - 40, cellW - 12, 26, name, on ? TXT : DIM, TextAlignmentOptions.Center, 4);

				m_buttons.Add(new TouchButton
				{
					area = new Rect(x, y, cellW, cellH),
					onPress = () =>
					{
						if (app == null) return;
						bool wasOn = AppOn(app);
						if (wasOn) app.SetFalse(true); else app.SetTrue(true);
						if (!wasOn) m_mirrorWanted = true;
						Utils.Log("Wrist computer toolbar button " + (wasOn ? "off: " : "on: ") + (AppIcon(app) != null ? AppIcon(app).name : "?"));
					},
				});
			}

			if (paged)
			{
				int last = slots - 1, count = apps.Count;
				float x = left + (last % columns) * (cellW + gap), y = top + (last / columns) * (cellH + gap);
				Button(x, y, cellW, cellH, "MORE", "", DIM, false, true, () =>
				{
					m_listOffset += perPage;
					if (m_listOffset >= count) m_listOffset = 0;
				});
			}
		}

		#endregion
	}
}
