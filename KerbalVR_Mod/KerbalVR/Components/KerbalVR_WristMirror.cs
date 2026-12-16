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
		public static float vrMirrorPixels = 1643;    // how many of the monitor's pixels fit across the box (fewer = bigger picture)
		public const float MinMirrorPixels = 500, MaxMirrorPixels = 4000;
		public static bool vrMirrorKeepMonitor = true; // the monitor keeps showing the game while the flat screen is on
		public static bool vrMirrorBackgroundClicks = true; // a press brings the game's window to the front for the click, then gives the front back
		public static int vrMirrorFlip = -1;          // -1 = work it out, 0 = as copied, 1 = upside down

		const float MirrorWidth = 0.26f, MirrorHeight = 0.18f; // the box, in the model's metres at hologram size 1
		const int MirrorTextureWidth = 1280;

		// One flat screen: a box that shows a part of the monitor.  One can sit on the arm; any number more can be
		// left around the cockpit, each looking at its own part of the monitor.
		class Panel
		{
			public GameObject fx, beam;
			public Transform quad, dot, mouse, close;
			public float fxSize, closeSize;
			public RenderTexture view;
			public Material material;
			public Vector2 centre = new Vector2(1.0f, 1.0f); // middle of the shown part, 0..1 across and up the monitor
			public Vector2 origin, size;                       // the shown part, 0..1, from the bottom left
			public float pixels;                               // how many of the monitor's pixels fit across it
			public bool detached;                              // off the arm: in a hand, or left somewhere
			public bool pinned;                                // fixed to the ship (or the ground) as a tablet, not carried along with the wearer
			public Transform pin;                              // the pin button under the X
			public GameObject pinMark, tablet;                 // the button's lit middle, and the tablet's case
			public Tablet record;                              // a pinned one is kept in the saved game
			public Transform recordHome;                       // what it was fixed to when that was written down

			// how much wider or taller than its base shape it has been pulled
			public Vector2 Stretch()
			{
				Vector3 scale = fx.transform.localScale;
				float least = Mathf.Max(Mathf.Min(Mathf.Abs(scale.x), Mathf.Abs(scale.y)), 1e-6f);
				return new Vector2(Mathf.Abs(scale.x) / least, Mathf.Abs(scale.y) / least);
			}
		}

		readonly List<Panel> m_panels = new List<Panel>();
		const int MaxPanels = 6;
		bool m_mirrorWanted;   // a flat screen on the arm is wanted
		bool m_mirrorShowing;  // the monitor is being copied
		RenderTexture m_mirrorFull, m_monitorKeep;
		bool m_haveKeep, m_wipeNow;
		Camera m_clearCamera;
		bool m_savedDeviceView;
		bool m_mouseDown;
		float m_mouseDownAt;
		bool m_pressPending, m_wasPressing, m_mouseSent, m_mouseFocused;
		Vector2 m_mouseDownSpot;
		const float ClickStill = 0.25f; // the pointer holds still this long after a press, so a click is a click and not a drag
		const float ClickHold = 0.12f;  // and the button stays down at least this long, so every kind of window notices it
		Coroutine m_mirrorCopy;
		bool m_mirrorLogged;
		float m_mirrorLastCopy;
		const float MirrorCopiesPerSecond = 30; // the monitor is copied this often at most; every copy costs frame rate at 4K
		bool m_mirrorKeptMonitor;

		Panel m_grabPanel;                   // the one held by a grip
		Hand m_grabHand;
		bool m_grabTwoHands;
		Panel m_closePanel;                  // the one whose X or pin is pointed at
		int m_closeButton;                   // 1 = its X, 2 = its pin
		bool m_closeArmed;
		Vector2 m_grabSpan2;
		Vector3 m_grabScale3;
		readonly bool[] m_gripWas = new bool[2];
		static int s_overMirrorFrame = -10;
		static SteamVR_Action_Vector2 s_moveStickAction, s_lookStickAction, s_anyStickAction;
		bool m_stickSetOn;
		static SteamVR_Action_Boolean s_gripAction;
		static bool s_stickFailed, s_gripFailed; // each input fails by itself: a stick that can't be read must not stop the trigger
		const float MirrorGrabReach = 0.10f; // metres around a box within which a grip takes hold of it
		const float MirrorDockReach = 0.12f; // metres from the place on the arm within which letting go puts it there

		/// <summary>A flat screen is pressing the real mouse button, so the game's own mouse handling must be the one listening.</summary>
		internal static bool FlatScreenPressing => Fresh(s_mousePressFrame);
		static int s_mousePressFrame = -10;
		float m_pressRefusedUntil;
		int m_pressFrames;
		const int PressWaitFrames = 3; // the game's own mouse handling needs a moving pointer and a frame to itself before it notices a press

		/// <summary>The left stick is zooming the flat screen, so it shouldn't also move the kerbal or the ship.</summary>
		internal static bool MoveStickCaptured => Fresh(s_overMirrorFrame);

		// The walking and looking sticks only answer outside on foot.  The "editor" set's Move is bound to both
		// sticks and nothing else uses it, so it is switched on while the flat screen shows and read per hand;
		// whichever of the two answers is used.
		static Vector2 SideStick(SteamVR_Input_Sources side)
		{
			if (s_stickFailed) return Vector2.zero;
			try
			{
				if (s_anyStickAction == null) s_anyStickAction = SteamVR_Input.GetVector2Action("editor", "Move");
				Vector2 stick = s_anyStickAction != null ? s_anyStickAction.GetAxis(side) : Vector2.zero;
				Vector2 walking;
				if (side == SteamVR_Input_Sources.LeftHand)
				{
					if (s_moveStickAction == null) s_moveStickAction = SteamVR_Input.GetVector2Action("MoveStick");
					walking = s_moveStickAction.GetAxis(SteamVR_Input_Sources.Any);
				}
				else
				{
					if (s_lookStickAction == null) s_lookStickAction = SteamVR_Input.GetVector2Action("LookStick");
					walking = s_lookStickAction.GetAxis(SteamVR_Input_Sources.Any);
				}
				return walking.sqrMagnitude > stick.sqrMagnitude ? walking : stick;
			}
			catch (Exception e)
			{
				s_stickFailed = true;
				Utils.LogWarning("Wrist flat screen can't read the sticks: " + e.Message);
				return Vector2.zero;
			}
		}

		void StickSet(bool on)
		{
			if (m_stickSetOn == on) return;
			m_stickSetOn = on;
			try { KerbalVR.Core.SetActionSetActive("editor", on); }
			catch (Exception e) { Utils.LogWarning("Wrist flat screen can't switch its stick set: " + e.Message); }
		}

		static bool GripHeld(Hand hand)
		{
			if (s_gripFailed || hand == null) return false;
			try
			{
				if (s_gripAction == null) s_gripAction = SteamVR_Input.GetBooleanAction("default", "GrabGrip");
				return s_gripAction.GetState(hand.handType);
			}
			catch (Exception e)
			{
				s_gripFailed = true;
				Utils.LogWarning("Wrist flat screen can't read the grips: " + e.Message);
				return false;
			}
		}

		static void LoadMirror(ConfigNode node)
		{
			node.TryGetValue(nameof(vrWristInCockpit), ref vrWristInCockpit);
			node.TryGetValue(nameof(vrMirrorKeepMonitor), ref vrMirrorKeepMonitor);
			node.TryGetValue(nameof(vrMirrorPixels), ref vrMirrorPixels);
			vrMirrorPixels = Mathf.Clamp(vrMirrorPixels, MinMirrorPixels, MaxMirrorPixels);
			node.TryGetValue(nameof(vrMirrorFlip), ref vrMirrorFlip);
			node.TryGetValue(nameof(vrMirrorBackgroundClicks), ref vrMirrorBackgroundClicks);
		}

		#region The real mouse

		[StructLayout(LayoutKind.Sequential)]
		struct ScreenPoint { public int x, y; }

		[DllImport("user32.dll")] static extern bool GetCursorPos(out ScreenPoint point);
		[DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
		[DllImport("user32.dll")] static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
		[DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
		[DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window, ref ScreenPoint point);
		[StructLayout(LayoutKind.Sequential)]
		struct ScreenRect { public int left, top, right, bottom; }
		[DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window, out ScreenRect rect);
		[DllImport("user32.dll")] static extern IntPtr WindowFromPoint(ScreenPoint point);
		[DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
		[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr window, StringBuilder text, int max);
		[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr window, StringBuilder text, int max);
		[DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
		[DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
		[DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
		[DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
		[DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window, int how);
		const int ShowRestore = 9;
		[DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
		static readonly IntPtr WindowTopmost = new IntPtr(-1), WindowNotTopmost = new IntPtr(-2);
		const uint KeepSize = 0x0001, KeepPlace = 0x0002, NoActivate = 0x0010;
		const uint MouseLeftDown = 0x0002, MouseLeftUp = 0x0004, RootWindow = 2;
		static bool s_mouseFailed;
		static IntPtr s_gameWindow;

		// The game's own window, learnt while it has the keyboard (again each time: a change of screen mode can replace it).
		static void FindGameWindow()
		{
			if (s_mouseFailed || !Application.isFocused) return;
			try
			{
				IntPtr window = GetActiveWindow();
				if (window != IntPtr.Zero) s_gameWindow = window;
			}
			catch (Exception e)
			{
				s_mouseFailed = true;
				Utils.LogWarning("Wrist flat screen can't find the game's window: " + e.Message);
			}
		}

		// A spot in the game's picture (pixels from the bottom left) as a place on the desktop.
		static bool ToDesktop(Vector2 spot, out ScreenPoint point)
		{
			point = new ScreenPoint();
			if (s_gameWindow == IntPtr.Zero || !GetClientRect(s_gameWindow, out ScreenRect client)) return false;
			if (client.right <= 0 || client.bottom <= 0) return false; // minimised
			// the window can be another size than the picture, when the game's resolution isn't the monitor's
			point.x = Mathf.RoundToInt(spot.x * client.right / Mathf.Max(Screen.width, 1));
			point.y = Mathf.RoundToInt((Screen.height - 1 - spot.y) * client.bottom / Mathf.Max(Screen.height, 1));
			return ClientToScreen(s_gameWindow, ref point);
		}

		// The real mouse is only moved to, and only pressed on, a spot where the game's window is the one on top.
		// So a click made in the headset can never land on another program or the desktop, and the game doesn't
		// have to have the keyboard: a click on it gives it that, like any click on a window.
		static bool DesktopSpotIsGame(ScreenPoint point)
		{
			if (s_gameWindow == IntPtr.Zero) return false;
			IntPtr top = WindowFromPoint(point);
			return top == s_gameWindow || GetAncestor(top, RootWindow) == s_gameWindow;
		}

		// A press made while another program is in front.  The real mouse can only press what is on top, so the game's
		// window is brought to the front for the press, and the program that was in front gets the front (and the
		// keyboard) back a moment after the button is let go.  Nothing on the monitor matters to someone in the headset.
		IntPtr m_frontOwner;
		int m_frontBackFrame = -1;
		bool m_frontBorrowed;                // the press that is waiting had to bring the window forward
		const float FrontPatience = 2.0f;    // seconds it may take until the window is there
		void BorrowFront(Vector2 spot)
		{
			if (!vrMirrorBackgroundClicks || s_mouseFailed || s_gameWindow == IntPtr.Zero) return;
			try
			{
				IntPtr front = GetForegroundWindow();
				bool gameInFront = front == s_gameWindow || (front != IntPtr.Zero && GetAncestor(front, RootWindow) == s_gameWindow);
				bool covered = !MouseIsSafe(spot);
				if (gameInFront && !covered) return;
				if (!gameInFront && front != IntPtr.Zero && m_frontOwner == IntPtr.Zero) m_frontOwner = front;
				m_frontBackFrame = -1;
				m_frontBorrowed = true;
				// the game minimises itself in full screen when another program gets the front; that takes a moment to undo
				bool minimised = IsIconic(s_gameWindow);
				if (minimised) ShowWindowAsync(s_gameWindow, ShowRestore);
				// above the other windows without taking the keyboard, then an ordinary window again
				SetWindowPos(s_gameWindow, WindowTopmost, 0, 0, 0, 0, KeepSize | KeepPlace | NoActivate);
				SetWindowPos(s_gameWindow, WindowNotTopmost, 0, 0, 0, 0, KeepSize | KeepPlace | NoActivate);
				bool taken = SetForegroundWindow(s_gameWindow); // Windows may refuse this; the click itself then does it
				Utils.Log("Wrist flat screen press with the game " + (gameInFront ? "in front but covered" : "behind another program") + (minimised ? ", minimised" : "") + ": window raised, front " + (taken ? "taken" : "not given"));
			}
			catch (Exception e)
			{
				Utils.LogWarning("Wrist flat screen can't bring the game's window forward: " + e.Message);
				m_frontOwner = IntPtr.Zero;
			}
		}

		// called every frame: gives the front back once the press is over
		void ReturnFront()
		{
			if (m_frontOwner == IntPtr.Zero) return;
			if (m_pressPending || m_mouseDown) { m_frontBackFrame = -1; return; }
			if (m_frontBackFrame < 0) { m_frontBackFrame = Time.frameCount + 4; return; } // the game gets a few frames to take the click in
			if (Time.frameCount < m_frontBackFrame) return;
			GiveFrontBack();
		}

		// Only undoes what the press did: when the wearer has gone to a third program meanwhile, that one keeps the front.
		void GiveFrontBack()
		{
			IntPtr owner = m_frontOwner;
			m_frontOwner = IntPtr.Zero;
			m_frontBackFrame = -1;
			if (owner == IntPtr.Zero || owner == s_gameWindow) return;
			try
			{
				if (!IsWindow(owner)) return;
				IntPtr front = GetForegroundWindow();
				if (front == s_gameWindow) SetForegroundWindow(owner);
				else if (front == owner) SetWindowPos(s_gameWindow, owner, 0, 0, 0, 0, KeepSize | KeepPlace | NoActivate); // it kept the keyboard: only put the game behind it again
			}
			catch (Exception e) { Utils.LogWarning("Wrist flat screen can't give the front back: " + e.Message); }
		}

		// The title of whatever window lies over that spot of the game's picture on the monitor; empty when it can't be told.
		// kind: what sort of window it is.  Only that goes in the log, which people post online; a title can be private.
		static string WindowOver(Vector2 spot, out string kind)
		{
			kind = "";
			try
			{
				if (s_mouseFailed || !ToDesktop(spot, out ScreenPoint point)) return "";
				IntPtr top = WindowFromPoint(point);
				if (top == IntPtr.Zero) return "";
				IntPtr root = GetAncestor(top, RootWindow);
				var className = new StringBuilder(128);
				GetClassNameW(root != IntPtr.Zero ? root : top, className, className.Capacity);
				kind = className.ToString();
				var title = new StringBuilder(128);
				GetWindowTextW(root != IntPtr.Zero ? root : top, title, title.Capacity);
				return title.ToString();
			}
			catch (Exception) { return ""; }
		}
		float m_coveredToldAt = -100;

		// A few words across the bottom of a flat screen for a few seconds.  The game's own messages are not drawn in
		// the headset inside the ship.
		GameObject m_notice;
		void ShowNotice(Panel panel, string words)
		{
			if (m_notice != null) Destroy(m_notice);
			if (panel == null || panel.fx == null) return;
			const float units = 0.0005f; // metres per unit of the lettering
			float w = MirrorWidth * vrHologramSize, h = 0.036f * vrHologramSize;
			m_notice = new GameObject("Notice");
			m_notice.transform.SetParent(panel.fx.transform, false);
			m_notice.transform.localPosition = new Vector3(0, (-MirrorHeight * vrHologramSize + h) * 0.5f, -0.003f);
			FxQuad(m_notice.transform, Vector3.zero, w, h, FlatAt(DARK, 2482));
			var go = new GameObject("Words");
			go.transform.SetParent(m_notice.transform, false);
			go.transform.localPosition = new Vector3(0, 0, -0.0005f);
			go.transform.localScale = Vector3.one * units;
			var label = go.AddComponent<TextMeshPro>();
			if (m_font != null) label.font = m_font;
			label.rectTransform.sizeDelta = new Vector2(w * 0.94f, h * 0.9f) / units;
			label.alignment = TextAlignmentOptions.Center;
			label.richText = false; // a window's title is shown as it is
			label.enableAutoSizing = true;
			label.fontSizeMin = 40;
			label.fontSizeMax = 200;
			label.enableWordWrapping = true;
			label.overflowMode = TextOverflowModes.Ellipsis;
			label.color = AMBER;
			label.text = words;
			label.fontMaterial.renderQueue = Late(2484); // its own copy of the lettering's material, in front of the strip
			Utils.SetLayer(m_notice, panel.fx.layer);
			Destroy(m_notice, 4.0f);
		}

		static bool MouseIsSafe(Vector2 spot)
		{
			if (s_mouseFailed) return false;
			try
			{
				return spot.x >= 0f && spot.y >= 0f && spot.x <= Screen.width - 1 && spot.y <= Screen.height - 1
					&& ToDesktop(spot, out ScreenPoint point) && DesktopSpotIsGame(point);
			}
			catch (Exception e)
			{
				s_mouseFailed = true;
				Utils.LogWarning("Wrist flat screen can't check the mouse's place: " + e.Message);
				return false;
			}
		}

		// Moves the real mouse pointer to a spot in the game's window (pixels from the bottom left).
		static void MoveMouse(Vector2 target)
		{
			target.x = Mathf.Clamp(target.x, 0, Screen.width - 1);
			target.y = Mathf.Clamp(target.y, 0, Screen.height - 1);
			if (s_mouseFailed || !MouseIsSafe(target)) return;
			try
			{
				if (ToDesktop(target, out ScreenPoint point)) SetCursorPos(point.x, point.y);
			}
			catch (Exception e)
			{
				s_mouseFailed = true;
				Utils.LogWarning("Wrist flat screen can't move the mouse: " + e.Message);
			}
		}

		// The real mouse pointer has arrived at a spot in the game's window.
		static bool MouseIsAt(Vector2 target)
		{
			if (s_mouseFailed) return false;
			try
			{
				target.x = Mathf.Clamp(target.x, 0, Screen.width - 1);
				target.y = Mathf.Clamp(target.y, 0, Screen.height - 1);
				return ToDesktop(target, out ScreenPoint wanted) && GetCursorPos(out ScreenPoint now)
					&& Mathf.Abs(now.x - wanted.x) <= 2 && Mathf.Abs(now.y - wanted.y) <= 2;
			}
			catch (Exception)
			{
				return false;
			}
		}

		// Returns false when a press was not sent.  Letting go is always sent, so a held button can't get stuck.
		static bool MouseButton(bool down)
		{
			if (down && s_mouseFailed) return false;
			try
			{
				if (down && !(GetCursorPos(out ScreenPoint now) && DesktopSpotIsGame(now))) return false;
				mouse_event(down ? MouseLeftDown : MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
				return true;
			}
			catch (Exception e)
			{
				s_mouseFailed = true;
				Utils.LogWarning("Wrist flat screen can't click the mouse: " + e.Message);
				return false;
			}
		}

		#endregion

		// the flat screen on the arm, if there is one
		Panel Docked()
		{
			foreach (Panel panel in m_panels)
			{
				if (!panel.detached) return panel;
			}
			return null;
		}

		int PlacedPanels()
		{
			int count = 0;
			foreach (Panel panel in m_panels)
			{
				if (panel.detached) count++;
			}
			return count;
		}

		// where the box sits on the wrist computer (its middle)
		static Vector3 DockPoint()
		{
			return HoloOrigin + new Vector3(0, MirrorHeight * vrHologramSize * 0.5f, 0);
		}

		void ClosePanel(Panel panel)
		{
			if (m_grabPanel == panel) { m_grabPanel = null; m_grabHand = null; }
			if (m_closePanel == panel) m_closePanel = null;
			if (panel.fx != null) Destroy(panel.fx);
			if (panel.view != null) { panel.view.Release(); Destroy(panel.view); }
			if (panel.material != null) Destroy(panel.material);
			m_panels.Remove(panel);
			m_signature = null;
		}

		void SetWipe(bool on)
		{
			// wiped: the monitor shows the flat interface alone on a dark background, which is what gets copied
			m_wipeNow = on;
			XRSettings.showDeviceView = on ? false : m_savedDeviceView;
			if (m_clearCamera != null) m_clearCamera.enabled = on;
		}

		void UpdateMirror(Hand rightHand)
		{
			Hand leftHand = InteractionSystem.Instance != null ? InteractionSystem.Instance.LeftHand : null;
			Transform room = leftHand != null ? leftHand.transform.parent : null; // what the hands move in
			ReturnFront();

			// boxes whose objects went with a rebuilt wrist computer, or that were left in a room the hands are no
			// longer in (inside to outside), are gone
			for (int i = m_panels.Count - 1; i >= 0; i--)
			{
				Panel panel = m_panels[i];
				bool lost = panel.fx == null;
				// (a pinned one stays with what it is pinned to, and goes when that goes)
				if (!lost && panel.pinned && panel != m_grabPanel && panel.fx.transform.parent == null) lost = true;
				if (!lost && panel.detached && !panel.pinned && panel != m_grabPanel && (room == null || panel.fx.transform.parent != room)) lost = true;
				if (lost) ClosePanel(panel);
			}
			try { UpdateTablets(); }
			catch (Exception e) { Utils.LogWarning("Wrist tablets: " + e.Message); m_nextTabletSync = Time.unscaledTime + 10.0f; }

			FindGameWindow();
			Panel docked = Docked();
			if (m_mirrorWanted && docked == null && m_panels.Count < MaxPanels)
			{
				docked = new Panel { pixels = vrMirrorPixels };
				m_panels.Add(docked);
				BuildPanelFx(docked);
				m_signature = null;
			}
			if (m_mirrorWanted && docked == null)
			{
				// no room for another
				m_mirrorWanted = false;
				m_signature = null;
			}
			if (!m_mirrorWanted && docked != null)
			{
				ClosePanel(docked);
				docked = null;
			}
			if (m_mirrorJumpSet && docked != null)
			{
				m_mirrorJumpSet = false;
				docked.centre = m_mirrorJump;
			}

			if (m_panels.Count == 0)
			{
				if (m_mirrorShowing) HideMirror();
				return;
			}
			if (m_mirrorShowing && m_mirrorKeptMonitor != vrMirrorKeepMonitor) HideMirror(); // switched: start again

			if (!m_mirrorShowing)
			{
				m_mirrorShowing = true;
				m_savedDeviceView = XRSettings.showDeviceView;
				m_mirrorKeptMonitor = vrMirrorKeepMonitor;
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
				// The copy is always of the flat interface alone.  With the monitor kept, only every other copy's
				// frame is drawn that way, and the monitor is given back its normal picture straight afterwards.
				m_haveKeep = false;
				SetWipe(!m_mirrorKeptMonitor);
				StickSet(true);
				m_mirrorCopy = StartCoroutine(CopyScreen());
				Utils.Log("Wrist flat screen on, monitor " + (m_mirrorKeptMonitor ? "keeps showing the game" : "dark"));
			}

			// the one on the arm gives way to the part menu's hologram, which uses the same place
			if (docked != null)
			{
				if (!Mathf.Approximately(docked.fxSize, vrHologramSize)) BuildPanelFx(docked);
				bool menuInPlace = m_hologramOn && !MenuOffArm; // the part menu stands where the docked box does
				if (docked.fx.activeSelf == menuInPlace) docked.fx.SetActive(!menuInPlace);
			}
			foreach (Panel panel in m_panels)
			{
				if (panel.detached && !panel.fx.activeSelf) panel.fx.SetActive(true);
				if (panel.material != null && panel.view != null && panel.material.mainTexture != panel.view) panel.material.mainTexture = panel.view;
			}

			bool carried = UpdateMirrorGrab(leftHand, rightHand, room);

			// what the right hand points at: the nearest box under the pointer, its picture or its X
			Panel pointed = null;
			Vector3 local = Vector3.zero;
			bool byLine = false, onClose = false;
			int button = 0;
			float depth = -1, nearest = float.MaxValue;
			if (rightHand != null)
			{
				// a flat screen further away than the wrist screen or the part menu the hand points at is behind it
				if (PointAt(rightHand, m_screen, out Vector3 wristSpot, out _, out _)
					&& Mathf.Abs(wristSpot.x) <= ScreenW * 0.5f && Mathf.Abs(wristSpot.y) <= ScreenH * 0.5f)
				{
					nearest = (m_screen.TransformPoint(wristSpot) - rightHand.transform.position).sqrMagnitude;
				}
				if (m_hologramOn && m_holoCanvas != null && FingerOnHologram(rightHand, out Vector3 menuSpot, out _))
				{
					nearest = Mathf.Min(nearest, (menuSpot - rightHand.transform.position).sqrMagnitude);
				}
			}
			if (!carried && rightHand != null && m_deviceHand != rightHand)
			{
				foreach (Panel panel in m_panels)
				{
					if (!panel.fx.activeInHierarchy || !SameSpace(panel)) continue;
					if (!PointAt(rightHand, panel.quad, out Vector3 spot, out float spotDepth, out bool spotByLine)) continue;
					if (!spotByLine && spotDepth <= -HoloReach) continue;
					bool onPicture = Mathf.Abs(spot.x) <= 0.5f && Mathf.Abs(spot.y) <= 0.5f;
					// the X and the pin under it, in the picture's own measure (they keep their shape when the box is pulled)
					Vector2 stretch = panel.Stretch();
					float w = Mathf.Max(panel.quad.localScale.x, 1e-6f) * stretch.x, h = Mathf.Max(panel.quad.localScale.y, 1e-6f) * stretch.y, c = panel.closeSize;
					bool inColumn = Mathf.Abs(spot.x - (0.5f + c * 0.8f / w)) <= c * 0.75f / w;
					bool onX = inColumn && Mathf.Abs(spot.y - (0.5f - c * 0.5f / h)) <= c * 0.7f / h;
					bool onPin = inColumn && !onX && Mathf.Abs(spot.y - (0.5f - c * 1.9f / h)) <= c * 0.7f / h;
					onX |= onPin;
					if (!onPicture && !onX) continue;
					float distance = (panel.quad.TransformPoint(spot) - rightHand.transform.position).sqrMagnitude;
					if (distance >= nearest) continue;
					nearest = distance;
					pointed = panel;
					local = spot;
					depth = spotDepth;
					byLine = spotByLine;
					onClose = onX;
					button = onPin ? 2 : (onX ? 1 : 0);
				}
			}
			bool over = pointed != null && !onClose;
			bool pressing = pointed != null && (TriggerHeld() || (!byLine && depth > -HoloTouch));
			if (pointed != null) s_overHologramFrame = Time.frameCount; // the trigger and the right stick are ours

			// the X beside the corner puts that flat screen away; the press has to start on the X
			if (!onClose || pointed != m_closePanel || button != m_closeButton) m_closeArmed = false;
			m_closePanel = onClose ? pointed : null;
			m_closeButton = button;
			if (onClose)
			{
				if (!pressing) m_closeArmed = true;
				else if (m_closeArmed)
				{
					m_closeArmed = false;
					HapticUtils.Light(SteamVR_Input_Sources.RightHand);
					if (button == 2)
					{
						TogglePin(pointed, room);
					}
					else
					{
						Utils.Log("Wrist flat screen closed with its X, " + (m_panels.Count - 1) + " left");
						if (!pointed.detached) m_mirrorWanted = false;
						ForgetTablet(pointed);
						ClosePanel(pointed);
						return;
					}
				}
			}

			// only one that is pointed at: while one is just carried, the left stick still walks
			Panel zoomed = over ? pointed : null;
			float aspect = MirrorHeight / MirrorWidth;
			Vector3 pointer = Input.mousePosition;
			foreach (Panel panel in m_panels)
			{
				if (panel == zoomed)
				{
					// the left stick zooms: pushed away for closer, pulled back for more of the monitor
					s_overMirrorFrame = Time.frameCount;
					Vector2 zoom = SideStick(SteamVR_Input_Sources.LeftHand);
					if (Mathf.Abs(zoom.y) > 0.3f && Mathf.Abs(zoom.y) > Mathf.Abs(zoom.x))
					{
						panel.pixels = Mathf.Clamp(panel.pixels * Mathf.Exp(-zoom.y * 1.3f * Time.unscaledDeltaTime), MinMirrorPixels, MaxMirrorPixels);
						if (!panel.detached) vrMirrorPixels = panel.pixels;
					}
				}

				// which part of the monitor it shows
				// Zoomed out as far as the monitor goes in either direction is as far as it goes: the part shown keeps
				// the box's own shape, so a wide or tall box is never squeezed.
				Vector2 pulled = panel.Stretch();
				float across = panel.pixels / Mathf.Max(Screen.width, 1);
				float up = panel.pixels * aspect * pulled.y / pulled.x / Mathf.Max(Screen.height, 1);
				float most = Mathf.Max(across, up);
				if (most > 1.0f)
				{
					panel.pixels /= most;
					across /= most;
					up /= most;
					if (!panel.detached) vrMirrorPixels = Mathf.Clamp(panel.pixels, MinMirrorPixels, MaxMirrorPixels);
				}
				panel.size = new Vector2(across, up);
				if (panel == pointed && over)
				{
					// the right stick moves the box over the monitor
					Vector2 stick = SideStick(SteamVR_Input_Sources.RightHand);
					if (Mathf.Abs(stick.x) < 0.2f) stick.x = 0;
					if (Mathf.Abs(stick.y) < 0.2f) stick.y = 0;
					panel.centre += new Vector2(stick.x * across, stick.y * up) * (0.9f * Time.unscaledDeltaTime);
				}
				panel.centre.x = Mathf.Clamp(panel.centre.x, across * 0.5f, 1.0f - across * 0.5f);
				panel.centre.y = Mathf.Clamp(panel.centre.y, up * 0.5f, 1.0f - up * 0.5f);
				panel.origin = panel.centre - panel.size * 0.5f;

				// the real mouse pointer, wherever it is on the part that shows
				float mouseX = (pointer.x / Mathf.Max(Screen.width, 1) - panel.origin.x) / across - 0.5f;
				float mouseY = (pointer.y / Mathf.Max(Screen.height, 1) - panel.origin.y) / up - 0.5f;
				bool mouseShows = Mathf.Abs(mouseX) <= 0.5f && Mathf.Abs(mouseY) <= 0.5f;
				if (panel.mouse.gameObject.activeSelf != mouseShows) panel.mouse.gameObject.SetActive(mouseShows);
				if (mouseShows) panel.mouse.localPosition = new Vector3(mouseX * panel.quad.localScale.x, mouseY * panel.quad.localScale.y, -0.0025f);

				bool dotShows = panel == pointed && over;
				if (panel.dot.gameObject.activeSelf != dotShows) panel.dot.gameObject.SetActive(dotShows);
				// the buttons, the dot and the arrow keep their own shape whatever shape the box has been pulled into
				Vector3 keep = new Vector3(1.0f / pulled.x, 1.0f / pulled.y, 1);
				float qw = panel.quad.localScale.x, qh = panel.quad.localScale.y, cs = panel.closeSize;
				panel.close.localPosition = new Vector3(qw * 0.5f + cs * 0.8f / pulled.x, qh * 0.5f - cs * 0.5f / pulled.y, 0);
				panel.pin.localPosition = new Vector3(qw * 0.5f + cs * 0.8f / pulled.x, qh * 0.5f - cs * 1.9f / pulled.y, 0);
				panel.close.localScale = keep * (panel == pointed && button == 1 ? 1.25f : 1.0f);
				panel.pin.localScale = keep * (panel == pointed && button == 2 ? 1.25f : 1.0f);
				panel.mouse.localScale = keep;
				if (panel.pinMark.activeSelf != panel.pinned) panel.pinMark.SetActive(panel.pinned);
				if (panel.tablet.activeSelf != panel.pinned) panel.tablet.SetActive(panel.pinned);
			}

			if (over)
			{
				pointed.dot.localPosition = new Vector3(local.x * pointed.quad.localScale.x, local.y * pointed.quad.localScale.y, -0.002f);
				Vector2 dotKeep = pointed.Stretch();
				pointed.dot.localScale = new Vector3(1.0f / dotKeep.x, 1.0f / dotKeep.y, 1) * (pressing ? 0.0075f : 0.005f);
				bool refused = Time.unscaledTime < m_pressRefusedUntil;
				Material dotMaterial = FlatAt(refused ? RED : HOLO, 2480);
				var dotRenderer = pointed.dot.GetComponent<MeshRenderer>();
				if (dotRenderer.sharedMaterial != dotMaterial) dotRenderer.sharedMaterial = dotMaterial;

				// the pointer is the mouse
				Vector2 spot = new Vector2(
					(pointed.origin.x + (local.x + 0.5f) * pointed.size.x) * Screen.width,
					(pointed.origin.y + (local.y + 0.5f) * pointed.size.y) * Screen.height);
				// A press: the pointer is sent to the spot and held there, the button goes down once it has arrived
				// (a frame later), and it stays still for a moment so a click is a click and not a drag.
				if (pressing && !m_wasPressing && !m_mouseDown)
				{
					m_pressPending = true;
					m_pressFrames = 0;
					m_mouseDownAt = Time.unscaledTime;
					m_mouseDownSpot = spot;
					m_frontBorrowed = false;
					BorrowFront(spot);
				}
				float held = Time.unscaledTime - m_mouseDownAt;
				if (m_pressPending)
				{
					// Unity changes over to the game's own mouse handling only when the pointer moves, and lets nothing
					// through in the frame it does.  So the pointer wiggles by a pixel first and the press comes after.
					// (a window that is only now coming forward can't be pointed at yet: the count starts when it is there)
					if (m_frontBorrowed && held < FrontPatience && !MouseIsSafe(m_mouseDownSpot)) m_pressFrames = 0;
					else m_pressFrames++;
					bool ready = m_pressFrames >= PressWaitFrames;
					float wiggle = ready || m_pressFrames % 2 == 0 ? 0 : (m_mouseDownSpot.x > 2 ? -2 : 2);
					MoveMouse(m_mouseDownSpot + new Vector2(wiggle, 0));
					bool arrived = ready && MouseIsAt(m_mouseDownSpot);
					if (arrived || (ready && held > 0.3f))
					{
						m_pressPending = false;
						m_mouseDownAt = Time.unscaledTime;
						m_mouseDown = true;
						m_mouseFocused = Application.isFocused;
						m_mouseSent = arrived && MouseButton(true); // never where the pointer happens to be instead
						if (m_mouseSent) HapticUtils.Light(SteamVR_Input_Sources.RightHand);
						else
						{
							// nothing was pressed: no buzz, and the dot turns red for a moment
							m_mouseDown = false;
							m_pressRefusedUntil = Time.unscaledTime + 0.6f;
							Utils.Log("Wrist flat screen press not sent at " + m_mouseDownSpot.x.ToString("F0") + "," + m_mouseDownSpot.y.ToString("F0") + " of " + Screen.width + "x" + Screen.height
								+ ": the game's window is " + (s_gameWindow == IntPtr.Zero ? "not known yet" : "not on top there") + ", focused " + Application.isFocused);
							if (s_gameWindow != IntPtr.Zero)
							{
								string covering = WindowOver(m_mouseDownSpot, out string kind);
								Utils.Log("Wrist flat screen: the window over that spot is of the kind \"" + kind + "\"");
								ShowNotice(pointed, "Press not sent: another window is covering KSP on your monitor" + (covering.Length > 0 ? "\n" + covering : ""));
								if (Time.unscaledTime - m_coveredToldAt > 5.0f)
								{
									m_coveredToldAt = Time.unscaledTime;
									ScreenMessages.PostScreenMessage("Another window is covering KSP on your monitor" + (covering.Length > 0 ? " (" + covering + ")" : "") + ", so the press was not sent", 4.0f, ScreenMessageStyle.UPPER_CENTER);
								}
							}
						}
					}
				}
				else if (!m_mouseDown || held > ClickStill) MoveMouse(spot); // pointing, or a drag
				else MoveMouse(m_mouseDownSpot + new Vector2(held > ClickHold * 0.5f ? 1 : 0, 0)); // one pixel of movement while down
			}
			else m_pressPending = false;
			if (m_pressPending || m_mouseDown) s_mousePressFrame = Time.frameCount;
			bool pressingPicture = over && pressing;
			m_wasPressing = pressingPicture;

			if (m_mouseDown && !pressingPicture && Time.unscaledTime - m_mouseDownAt >= ClickHold)
			{
				m_mouseDown = false;
				MouseButton(false);
				if (m_mouseSent) Utils.Log("Wrist flat screen click at " + m_mouseDownSpot.x.ToString("F0") + "," + m_mouseDownSpot.y.ToString("F0")
					+ " of " + Screen.width + "x" + Screen.height + ", held " + (Time.unscaledTime - m_mouseDownAt).ToString("F2") + " s" + (m_mouseFocused ? "" : ", the game didn't have the keyboard"));
			}
		}

		// Gripping a box takes it off the arm; the other grip as well pulls it bigger or smaller; let go near the
		// place on the arm and it goes there, anywhere else and it stays where it was left.
		// Returns true while a hand is holding one.
		bool UpdateMirrorGrab(Hand leftHand, Hand rightHand, Transform room)
		{
			bool rightGrip = GripHeld(rightHand), leftGrip = GripHeld(leftHand);
			bool rightPressed = rightGrip && !m_gripWas[0], leftPressed = leftGrip && !m_gripWas[1];
			m_gripWas[0] = rightGrip;
			m_gripWas[1] = leftGrip;

			if (m_grabPanel == null)
			{
				if (m_holoGrabHand != null || m_deviceHand != null) return false; // the hands are busy with the part menu or the device itself
				// the one on the arm rides the left hand, so only the right hand can take it; the others, either hand
				Hand taker = null;
				Panel taken = null;
				if (rightPressed) { taken = NearestPanel(rightHand, true); taker = rightHand; }
				if (taken == null && leftPressed) { taken = NearestPanel(leftHand, false); taker = leftHand; }
				if (taken == null) return false;
				m_grabPanel = taken;
				m_grabHand = taker;
				m_grabTwoHands = false;
				if (!taken.detached)
				{
					// the arm is free again: the SCREEN page can put a new one there
					taken.detached = true;
					m_mirrorWanted = false;
					m_signature = null;
				}
				taken.fx.transform.SetParent(taker.transform, true);
				if (taken.beam != null) taken.beam.SetActive(false);
				HapticUtils.Light(taker.handType);
				return true;
			}

			Transform fx = m_grabPanel.fx.transform;
			Hand other = m_grabHand == rightHand ? leftHand : rightHand;
			bool grabberGrip = m_grabHand == rightHand ? rightGrip : leftGrip;
			bool otherGrip = m_grabHand == rightHand ? leftGrip : rightGrip;

			if (!grabberGrip || m_grabHand == null || !m_grabHand.gameObject.activeInHierarchy)
			{
				// let go
				Panel panel = m_grabPanel;
				m_grabPanel = null;
				m_grabHand = null;
				m_grabTwoHands = false;
				Vector3 dock = m_root.transform.TransformPoint(DockPoint());
				float reach = MirrorDockReach * Mathf.Max(m_root.transform.lossyScale.x, 1e-6f);
				if (Docked() == null && (room == null || Vector3.Distance(fx.position, dock) < reach))
				{
					panel.detached = false;
					m_mirrorWanted = true;
					fx.SetParent(m_root.transform, false);
					fx.localPosition = DockPoint();
					fx.localRotation = Quaternion.identity;
					fx.localScale = Vector3.one;
					panel.pinned = false;
					if (panel.beam != null) panel.beam.SetActive(true);
					if (m_layer >= 0) Utils.SetLayer(panel.fx, m_layer); // the arm may have changed layer while the box was off it
					vrMirrorPixels = panel.pixels;
					HapticUtils.Light(SteamVR_Input_Sources.LeftHand);
					Utils.Log("Wrist flat screen back on the arm");
				}
				else if (panel.pinned)
				{
					// a tablet stays where it is put on the ship
					Transform anchor = PinAnchor();
					if (anchor != null) fx.SetParent(anchor, true);
					else { panel.pinned = false; if (room != null) fx.SetParent(room, true); else ClosePanel(panel); }
				}
				else if (room == null) ClosePanel(panel);
				else
				{
					fx.SetParent(room, true);
					Utils.Log("Wrist flat screen left off the arm, " + PlacedPanels() + " placed");
				}
				m_signature = null;
				return false;
			}

			// Both grips: the hands pull it into shape.  How far apart they are across the box sets its width, and up
			// and down it its height, each by itself, so it can be made wide or tall to fit a window.
			if (otherGrip && other != null)
			{
				Vector3 between = other.transform.position - m_grabHand.transform.position;
				Vector2 span = new Vector2(Mathf.Abs(Vector3.Dot(between, fx.right)), Mathf.Abs(Vector3.Dot(between, fx.up)));
				if (!m_grabTwoHands)
				{
					m_grabTwoHands = true;
					m_grabSpan2 = span;
					m_grabScale3 = fx.localScale;
				}
				else
				{
					// the size limits are against the wrist computer's own size
					float unit = fx.localScale.x / Mathf.Max(fx.lossyScale.x, 1e-6f) * Mathf.Max(m_root.transform.lossyScale.x, 1e-6f);
					float least = 0.08f * Mathf.Max(m_grabHand.transform.lossyScale.x, 1e-6f); // hands closer than this along a side leave it alone
					Vector3 scale = fx.localScale;
					if (m_grabSpan2.x > least) scale.x = Mathf.Clamp(m_grabScale3.x * span.x / m_grabSpan2.x, 0.3f * unit, 8.0f * unit);
					if (m_grabSpan2.y > least) scale.y = Mathf.Clamp(m_grabScale3.y * span.y / m_grabSpan2.y, 0.3f * unit, 8.0f * unit);
					scale.z = Mathf.Min(scale.x, scale.y);
					fx.localScale = scale;
				}
			}
			else m_grabTwoHands = false;
			return true;
		}

		// Drawn by the camera the hands are drawn by: a tablet left inside the ship is not there to point at from outside.
		bool SameSpace(Panel panel)
		{
			return m_layer < 0 || panel.fx.layer == m_layer;
		}

		// What a tablet is fixed to: inside, the cabin; outside, the nearest part of a ship close by, or else the ground.
		Transform PinAnchor()
		{
			try
			{
				if (Scene.IsInIVA())
				{
					Kerbal kerbal = CameraManager.Instance != null ? CameraManager.Instance.IVACameraActiveKerbal : null;
					if (kerbal != null && kerbal.InPart != null && kerbal.InPart.internalModel != null) return kerbal.InPart.internalModel.transform;
					return null;
				}
				Vector3 here = m_root.transform.position;
				Transform best = null;
				float nearest = 30.0f * 30.0f;
				foreach (Vessel vessel in FlightGlobals.VesselsLoaded)
				{
					if (vessel == null || vessel.isEVA) continue;
					foreach (Part part in vessel.parts)
					{
						if (part == null) continue;
						float distance = (part.transform.position - here).sqrMagnitude;
						if (distance >= nearest) continue;
						nearest = distance;
						best = part.transform;
					}
				}
				if (best != null) return best;
				return FlightGlobals.currentMainBody != null ? FlightGlobals.currentMainBody.transform : null;
			}
			catch (Exception e)
			{
				Utils.LogWarning("Wrist flat screen found nothing to pin to: " + e.Message);
				return null;
			}
		}

		// The pin under the X: fixes the box where it is as a tablet on the ship, or lets it go along with the wearer again.
		void TogglePin(Panel panel, Transform room)
		{
			Transform fx = panel.fx.transform;
			if (!panel.pinned)
			{
				Transform anchor = PinAnchor();
				if (anchor == null)
				{
					m_pressRefusedUntil = Time.unscaledTime + 0.6f;
					return;
				}
				if (!panel.detached)
				{
					// off the arm, which is free for another
					panel.detached = true;
					m_mirrorWanted = false;
					if (panel.beam != null) panel.beam.SetActive(false);
				}
				panel.pinned = true;
				fx.SetParent(anchor, true);
				Utils.Log("Wrist flat screen pinned as a tablet to " + anchor.name);
			}
			else
			{
				panel.pinned = false;
				if (room != null) fx.SetParent(room, true);
				Utils.Log("Wrist flat screen unpinned");
			}
			m_signature = null;
		}

		// the box whose face the hand is closest to and within reach of
		Panel NearestPanel(Hand hand, bool dockedToo)
		{
			if (hand == null) return null;
			Panel best = null;
			float nearest = float.MaxValue;
			float reach = MirrorGrabReach * Mathf.Max(m_root.transform.lossyScale.x, 1e-6f);
			foreach (Panel panel in m_panels)
			{
				if (!panel.fx.activeInHierarchy || !SameSpace(panel) || (!panel.detached && !dockedToo)) continue;
				Vector3 local = panel.quad.InverseTransformPoint(hand.transform.position);
				Vector3 scale = panel.quad.lossyScale;
				float x = Mathf.Max(Mathf.Abs(local.x) - 0.5f, 0) * scale.x, y = Mathf.Max(Mathf.Abs(local.y) - 0.5f, 0) * scale.y;
				float z = Mathf.Abs(local.z) * scale.z;
				if (x >= reach || y >= reach || z >= reach * 1.5f) continue;
				float distance = x * x + y * y + z * z;
				if (distance >= nearest) continue;
				nearest = distance;
				best = panel;
			}
			return best;
		}

		void HideMirror()
		{
			m_mirrorShowing = false;
			if (m_mouseDown)
			{
				m_mouseDown = false;
				MouseButton(false);
			}
			m_pressPending = false;
			GiveFrontBack(); // nothing calls ReturnFront while this is hidden
			StickSet(false);
			if (m_mirrorCopy != null) StopCoroutine(m_mirrorCopy);
			m_mirrorCopy = null;
			foreach (Panel panel in m_panels)
			{
				if (panel.fx != null) panel.fx.SetActive(false);
			}
			m_wipeNow = false;
			if (m_clearCamera != null) m_clearCamera.enabled = false;
			XRSettings.showDeviceView = m_savedDeviceView;
			Utils.Log("Wrist flat screen off");
		}

		void DestroyMirror()
		{
			if (m_mirrorShowing) HideMirror();
			for (int i = m_panels.Count - 1; i >= 0; i--) ClosePanel(m_panels[i]); // some may be off the arm, outside the wrist computer's own objects
			if (m_clearCamera != null) Destroy(m_clearCamera.gameObject);
			if (m_mirrorFull != null) { m_mirrorFull.Release(); Destroy(m_mirrorFull); }
			if (m_monitorKeep != null) { m_monitorKeep.Release(); Destroy(m_monitorKeep); }
		}

		RenderTexture MonitorSized(RenderTexture texture, int width, int height)
		{
			if (texture != null && texture.width == width && texture.height == height) return texture;
			if (texture != null) { texture.Release(); Destroy(texture); }
			texture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32);
			texture.Create();
			return texture;
		}

		// Copies the monitor's finished picture, and from it the part each box shows.  The picture copied is the flat
		// interface alone (windows, toolbar, menus) on a dark background, never the scene.  For the monitor to carry
		// on showing the game, only the frames that are copied are drawn that way: the frame before is copied whole,
		// and put back on the monitor straight after the interface has been copied.
		IEnumerator CopyScreen()
		{
			var endOfFrame = new WaitForEndOfFrame();
			while (true)
			{
				yield return endOfFrame;

				int width = Screen.width, height = Screen.height;
				if (width <= 0 || height <= 0) continue;
				// on some graphics systems the copy comes out upside down
				bool flip = vrMirrorFlip < 0 ? SystemInfo.graphicsUVStartsAtTop : vrMirrorFlip == 1;
				bool due = Time.unscaledTime - m_mirrorLastCopy >= 1.0f / MirrorCopiesPerSecond;

				if (!m_wipeNow)
				{
					// a normal frame: remember it, and have the next one drawn with the interface alone
					if (!due) continue;
					m_monitorKeep = MonitorSized(m_monitorKeep, width, height);
					ScreenCapture.CaptureScreenshotIntoRenderTexture(m_monitorKeep);
					m_haveKeep = true;
					SetWipe(true);
					continue;
				}

				if (!m_mirrorKeptMonitor && !due) continue;
				m_mirrorLastCopy = Time.unscaledTime;
				m_mirrorFull = MonitorSized(m_mirrorFull, width, height);
				ScreenCapture.CaptureScreenshotIntoRenderTexture(m_mirrorFull);

				foreach (Panel panel in m_panels)
				{
					if (panel.view == null)
					{
						// A picture with no see-through channel: what the monitor leaves in that channel is anyone's
						// guess, and the box's material would use it.
						RenderTextureFormat format = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float)
							? RenderTextureFormat.RGB111110Float : RenderTextureFormat.RGB565;
						panel.view = new RenderTexture(MirrorTextureWidth, Mathf.RoundToInt(MirrorTextureWidth * MirrorHeight / MirrorWidth), 0, format);
						panel.view.filterMode = FilterMode.Bilinear;
						panel.view.Create();
					}
					Vector2 scale = panel.size, offset = panel.origin;
					if (flip)
					{
						scale.y = -panel.size.y;
						offset.y = 1.0f - panel.origin.y;
					}
					Graphics.Blit(m_mirrorFull, panel.view, scale, offset);
				}

				if (m_mirrorKeptMonitor)
				{
					// the monitor gets the frame before back, so it never shows the wiped one
					if (m_haveKeep) Graphics.Blit(m_monitorKeep, (RenderTexture)null, new Vector2(1, flip ? -1 : 1), new Vector2(0, flip ? 1 : 0));
					SetWipe(false);
				}

				if (!m_mirrorLogged)
				{
					m_mirrorLogged = true;
					Utils.Log($"Wrist flat screen copies a {width}x{height} monitor picture, upside down: {flip}");
				}
			}
		}

		// Builds (or rebuilds) a box in its place on the arm.
		void BuildPanelFx(Panel panel)
		{
			if (panel.fx != null) Destroy(panel.fx);
			panel.detached = false;
			panel.fxSize = vrHologramSize;

			float w = MirrorWidth * vrHologramSize, h = MirrorHeight * vrHologramSize;
			// everything is placed around the middle of the box, so it can be carried and resized about that point
			Vector3 dock = DockPoint();
			panel.fx = new GameObject("FlatScreen");
			panel.fx.transform.SetParent(m_root.transform, false);
			panel.fx.transform.localPosition = dock;
			Transform fx = panel.fx.transform;
			Vector3 centre = Vector3.zero;
			Vector3 bottom = new Vector3(0, -h * 0.5f, 0);

			// Everything of the flat screen is drawn before the see-through things (queue 2500 and under): with the
			// deferred renderer, see-through things closer than about 20 cm to the eye are not drawn at all.
			if (panel.material == null)
			{
				FlatAt(HOLO, 2480); // makes sure the shader has been looked up
				panel.material = new Material(s_flatShader);
				panel.material.renderQueue = Late(2460);
			}
			panel.material.mainTexture = panel.view;
			panel.quad = FxQuad(fx, centre, w, h, panel.material).transform;
			BackPlate(fx, centre, w + 0.0012f, h + 0.0012f);

			Material edge = FlatAt(Alpha(HOLO, 170), 2470);
			float t = 0.0012f;
			FxQuad(fx, centre + new Vector3(0, h * 0.5f, -0.0005f), w + t, t, edge);
			FxQuad(fx, centre + new Vector3(0, -h * 0.5f, -0.0005f), w + t, t, edge);
			FxQuad(fx, centre + new Vector3(-w * 0.5f, 0, -0.0005f), t, h, edge);
			FxQuad(fx, centre + new Vector3(w * 0.5f, 0, -0.0005f), t, h, edge);

			panel.beam = new GameObject("Beam");
			panel.beam.transform.SetParent(fx, false);
			var mesh = new Mesh { name = "KVR_MirrorBeam" };
			mesh.vertices = new[] { HoloEmitter - dock, bottom + new Vector3(-w * 0.5f, 0, 0), bottom + new Vector3(w * 0.5f, 0, 0) };
			mesh.uv = new[] { new Vector2(0.5f, 0), new Vector2(0, 1), new Vector2(1, 1) };
			mesh.triangles = new[] { 0, 1, 2, 0, 2, 1 };
			mesh.RecalculateBounds();
			panel.beam.AddComponent<MeshFilter>().sharedMesh = mesh;
			var beamRenderer = panel.beam.AddComponent<MeshRenderer>();
			beamRenderer.sharedMaterial = FlatAt(Alpha(HOLO, 40), 2456);
			beamRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			beamRenderer.receiveShadows = false;

			panel.dot = FxQuad(fx, centre, 0.005f, 0.005f, FlatAt(HOLO, 2480)).transform;
			panel.dot.gameObject.SetActive(false);

			// a little X just outside the top right corner, to put the flat screen away
			panel.closeSize = 0.02f * vrHologramSize;
			var close = new GameObject("Close");
			close.transform.SetParent(fx, false);
			float c = panel.closeSize;
			close.transform.localPosition = new Vector3(w * 0.5f + c * 0.8f, h * 0.5f - c * 0.5f, 0);
			panel.close = close.transform;
			BackPlate(panel.close, Vector3.zero, c, c);
			FxQuad(panel.close, new Vector3(0, c * 0.5f, 0), c + t, t, edge);
			FxQuad(panel.close, new Vector3(0, -c * 0.5f, 0), c + t, t, edge);
			FxQuad(panel.close, new Vector3(-c * 0.5f, 0, 0), t, c, edge);
			FxQuad(panel.close, new Vector3(c * 0.5f, 0, 0), t, c, edge);
			Material cross = FlatAt(ORANGE, 2472);
			FxQuad(panel.close, new Vector3(0, 0, -0.0003f), c * 0.85f, t * 1.8f, cross).transform.localRotation = Quaternion.Euler(0, 0, 45);
			FxQuad(panel.close, new Vector3(0, 0, -0.0003f), c * 0.85f, t * 1.8f, cross).transform.localRotation = Quaternion.Euler(0, 0, -45);

			// under the X, the pin: fixes the box to the ship as a tablet; its middle lights when pinned
			var pin = new GameObject("Pin");
			pin.transform.SetParent(fx, false);
			pin.transform.localPosition = new Vector3(w * 0.5f + c * 0.8f, h * 0.5f - c * 1.9f, 0);
			panel.pin = pin.transform;
			BackPlate(panel.pin, Vector3.zero, c, c);
			FxQuad(panel.pin, new Vector3(0, c * 0.5f, 0), c + t, t, edge);
			FxQuad(panel.pin, new Vector3(0, -c * 0.5f, 0), c + t, t, edge);
			FxQuad(panel.pin, new Vector3(-c * 0.5f, 0, 0), t, c, edge);
			FxQuad(panel.pin, new Vector3(c * 0.5f, 0, 0), t, c, edge);
			FxQuad(panel.pin, new Vector3(0, 0, -0.0003f), c * 0.34f, c * 0.34f, FlatAt(HOLO, 2472)).transform.localRotation = Quaternion.Euler(0, 0, 45);
			panel.pinMark = FxQuad(panel.pin, new Vector3(0, 0, -0.0002f), c * 0.8f, c * 0.8f, FlatAt(Alpha(HOLO, 120), 2471));
			panel.pinMark.SetActive(false);

			// the tablet's case, there when it is pinned: a white shell with a dark face around the picture
			panel.tablet = new GameObject("Tablet");
			panel.tablet.transform.SetParent(fx, false);
			TabletBox(panel.tablet.transform, new Vector3(0, 0, 0.0065f), new Vector3(w + 0.022f, h + 0.022f, 0.009f), new Color32(226, 228, 224, 255));
			TabletBox(panel.tablet.transform, new Vector3(0, 0, 0.0022f), new Vector3(w + 0.012f, h + 0.012f, 0.0012f), new Color32(24, 28, 34, 255));
			panel.tablet.SetActive(false);

			// the real mouse pointer: a small white arrow with its tip on the spot
			var arrow = new GameObject("Mouse");
			arrow.transform.SetParent(fx, false);
			var arrowMesh = new Mesh { name = "KVR_MirrorMouse" };
			float a = 0.009f * vrHologramSize;
			arrowMesh.vertices = new[] { Vector3.zero, new Vector3(0, -a, 0), new Vector3(a * 0.28f, -a * 0.72f, 0), new Vector3(a * 0.7f, -a * 0.7f, 0) };
			arrowMesh.uv = new[] { Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero };
			arrowMesh.triangles = new[] { 0, 1, 2, 0, 2, 1, 0, 2, 3, 0, 3, 2 };
			arrowMesh.RecalculateBounds();
			arrow.AddComponent<MeshFilter>().sharedMesh = arrowMesh;
			var arrowRenderer = arrow.AddComponent<MeshRenderer>();
			arrowRenderer.sharedMaterial = FlatAt(TXT, 2485);
			arrowRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			arrowRenderer.receiveShadows = false;
			panel.mouse = arrow.transform;
			arrow.SetActive(false);

			if (m_layer >= 0) Utils.SetLayer(panel.fx, m_layer);
		}

		static readonly Dictionary<int, Material> s_tabletMaterials = new Dictionary<int, Material>();

		// one solid block of the tablet's case, lit like a part and glowing a little like the wrist computer's case
		void TabletBox(Transform parent, Vector3 centre, Vector3 size, Color32 colour)
		{
			GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
			Collider collider = box.GetComponent<Collider>();
			if (collider != null) Destroy(collider); // it must not push anything
			box.name = "Case";
			box.transform.SetParent(parent, false);
			box.transform.localPosition = centre;
			box.transform.localScale = size;
			int key = (colour.r << 16) | (colour.g << 8) | colour.b;
			if (!s_tabletMaterials.TryGetValue(key, out Material material) || material == null)
			{
				Shader shader = Shader.Find("KSP/Emissive/Diffuse") ?? Shader.Find("KSP/Diffuse");
				if (shader == null) { Destroy(box); return; }
				material = new Material(shader);
				material.mainTexture = Pixel(colour);
				if (material.HasProperty("_EmissiveColor")) material.SetColor("_EmissiveColor", (Color)colour * CaseGlow);
				s_tabletMaterials[key] = material;
			}
			var renderer = box.GetComponent<MeshRenderer>();
			renderer.sharedMaterial = material;
			renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
		}

		// what the SCREEN page shows of the flat screens
		string MirrorState()
		{
			return (m_mirrorWanted ? "1" : "0") + m_panels.Count + (vrMirrorKeepMonitor ? "k" : "d");
		}

		// The SCREEN page: the flat screen on and off, how much of the monitor fits in the box, and where to look.
		void BuildScreenPage()
		{
			int placed = PlacedPanels();
			bool room = m_panels.Count < MaxPanels || m_mirrorWanted;
			Button(22, 82, 218, 150, placed > 0 && !m_mirrorWanted ? "NEW SCREEN" : "FLAT SCREEN", m_mirrorWanted ? "ON" : (room ? "OFF" : "no more"), m_mirrorWanted ? CYAN : DIM, m_mirrorWanted, room, () => m_mirrorWanted = !m_mirrorWanted);
			Button(252, 82, 218, 150, "PUT AWAY", placed == 0 ? "none placed" : placed + " placed", DIM, false, placed > 0, () =>
			{
				for (int i = m_panels.Count - 1; i >= 0; i--)
				{
					if (m_panels[i].detached && m_panels[i] != m_grabPanel)
					{
						ForgetTablet(m_panels[i]);
						ClosePanel(m_panels[i]);
					}
				}
			});
			Label(m_content, 22, 240, 448, 22, "Toolbar and mod windows, above the wrist", DIM, TextAlignmentOptions.Center, 4);

			Button(22, 274, 218, 110, "SMALLER", "see more", DIM, false, true, () => ZoomDocked(1.25f));
			Button(252, 274, 218, 110, "BIGGER", "see less", DIM, false, true, () => ZoomDocked(1.0f / 1.25f));
			Button(22, 396, 218, 80, "TURN OVER", "", DIM, false, true, () =>
			{
				bool flipped = vrMirrorFlip < 0 ? SystemInfo.graphicsUVStartsAtTop : vrMirrorFlip == 1;
				vrMirrorFlip = flipped ? 0 : 1;
			});
			Button(252, 396, 218, 80, "MONITOR", vrMirrorKeepMonitor ? "shows the game" : "dark", vrMirrorKeepMonitor ? CYAN : DIM, false, true, () => vrMirrorKeepMonitor = !vrMirrorKeepMonitor);
			Label(m_content, 22, 488, 448, 20, "Point: mouse.  Trigger: click.  Right stick: move.", DIM, TextAlignmentOptions.Center, 4);
			Label(m_content, 22, 514, 448, 20, "Left stick: zoom.  Grip: take off, both grips: shape.  X: close.  Pin: fix to ship.", DIM, TextAlignmentOptions.Center, 4);

			// jump the box on the arm to a part of the monitor
			string[] names = { "TOP LEFT", "TOP", "TOP RIGHT", "LEFT", "MIDDLE", "RIGHT", "BOTTOM LEFT", "BOTTOM", "BOTTOM RIGHT" };
			const float bx = 494, by = 82, bw = 162, bh = 148, gap = 11;
			for (int i = 0; i < 9; i++)
			{
				int column = i % 3, row = i / 3;
				Vector2 centre = new Vector2(column * 0.5f, 1.0f - row * 0.5f);
				Button(bx + column * (bw + gap), by + row * (bh + gap), bw, bh, names[i], "", DIM, false, true, () =>
				{
					m_mirrorJump = centre;
					m_mirrorJumpSet = true;
					m_mirrorWanted = true;
				});
			}
		}

		Vector2 m_mirrorJump;
		bool m_mirrorJumpSet;

		void ZoomDocked(float factor)
		{
			vrMirrorPixels = Mathf.Clamp(vrMirrorPixels * factor, MinMirrorPixels, MaxMirrorPixels);
			Panel docked = Docked();
			if (docked != null) docked.pixels = vrMirrorPixels;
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
						material.renderQueue = Late(2404);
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
