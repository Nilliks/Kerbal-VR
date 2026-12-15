using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalVR
{
	/// <summary>
	/// One-press tuning of the VR-only graphics settings.  It measures the frame rate where you are standing and, while
	/// it is below the target, turns the settings down one step at a time, cheapest loss of looks first, measuring again
	/// after each step.  It stops as soon as the target is met.  Only KerbalVR's own VR settings are touched, and
	/// "Undo" puts back exactly what was there before.
	/// </summary>
	static class VrAutoTune
	{
		public static readonly float[] Targets = { 36f, 45f, 60f, 72f, 90f };
		public static readonly string[] TargetLabels = { "36", "45", "60", "72", "90" };
		public static int targetIndex = 1;

		public static bool Running { get; private set; }
		public static bool CanUndo => snapshot != null && !Running;

		public static string Status { get; private set; } = string.Empty;

		const float SettleSeconds = 4.0f;   // changing the resolution or the clouds takes a moment to settle
		const float MeasureSeconds = 3.0f;

		class Step
		{
			public string name;
			public Func<bool> needed;   // false: already at or below this step, skip it
			public Action apply;
		}

		class Snapshot
		{
			public float renderScale, shadowDistance, tessellation;
			public int cloudUpscaling;
			public bool autoResolution, godrays, tufxTaa, scattererTaa, tufx;
		}

		static List<Step> steps;
		static int nextStep;
		static Snapshot snapshot;
		static float phaseEnds, measureStart, target, firstFps, lastFps;
		static int measureFrames, stepsTaken;
		static bool measuring, dirty;

		/// <summary>True once after settings were changed, so the settings window knows to save them.</summary>
		public static bool ConsumeDirty()
		{
			bool was = dirty;
			dirty = false;
			return was;
		}

		static List<Step> BuildSteps()
		{
			var list = new List<Step>();
			Action<string, Func<bool>, Action> add = (name, needed, apply) => list.Add(new Step { name = name, needed = needed, apply = apply });

			add("godrays off", () => !VrModSwitches.vrDisableGodrays, () => VrModSwitches.vrDisableGodrays = true);
			add("temporal anti-aliasing off", () => !VrModSwitches.vrDisableTufxTaa || !VrModSwitches.vrDisableScattererTaa,
				() => { VrModSwitches.vrDisableTufxTaa = true; VrModSwitches.vrDisableScattererTaa = true; });
			add("shadow distance 50%", () => VrQuality.vrShadowDistanceScale > 0.5f, () => VrQuality.vrShadowDistanceScale = 0.5f);
			add("cloud detail lower", () => VrModSwitches.vrCloudUpscaling < 8, () => VrModSwitches.vrCloudUpscaling = 8);
			add("terrain detail 16", () => TessellationAbove(16), () => VrModSwitches.vrParallaxMaxTessellation = 16);
			add("resolution 90%", () => VrQuality.vrRenderScale > 0.9f, () => VrQuality.vrRenderScale = 0.9f);
			add("resolution 80%", () => VrQuality.vrRenderScale > 0.8f, () => VrQuality.vrRenderScale = 0.8f);
			add("terrain detail 8", () => TessellationAbove(8), () => VrModSwitches.vrParallaxMaxTessellation = 8);
			add("cloud detail lowest", () => VrModSwitches.vrCloudUpscaling < 9, () => VrModSwitches.vrCloudUpscaling = 9);
			add("resolution 70%", () => VrQuality.vrRenderScale > 0.7f, () => VrQuality.vrRenderScale = 0.7f);
			add("TUFX post-processing off", () => !VrModSwitches.vrDisableTufx, () => VrModSwitches.vrDisableTufx = true);
			add("shadow distance 25%", () => VrQuality.vrShadowDistanceScale > 0.25f, () => VrQuality.vrShadowDistanceScale = 0.25f);
			add("resolution 60%", () => VrQuality.vrRenderScale > 0.6f, () => VrQuality.vrRenderScale = 0.6f);
			add("terrain detail off", () => TessellationAbove(1), () => VrModSwitches.vrParallaxMaxTessellation = 1);
			add("resolution 50%", () => VrQuality.vrRenderScale > 0.5f, () => VrQuality.vrRenderScale = 0.5f);
			return list;
		}

		// -1 means "same as outside VR", which is as high as it goes
		static bool TessellationAbove(float value)
		{
			return VrModSwitches.vrParallaxMaxTessellation < 0 || VrModSwitches.vrParallaxMaxTessellation > value;
		}

		public static void Start()
		{
			if (Running) return;
			if (!Core.IsVrRunning)
			{
				// the menu is on the monitor and VR switches off when the headset comes off, so wait for it to be back on
				waitingForVr = true;
				waitDeadline = Time.realtimeSinceStartup + 90.0f;
				Running = true;
				Status = "Put the headset on (or switch VR on): the tuning starts by itself when VR is running.";
				return;
			}
			Begin();
		}

		static bool waitingForVr;
		static float waitDeadline;
		static string targetNote = string.Empty;

		static float HeadsetRefreshRate()
		{
			try
			{
				var system = Valve.VR.OpenVR.System;
				if (system == null) return 0;
				var error = Valve.VR.ETrackedPropertyError.TrackedProp_Success;
				float hz = system.GetFloatTrackedDeviceProperty(Valve.VR.OpenVR.k_unTrackedDeviceIndex_Hmd, Valve.VR.ETrackedDeviceProperty.Prop_DisplayFrequency_Float, ref error);
				return error == Valve.VR.ETrackedPropertyError.TrackedProp_Success ? hz : 0;
			}
			catch (Exception)
			{
				return 0;
			}
		}

		static void Begin()
		{
			waitingForVr = false;
			snapshot = new Snapshot
			{
				renderScale = VrQuality.vrRenderScale,
				shadowDistance = VrQuality.vrShadowDistanceScale,
				tessellation = VrModSwitches.vrParallaxMaxTessellation,
				cloudUpscaling = VrModSwitches.vrCloudUpscaling,
				autoResolution = VrQuality.vrAutoResolution,
				godrays = VrModSwitches.vrDisableGodrays,
				tufxTaa = VrModSwitches.vrDisableTufxTaa,
				scattererTaa = VrModSwitches.vrDisableScattererTaa,
				tufx = VrModSwitches.vrDisableTufx,
			};

			steps = BuildSteps();
			nextStep = 0;
			stepsTaken = 0;
			firstFps = lastFps = 0;
			target = Targets[Mathf.Clamp(targetIndex, 0, Targets.Length - 1)];
			Running = true;

			// no setting can take the game past what the headset shows per second
			targetNote = string.Empty;
			float refresh = HeadsetRefreshRate();
			if (refresh > 1 && target > refresh)
			{
				targetNote = $"  (This headset runs at {refresh:0} Hz, so the target is {refresh:0}, not {target:0}.)";
				target = refresh;
			}

			// the automatic resolution would change things under our feet while we measure
			if (VrQuality.vrAutoResolution)
			{
				VrQuality.vrAutoResolution = false;
				ApplySettings();
			}
			BeginMeasure("Measuring the frame rate here...");
			Utils.Log($"Automatic tuning started, target {target:0} fps");
		}

		public static void Cancel()
		{
			if (!Running) return;
			Running = false;
			if (waitingForVr)
			{
				waitingForVr = false;
				Status = "Tuning cancelled.";
				return;
			}
			Status = $"Stopped at {lastFps:0} fps after {stepsTaken} changes.  Undo puts the old settings back.";
		}

		public static void Undo()
		{
			if (snapshot == null || Running) return;
			VrQuality.vrRenderScale = snapshot.renderScale;
			VrQuality.vrShadowDistanceScale = snapshot.shadowDistance;
			VrModSwitches.vrParallaxMaxTessellation = snapshot.tessellation;
			VrModSwitches.vrCloudUpscaling = snapshot.cloudUpscaling;
			VrQuality.vrAutoResolution = snapshot.autoResolution;
			VrModSwitches.vrDisableGodrays = snapshot.godrays;
			VrModSwitches.vrDisableTufxTaa = snapshot.tufxTaa;
			VrModSwitches.vrDisableScattererTaa = snapshot.scattererTaa;
			VrModSwitches.vrDisableTufx = snapshot.tufx;
			snapshot = null;
			ApplySettings();
			Status = "The settings from before the tuning are back.";
			Utils.Log("Automatic tuning undone");
		}

		static void ApplySettings()
		{
			dirty = true;
			VrQuality.ResetAutoResolution();
			if (Core.IsVrRunning) VrQuality.SetVrRunning(true);
		}

		static void BeginMeasure(string status)
		{
			Status = status;
			measuring = false;
			phaseEnds = Time.realtimeSinceStartup + SettleSeconds;
		}

		/// <summary>Called once per frame.</summary>
		public static void Update()
		{
			if (!Running) return;

			if (waitingForVr)
			{
				if (Core.IsVrRunning) Begin();
				else if (Time.realtimeSinceStartup > waitDeadline)
				{
					waitingForVr = false;
					Running = false;
					Status = "VR did not come on, so nothing was tuned.";
				}
				return;
			}

			if (!Core.IsVrRunning)
			{
				Running = false;
				Status = "Tuning stopped because VR was switched off.";
				return;
			}

			float now = Time.realtimeSinceStartup;
			if (!measuring)
			{
				if (now < phaseEnds) return;
				measuring = true;
				measureStart = now;
				measureFrames = 0;
				return;
			}

			measureFrames++;
			if (now - measureStart < MeasureSeconds) return;

			lastFps = measureFrames / (now - measureStart);
			if (firstFps <= 0) firstFps = lastFps;
			Utils.Log($"Automatic tuning: {lastFps:0.0} fps after {stepsTaken} changes");

			// a headset holds the frame rate at fixed steps, so "just under" the target still counts
			if (lastFps >= target - 1.5f)
			{
				Finish(stepsTaken == 0
					? $"Already at {lastFps:0} fps here: nothing changed."
					: $"Done: {firstFps:0} to {lastFps:0} fps with {stepsTaken} changes.  Undo puts the old settings back." + targetNote);
				return;
			}

			while (nextStep < steps.Count && !steps[nextStep].needed()) nextStep++;
			if (nextStep >= steps.Count)
			{
				// Turning everything down bought next to nothing: the graphics settings are not what holds the frame rate
				// back here (it is the game's own work per frame: a big ship, many parts, other mods), so give the looks back.
				if (stepsTaken > 0 && lastFps < firstFps * 1.10f + 1.0f)
				{
					float was = firstFps, got = lastFps;
					Running = false;
					Undo();
					Finish($"Lowering every setting only took it from {was:0} to {got:0} fps, so the graphics settings are not what limits the frame rate here.  Your settings were put back.");
					return;
				}
				Finish($"Everything is at its lowest and it reaches {lastFps:0} fps (was {firstFps:0}).  The target of {target:0} is not reachable here." + targetNote);
				return;
			}

			Step step = steps[nextStep++];
			try
			{
				step.apply();
				stepsTaken++;
				ApplySettings();
				Utils.Log("Automatic tuning: " + step.name);
			}
			catch (Exception e)
			{
				Utils.LogError("Automatic tuning step '" + step.name + "' failed: " + e);
			}
			BeginMeasure($"{lastFps:0} fps, target {target:0}.  Trying: {step.name}...");
		}

		static void Finish(string status)
		{
			Running = false;
			Status = status;
			Utils.Log("Automatic tuning finished: " + status);
		}
	}
}
