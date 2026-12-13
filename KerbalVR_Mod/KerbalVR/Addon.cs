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

		public void Awake()
		{
			Utils.Log("Addon Awake");
			DontDestroyOnLoad(this);

			if (XRSettings.enabled)
			{
				InitVR();
				ApplyPatches();
			}
			else if (CanStartVRLater())
			{
				// SteamVR (or the headset) wasn't ready when the game booted.  Rather than requiring a restart,
				// keep trying to bring the VR device up for as long as the game is on the loading screen.
				// Some of the patches affect part and prop loading, so they need to be in place right away.
				Utils.Log("VR was not active at startup; will keep trying to start it until loading finishes");
				ApplyPatches();
				StartCoroutine(WaitForVR());
			}
			else
			{
				Utils.Log("VR is not enabled");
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
				settingsNode.config.TryGetEnum<KeyCode>("toggleKey", ref toggleKey, toggleKey);
			}

			m_vrToggle = new KeyBinding(toggleKey);
		}

		const string OpenVRDeviceName = "OpenVR";
		const string HarmonyId = "KerbalVR";
		const float VRRetryIntervalSeconds = 5.0f;

		private static void InitVR()
		{
			Core.InitSteamVRInput();
			SteamVR.Initialize();
			HardwareUtils.Init();

			// for whatever reason, enabling VR mode during loading makes it super slow (vsync maybe?)
			XRSettings.enabled = false;
		}

		// True if Unity VR is installed (vrinstaller was run) and the player didn't explicitly ask for a non-VR session
		private static bool CanStartVRLater()
		{
			if (!XRSettings.supportedDevices.Any(device => string.Equals(device, OpenVRDeviceName, StringComparison.OrdinalIgnoreCase)))
			{
				return false;
			}

			string[] args = Environment.GetCommandLineArgs();
			for (int i = 0; i < args.Length - 1; i++)
			{
				if (string.Equals(args[i], "-vrmode", StringComparison.OrdinalIgnoreCase) &&
					string.Equals(args[i + 1], "none", StringComparison.OrdinalIgnoreCase))
				{
					return false;
				}
			}

			return true;
		}

		private IEnumerator WaitForVR()
		{
			// Everything else in the mod sets itself up when loading finishes, based on whether VR is enabled at that point.
			// So the VR device has until the end of the loading screen to show up.
			while (HighLogic.LoadedScene == GameScenes.LOADING)
			{
				XRSettings.LoadDeviceByName(OpenVRDeviceName);

				// the device is loaded at the start of the next frame
				yield return null;
				yield return null;

				if (string.Equals(XRSettings.loadedDeviceName, OpenVRDeviceName, StringComparison.OrdinalIgnoreCase))
				{
					XRSettings.enabled = true;
					yield return null;

					if (XRSettings.enabled)
					{
						Utils.Log("VR device started during loading");
						InitVR();
						break;
					}
				}

				yield return new WaitForSecondsRealtime(VRRetryIntervalSeconds);
			}

			if (!Core.IsVrEnabled)
			{
				Utils.Log("VR did not start before loading finished; continuing without VR");
				new Harmony(HarmonyId).UnpatchAll(HarmonyId);
			}
		}

		private static void ApplyPatches()
		{
			var harmony = new Harmony(HarmonyId);
			harmony.PatchAll(Assembly.GetExecutingAssembly());
			CameraFOVPatch.PatchAll(harmony);
		}

		public void LateUpdate()
		{
			if (m_vrToggle.GetKeyDown() && GameSettings.MODIFIER_KEY.GetKey())
			{
				KerbalVR.Core.SetVrRunningDesired(!KerbalVR.Core.IsVrRunning);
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

		public void OnDestroy()
		{
			GameEvents.onLevelWasLoaded.Remove(OnLevelWasLoaded);
			PSystemManager.Instance.OnPSystemReady.Remove(OnPSystemReady);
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