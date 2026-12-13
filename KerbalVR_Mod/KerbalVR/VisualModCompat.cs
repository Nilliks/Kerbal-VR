using HarmonyLib;
using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace KerbalVR
{
	/// <summary>
	/// Small fixes for other visual mods that misbehave when rendering in VR.
	/// These are applied by name through reflection so that none of the mods are required.
	/// </summary>
	static class VisualModCompat
	{
		public static void PatchAll(Harmony harmony)
		{
			PatchScattererNullCommandBufferRemoval(harmony);
			VrModSwitches.PatchScattererGodrays(harmony);
			RealWindowsStereo.Patch(harmony);
		}

		// Scatterer 0.908's raymarched godrays renderer tries to remove a command buffer that was never created
		// for the camera being rendered when in VR.  That throws (and logs a stack trace) for every camera every frame.
		// Removing a null buffer is a no-op, so just skip the call.
		static void PatchScattererNullCommandBufferRemoval(Harmony harmony)
		{
			try
			{
				Type type = AccessTools.TypeByName("Scatterer.OrderedAfterForwardOpaqueCommandBuffer");
				if (type == null) return;

				var prefix = new HarmonyMethod(AccessTools.Method(typeof(VisualModCompat), nameof(SkipIfCommandBufferNull)));
				int patched = 0;

				foreach (MethodInfo method in AccessTools.GetDeclaredMethods(type))
				{
					if (method.Name != "RemoveCommandBuffer") continue;

					harmony.Patch(method, prefix: prefix);
					patched++;
				}

				Utils.Log($"Patched {patched} Scatterer RemoveCommandBuffer methods");
			}
			catch (Exception e)
			{
				Utils.LogError("Failed to patch Scatterer: " + e);
			}
		}

		static bool SkipIfCommandBufferNull(object[] __args)
		{
			for (int i = 0; i < __args.Length; i++)
			{
				// note this has to handle both "no object" and a destroyed/unassigned reference
				if (__args[i] == null) return false;
			}
			return true;
		}
	}

	/// <summary>
	/// Graphics settings that are swapped in while VR is running and restored when it stops.
	/// VR renders the whole scene twice at headset resolution, so settings that are fine on a monitor can be far too expensive.
	/// </summary>
	static class VrQuality
	{
		// configurable from the KerbalVRConfig node in settings.cfg; a negative value means "leave this setting alone"
		public static int vrAntiAliasing = 0;
		public static int vrPixelLightCount = 8;
		public static float vrRenderScale = 1.0f;
		public static float vrShadowDistanceScale = 1.0f;

		// Texture detail while VR is on: -1 same as outside VR, 0 full, 1 half size, 2 quarter, 3 eighth.
		// Half-size textures take a quarter of the graphics memory, which is what VR needs room for.
		public static int vrTextureLimit = 1;
		static bool textureLimitApplied;
		static int savedTextureLimit;
		static float textureLimitAppliedAt;

		/// <summary>
		/// Separate from the rest because it is done just before the VR device starts, so that the memory is
		/// free by the time the headset pictures are allocated.
		/// </summary>
		public static void ApplyTextureLimit(bool vr)
		{
			if (vr)
			{
				if (!textureLimitApplied)
				{
					savedTextureLimit = QualitySettings.masterTextureLimit;
					textureLimitApplied = true;
					Utils.Log($"VR texture detail: the game is at masterTextureLimit {savedTextureLimit} (its own setting is {GameSettings.TEXTURE_QUALITY}), VR setting is {vrTextureLimit}");
					textureLimitAppliedAt = Time.realtimeSinceStartup;
				}

				int target = vrTextureLimit < 0 ? savedTextureLimit : Mathf.Max(savedTextureLimit, Mathf.Min(vrTextureLimit, 3));
				if (QualitySettings.masterTextureLimit != target)
				{
					Utils.Log($"VR texture detail: masterTextureLimit {QualitySettings.masterTextureLimit} -> {target}");
					QualitySettings.masterTextureLimit = target;
				}
			}
			else if (textureLimitApplied)
			{
				textureLimitApplied = false;
				if (QualitySettings.masterTextureLimit != savedTextureLimit)
				{
					Utils.Log($"VR texture detail restored: masterTextureLimit {QualitySettings.masterTextureLimit} -> {savedTextureLimit}");
					QualitySettings.masterTextureLimit = savedTextureLimit;
				}
			}
		}

		// automatic resolution: lowers the eye resolution when the frame rate falls below the target, and raises it
		// again (up to vrRenderScale) when there is headroom
		public static bool vrAutoResolution = false;
		public static float vrTargetFps = 45.0f;
		public static float vrMinRenderScale = 0.5f;

		const float AutoSampleSeconds = 3.0f;
		const float AutoRaiseAfterSeconds = 12.0f;
		static float autoScale = -1.0f;
		static float sampleTime;
		static int sampleFrames;
		static float headroomTime;
		static float reapplyAt = -1;

		/// <summary>
		/// Other mods set their cameras and effects up during the first moments of a scene, and some reset the
		/// graphics settings when a scene loads.  Call this after a scene load to apply the VR settings again shortly afterwards.
		/// </summary>
		public static void ReapplySoon()
		{
			if (applied) reapplyAt = Time.realtimeSinceStartup + 3.0f;
		}

		/// <summary>The resolution scale currently in use while VR is running.</summary>
		public static float CurrentRenderScale => vrAutoResolution && autoScale > 0 ? Mathf.Min(autoScale, vrRenderScale) : vrRenderScale;

		/// <summary>The frame rate measured over the last sample window, or 0 if not measured yet.</summary>
		public static float MeasuredFps { get; private set; }

		public static void ResetAutoResolution()
		{
			autoScale = vrRenderScale;
			sampleTime = 0;
			sampleFrames = 0;
			headroomTime = 0;
		}

		/// <summary>Called once per frame.</summary>
		public static void Update()
		{
			// VR was being started but never came up: don't leave the textures lowered
			if (textureLimitApplied && !applied && !Core.IsVrRunning && Time.realtimeSinceStartup - textureLimitAppliedAt > 30.0f)
			{
				ApplyTextureLimit(false);
			}

			if (!applied) return;

			if (reapplyAt > 0 && Time.realtimeSinceStartup >= reapplyAt)
			{
				reapplyAt = -1;
				SetVrRunning(true);
			}

			sampleTime += Time.unscaledDeltaTime;
			sampleFrames++;
			if (sampleTime < AutoSampleSeconds) return;

			MeasuredFps = sampleFrames / sampleTime;
			sampleTime = 0;
			sampleFrames = 0;

			VrModSwitches.Enforce();

			if (!vrAutoResolution || vrRenderScale <= 0) return;
			if (autoScale <= 0) autoScale = vrRenderScale;

			float minScale = Mathf.Min(vrMinRenderScale, vrRenderScale);

			if (MeasuredFps < vrTargetFps * 0.9f)
			{
				headroomTime = 0;
				if (autoScale > minScale + 0.01f)
				{
					autoScale = Mathf.Max(minScale, autoScale - 0.1f);
					ApplyRenderScale();
					Utils.Log($"Auto resolution: {MeasuredFps:0} fps is below the {vrTargetFps:0} fps target, lowering to {autoScale:0.00}");
				}
			}
			else if (MeasuredFps > vrTargetFps * 1.2f)
			{
				headroomTime += AutoSampleSeconds;
				if (headroomTime >= AutoRaiseAfterSeconds && autoScale < vrRenderScale - 0.01f)
				{
					headroomTime = 0;
					autoScale = Mathf.Min(vrRenderScale, autoScale + 0.05f);
					ApplyRenderScale();
					Utils.Log($"Auto resolution: {MeasuredFps:0} fps has headroom, raising to {autoScale:0.00}");
				}
			}
			else
			{
				headroomTime = 0;
			}
		}

		static void ApplyRenderScale()
		{
			float scale = CurrentRenderScale;
			if (scale > 0 && !Mathf.Approximately(UnityEngine.XR.XRSettings.eyeTextureResolutionScale, scale))
			{
				UnityEngine.XR.XRSettings.eyeTextureResolutionScale = scale;
			}
		}

		static bool applied;
		static int savedAntiAliasing;
		static int savedPixelLightCount;
		static float savedRenderScale;
		static float savedShadowDistance;

		public static void Load(ConfigNode node)
		{
			node.TryGetValue(nameof(vrAntiAliasing), ref vrAntiAliasing);
			node.TryGetValue(nameof(vrPixelLightCount), ref vrPixelLightCount);
			node.TryGetValue(nameof(vrRenderScale), ref vrRenderScale);
			node.TryGetValue(nameof(vrShadowDistanceScale), ref vrShadowDistanceScale);
			node.TryGetValue(nameof(vrTextureLimit), ref vrTextureLimit);
			node.TryGetValue(nameof(vrAutoResolution), ref vrAutoResolution);
			node.TryGetValue(nameof(vrTargetFps), ref vrTargetFps);
			node.TryGetValue(nameof(vrMinRenderScale), ref vrMinRenderScale);
			VrModSwitches.Load(node);
			VrScale.Load(node);
		}

		public static void SetVrRunning(bool running)
		{
			if (running)
			{
				if (!applied)
				{
					savedAntiAliasing = QualitySettings.antiAliasing;
					savedPixelLightCount = QualitySettings.pixelLightCount;
					savedRenderScale = UnityEngine.XR.XRSettings.eyeTextureResolutionScale;
					savedShadowDistance = QualitySettings.shadowDistance;
					applied = true;
					ResetAutoResolution();
				}

				// these are re-applied every time because the game resets them when it applies its own settings
				if (vrAntiAliasing >= 0) QualitySettings.antiAliasing = vrAntiAliasing;
				if (vrPixelLightCount >= 0) QualitySettings.pixelLightCount = Mathf.Min(vrPixelLightCount, savedPixelLightCount);
				ApplyRenderScale();
				ApplyTextureLimit(true);
				if (vrShadowDistanceScale > 0) QualitySettings.shadowDistance = savedShadowDistance * Mathf.Min(vrShadowDistanceScale, 1.0f);

				Utils.Log($"VR quality applied: antiAliasing {savedAntiAliasing} -> {QualitySettings.antiAliasing}, pixelLightCount {savedPixelLightCount} -> {QualitySettings.pixelLightCount}, renderScale {UnityEngine.XR.XRSettings.eyeTextureResolutionScale}, shadowDistance {savedShadowDistance} -> {QualitySettings.shadowDistance}, eye texture {UnityEngine.XR.XRSettings.eyeTextureWidth}x{UnityEngine.XR.XRSettings.eyeTextureHeight}");

				VrModSwitches.Apply(true);
			}
			else if (applied)
			{
				QualitySettings.antiAliasing = savedAntiAliasing;
				QualitySettings.pixelLightCount = savedPixelLightCount;
				UnityEngine.XR.XRSettings.eyeTextureResolutionScale = savedRenderScale;
				QualitySettings.shadowDistance = savedShadowDistance;
				ApplyTextureLimit(false);
				applied = false;
				reapplyAt = -1;

				VrModSwitches.Apply(false);

				Utils.Log("VR quality settings restored");
			}
		}
	}
}
