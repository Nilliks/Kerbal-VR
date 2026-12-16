using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.XR;
using Valve.VR;

namespace KerbalVR
{
	[KSPAddon(KSPAddon.Startup.Instantly, true)]
	public class FirstPersonKerbalAddon : MonoBehaviour
	{
		static KeyBinding m_vrToggle = new KeyBinding(KeyCode.V);
		static public Vector3 kerbalEyePosition = new Vector3(0, 0.7f, 0);
		static public bool hideIvaBody = true;

		internal static FirstPersonKerbalAddon Instance { get; private set; }

		public void Awake()
		{
			Utils.Log("Addon Awake");
			DontDestroyOnLoad(this);

			Instance = this;

			// must happen before VR is first started
			NativeLoader.Load();

			if (XRSettings.enabled)
			{
				// SteamVR was already up when the game booted, so set everything up right away.
				Core.PreInitVR();
				Core.InitVRRuntime();

				// for whatever reason, enabling VR mode during loading makes it super slow (vsync maybe?)
				XRSettings.enabled = false;

				if (Core.IsVrEnabled)
				{
					ApplyPatches();
				}
			}
			else if (Core.IsVrInstalled())
			{
				// Unity VR is installed but nothing is running yet.  Set up everything that doesn't need SteamVR;
				// SteamVR itself is only started the first time the player asks for VR mode.
				Utils.Log("VR is installed but not started; it will start the first time VR mode is toggled on");
				Core.PreInitVR();
				ApplyPatches();
				VrInstaller.CleanUp();
			}
			else
			{
				Utils.Log("VR is not enabled in the game files");
				VrInstaller.OfferAtStartup();
			}

			GameEvents.onLevelWasLoaded.Add(OnLevelWasLoaded);
			GameEvents.onGameSceneLoadRequested.Add(OnGameSceneLoadRequested);
		}

		public static void ModuleManagerPostLoad()
		{
			Utils.Log("ModuleManagerPostLoad");

			KeyCode toggleKey = GameSettings.CAMERA_NEXT.primary.code;

			var settingsNode = GameDatabase.Instance.GetConfigs("KerbalVRConfig").FirstOrDefault();

			if (settingsNode != null)
			{
				settingsNode.config.TryGetValue(nameof(kerbalEyePosition), ref kerbalEyePosition);
				settingsNode.config.TryGetValue(nameof(Core.requireHeadsetPresent), ref Core.requireHeadsetPresent);
				settingsNode.config.TryGetValue(nameof(hideIvaBody), ref hideIvaBody);
				VrQuality.Load(settingsNode.config);
				settingsNode.config.TryGetEnum<KeyCode>("toggleKey", ref toggleKey, toggleKey);
			}

			m_vrToggle = new KeyBinding(toggleKey);
		}

		private static void ApplyPatches()
		{
			var harmony = new Harmony("KerbalVR");
			harmony.PatchAll(Assembly.GetExecutingAssembly());
			CameraFOVPatch.PatchAll(harmony);
			VisualModCompat.PatchAll(harmony);
		}

		public void LateUpdate()
		{
			KerbalVR.Core.UpdateConnection();
			VrAudio.Update();
			VrMemoryLog.Update();
			VrQuality.Update();
			VrAutoTune.Update();
			VrScale.UpdateInsideHeight();

			if (m_vrToggle.GetKeyDown() && GameSettings.MODIFIER_KEY.GetKey())
			{
				if (!Core.IsVrEnabled && !Core.IsVrInstalled())
				{
					// VR is not enabled in the game files yet; offer to do that
					VrInstaller.ShowPrompt();
				}
				else
				{
					KerbalVR.Core.SetVrRunningDesired(!KerbalVR.Core.IsVrRunning);
				}
			}
		}

		private void OnGameSceneLoadRequested(GameScenes data)
		{
			if (InteractionSystem.Instance != null)
			{
				InteractionSystem.Instance.transform.SetParent(null, false);
				GameObject.DontDestroyOnLoad(InteractionSystem.Instance);
			}

		}

		public void OnApplicationQuit()
		{
			// some of the other mods save their settings on exit; make sure they see their normal values
			VrQuality.SetVrRunning(false);
		}

		public void OnDestroy()
		{
			GameEvents.onLevelWasLoaded.Remove(OnLevelWasLoaded);
			if (PSystemManager.Instance != null)
			{
				PSystemManager.Instance.OnPSystemReady.Remove(OnPSystemReady);
			}
		}

		public void OnLevelWasLoaded(GameScenes gameScene)
		{
			Utils.Log($"OnLevelWasLoaded: {gameScene}");

			if (gameScene == GameScenes.PSYSTEM)
			{
				KerbalVR.Core.InitSystems();
			}

			if (KerbalVR.Core.IsVrEnabled)
			{
				if (gameScene == GameScenes.PSYSTEM)
				{
					Valve.VR.SteamVR_Settings.instance.trackingSpace = Valve.VR.ETrackingUniverseOrigin.TrackingUniverseSeated;
					Valve.VR.SteamVR_Settings.instance.lockPhysicsUpdateRateToRenderFrequency = false;

					PSystemManager.Instance.OnPSystemReady.Add(OnPSystemReady);
				}

				KerbalVR.Core.SetVrRunningDesired(Core.IsVrRunning && Scene.SceneSupportsVR(gameScene));

				VrModSwitches.OnSceneLoaded();

				if (Core.IsVrRunning)
				{
					// the game re-applies its own graphics settings on scene changes
					VrQuality.SetVrRunning(true);
					VrQuality.ReapplySoon();
				}
			}
		}
		private void OnPSystemReady()
		{
			Utils.Log("OnPSystemReady");

			GameObject.Find("UIMainCamera").GetComponent<Camera>().stereoTargetEye = StereoTargetEyeMask.None;
			GameObject.Find("UIVectorCamera").GetComponent<Camera>().stereoTargetEye = StereoTargetEyeMask.None;

			Core.InitHeadsetState();
		}

		[HarmonyPatch(typeof(CameraManager), "Update")]
		class CameraManagerPatch
		{
			public static bool Prefix()
			{
				if (m_vrToggle.GetKeyDown() && GameSettings.MODIFIER_KEY.GetKey())
				{
					return false;
				}
				return true;
			}
		}

		[HarmonyPatch(typeof(PSystemManager), nameof(PSystemManager.SetupScaledSpace))]
		class PSystemManagerPatch
		{
			public static void Postfix()
			{
				if (KerbalVR.Core.IsVrEnabled)
				{
					Camera scaledCamera = ScaledCamera.Instance.cam;
					Camera galaxyCamera = ScaledCamera.Instance.galaxyCamera;

					// fudge the scaled camera
					var scaledCameraAnchor = CameraUtils.CreateVRAnchor(scaledCamera);
					scaledCameraAnchor.transform.localScale = Vector3.one * ScaledSpace.InverseScaleFactor;
					var dummyListener = scaledCameraAnchor.AddComponent<AudioListener>(); // PlanetariumCamera.Awake requires an audiolistener
					var dummyCamera = scaledCameraAnchor.AddComponent<Camera>(); // PlanetariumCamera.Deactivate requires a camera object
					PlanetariumCamera._fetch = CameraUtils.MoveComponent<PlanetariumCamera>(scaledCamera.gameObject, scaledCameraAnchor);
					PSystemManager.Instance.scaledSpaceCamera = PlanetariumCamera.fetch;
					Component.DestroyImmediate(dummyListener);
					dummyCamera.enabled = false;

					PlanetariumCamera.camRef = scaledCamera;
					var scaledCameraDriver = CameraUtils.MoveComponent<ScaledCamera>(scaledCamera.gameObject, scaledCameraAnchor);

					// disable position tracking on the galaxy camera
					var galaxyCameraAnchor = CameraUtils.CreateVRAnchor(galaxyCamera);
					galaxyCameraAnchor.transform.localScale = Vector3.zero;
					var followRot = CameraUtils.MoveComponent<FollowRot>(galaxyCamera.gameObject, galaxyCameraAnchor);
					followRot.tgt = scaledCameraAnchor.transform;
				}
			}
		}
	}
	
}