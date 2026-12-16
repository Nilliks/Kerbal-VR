using KSP.UI.Screens;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.XR;

namespace KerbalVR
{
	/// <summary>
	/// In-game window for the VR settings.  Opened from the toolbar button or with the modifier key + F9.
	/// Changes apply immediately and are saved back to GameData/KerbalVR/settings.cfg.
	/// Note this is a normal (monitor) window; it is not drawn inside the headset.
	/// </summary>
	[KSPAddon(KSPAddon.Startup.Instantly, true)]
	public class SettingsWindow : MonoBehaviour
	{
		const string SettingsRelativePath = "GameData/KerbalVR/settings.cfg";
		static readonly int[] textureLimitChoices = { -1, 0, 1, 2 };
		static readonly string[] textureLimitLabels = { "Same as 2D", "Full", "Half", "Quarter" };
		static readonly int[] antiAliasingChoices = { 0, 2, 4, 8 };
		static readonly string[] antiAliasingLabels = { "Off", "2x", "4x", "8x" };

		ApplicationLauncherButton m_button;
		bool m_visible;
		bool m_dirty;
		const float WindowWidth = 460, ContentWidth = WindowWidth - 60;
		Rect m_windowRect = new Rect(300, 80, WindowWidth, 10);
		int m_windowId;
		string m_status = string.Empty;
		Vector2 m_scroll;
		string[] m_handProfileNames;
		bool m_layoutVrRunning;
		bool m_layoutCanRestart;
		bool m_layoutShowFps;
		bool m_layoutAuto;
		bool m_layoutTuning, m_layoutCanUndoTune;
		float m_pendingScatterRange = -1;

		static readonly int[] cloudChoices = { -1, 0, 6, 8, 9 };
		static readonly string[] cloudLabels = { "Same as 2D", "No reuse (slow)", "Normal", "Lower*", "Lowest*" };
		static readonly float[] tessellationChoices = { -1, 32, 16, 8, 1 };
		static readonly string[] tessellationLabels = { "Same as 2D", "32", "16", "8", "Off" };

		static SettingsWindow s_current;

		/// <summary>Writes the settings as they are now to settings.cfg (for a setting changed in the headset).</summary>
		internal static void SaveNow()
		{
			if (s_current != null) s_current.SaveIfDirty(true);
		}

		void Awake()
		{
			s_current = this;
			DontDestroyOnLoad(this);
			m_windowId = GetInstanceID();
			GameEvents.onGUIApplicationLauncherReady.Add(AddButton);
			GameEvents.onGUIApplicationLauncherUnreadifying.Add(OnLauncherUnreadifying);
		}

		void OnDestroy()
		{
			GameEvents.onGUIApplicationLauncherReady.Remove(AddButton);
			GameEvents.onGUIApplicationLauncherUnreadifying.Remove(OnLauncherUnreadifying);
		}

		void AddButton()
		{
			if (m_button != null || ApplicationLauncher.Instance == null || !Core.IsVrEnabled) return;

			Texture2D icon = GameDatabase.Instance.GetTexture("KerbalVR/Textures/app_button_logo", false);
			if (icon == null) icon = Texture2D.whiteTexture;

			m_button = ApplicationLauncher.Instance.AddModApplication(
				() => m_visible = true,
				() => m_visible = false,
				null, null, null, null,
				ApplicationLauncher.AppScenes.FLIGHT | ApplicationLauncher.AppScenes.MAPVIEW | ApplicationLauncher.AppScenes.SPACECENTER |
				ApplicationLauncher.AppScenes.VAB | ApplicationLauncher.AppScenes.SPH | ApplicationLauncher.AppScenes.TRACKSTATION,
				icon);
		}

		void OnLauncherUnreadifying(GameScenes scene)
		{
			SaveIfDirty();
		}

		void Update()
		{
			if (Core.IsVrEnabled && GameSettings.MODIFIER_KEY.GetKey() && Input.GetKeyDown(KeyCode.F9))
			{
				m_visible = !m_visible;
				if (m_button != null)
				{
					if (m_visible) m_button.SetTrue(false); else m_button.SetFalse(false);
				}
				if (!m_visible) SaveIfDirty();
			}
		}

		void OnGUI()
		{
			if (!m_visible) return;

			GUI.skin = HighLogic.Skin;
			m_windowRect = GUILayout.Window(m_windowId, m_windowRect, DrawWindow, "KerbalVR Settings");
		}

		// which drop-down list is open ("" for none); the layout copy is what decides the controls drawn
		string m_openDropdown = string.Empty, m_layoutOpenDropdown = string.Empty;

		/// <summary>
		/// A choice shown as one button with the current value; pressing it opens the list of choices underneath.
		/// Takes no more width than the window, however many choices there are.
		/// </summary>
		int Dropdown(string key, int index, string[] labels)
		{
			if (labels == null || labels.Length == 0) return index;
			index = Mathf.Clamp(index, 0, labels.Length - 1);
			bool open = m_layoutOpenDropdown == key;
			if (GUILayout.Button(labels[index] + (open ? "   (close)" : "   (change)")))
			{
				m_openDropdown = open ? string.Empty : key;
			}
			if (open)
			{
				for (int i = 0; i < labels.Length; i++)
				{
					GUILayout.BeginHorizontal();
					GUILayout.Space(24);
					if (GUILayout.Button((i == index ? "> " : "   ") + labels[i]))
					{
						index = i;
						m_openDropdown = string.Empty;
					}
					GUILayout.EndHorizontal();
				}
			}
			return index;
		}

		// A tick box in the game's skin has a fixed narrow width with its text running out to the right, so it can't
		// wrap: with wrapping on, the text is squeezed into that width, one letter per line.  The box and the text are
		// drawn as two things instead: the box by itself, and the text as a label that wraps.
		static bool WrapToggle(bool value, string text)
		{
			GUILayout.BeginHorizontal();
			bool newValue = GUILayout.Toggle(value, GUIContent.none, GUILayout.Width(22));
			// only the box takes the click: with the text clickable too, a stray click anywhere on a line flipped the setting
			GUILayout.Label(text.TrimStart());
			GUILayout.EndHorizontal();
			return newValue;
		}

		void DrawWindow(int id)
		{
			// long texts wrap onto a second line, so nothing in the list is wider than the window
			GUISkin skin = GUI.skin;
			bool toggleWrap = skin.toggle.wordWrap, buttonWrap = skin.button.wordWrap, labelWrap = skin.label.wordWrap;
			skin.toggle.wordWrap = skin.button.wordWrap = skin.label.wordWrap = true;
			try
			{
				DrawWindowContents();
			}
			finally
			{
				skin.toggle.wordWrap = toggleWrap;
				skin.button.wordWrap = buttonWrap;
				skin.label.wordWrap = labelWrap;
			}
		}

		void DrawWindowContents()
		{
			// IMGUI needs the same set of controls in the layout pass and the event passes that follow it,
			// so anything that decides which controls exist is only sampled during layout
			if (Event.current.type == EventType.Layout)
			{
				m_layoutVrRunning = Core.IsVrRunning;
				m_layoutCanRestart = Core.IsVrInitialized && !Core.IsVrBusy;
				m_layoutShowFps = Core.IsVrRunning && VrQuality.MeasuredFps > 0;
				m_layoutAuto = VrQuality.vrAutoResolution;
				m_layoutTuning = VrAutoTune.Running;
				m_layoutCanUndoTune = VrAutoTune.CanUndo;
				m_layoutOpenDropdown = m_openDropdown;
			}

			GUILayout.BeginVertical();

			string state = Core.IsVrRunning ? "running" : (Core.IsVrInitialized ? "off" : "not started");
			GUILayout.Label($"VR is {state}.");
			if (m_layoutVrRunning)
			{
				GUILayout.Label($"Eye picture: {XRSettings.eyeTextureWidth} x {XRSettings.eyeTextureHeight} per eye");
			}

			if (GUILayout.Button(Core.IsVrRunning ? "Switch VR off" : "Switch VR on"))
			{
				Core.SetVrRunningDesired(!Core.IsVrRunning);
			}
			if (m_layoutCanRestart && GUILayout.Button("Restart VR (use when the headset will not come back)"))
			{
				m_status = "Restarting VR";
				Core.RestartVr();
			}
			if (!m_layoutVrRunning && GUILayout.Button("Open SteamVR (does not switch the game to VR)"))
			{
				try
				{
					// 250820 is SteamVR's app id; Steam starts it if it isn't running yet
					Application.OpenURL("steam://run/250820");
					m_status = "Asked Steam to start SteamVR";
					Utils.Log("Asked Steam to start SteamVR");
				}
				catch (Exception e)
				{
					m_status = "Could not start SteamVR";
					Utils.LogError("Could not start SteamVR: " + e);
				}
			}
			if (m_layoutVrRunning && GUILayout.Button("Recentre view"))
			{
				Core.ResetVRPosition();
			}
			if (GUILayout.Button("Restart game sound (if it plays on the wrong speakers)"))
			{
				VrAudio.ResetNow();
			}

			m_scroll.x = 0;
			m_scroll = GUILayout.BeginScrollView(m_scroll, false, true, GUILayout.Height(Mathf.Min(520, Screen.height * 0.6f)));
			// A scroll view lets its contents be any width, and a wrapping text then shrinks to one letter per line.
			// A fixed width, a little under the window's, gives the texts a line length to wrap to.
			GUILayout.BeginVertical(GUILayout.Width(ContentWidth));

			GUILayout.Label("<b>Used only while VR is on</b>");

			// resolution scale
			if (m_layoutShowFps)
			{
				GUILayout.Label($"Frame rate: {VrQuality.MeasuredFps:0} fps");
			}

			// one-press tuning
			if (VrAutoTune.ConsumeDirty()) MarkDirty();
			GUILayout.Label("Tune the VR graphics for me, to this frame rate:");
			VrAutoTune.targetIndex = Dropdown("tune", VrAutoTune.targetIndex, VrAutoTune.TargetLabels);
			GUILayout.BeginHorizontal();
			if (m_layoutTuning)
			{
				if (GUILayout.Button("Stop tuning")) VrAutoTune.Cancel();
			}
			else
			{
				if (GUILayout.Button("Tune now (stand still for about a minute)")) VrAutoTune.Start();
				if (m_layoutCanUndoTune && GUILayout.Button("Undo")) VrAutoTune.Undo();
			}
			GUILayout.EndHorizontal();
			// always drawn: a button above can set the text in the middle of a pass, and a label that appears between
			// the layout pass and the next one breaks the window
			GUILayout.Label(string.IsNullOrEmpty(VrAutoTune.Status) ? " " : VrAutoTune.Status);

			GUILayout.Label(VrQuality.vrAutoResolution
				? $"Maximum resolution: {Mathf.RoundToInt(VrQuality.vrRenderScale * 100)}%  (now using {Mathf.RoundToInt(VrQuality.CurrentRenderScale * 100)}%)"
				: $"Resolution: {Mathf.RoundToInt(VrQuality.vrRenderScale * 100)}%  (lower is faster and uses less memory)");
			float scale = GUILayout.HorizontalSlider(VrQuality.vrRenderScale, 0.4f, 1.5f);
			scale = Mathf.Round(scale * 20.0f) / 20.0f; // 5% steps, since every change reallocates the eye pictures
			if (!Mathf.Approximately(scale, VrQuality.vrRenderScale))
			{
				VrQuality.vrRenderScale = scale;
				VrQuality.ResetAutoResolution();
				Changed();
			}

			// automatic resolution
			bool auto = WrapToggle(VrQuality.vrAutoResolution, " Automatic resolution (lower it when frames run late)");
			if (auto != VrQuality.vrAutoResolution)
			{
				VrQuality.vrAutoResolution = auto;
				VrQuality.ResetAutoResolution();
				Changed();
			}
			if (m_layoutAuto)
			{
				GUILayout.Label($"Target frame rate: {VrQuality.vrTargetFps:0} fps");
				float target = Mathf.Round(GUILayout.HorizontalSlider(VrQuality.vrTargetFps, 30.0f, 90.0f) / 5.0f) * 5.0f;
				if (!Mathf.Approximately(target, VrQuality.vrTargetFps))
				{
					VrQuality.vrTargetFps = target;
					Changed();
				}

				GUILayout.Label($"Lowest resolution allowed: {Mathf.RoundToInt(VrQuality.vrMinRenderScale * 100)}%");
				float min = Mathf.Round(GUILayout.HorizontalSlider(VrQuality.vrMinRenderScale, 0.3f, 1.0f) * 20.0f) / 20.0f;
				if (!Mathf.Approximately(min, VrQuality.vrMinRenderScale))
				{
					VrQuality.vrMinRenderScale = min;
					Changed();
				}
			}

			// texture detail
			GUILayout.Label("Texture detail (lower frees a lot of graphics memory; short pause when it changes):");
			int texIndex = Mathf.Max(0, Array.IndexOf(textureLimitChoices, VrQuality.vrTextureLimit));
			int newTexIndex = Dropdown("texture", texIndex, textureLimitLabels);
			if (newTexIndex != texIndex)
			{
				VrQuality.vrTextureLimit = textureLimitChoices[newTexIndex];
				Changed();
			}

			// anti-aliasing
			GUILayout.Label("Anti-aliasing (MSAA):");
			int aaIndex = Mathf.Max(0, Array.IndexOf(antiAliasingChoices, VrQuality.vrAntiAliasing));
			int newAaIndex = Dropdown("aa", aaIndex, antiAliasingLabels);
			if (newAaIndex != aaIndex || VrQuality.vrAntiAliasing != antiAliasingChoices[newAaIndex])
			{
				VrQuality.vrAntiAliasing = antiAliasingChoices[newAaIndex];
				Changed();
			}

			// pixel lights
			GUILayout.Label($"Pixel lights: {VrQuality.vrPixelLightCount}");
			int lights = Mathf.RoundToInt(GUILayout.HorizontalSlider(VrQuality.vrPixelLightCount, 0, 32));
			if (lights != VrQuality.vrPixelLightCount)
			{
				VrQuality.vrPixelLightCount = lights;
				Changed();
			}

			// shadow distance
			GUILayout.Label($"Shadow distance: {Mathf.RoundToInt(VrQuality.vrShadowDistanceScale * 100)}%");
			float shadows = Mathf.Round(GUILayout.HorizontalSlider(VrQuality.vrShadowDistanceScale, 0.1f, 1.0f) * 20.0f) / 20.0f;
			if (!Mathf.Approximately(shadows, VrQuality.vrShadowDistanceScale))
			{
				VrQuality.vrShadowDistanceScale = shadows;
				Changed();
			}

			GUILayout.Space(8);
			GUILayout.Label("<b>Other mods, only while VR is on</b>");

			ModToggle(ref VrModSwitches.vrDisableRealWindows, " RealWindows off (on has crashed the game in the outside view)");
			ModToggle(ref VrModSwitches.vrRealWindowsStereo, RealWindowsStereo.Failed ? " RealWindows drawn for each eye (failed this session, see log)" : " RealWindows drawn for each eye (slower; without it windows look wrong in VR)");
			ModToggle(ref VrModSwitches.vrResetAudio, " Restart game sound when VR starts, so it follows the headset");
			ModToggle(ref VrModSwitches.vrDisableTufx, " TUFX post-processing off");
			ModToggle(ref VrModSwitches.vrDisableScattererTaa, " Scatterer temporal anti-aliasing off (it leaves a faint ghost image in VR)");
			ModToggle(ref VrModSwitches.vrDisableTufxTaa, " TUFX temporal anti-aliasing replaced by FXAA");
			ModToggle(ref VrModSwitches.vrDisableGodrays, " Scatterer cloud godrays off");
			ModToggle(ref VrModSwitches.vrDisableSunflare, " Scatterer sunflare off");
			ModToggle(ref VrModSwitches.vrLowOcean, " Scatterer ocean at low quality (short pause when switching)");
			ModToggle(ref VrModSwitches.vrDisableSSR, " Deferred screen-space reflections off");
			ModToggle(ref VrModSwitches.vrDisableReflectionUpdates, " Freeze reflections on shiny parts");
			ModToggle(ref VrModSwitches.vrDisableParallaxScaledShadows, " Parallax shadows on planets seen from orbit off");
			ModToggle(ref VrModSwitches.vrDisableEveShadows, " EVE cloud shadows on the ground off (try this for the ghost image)");

			GUILayout.Label("Cloud detail (EVE volumetric clouds):");
			int cloudIndex = Mathf.Max(0, Array.IndexOf(cloudChoices, VrModSwitches.vrCloudUpscaling));
			int newCloudIndex = Dropdown("cloud", cloudIndex, cloudLabels);
			GUILayout.Label("* may leave faint trails behind moving clouds in VR");
			if (newCloudIndex != cloudIndex)
			{
				VrModSwitches.vrCloudUpscaling = cloudChoices[newCloudIndex];
				Changed();
			}

			GUILayout.Label("Parallax terrain detail (tessellation):");
			int tessIndex = Mathf.Max(0, Array.IndexOf(tessellationChoices, VrModSwitches.vrParallaxMaxTessellation));
			int newTessIndex = Dropdown("tess", tessIndex, tessellationLabels);
			if (newTessIndex != tessIndex)
			{
				VrModSwitches.vrParallaxMaxTessellation = tessellationChoices[newTessIndex];
				Changed();
			}

			GUILayout.Label($"Parallax grass and rock distance: {Mathf.RoundToInt(VrModSwitches.vrParallaxScatterRange * 100)}%  (pauses to rebuild terrain; press Apply)");
			m_pendingScatterRange = Mathf.Round(GUILayout.HorizontalSlider(m_pendingScatterRange < 0 ? VrModSwitches.vrParallaxScatterRange : m_pendingScatterRange, 0.25f, 1.0f) * 20.0f) / 20.0f;
			bool scatterChanged = !Mathf.Approximately(m_pendingScatterRange, VrModSwitches.vrParallaxScatterRange);
			GUI.enabled = scatterChanged;
			bool applyScatter = GUILayout.Button($"Apply {Mathf.RoundToInt(m_pendingScatterRange * 100)}%");
			GUI.enabled = true;
			if (applyScatter && scatterChanged)
			{
				VrModSwitches.vrParallaxScatterRange = m_pendingScatterRange;
				Changed();
			}

			GUILayout.Space(8);
			GUILayout.Label("<b>Body and hands</b>");

			bool hideBody = WrapToggle(FirstPersonKerbalAddon.hideIvaBody, " Hide your kerbal's body in the cockpit");
			if (hideBody != FirstPersonKerbalAddon.hideIvaBody)
			{
				FirstPersonKerbalAddon.hideIvaBody = hideBody;
				if (FirstPersonKerbalFlight.Instance != null) FirstPersonKerbalFlight.Instance.UpdateBodyVisibility();
				MarkDirty();
			}

			bool hideEvaBody = WrapToggle(KerbalVR_EvaBody.vrHideEvaBody, " Hide your kerbal's body outside (first-person EVA)");
			if (hideEvaBody != KerbalVR_EvaBody.vrHideEvaBody)
			{
				KerbalVR_EvaBody.vrHideEvaBody = hideEvaBody;
				MarkDirty();
			}

			bool realisticHelmet = WrapToggle(KerbalVR_EvaBody.vrRealisticHelmet, " Head-sized helmet fixed to your head outside");
			if (realisticHelmet != KerbalVR_EvaBody.vrRealisticHelmet)
			{
				KerbalVR_EvaBody.vrRealisticHelmet = realisticHelmet;
				MarkDirty();
			}

			GUILayout.Label($"Helmet size: {Mathf.RoundToInt(KerbalVR_EvaBody.vrHelmetScale * 100)}% of the kerbal's helmet");
			float helmetScale = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_EvaBody.vrHelmetScale, KerbalVR_EvaBody.MinHelmetScale, KerbalVR_EvaBody.MaxHelmetScale) * 20.0f) / 20.0f;
			if (!Mathf.Approximately(helmetScale, KerbalVR_EvaBody.vrHelmetScale))
			{
				KerbalVR_EvaBody.vrHelmetScale = helmetScale;
				MarkDirty();
			}

			GUILayout.Label($"Helmet forward/back: {Mathf.RoundToInt(KerbalVR_EvaBody.vrHelmetForward * 100)} cm  (forward brings the rim of the opening into view)");
			float helmetForward = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_EvaBody.vrHelmetForward, KerbalVR_EvaBody.MinHelmetForward, KerbalVR_EvaBody.MaxHelmetForward) * 100.0f) / 100.0f;
			if (!Mathf.Approximately(helmetForward, KerbalVR_EvaBody.vrHelmetForward))
			{
				KerbalVR_EvaBody.vrHelmetForward = helmetForward;
				MarkDirty();
			}

			GUILayout.Label($"Helmet up/down: {Mathf.RoundToInt(KerbalVR_EvaBody.vrHelmetUp * 100)} cm");
			float helmetUp = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_EvaBody.vrHelmetUp, KerbalVR_EvaBody.MinHelmetUp, KerbalVR_EvaBody.MaxHelmetUp) * 100.0f) / 100.0f;
			if (!Mathf.Approximately(helmetUp, KerbalVR_EvaBody.vrHelmetUp))
			{
				KerbalVR_EvaBody.vrHelmetUp = helmetUp;
				MarkDirty();
			}

			GUILayout.Label($"Helmet glass, reflections and smudges: {Mathf.RoundToInt(KerbalVR_EvaBody.vrHelmetGlassShine * 100)}%  (0 leaves the glass out)");
			float helmetGlass = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_EvaBody.vrHelmetGlassShine, 0.0f, KerbalVR_EvaBody.MaxHelmetGlassShine) * 20.0f) / 20.0f;
			if (!Mathf.Approximately(helmetGlass, KerbalVR_EvaBody.vrHelmetGlassShine))
			{
				KerbalVR_EvaBody.vrHelmetGlassShine = helmetGlass;
				MarkDirty();
			}

			GUILayout.Label($"Helmet tilt: {Mathf.RoundToInt(KerbalVR_EvaBody.vrHelmetTilt)} degrees  (above 0 tips it forward, below 0 back)");
			float helmetTilt = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_EvaBody.vrHelmetTilt, KerbalVR_EvaBody.MinHelmetTilt, KerbalVR_EvaBody.MaxHelmetTilt));
			if (!Mathf.Approximately(helmetTilt, KerbalVR_EvaBody.vrHelmetTilt))
			{
				KerbalVR_EvaBody.vrHelmetTilt = helmetTilt;
				MarkDirty();
			}

			bool keepUpright = WrapToggle(KerbalVR_EvaBody.vrEvaKeepUpright, " Keep the view upright while walking and running outside");
			if (keepUpright != KerbalVR_EvaBody.vrEvaKeepUpright)
			{
				KerbalVR_EvaBody.vrEvaKeepUpright = keepUpright;
				MarkDirty();
			}

			bool noFalling = WrapToggle(KerbalVR_EvaBody.vrEvaNoFalling, " No falling over outside (the kerbal doesn't tumble from bumps)");
			if (noFalling != KerbalVR_EvaBody.vrEvaNoFalling)
			{
				KerbalVR_EvaBody.vrEvaNoFalling = noFalling;
				MarkDirty();
			}

			bool hudFuelBar = WrapToggle(HeadUpDisplay.vrHudFuelBar, " Jetpack fuel bar in the helmet display (upper right)");
			if (hudFuelBar != HeadUpDisplay.vrHudFuelBar)
			{
				HeadUpDisplay.vrHudFuelBar = hudFuelBar;
				MarkDirty();
			}

			bool hudFollowHead = WrapToggle(HeadUpDisplay.vrHudFollowHead, " Compass and readouts follow your head outside");
			if (hudFollowHead != HeadUpDisplay.vrHudFollowHead)
			{
				HeadUpDisplay.vrHudFollowHead = hudFollowHead;
				MarkDirty();
			}

			GUILayout.Label($"Compass and readouts distance: {Mathf.RoundToInt(HeadUpDisplay.vrHudDistance * 100)} cm");
			float hudDistance = Mathf.Round(GUILayout.HorizontalSlider(HeadUpDisplay.vrHudDistance, HeadUpDisplay.MinHudDistance, HeadUpDisplay.MaxHudDistance) * 100.0f) / 100.0f;
			if (!Mathf.Approximately(hudDistance, HeadUpDisplay.vrHudDistance))
			{
				HeadUpDisplay.vrHudDistance = hudDistance;
				MarkDirty();
			}

			GUILayout.Label($"Compass left / right: {Mathf.RoundToInt(HeadUpDisplay.vrCompassSide * 100)}");
			float compassSide = Mathf.Round(GUILayout.HorizontalSlider(HeadUpDisplay.vrCompassSide, -1f, 1f) * 100.0f) / 100.0f;
			if (!Mathf.Approximately(compassSide, HeadUpDisplay.vrCompassSide))
			{
				HeadUpDisplay.vrCompassSide = compassSide;
				MarkDirty();
			}

			GUILayout.Label($"Compass down / up: {Mathf.RoundToInt(HeadUpDisplay.vrCompassUp * 100)}");
			float compassUp = Mathf.Round(GUILayout.HorizontalSlider(HeadUpDisplay.vrCompassUp, -1f, 1f) * 100.0f) / 100.0f;
			if (!Mathf.Approximately(compassUp, HeadUpDisplay.vrCompassUp))
			{
				HeadUpDisplay.vrCompassUp = compassUp;
				MarkDirty();
			}

			GUILayout.Label($"Compass size: {Mathf.RoundToInt(HeadUpDisplay.vrCompassSize * 100)}%");
			float compassSize = Mathf.Round(GUILayout.HorizontalSlider(HeadUpDisplay.vrCompassSize, HeadUpDisplay.MinCompassSize, HeadUpDisplay.MaxCompassSize) * 20.0f) / 20.0f;
			if (!Mathf.Approximately(compassSize, HeadUpDisplay.vrCompassSize))
			{
				HeadUpDisplay.vrCompassSize = compassSize;
				MarkDirty();
			}

			bool smoothWalking = WrapToggle(KerbalVR_EvaBody.vrEvaSmoothWalking, " Smooth walking outside (less judder of things close by)");
			if (smoothWalking != KerbalVR_EvaBody.vrEvaSmoothWalking)
			{
				KerbalVR_EvaBody.vrEvaSmoothWalking = smoothWalking;
				MarkDirty();
			}

			bool switchGuard = WrapToggle(InternalModules.VRSwitch.vrSwitchGuard, " Cockpit switches ignore a passing hand (fast, gripping, through the panel, or using the wrist computer)");
			if (switchGuard != InternalModules.VRSwitch.vrSwitchGuard)
			{
				InternalModules.VRSwitch.vrSwitchGuard = switchGuard;
				MarkDirty();
			}

			GUILayout.Label("Part menus on a spacewalk:");
			int evaPartMenus = Dropdown("evaPartMenus", EvaPartMenus.vrEvaPartMenus, EvaPartMenus.Labels);
			if (evaPartMenus != EvaPartMenus.vrEvaPartMenus)
			{
				EvaPartMenus.vrEvaPartMenus = evaPartMenus;
				MarkDirty();
			}

			bool instantMovingJump = WrapToggle(KerbalVR_EvaBody.vrEvaInstantMovingJump, " Also jump at once while walking or running (untick if those jumps fail)");
			if (instantMovingJump != KerbalVR_EvaBody.vrEvaInstantMovingJump)
			{
				KerbalVR_EvaBody.vrEvaInstantMovingJump = instantMovingJump;
				MarkDirty();
			}

			bool groundUnderFeet = WrapToggle(KerbalVR_EvaBody.vrEvaGroundUnderFeetOnly, " Only what is under your feet counts as ground outside (stops floating and repeat jumps beside a craft)");
			if (groundUnderFeet != KerbalVR_EvaBody.vrEvaGroundUnderFeetOnly)
			{
				KerbalVR_EvaBody.vrEvaGroundUnderFeetOnly = groundUnderFeet;
				MarkDirty();
			}

			bool instantJump = WrapToggle(KerbalVR_EvaBody.vrEvaInstantJump, " Jump at once when the button is pressed outside (no crouch first)");
			if (instantJump != KerbalVR_EvaBody.vrEvaInstantJump)
			{
				KerbalVR_EvaBody.vrEvaInstantJump = instantJump;
				MarkDirty();
			}

			bool quickStop = WrapToggle(KerbalVR_EvaBody.vrEvaQuickStop, " Stop at once when the stick is let go outside");
			if (quickStop != KerbalVR_EvaBody.vrEvaQuickStop)
			{
				KerbalVR_EvaBody.vrEvaQuickStop = quickStop;
				MarkDirty();
			}

			bool boardWithTrigger = WrapToggle(KerbalVR_EvaBody.vrBoardWithTrigger, " Trigger boards when you are at a hatch (not while a part menu is open)");
			if (boardWithTrigger != KerbalVR_EvaBody.vrBoardWithTrigger)
			{
				KerbalVR_EvaBody.vrBoardWithTrigger = boardWithTrigger;
				MarkDirty();
			}

			bool boardWithSprint = WrapToggle(KerbalVR_EvaBody.vrBoardWithSprint, " Sprint button boards when you are at a hatch");
			if (boardWithSprint != KerbalVR_EvaBody.vrBoardWithSprint)
			{
				KerbalVR_EvaBody.vrBoardWithSprint = boardWithSprint;
				MarkDirty();
			}

			bool gripLadder = WrapToggle(KerbalVR_EvaBody.vrLadderGripStock, " Gripping a ladder starts stock ladder climbing (off: climb hand over hand)");
			if (gripLadder != KerbalVR_EvaBody.vrLadderGripStock)
			{
				KerbalVR_EvaBody.vrLadderGripStock = gripLadder;
				MarkDirty();
			}

			bool stockLadder = WrapToggle(KerbalVR_EvaBody.vrStockLadderGrab, " Sprint button grabs a ladder in reach (stock ladder climbing)");
			if (stockLadder != KerbalVR_EvaBody.vrStockLadderGrab)
			{
				KerbalVR_EvaBody.vrStockLadderGrab = stockLadder;
				MarkDirty();
			}

			GUILayout.Label($"Extra eye height outside: {KerbalVR_EvaBody.vrEvaExtraHeight:0.00} m  (a kerbal's eyes are about 0.6 m up; raise this until the ground feels right)");
			float extraHeight = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_EvaBody.vrEvaExtraHeight, 0.0f, KerbalVR_EvaBody.MaxExtraHeight) * 20.0f) / 20.0f;
			if (!Mathf.Approximately(extraHeight, KerbalVR_EvaBody.vrEvaExtraHeight))
			{
				KerbalVR_EvaBody.vrEvaExtraHeight = extraHeight;
				MarkDirty();
			}

			GUILayout.Label($"Nearest thing drawn outside: {Mathf.RoundToInt(KerbalVR_EvaBody.vrEvaNearClip * 100)} cm  (low keeps hands visible near the face; 21 is the game's own; under about 5 the sunlit world turns black, so it is not allowed lower)");
			float nearClip = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_EvaBody.vrEvaNearClip, KerbalVR_EvaBody.MinNearClip, KerbalVR_EvaBody.MaxNearClip) * 100.0f) / 100.0f;
			if (!Mathf.Approximately(nearClip, KerbalVR_EvaBody.vrEvaNearClip))
			{
				KerbalVR_EvaBody.vrEvaNearClip = nearClip;
				MarkDirty();
			}

			bool wristComputer = WrapToggle(KerbalVR_WristComputer.vrWristComputer, " Wrist computer on your left arm outside (touch it with your right index finger)");
			if (wristComputer != KerbalVR_WristComputer.vrWristComputer)
			{
				KerbalVR_WristComputer.vrWristComputer = wristComputer;
				MarkDirty();
			}

			GUILayout.Label($"Wrist computer size: {Mathf.RoundToInt(KerbalVR_WristComputer.vrWristScale * 100)}%");
			float wristSize = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_WristComputer.vrWristScale, KerbalVR_WristComputer.MinWristSize, KerbalVR_WristComputer.MaxWristSize) * 20.0f) / 20.0f;
			if (!Mathf.Approximately(wristSize, KerbalVR_WristComputer.vrWristScale))
			{
				KerbalVR_WristComputer.vrWristScale = wristSize;
				MarkDirty();
			}

			bool wristGrab = WrapToggle(KerbalVR_WristComputer.vrWristGrab, " Grip the wrist computer to move it: let go near your arm and it locks on there, let go elsewhere and it falls");
			if (wristGrab != KerbalVR_WristComputer.vrWristGrab)
			{
				KerbalVR_WristComputer.vrWristGrab = wristGrab;
				MarkDirty();
			}

			bool inventoryHand = WrapToggle(KerbalVR_WristComputer.vrWristInventoryHand, " An item clicked out of an inventory rides your right hand; trigger away from the menus puts it down there");
			if (inventoryHand != KerbalVR_WristComputer.vrWristInventoryHand)
			{
				KerbalVR_WristComputer.vrWristInventoryHand = inventoryHand;
				MarkDirty();
			}

			bool wristInCockpit = WrapToggle(KerbalVR_WristComputer.vrWristInCockpit, " Wrist computer also shows inside the ship (flat screen page only)");
			if (wristInCockpit != KerbalVR_WristComputer.vrWristInCockpit)
			{
				KerbalVR_WristComputer.vrWristInCockpit = wristInCockpit;
				MarkDirty();
			}

			bool wristHologram = WrapToggle(KerbalVR_WristComputer.vrWristHologram, " Part menus show as a hologram above the wrist computer (menu button on the right hand)");
			if (wristHologram != KerbalVR_WristComputer.vrWristHologram)
			{
				KerbalVR_WristComputer.vrWristHologram = wristHologram;
				MarkDirty();
			}

			GUILayout.Label($"Hologram size: {Mathf.RoundToInt(KerbalVR_WristComputer.vrHologramSize * 100)}%");
			float hologramSize = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_WristComputer.vrHologramSize, KerbalVR_WristComputer.MinHologramSize, KerbalVR_WristComputer.MaxHologramSize) * 10.0f) / 10.0f;
			if (!Mathf.Approximately(hologramSize, KerbalVR_WristComputer.vrHologramSize))
			{
				KerbalVR_WristComputer.vrHologramSize = hologramSize;
				MarkDirty();
			}

			GUILayout.Label($"Wrist computer screen brightness: {Mathf.RoundToInt(KerbalVR_WristComputer.vrWristBrightness * 100)}%");
			float wristBrightness = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_WristComputer.vrWristBrightness, KerbalVR_WristComputer.MinBrightness, KerbalVR_WristComputer.MaxBrightness) * 10.0f) / 10.0f;
			if (!Mathf.Approximately(wristBrightness, KerbalVR_WristComputer.vrWristBrightness))
			{
				KerbalVR_WristComputer.vrWristBrightness = wristBrightness;
				MarkDirty();
			}

			GUILayout.Label($"Wrist computer position, along the arm: {KerbalVR_WristComputer.vrWristUpArm * 100:0.#} cm toward the elbow  (below 0 moves it toward the hand)");
			float wristAlong = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_WristComputer.vrWristUpArm, KerbalVR_WristComputer.MinAlongArm, KerbalVR_WristComputer.MaxAlongArm) * 1000.0f) / 1000.0f;
			if (!Mathf.Approximately(wristAlong, KerbalVR_WristComputer.vrWristUpArm))
			{
				KerbalVR_WristComputer.vrWristUpArm = wristAlong;
				MarkDirty();
			}

			bool wristPredict = WrapToggle(KerbalVR_WristComputer.vrWristPredictArm, " Wrist computer sits where your forearm should be (off: fixed to the hand)");
			if (wristPredict != KerbalVR_WristComputer.vrWristPredictArm)
			{
				KerbalVR_WristComputer.vrWristPredictArm = wristPredict;
				MarkDirty();
			}

			GUILayout.Label($"Wrist screen turns toward your eyes: up to {Mathf.RoundToInt(KerbalVR_WristComputer.vrWristFaceHead)} degrees  (0 keeps it fixed to the arm)");
			float vrWristFaceHeadValue = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_WristComputer.vrWristFaceHead, 0.0f, 90.0f) / 5.0f) * 5.0f;
			if (!Mathf.Approximately(vrWristFaceHeadValue, KerbalVR_WristComputer.vrWristFaceHead))
			{
				KerbalVR_WristComputer.vrWristFaceHead = vrWristFaceHeadValue;
				MarkDirty();
			}
			GUILayout.Label($"Wrist computer follows the predicted arm: {Mathf.RoundToInt(KerbalVR_WristComputer.vrWristArmFollow * 100)}%  (0 turns exactly with your hand)");
			float vrWristArmFollowValue = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_WristComputer.vrWristArmFollow, 0.0f, 1.0f) * 20.0f) / 20.0f;
			if (!Mathf.Approximately(vrWristArmFollowValue, KerbalVR_WristComputer.vrWristArmFollow))
			{
				KerbalVR_WristComputer.vrWristArmFollow = vrWristArmFollowValue;
				MarkDirty();
			}

			GUILayout.Label($"Wrist computer tipped up/down: {Mathf.RoundToInt(KerbalVR_WristComputer.vrWristPitch)} degrees");
			float vrWristPitchValue = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_WristComputer.vrWristPitch, KerbalVR_WristComputer.MinWristTilt, KerbalVR_WristComputer.MaxWristTilt));
			if (!Mathf.Approximately(vrWristPitchValue, KerbalVR_WristComputer.vrWristPitch))
			{
				KerbalVR_WristComputer.vrWristPitch = vrWristPitchValue;
				MarkDirty();
			}

			GUILayout.Label($"Wrist computer swung sideways: {Mathf.RoundToInt(KerbalVR_WristComputer.vrWristYaw)} degrees");
			float vrWristYawValue = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_WristComputer.vrWristYaw, KerbalVR_WristComputer.MinWristTilt, KerbalVR_WristComputer.MaxWristTilt));
			if (!Mathf.Approximately(vrWristYawValue, KerbalVR_WristComputer.vrWristYaw))
			{
				KerbalVR_WristComputer.vrWristYaw = vrWristYawValue;
				MarkDirty();
			}

			GUILayout.Label($"Wrist computer position, up/down: {KerbalVR_WristComputer.vrWristLift * 100:0.#} cm  (below 0 lowers the screen, above 0 raises it)");
			float wristLift = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_WristComputer.vrWristLift, KerbalVR_WristComputer.MinWristOffset, KerbalVR_WristComputer.MaxWristOffset) * 1000.0f) / 1000.0f;
			if (!Mathf.Approximately(wristLift, KerbalVR_WristComputer.vrWristLift))
			{
				KerbalVR_WristComputer.vrWristLift = wristLift;
				MarkDirty();
			}

			GUILayout.Label($"Wrist computer position, sideways: {KerbalVR_WristComputer.vrWristSide * 100:0.#} cm  (above 0 moves it away from you)");
			float wristSide = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_WristComputer.vrWristSide, KerbalVR_WristComputer.MinWristOffset, KerbalVR_WristComputer.MaxWristOffset) * 1000.0f) / 1000.0f;
			if (!Mathf.Approximately(wristSide, KerbalVR_WristComputer.vrWristSide))
			{
				KerbalVR_WristComputer.vrWristSide = wristSide;
				MarkDirty();
			}

			GUILayout.Label($"Wrist computer turned around the arm: {Mathf.RoundToInt(KerbalVR_WristComputer.vrWristTwist)} degrees");
			float wristTwist = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_WristComputer.vrWristTwist, KerbalVR_WristComputer.MinTwist, KerbalVR_WristComputer.MaxTwist));
			if (!Mathf.Approximately(wristTwist, KerbalVR_WristComputer.vrWristTwist))
			{
				KerbalVR_WristComputer.vrWristTwist = wristTwist;
				MarkDirty();
			}

			GUILayout.Label($"Extra eye height sitting in a seat: {VrScale.vrSeatExtraHeight:0.00} m");
			float seatHeight = Mathf.Round(GUILayout.HorizontalSlider(VrScale.vrSeatExtraHeight, VrScale.MinInsideHeight, VrScale.MaxInsideHeight) * 50.0f) / 50.0f;
			if (!Mathf.Approximately(seatHeight, VrScale.vrSeatExtraHeight))
			{
				VrScale.vrSeatExtraHeight = seatHeight;
				MarkDirty();
			}

			GUILayout.Label($"Extra eye height moving around inside the ship: {VrScale.vrIvaExtraHeight:0.00} m");
			float insideHeight = Mathf.Round(GUILayout.HorizontalSlider(VrScale.vrIvaExtraHeight, VrScale.MinInsideHeight, VrScale.MaxInsideHeight) * 50.0f) / 50.0f;
			if (!Mathf.Approximately(insideHeight, VrScale.vrIvaExtraHeight))
			{
				VrScale.vrIvaExtraHeight = insideHeight;
				MarkDirty();
			}

			GUILayout.Label($"Walking speed outside: {Mathf.RoundToInt(KerbalVR_EvaBody.vrEvaWalkSpeed * 100)}%");
			float walkSpeed = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_EvaBody.vrEvaWalkSpeed, KerbalVR_EvaBody.MinSpeedScale, KerbalVR_EvaBody.MaxSpeedScale) * 10.0f) / 10.0f;
			if (!Mathf.Approximately(walkSpeed, KerbalVR_EvaBody.vrEvaWalkSpeed))
			{
				KerbalVR_EvaBody.vrEvaWalkSpeed = walkSpeed;
				MarkDirty();
			}

			GUILayout.Label($"Running speed outside: {Mathf.RoundToInt(KerbalVR_EvaBody.vrEvaRunSpeed * 100)}%");
			float runSpeed = Mathf.Round(GUILayout.HorizontalSlider(KerbalVR_EvaBody.vrEvaRunSpeed, KerbalVR_EvaBody.MinSpeedScale, KerbalVR_EvaBody.MaxSpeedScale) * 10.0f) / 10.0f;
			if (!Mathf.Approximately(runSpeed, KerbalVR_EvaBody.vrEvaRunSpeed))
			{
				KerbalVR_EvaBody.vrEvaRunSpeed = runSpeed;
				MarkDirty();
			}

			// the slider's left end means "no separate size"
			GUILayout.Label(VrScale.vrEvaWorldScale > 0.0f
				? $"World size outside on foot: {Mathf.RoundToInt(VrScale.vrEvaWorldScale * 100)}%  (about 250% puts the ground at standing height)"
				: "World size outside on foot: same as World size  (slide right for a separate size)");
			float evaSlider = Mathf.Round(GUILayout.HorizontalSlider(VrScale.vrEvaWorldScale > 0.0f ? VrScale.vrEvaWorldScale : 0.45f, 0.45f, VrScale.MaxEvaWorldScale) * 20.0f) / 20.0f;
			float evaWorldScale = evaSlider < VrScale.MinWorldScale ? 0.0f : evaSlider;
			if (!Mathf.Approximately(evaWorldScale, VrScale.vrEvaWorldScale))
			{
				VrScale.vrEvaWorldScale = evaWorldScale;
				VrScale.Apply();
				MarkDirty();
			}

			GUILayout.Label($"World size: {Mathf.RoundToInt(VrScale.vrWorldScale * 100)}%  (higher makes everything look bigger)");
			float worldScale = Mathf.Round(GUILayout.HorizontalSlider(VrScale.vrWorldScale, VrScale.MinWorldScale, VrScale.MaxWorldScale) * 20.0f) / 20.0f;
			if (!Mathf.Approximately(worldScale, VrScale.vrWorldScale))
			{
				VrScale.vrWorldScale = worldScale;
				VrScale.Apply();
				MarkDirty();
			}

			GUILayout.Label($"Hand size: {Mathf.RoundToInt(VrScale.vrHandScale * 100)}%");
			float handScale = Mathf.Round(GUILayout.HorizontalSlider(VrScale.vrHandScale, VrScale.MinHandScale, VrScale.MaxHandScale) * 20.0f) / 20.0f;
			if (!Mathf.Approximately(handScale, VrScale.vrHandScale))
			{
				VrScale.vrHandScale = handScale;
				VrScale.Apply();
				MarkDirty();
			}

			if (m_handProfileNames == null)
			{
				var names = new List<string>();
				foreach (var profile in HandProfileManager.profiles) names.Add(profile.name);
				m_handProfileNames = names.ToArray();
			}

			if (m_handProfileNames.Length > 0)
			{
				HandProfileManager hands = HandProfileManager.Instance;

				GUILayout.Label("Hands in the cockpit:");
				int ivaIndex = Mathf.Max(0, Array.IndexOf(m_handProfileNames, hands.ivaProfile));
				int newIvaIndex = Dropdown("handsIva", ivaIndex, m_handProfileNames);

				GUILayout.Label("Hands outside (EVA):");
				int evaIndex = Mathf.Max(0, Array.IndexOf(m_handProfileNames, hands.evaProfile));
				int newEvaIndex = Dropdown("handsEva", evaIndex, m_handProfileNames);

				if (newIvaIndex != ivaIndex || newEvaIndex != evaIndex)
				{
					hands.ivaProfile = m_handProfileNames[newIvaIndex];
					hands.evaProfile = m_handProfileNames[newEvaIndex];
					ApplyHandProfiles();
					MarkDirty();
				}
			}

			GUILayout.EndVertical();
			GUILayout.EndScrollView();

			if (!string.IsNullOrEmpty(m_status)) GUILayout.Label(m_status);

			GUILayout.BeginHorizontal();
			if (GUILayout.Button("Save")) SaveIfDirty(true);
			if (GUILayout.Button("Close"))
			{
				m_visible = false;
				if (m_button != null) m_button.SetFalse(false);
				SaveIfDirty();
			}
			GUILayout.EndHorizontal();

			GUILayout.EndVertical();
			GUI.DragWindow();
		}

		void ModToggle(ref bool value, string label)
		{
			bool newValue = WrapToggle(value, label);
			if (newValue != value)
			{
				value = newValue;
				Changed();
			}
		}

		void MarkDirty()
		{
			m_dirty = true;
			m_status = "Changed (not saved yet)";
		}

		void ApplyHandProfiles()
		{
			try
			{
				InteractionSystem system = InteractionSystem.Instance;
				if (system == null || system.LeftHand == null || system.RightHand == null) return;

				HandProfileManager hands = HandProfileManager.Instance;
				system.LeftHand.ChangeProfiles(hands.GetProfile(true), hands.GetProfile(false));
				system.RightHand.ChangeProfiles(hands.GetProfile(true), hands.GetProfile(false));
			}
			catch (Exception e)
			{
				m_status = "Could not switch hands now; the change will apply after a restart";
				Utils.LogError("Could not switch hand models: " + e);
			}
		}

		void Changed()
		{
			MarkDirty();
			if (Core.IsVrRunning)
			{
				VrQuality.SetVrRunning(true);
			}
		}

		static string Format(bool value) => value ? "True" : "False";

		void SaveIfDirty(bool force = false)
		{
			if (!m_dirty && !force) return;

			try
			{
				var values = new Dictionary<string, string>
				{
					{ nameof(VrQuality.vrRenderScale), VrQuality.vrRenderScale.ToString("0.##", CultureInfo.InvariantCulture) },
					{ nameof(VrQuality.vrAntiAliasing), VrQuality.vrAntiAliasing.ToString(CultureInfo.InvariantCulture) },
					{ nameof(VrQuality.vrTextureLimit), VrQuality.vrTextureLimit.ToString(CultureInfo.InvariantCulture) },
					{ nameof(VrQuality.vrPixelLightCount), VrQuality.vrPixelLightCount.ToString(CultureInfo.InvariantCulture) },
					{ nameof(VrQuality.vrShadowDistanceScale), VrQuality.vrShadowDistanceScale.ToString("0.##", CultureInfo.InvariantCulture) },
					{ nameof(VrQuality.vrAutoResolution), VrQuality.vrAutoResolution ? "True" : "False" },
					{ nameof(VrQuality.vrTargetFps), VrQuality.vrTargetFps.ToString("0", CultureInfo.InvariantCulture) },
					{ nameof(VrQuality.vrMinRenderScale), VrQuality.vrMinRenderScale.ToString("0.##", CultureInfo.InvariantCulture) },
					{ nameof(VrModSwitches.vrCloudUpscaling), VrModSwitches.vrCloudUpscaling.ToString(CultureInfo.InvariantCulture) },
					{ nameof(VrModSwitches.vrParallaxMaxTessellation), VrModSwitches.vrParallaxMaxTessellation.ToString("0.##", CultureInfo.InvariantCulture) },
					{ nameof(VrModSwitches.vrParallaxScatterRange), VrModSwitches.vrParallaxScatterRange.ToString("0.##", CultureInfo.InvariantCulture) },
				};

				values[nameof(FirstPersonKerbalAddon.hideIvaBody)] = Format(FirstPersonKerbalAddon.hideIvaBody);
				values[nameof(VrScale.vrWorldScale)] = VrScale.vrWorldScale.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(VrScale.vrEvaWorldScale)] = VrScale.vrEvaWorldScale.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(VrScale.vrHandScale)] = VrScale.vrHandScale.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_EvaBody.vrHideEvaBody)] = Format(KerbalVR_EvaBody.vrHideEvaBody);
				values[nameof(KerbalVR_EvaBody.vrRealisticHelmet)] = Format(KerbalVR_EvaBody.vrRealisticHelmet);
				values[nameof(KerbalVR_EvaBody.vrHelmetScale)] = KerbalVR_EvaBody.vrHelmetScale.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_EvaBody.vrHelmetForward)] = KerbalVR_EvaBody.vrHelmetForward.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_EvaBody.vrHelmetGlassShine)] = KerbalVR_EvaBody.vrHelmetGlassShine.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_EvaBody.vrHelmetTilt)] = KerbalVR_EvaBody.vrHelmetTilt.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_EvaBody.vrHelmetUp)] = KerbalVR_EvaBody.vrHelmetUp.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_EvaBody.vrEvaKeepUpright)] = Format(KerbalVR_EvaBody.vrEvaKeepUpright);
				values[nameof(KerbalVR_EvaBody.vrEvaNoFalling)] = Format(KerbalVR_EvaBody.vrEvaNoFalling);
				values[nameof(HeadUpDisplay.vrHudFuelBar)] = Format(HeadUpDisplay.vrHudFuelBar);
				values[nameof(HeadUpDisplay.vrHudFollowHead)] = Format(HeadUpDisplay.vrHudFollowHead);
				values[nameof(HeadUpDisplay.vrHudDistance)] = HeadUpDisplay.vrHudDistance.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(HeadUpDisplay.vrCompassSide)] = HeadUpDisplay.vrCompassSide.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(HeadUpDisplay.vrCompassUp)] = HeadUpDisplay.vrCompassUp.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(HeadUpDisplay.vrCompassSize)] = HeadUpDisplay.vrCompassSize.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_EvaBody.vrEvaSmoothWalking)] = Format(KerbalVR_EvaBody.vrEvaSmoothWalking);
				values[nameof(KerbalVR_EvaBody.vrEvaQuickStop)] = Format(KerbalVR_EvaBody.vrEvaQuickStop);
				values[nameof(KerbalVR_EvaBody.vrEvaInstantJump)] = Format(KerbalVR_EvaBody.vrEvaInstantJump);
				values[nameof(EvaPartMenus.vrEvaPartMenus)] = EvaPartMenus.vrEvaPartMenus.ToString(CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_EvaBody.vrEvaInstantMovingJump)] = Format(KerbalVR_EvaBody.vrEvaInstantMovingJump);
				values[nameof(InternalModules.VRSwitch.vrSwitchGuard)] = Format(InternalModules.VRSwitch.vrSwitchGuard);
				values[nameof(KerbalVR_EvaBody.vrEvaGroundUnderFeetOnly)] = Format(KerbalVR_EvaBody.vrEvaGroundUnderFeetOnly);
				values[nameof(KerbalVR_EvaBody.vrStockLadderGrab)] = Format(KerbalVR_EvaBody.vrStockLadderGrab);
				values[nameof(KerbalVR_EvaBody.vrLadderGripStock)] = Format(KerbalVR_EvaBody.vrLadderGripStock);
				values[nameof(KerbalVR_EvaBody.vrBoardWithSprint)] = Format(KerbalVR_EvaBody.vrBoardWithSprint);
				values[nameof(KerbalVR_EvaBody.vrBoardWithTrigger)] = Format(KerbalVR_EvaBody.vrBoardWithTrigger);
				values[nameof(KerbalVR_EvaBody.vrEvaExtraHeight)] = KerbalVR_EvaBody.vrEvaExtraHeight.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_EvaBody.vrEvaNearClip)] = KerbalVR_EvaBody.vrEvaNearClip.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_WristComputer.vrWristComputer)] = Format(KerbalVR_WristComputer.vrWristComputer);
				values[nameof(KerbalVR_WristComputer.vrWristScale)] = KerbalVR_WristComputer.vrWristScale.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_WristComputer.vrWristUpArm)] = KerbalVR_WristComputer.vrWristUpArm.ToString("0.###", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_WristComputer.vrWristPredictArm)] = Format(KerbalVR_WristComputer.vrWristPredictArm);
				values[nameof(KerbalVR_WristComputer.vrWristLift)] = KerbalVR_WristComputer.vrWristLift.ToString("0.###", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_WristComputer.vrWristSide)] = KerbalVR_WristComputer.vrWristSide.ToString("0.###", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_WristComputer.vrWristFaceHead)] = KerbalVR_WristComputer.vrWristFaceHead.ToString("0", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_WristComputer.vrWristArmFollow)] = KerbalVR_WristComputer.vrWristArmFollow.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_WristComputer.vrWristPitch)] = KerbalVR_WristComputer.vrWristPitch.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_WristComputer.vrWristYaw)] = KerbalVR_WristComputer.vrWristYaw.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_WristComputer.vrWristBrightness)] = KerbalVR_WristComputer.vrWristBrightness.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_WristComputer.vrWristHologram)] = Format(KerbalVR_WristComputer.vrWristHologram);
				values[nameof(KerbalVR_WristComputer.vrHologramSize)] = KerbalVR_WristComputer.vrHologramSize.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_WristComputer.vrWristInCockpit)] = Format(KerbalVR_WristComputer.vrWristInCockpit);
				values[nameof(KerbalVR_WristComputer.vrMirrorPixels)] = KerbalVR_WristComputer.vrMirrorPixels.ToString("0", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_WristComputer.vrMirrorKeepMonitor)] = Format(KerbalVR_WristComputer.vrMirrorKeepMonitor);
				values[nameof(KerbalVR_WristComputer.vrWristGrab)] = Format(KerbalVR_WristComputer.vrWristGrab);
				values[nameof(KerbalVR_WristComputer.vrWristInventoryHand)] = Format(KerbalVR_WristComputer.vrWristInventoryHand);
				values[nameof(KerbalVR_WristComputer.vrMirrorBackgroundClicks)] = Format(KerbalVR_WristComputer.vrMirrorBackgroundClicks);
				values[nameof(KerbalVR_WristComputer.vrMirrorFlip)] = KerbalVR_WristComputer.vrMirrorFlip.ToString(CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_WristComputer.vrWristTwist)] = KerbalVR_WristComputer.vrWristTwist.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(VrScale.vrSeatExtraHeight)] = VrScale.vrSeatExtraHeight.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(VrScale.vrIvaExtraHeight)] = VrScale.vrIvaExtraHeight.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_EvaBody.vrEvaWalkSpeed)] = KerbalVR_EvaBody.vrEvaWalkSpeed.ToString("0.##", CultureInfo.InvariantCulture);
				values[nameof(KerbalVR_EvaBody.vrEvaRunSpeed)] = KerbalVR_EvaBody.vrEvaRunSpeed.ToString("0.##", CultureInfo.InvariantCulture);
				values["iva"] = HandProfileManager.Instance.ivaProfile;
				values["eva"] = HandProfileManager.Instance.evaProfile;

				foreach (string name in VrModSwitches.boolSettingNames)
				{
					values[name] = Format((bool)typeof(VrModSwitches).GetField(name).GetValue(null));
				}

				string path = Path.Combine(KSPUtil.ApplicationRootPath, SettingsRelativePath);
				var lines = new List<string>(File.ReadAllLines(path));

				foreach (var pair in values)
				{
					// keep the file's layout and comments; only replace the value
					var regex = new Regex(@"^(\s*" + Regex.Escape(pair.Key) + @"\s*=\s*)([^/]*?)(\s*(//.*)?)$");
					bool found = false;
					for (int i = 0; i < lines.Count; i++)
					{
						Match match = regex.Match(lines[i]);
						if (match.Success)
						{
							lines[i] = match.Groups[1].Value + pair.Value + match.Groups[3].Value;
							found = true;
							break;
						}
					}

					if (!found)
					{
						// add it after the opening brace of the KerbalVRConfig node
						int brace = lines.FindIndex(line => line.Trim() == "{");
						lines.Insert(brace < 0 ? lines.Count : brace + 1, "\t" + pair.Key + " = " + pair.Value);
					}
				}

				File.WriteAllLines(path, lines.ToArray());
				m_dirty = false;
				m_status = "Saved";
			}
			catch (Exception e)
			{
				m_status = "Could not save settings: " + e.Message;
				Utils.LogError("Could not save settings: " + e);
			}
		}
	}
}
