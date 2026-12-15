using KSP.UI;
using System;
using System.Collections;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.XR;
using Valve.VR;

namespace KerbalVR
{
	public static class Core
	{
		/// <summary>
		/// Whether or not VR mode is currently running.  This changes based on the current scene, whether the headset is on, or with a manual toggle.
		/// </summary>
		public static bool IsVrRunning { get; private set; }
		/// <summary>
		/// Whether or not the game was launched with VR mode enabled.  This never changes until the game is restarted.
		/// </summary>
		public static bool IsVrEnabled { get; private set; }

		private static SteamVR_Action_Boolean headsetOnAction;
		private static bool isHeadsetOn; // if the headset-on action is bound, whether or not the headset is on the head.  If it's not bound (perhaps the hardware doesn't support it), then always true
		private static bool vrRunningDesired; // whether or not the game wants VR running, e.g. based on the current scene or manual toggle

		public static void InitSystems()
		{
			//// initialize KerbalVR GameObjects
			//GameObject kvrConfiguration = new GameObject("KVR_Configuration");
			//kvrConfiguration.AddComponent<KerbalVR.Configuration>();
			//Configuration kvrConfigurationComponent = Configuration.Instance; // init the singleton
			//DontDestroyOnLoad(kvrConfiguration);

			//GameObject kvrScene = new GameObject("KVR_Scene");
			//kvrScene.AddComponent<KerbalVR.Scene>();
			//Scene kvrSceneComponent = Scene.Instance; // init the singleton
			//GameObject.DontDestroyOnLoad(kvrScene);

			GameObject kvrInteractionSys = new GameObject("KVR_InteractionSystem");
			kvrInteractionSys.AddComponent<KerbalVR.InteractionSystem>();
			InteractionSystem kvrInteractionSysComponent = InteractionSystem.Instance; // init the singleton
			GameObject.DontDestroyOnLoad(kvrInteractionSys);

			// must occur before we call SetVrRunningDesired
			var uiSystem = new GameObject("VRUISystem").AddComponent<UISystem>();
		}

		/// <summary>
		/// Whether SteamVR itself has been started and initialized.  When the game is launched without SteamVR running,
		/// this stays false until the player first toggles VR mode on.
		/// </summary>
		public static bool IsVrInitialized { get; private set; }

		/// <summary>
		/// If true, don't try to start SteamVR unless it reports that a headset is connected.  Starting SteamVR
		/// without a headset makes it show errors.  Can be turned off in settings.cfg if the check is wrong for some hardware.
		/// </summary>
		public static bool requireHeadsetPresent = true;

		const string OpenVRDeviceName = "OpenVR";
		const float HeadsetWaitSeconds = 120.0f;
		private static bool isStartingVr;

		/// <summary>
		/// True if vrinstaller has been run, i.e. Unity is able to load the OpenVR device.
		/// </summary>
		public static bool IsVrInstalled()
		{
			foreach (string device in XRSettings.supportedDevices)
			{
				if (string.Equals(device, OpenVRDeviceName, StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// Sets up everything that does not need SteamVR to be running.  After this the input actions exist
		/// (and report default values) so the rest of the mod can hook itself up as usual.
		/// </summary>
		public static void PreInitVR()
		{
			IsVrEnabled = true;
			SteamVR_Actions.PreInitialize();
			InstallSteamVrQuitHandling();
		}

		/// <summary>
		/// Connects to the SteamVR runtime.  Unity's OpenVR device must already be loaded and enabled.
		/// </summary>
		public static bool InitVRRuntime()
		{
			try
			{
				SteamVR_Input.IdentifyActionsFile();
				// after a reconnect every action handle has to be fetched again from the new SteamVR
				SteamVR_Input.Initialize(hasConnectedBefore);

				// Components created before SteamVR was up may have asked for it already and failed, which makes the
				// SteamVR plugin disable itself.  Setting this turns it back on and initializes it.
				SteamVR.enabled = true;

				if (SteamVR.instance == null)
				{
					throw new Exception($"SteamVR failed to initialize.  SteamVR.InitializedState: {SteamVR.initializedState}");
				}

				if (!hasConnectedBefore)
				{
					HardwareUtils.Init();
				}
			}
			catch (Exception e)
			{
				Utils.LogError($"VR initialization failed.  SteamVR.InitializedState: {SteamVR.initializedState}");
				Debug.LogException(e);

				if (!isStartingVr)
				{
					// failed while the game was booting: behave as if VR wasn't installed
					IsVrEnabled = false;
				}
				return false;
			}

			if (hasConnectedBefore)
			{
				// make SteamVR hear about the action sets again
				SetActionSetActive("default", false);
				SetActionSetActive("flight", false);
			}
			SetActionSetActive("default", true);
			//ActivateActionSet("editor");
			SetActionSetActive("flight", true);
			//ActivateActionSet("EVA");

			IsVrInitialized = true;
			hasConnectedBefore = true;
			return true;
		}

		private static bool hasConnectedBefore;
		private static bool steamVrQuitPending;
		private static float blockQuitUntil = -1.0f;
		private static float nextEventPollTime;
		private static bool quitGuardInstalled;

		static bool IsOpenVrDeviceLoaded()
		{
			return string.Equals(XRSettings.loadedDeviceName, OpenVRDeviceName, StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		/// Hooks up what keeps the game alive when SteamVR is closed.  Safe to call before SteamVR is running.
		/// </summary>
		public static void InstallSteamVrQuitHandling()
		{
			SteamVR_Behaviour.quitHandler = OnSteamVrQuit;
			if (!quitGuardInstalled)
			{
				quitGuardInstalled = true;
				Application.wantsToQuit += OnWantsToQuit;
			}
		}

		// SteamVR asks every program that uses it to close when it shuts down.  The stock behaviour is to close the game.
		private static void OnSteamVrQuit(VREvent_t vrEvent)
		{
			if (steamVrQuitPending) return;
			steamVrQuitPending = true;
			blockQuitUntil = Time.realtimeSinceStartup + 15.0f;
			Utils.Log("SteamVR is closing: switching the game back to the monitor instead of closing it");
			try
			{
				// tells SteamVR we heard it, which gives a little more time before it gives up on us
				var system = OpenVR.System;
				if (system != null) system.AcknowledgeQuit_Exiting();
			}
			catch (Exception e)
			{
				Utils.LogError("AcknowledgeQuit_Exiting failed: " + e.Message);
			}
		}

		private static bool OnWantsToQuit()
		{
			if (Time.realtimeSinceStartup < blockQuitUntil)
			{
				Utils.Log("Ignored a request to close the game that arrived right after SteamVR closed");
				return false;
			}
			return true;
		}

		/// <summary>
		/// Called every frame.  Watches for SteamVR closing while the game is on the monitor (nothing else reads
		/// SteamVR's messages then), and finishes a pending disconnect.
		/// </summary>
		public static void UpdateConnection()
		{
			if (!IsVrEnabled) return;

			if (!steamVrQuitPending && IsVrInitialized && !SteamVR.active && Time.realtimeSinceStartup >= nextEventPollTime)
			{
				nextEventPollTime = Time.realtimeSinceStartup + 0.25f;
				try
				{
					if (IsOpenVrDeviceLoaded())
					{
						var system = OpenVR.System;
						if (system != null)
						{
							var vrEvent = new VREvent_t();
							uint size = (uint)Marshal.SizeOf(typeof(VREvent_t));
							for (int i = 0; i < 64 && system.PollNextEvent(ref vrEvent, size); i++)
							{
								if ((EVREventType)vrEvent.eventType == EVREventType.VREvent_Quit)
								{
									OnSteamVrQuit(vrEvent);
									break;
								}
							}
						}
					}
				}
				catch (Exception e)
				{
					Utils.LogError("Reading SteamVR messages failed: " + e.Message);
				}
			}

			if (steamVrQuitPending)
			{
				steamVrQuitPending = false;
				DisconnectVr();
				ShowMessage("SteamVR was closed.  The game is back on the monitor; switch VR on again when SteamVR is ready.", 10.0f);
			}
		}

		/// <summary>
		/// Switches the game to the monitor and lets go of SteamVR completely, as if VR had never been started in this
		/// session.  The next time VR is switched on it starts from scratch.
		/// </summary>
		public static bool DisconnectVr()
		{
			if (isStartingVr)
			{
				// the start-up routine sees this and stops by itself
				vrRunningDesired = false;
				Utils.Log("VR is still starting; it was told to stop");
				return false;
			}

			try
			{
				vrRunningDesired = false;
				UpdateVrRunning();
			}
			catch (Exception e)
			{
				Utils.LogError("Switching VR off before disconnecting failed: " + e);
				IsVrRunning = false;
				// make sure the 2D settings and the menus still come back
				try { VrQuality.SetVrRunning(false); } catch (Exception e2) { Utils.LogError(e2.ToString()); }
				try { UISystem.Instance.VRRunningChanged(false); } catch (Exception e2) { Utils.LogError(e2.ToString()); }
			}

			IsVrInitialized = false;
			try
			{
				SteamVR.enabled = false;
				SteamVR_Input.MarkUninitialized();
				if (IsOpenVrDeviceLoaded())
				{
					XRSettings.enabled = false;
					XRSettings.LoadDeviceByName("None");
				}
				Utils.Log("Disconnected from SteamVR");
			}
			catch (Exception e)
			{
				Utils.LogError("Disconnecting from SteamVR failed: " + e);
			}
			return true;
		}

		/// <summary>
		/// Full restart of the VR connection, for when the headset went to sleep or SteamVR lost it.
		/// </summary>
		public static void RestartVr()
		{
			if (!IsVrEnabled || isStartingVr || isRestartingVr) return;
			FirstPersonKerbalAddon.Instance.StartCoroutine(RestartVrRoutine());
		}

		private static bool isRestartingVr;
		public static bool IsVrBusy => isStartingVr || isRestartingVr;

		private static IEnumerator RestartVrRoutine()
		{
			isRestartingVr = true;
			try
			{
				ShowMessage("Restarting VR...");
				DisconnectVr();
				// the VR device is unloaded at the start of the next frame; give SteamVR a moment to notice
				yield return new WaitForSecondsRealtime(3.0f);
			}
			finally
			{
				isRestartingVr = false;
			}
			SetVrRunningDesired(true);
		}

		private static void ShowMessage(string message, float duration = 8.0f)
		{
			Utils.Log(message);
			if (ScreenMessages.Instance != null)
			{
				ScreenMessages.PostScreenMessage("[KerbalVR] " + message, duration, ScreenMessageStyle.UPPER_CENTER);
			}
		}

		/// <summary>
		/// Starts SteamVR on demand, the first time VR mode is requested in a session where it wasn't running at boot.
		/// </summary>
		private static IEnumerator StartVrDeferred()
		{
			isStartingVr = true;

			try
			{
				if (requireHeadsetPresent && !OpenVR.IsHmdPresent())
				{
					ShowMessage("Waiting for your headset.  Turn it on and connect it to SteamVR (for example, open Steam Link on the headset).", 15.0f);

					float giveUpTime = Time.realtimeSinceStartup + HeadsetWaitSeconds;
					while (!OpenVR.IsHmdPresent())
					{
						if (!vrRunningDesired)
						{
							ShowMessage("Cancelled starting VR.");
							yield break;
						}
						if (Time.realtimeSinceStartup > giveUpTime)
						{
							ShowMessage("No headset was found.  Connect it and toggle VR again.");
							vrRunningDesired = false;
							yield break;
						}
						yield return new WaitForSecondsRealtime(1.0f);
					}
				}

				ShowMessage("Starting SteamVR...");

				if (!string.Equals(XRSettings.loadedDeviceName, OpenVRDeviceName, StringComparison.OrdinalIgnoreCase))
				{
					VrMemoryLog.Begin();
					// make room in graphics memory before the headset pictures are created
					VrQuality.ApplyTextureLimit(true);
					XRSettings.LoadDeviceByName(OpenVRDeviceName);

					// the device is loaded at the start of the next frame
					yield return null;
					yield return null;
				}

				if (!string.Equals(XRSettings.loadedDeviceName, OpenVRDeviceName, StringComparison.OrdinalIgnoreCase))
				{
					ShowMessage("SteamVR could not be started.  Check that SteamVR is installed and your headset is connected, then toggle VR again.");
					vrRunningDesired = false;
					yield break;
				}

				XRSettings.enabled = true;
				yield return null;

				if (!XRSettings.enabled || !InitVRRuntime())
				{
					XRSettings.enabled = false;
					ShowMessage("SteamVR started but KerbalVR could not connect to it.  See KSP.log for details.");
					vrRunningDesired = false;
					yield break;
				}

				// SteamVR is up but we haven't switched the game into VR mode yet; UpdateVrRunning does that below
				XRSettings.enabled = false;
				SteamVR.settings.trackingSpace = ETrackingUniverseOrigin.TrackingUniverseSeated;
				SteamVR.settings.lockPhysicsUpdateRateToRenderFrequency = false;
				InitHeadsetState();
			}
			finally
			{
				isStartingVr = false;
			}

			UpdateVrRunning();
		}

		private static void UpdateVrRunning()
		{
			bool running = vrRunningDesired;

			if (IsVrEnabled && running && !IsVrInitialized)
			{
				if (!isStartingVr)
				{
					FirstPersonKerbalAddon.Instance.StartCoroutine(StartVrDeferred());
				}
				return;
			}

			if (IsVrEnabled && running != IsVrRunning)
			{
				if (running)
				{
					// on the first start the "before" reading was already taken ahead of loading the VR device, and this call does nothing
					VrMemoryLog.Begin();
					VrQuality.ApplyTextureLimit(true);
				}
				XRSettings.enabled = running;
				Valve.VR.SteamVR.enabled = running;
				Valve.VR.SteamVR_Behaviour.instance.enabled = running;
				KerbalVR.InteractionSystem.Instance.enabled = running;

				if (KerbalVR.InteractionSystem.Instance.LeftHand != null)
				{
					KerbalVR.InteractionSystem.Instance.LeftHand.enabled = running;
					KerbalVR.InteractionSystem.Instance.RightHand.enabled = running;
				}

				IsVrRunning = running;
				VrQuality.SetVrRunning(running);

				if (running)
				{
					ResetVRPosition();
					if (InternalCamera.Instance)
					{
						InternalCamera.Instance.ResetCamera();
					}
				}

				UISystem.Instance.VRRunningChanged(running);
			}
		}

		public static void SetVrRunningDesired(bool running)
		{
			vrRunningDesired = running;
			UpdateVrRunning();
		}

		public static void SetActionSetActive(string actionSetName, bool active)
		{
			SteamVR_ActionSet actionSet = SteamVR_Input.GetActionSet(actionSetName, false, true);
			if (actionSet != null)
			{
				if (active)
				{
					actionSet.Activate(SteamVR_Input_Sources.Any);
				}
				else
				{
					actionSet.Deactivate(SteamVR_Input_Sources.Any);
				}
			}
			else
			{
				Utils.LogError("Action Set '" + actionSetName + "' does not exist");
			}
		}

		public static void ResetVRPosition()
		{
			if (SteamVR.active)
			{
				// seated mode means the transform of the Unity Camera is the nominal eye position for the VR headset
				// in standing mode the transform needs to be at ground level
				SteamVR.settings.trackingSpace = ETrackingUniverseOrigin.TrackingUniverseSeated;

				var chaperone = OpenVR.Chaperone;
				if (chaperone != null)
					chaperone.ResetZeroPose(SteamVR.settings.trackingSpace);
			}
		}

		private static bool headsetStateInitialized;

		internal static void InitHeadsetState()
		{
			// the headset action can only be read once SteamVR is running; when VR is started on demand this is called again then
			if (IsVrEnabled && IsVrInitialized && !headsetStateInitialized)
			{
				headsetStateInitialized = true;
				headsetOnAction = SteamVR_Input.GetBooleanAction("HeadsetOnHead");
				headsetOnAction.onChange += OnChangeHeadsetOnAction;
				isHeadsetOn = headsetOnAction.GetState(SteamVR_Input_Sources.Head) || !headsetOnAction.activeBinding; // for some reason activeBinding is false at startup
			}
		}

		private static void OnChangeHeadsetOnAction(SteamVR_Action_Boolean fromAction, SteamVR_Input_Sources fromSource, bool newState)
		{
			if (!newState)
			{
				vrRunningDesired = false;
			}
			if (newState && HighLogic.LoadedSceneIsFlight)
			{
				vrRunningDesired = true;
			}
			UpdateVrRunning();
			// TODO: fix camera orientations
		}
	}
}

#if false

namespace KerbalVR
{
	/// <summary>
	/// The entry point for the KerbalVR plugin. This mod should
	/// start up once, when the game starts.
	/// </summary>
	[KSPAddon(KSPAddon.Startup.Instantly, true)]
	public class Core : MonoBehaviour
	{
		// this function allows importing DLLs from a given path
		[DllImport("kernel32.dll", SetLastError = true)]
		protected static extern bool SetDllDirectory(string lpPathName);


		#region Types
		public enum OpenVrState
		{
			Uninitialized,
			Initializing,
			Initialized,
			InitFailed,
		}
		#endregion


		#region Properties
		/// <summary>
		/// Returns true if VR is currently enabled. Enabled
		/// does not necessarily mean VR is currently running, only
		/// that the user allowing VR to be activated.
		/// Set to true to enable VR; false to disable VR.
		/// </summary>
		public static bool IsVrEnabled { get; set; } = false;

		/// <summary>
		/// Returns true if VR is currently running, i.e. tracking devices
		/// and rendering images to the headset.
		/// </summary>
		public static bool IsVrRunning { get; private set; } = false;

		public static TrackedDevicePose_t[] GamePoses { get; private set; } = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];

		public static bool IsOpenVrReady
		{
			get
			{
				return openVrState == OpenVrState.Initialized;
			}
		}

		#endregion


		#region Private Members
		// keep track of when the HMD is rendering images
		protected static OpenVrState openVrState = OpenVrState.Uninitialized;
		protected static bool vrIsRunningPrev = false;
		protected static DateTime openVrInitLastAttempt;

		// store the tracked device poses
		protected static TrackedDevicePose_t[] devicePoses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
		protected static TrackedDevicePose_t[] renderPoses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
		#endregion


		/// <summary>
		/// Initialize the KerbalVR-related GameObjects, singleton classes, and initialize OpenVR.
		/// </summary>
		protected void Awake()
		{
			// set the location of the native plugin DLLs
			//SetDllDirectory(Globals.EXTERNAL_DLL_PATH);

			InitSystems();

			// for whatever reason, enabling VR mode during loading makes it super slow
			XRSettings.enabled = false;

			// initialize OpenVR immediately if allowed in config
			if (KerbalVR.Configuration.Instance.InitOpenVrAtStartup)
			{
				TryInitializeOpenVr();
			}

			// add an event triggered when game scene changes
			GameEvents.onGameSceneLoadRequested.Add(OnGameSceneLoadRequested);

			// don't destroy this object when switching scenes
			DontDestroyOnLoad(this);

			// ensure various settings to minimize latency
			Application.targetFrameRate = -1;
			Application.runInBackground = true; // don't require companion window focus
			QualitySettings.maxQueuedFrames = -1;
			QualitySettings.vSyncCount = 0; // this applies to the companion window
		}

		/// <summary>
		/// Start is called before the first frame update, to queue up the plugin renderer coroutine.
		/// </summary>
		IEnumerator Start()
		{
			yield return StartCoroutine("CallPluginAtEndOfFrames");
		}

		/// <summary>
		/// The plugin renderer coroutine which must run after all Cameras have rendered,
		/// then issues a callback to the native renderer, so that the native code runs on
		/// Unity's renderer thread.
		/// </summary>
		IEnumerator CallPluginAtEndOfFrames()
		{
			while (true)
			{
				// wait until all frame rendering is done
				yield return new WaitForEndOfFrame();

				/*
                // if VR is active, issue the render callback
                if (IsVrRunning) {
                    // need to obtain the latest poses for tracked devices. there seems to be two
                    // methods, and the latter looks/feels better than the other. I should note
                    // here that this function (CallPluginAtEndOfFrames) runs at a faster rate
                    // than LateUpdate. getting the pose data in LateUpdate results in unpleasant
                    // stuttering of the rendered images in the headset.

                    //
                    // (1) method: use this predicted photons stuff
                    //

                    // get latest device poses, emit an event to indicate devices have been updated
                    // float secondsToPhotons = Utils.CalculatePredictedSecondsToPhotons();
                    // OpenVR.System.GetDeviceToAbsoluteTrackingPose(Scene.Instance.TrackingSpace, 0f, devicePoses);

                    //
                    // (2) method: get the latest poses
                    //
                    EVRCompositorError vrCompositorError = OpenVR.Compositor.GetLastPoses(renderPoses, GamePoses);
                    if (vrCompositorError != EVRCompositorError.None) {
                        Debug.LogError("GetLastPoses error: " + vrCompositorError.ToString());
                        IsVrEnabled = false;
                    }

                    // the "0" currently does nothing on the native plugin code,
                    // so this can actually just be any int.
                    GL.IssuePluginEvent(GetRenderEventFunc(), 0);
                }
				*/
			}
		}

		/// <summary>
		/// Overrides the OnDestroy method, called when plugin is destroyed.
		/// </summary>
		protected void OnDestroy()
		{
			Utils.Log(KerbalVR.Globals.KERBALVR_NAME + " is shutting down...");
			CloseVr();
		}


		/// <summary>
		/// On Update, dispatch OpenVR events, retrieve tracked device poses.
		/// </summary>
		protected void LateUpdate()
		{
			// debug hooks
			if (Input.GetKeyDown(KeyCode.Y))
			{
				// Utils.PrintAllCameras();
				// Utils.PrintAllGameObjects();
			}

			// process the state of OpenVR
			ProcessOpenVrState();

			// dispatch any OpenVR events
			DispatchOpenVrEvents();

			// check if we are running the HMD
			IsVrRunning = (openVrState == OpenVrState.Initialized) && IsVrEnabled;

			if (IsVrRunning)
			{
				// we've just started VR
				if (!vrIsRunningPrev)
				{
					Utils.Log("VR is now turned on");
					ResetInitialHmdPosition();
				}
			}

			// update controllers input logic
			SteamVR_Input.Update();

			// VR has been deactivated
			if (!IsVrRunning && vrIsRunningPrev)
			{
				Utils.Log("VR is now turned off");
			}

			// emit an update if the running status changed
			if (IsVrRunning != vrIsRunningPrev)
			{
				vrIsRunningPrev = IsVrRunning;
				KerbalVR.Events.HmdStatusUpdated.Send(IsVrRunning);
			}
		}

		/// <summary>
		/// Dispatch other miscellaneous OpenVR-specific events.
		/// </summary>
		protected void DispatchOpenVrEvents()
		{
			if (IsOpenVrReady)
			{
				var vrEvent = new VREvent_t();
				var size = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(VREvent_t));
				for (int i = 0; i < 64; i++)
				{
					if (!OpenVR.System.PollNextEvent(ref vrEvent, size))
						break;

					switch ((EVREventType)vrEvent.eventType)
					{
						case EVREventType.VREvent_InputFocusCaptured: // another app has taken focus (likely dashboard)
							if (vrEvent.data.process.oldPid == 0)
							{
								SteamVR_Events.InputFocus.Send(false);
							}
							break;
						case EVREventType.VREvent_InputFocusReleased: // that app has released input focus
							if (vrEvent.data.process.pid == 0)
							{
								SteamVR_Events.InputFocus.Send(true);
							}
							break;
						case EVREventType.VREvent_ShowRenderModels:
							SteamVR_Events.HideRenderModels.Send(false);
							break;
						case EVREventType.VREvent_HideRenderModels:
							SteamVR_Events.HideRenderModels.Send(true);
							break;
						default:
							SteamVR_Events.System((EVREventType)vrEvent.eventType).Send(vrEvent);
							break;
					}
				}
			}
		}

		/// <summary>
		/// State machine which re-attempts to initialize OpenVR periodically if it fails.
		/// </summary>
		protected static void ProcessOpenVrState()
		{
			switch (openVrState)
			{
				case OpenVrState.Uninitialized:
					if (IsVrEnabled)
					{
						openVrState = OpenVrState.Initializing;
					}
					break;

				case OpenVrState.Initializing:
					TryInitializeOpenVr();
					break;

				case OpenVrState.InitFailed:
					if (DateTime.Now.Subtract(openVrInitLastAttempt).TotalSeconds > 10)
					{
						openVrState = OpenVrState.Uninitialized;
					}
					break;
			}
		}

		protected static void TryInitializeOpenVr()
		{
			openVrInitLastAttempt = DateTime.Now;
			try
			{
				InitializeOpenVr();
				openVrState = OpenVrState.Initialized;
				Utils.Log("Initialized OpenVR");

			}
			catch (Exception e)
			{
				openVrState = OpenVrState.InitFailed;
				Utils.LogError("InitializeOpenVr failed with error: " + e);
				IsVrEnabled = false;
			}
		}

		/// <summary>
		/// An event called when the game is switching scenes.
		/// </summary>
		/// <param name="scene">The scene being switched into</param>
		protected void OnGameSceneLoadRequested(GameScenes scene)
		{
			if (scene != GameScenes.LOADING)
			{
				XRSettings.enabled = true;

				GameObject.Find("UIMainCamera").GetComponent<Camera>().stereoTargetEye = StereoTargetEyeMask.None;
				GameObject.Find("UIVectorCamera").GetComponent<Camera>().stereoTargetEye = StereoTargetEyeMask.None;
			}
		}

		/// <summary>
		/// Initialize VR using OpenVR API calls. Throws an exception on error.
		/// </summary>
		protected static void InitializeOpenVr()
		{
			// return if OpenVR has already been initialized
			if (openVrState == OpenVrState.Initialized)
			{
				return;
			}

			// check if HMD is connected on the system
			if (!OpenVR.IsHmdPresent())
			{
				throw new InvalidOperationException("HMD not found on this system");
			}

			// check if SteamVR runtime is installed
			if (!OpenVR.IsRuntimeInstalled())
			{
				throw new InvalidOperationException("SteamVR runtime not found on this system");
			}

			// initialize OpenVR
			EVRInitError initErrorCode = EVRInitError.None;
			OpenVR.Init(ref initErrorCode, EVRApplicationType.VRApplication_Scene);
			if (initErrorCode != EVRInitError.None)
			{
				throw new Exception("OpenVR error: " + OpenVR.GetStringForHmdError(initErrorCode));
			}

			// reset "seated position" and capture initial position. this means you should hold the HMD in
			// the position you would like to consider "seated", before running this code.
			ResetInitialHmdPosition();

#if false
            // get HMD render target size
            uint renderTextureWidth = 0;
            uint renderTextureHeight = 0;
            OpenVR.System.GetRecommendedRenderTargetSize(ref renderTextureWidth, ref renderTextureHeight);
            Utils.Log("HMD texture size per eye: " + renderTextureWidth + " x " + renderTextureHeight);

            // check the graphics device
            switch (SystemInfo.graphicsDeviceType) {
                case UnityEngine.Rendering.GraphicsDeviceType.Direct3D11:
                    // at the moment, only Direct3D11 is working with Kerbal Space Program
                    break;
                default:
                    throw new InvalidOperationException(SystemInfo.graphicsDeviceType.ToString() + " is not supported");
            }

            // initialize render textures (for displaying on HMD)
            for (int i = 0; i < 2; i++) {
                HmdEyeRenderTexture[i] = new RenderTexture((int)renderTextureWidth, (int)renderTextureHeight, 24, RenderTextureFormat.ARGB32);
                HmdEyeRenderTexture[i].Create();

                /**
                 * texture rendering bounds:
                 * uMin = 0f
                 * uMax = 1f
                 * vMin = 1f   flip the vertical coord for some reason (I think it's a D3D11 thing)
                 * vMax = 0f
                 */

                // send the textures to the native renderer plugin
                SetTextureFromUnity(i, HmdEyeRenderTexture[i].GetNativeTexturePtr(), 0f, 1f, 1f, 0f);
            }
#endif

			InitSteamVRInput();
		}

		/// <summary>
		/// Sets the tracking space for the HMD
		/// </summary>
		public static void SetHmdTrackingSpace(ETrackingUniverseOrigin origin)
		{
			if (openVrState == OpenVrState.Initialized)
			{
				OpenVR.Compositor.SetTrackingSpace(origin);
			}
		}

		/// <summary>
		/// Sets the current real-world position of the HMD as the seated origin.
		/// </summary>
		public static void ResetInitialHmdPosition()
		{
			if (openVrState == OpenVrState.Initialized)
			{
				OpenVR.System.ResetSeatedZeroPose();
			}
		}

		/// <summary>
		/// Shuts down the OpenVR API.
		/// </summary>
		protected void CloseVr()
		{
			IsVrEnabled = false;
			OpenVR.Shutdown();
			openVrState = OpenVrState.Uninitialized;
		}

	} // class Core
} // namespace KerbalVR

#endif