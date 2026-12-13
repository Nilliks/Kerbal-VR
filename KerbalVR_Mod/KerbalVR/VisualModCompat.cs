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
				}

				// these are re-applied every time because the game resets them when it applies its own settings
				if (vrAntiAliasing >= 0) QualitySettings.antiAliasing = vrAntiAliasing;
				if (vrPixelLightCount >= 0) QualitySettings.pixelLightCount = Mathf.Min(vrPixelLightCount, savedPixelLightCount);
				if (vrRenderScale > 0 && !Mathf.Approximately(UnityEngine.XR.XRSettings.eyeTextureResolutionScale, vrRenderScale))
				{
					UnityEngine.XR.XRSettings.eyeTextureResolutionScale = vrRenderScale;
				}
				if (vrShadowDistanceScale > 0) QualitySettings.shadowDistance = savedShadowDistance * Mathf.Min(vrShadowDistanceScale, 1.0f);

				Utils.Log($"VR quality applied: antiAliasing {savedAntiAliasing} -> {QualitySettings.antiAliasing}, pixelLightCount {savedPixelLightCount} -> {QualitySettings.pixelLightCount}, renderScale {UnityEngine.XR.XRSettings.eyeTextureResolutionScale}, shadowDistance {savedShadowDistance} -> {QualitySettings.shadowDistance}, eye texture {UnityEngine.XR.XRSettings.eyeTextureWidth}x{UnityEngine.XR.XRSettings.eyeTextureHeight}");
			}
			else if (applied)
			{
				QualitySettings.antiAliasing = savedAntiAliasing;
				QualitySettings.pixelLightCount = savedPixelLightCount;
				UnityEngine.XR.XRSettings.eyeTextureResolutionScale = savedRenderScale;
				QualitySettings.shadowDistance = savedShadowDistance;
				applied = false;

				Utils.Log("VR quality settings restored");
			}
		}
	}
}
