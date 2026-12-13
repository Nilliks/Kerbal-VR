using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace KerbalVR
{
	/// <summary>
	/// Lowers the cost of other visual mods while VR is running, and puts everything back when it stops.
	/// Everything here goes through reflection (none of the mods are required) and every step is isolated,
	/// so that a mod changing its internals can only break its own switch.
	/// </summary>
	static class VrModSwitches
	{
		// --- settings (KerbalVRConfig node in settings.cfg) ---
		public static bool vrDisableRealWindows = true;     // RealWindows drawing in VR from the outside view crashes the game (2026-12-13), so off unless chosen
		public static bool vrRealWindowsStereo = true;      // draw RealWindows once per eye (see RealWindowsStereo)
		public static bool vrResetAudio = false;            // restart the game's sound output shortly after VR starts
		public static bool vrDisableTufx = false;
		// Temporal anti-aliasing blends each frame with the one before.  Scatterer's has no working two-eye path and
		// leaves a faint copy of the scene that follows the head; TUFX's depends on motion vectors Scatterer replaces.
		public static bool vrDisableScattererTaa = true;
		public static bool vrDisableTufxTaa = true;
		public static bool vrDisableGodrays = true;
		public static bool vrDisableSunflare = true;
		public static bool vrLowOcean = false;
		public static bool vrDisableReflectionUpdates = true;
		public static bool vrDisableSSR = true;
		public static int vrCloudUpscaling = -1;           // -1: same as outside VR; otherwise index into EVE's TemporalUpscaling (6 = x9, 8 = x16, 9 = x32)
		public static float vrParallaxMaxTessellation = -1; // -1: same as outside VR
		public static float vrParallaxScatterRange = 1.0f;  // multiplier on top of the normal range; 1: unchanged
		public static bool vrDisableParallaxScaledShadows = false;
		public static bool vrDisableEveShadows = false;   // EVE's cloud and eclipse shadows on the ground: a suspect for the faint ghost image in VR

		public static readonly string[] boolSettingNames =
		{
			nameof(vrDisableRealWindows), nameof(vrRealWindowsStereo), nameof(vrResetAudio), nameof(vrDisableTufx), nameof(vrDisableScattererTaa), nameof(vrDisableTufxTaa), nameof(vrDisableGodrays), nameof(vrDisableSunflare), nameof(vrLowOcean),
			nameof(vrDisableReflectionUpdates), nameof(vrDisableSSR), nameof(vrDisableParallaxScaledShadows), nameof(vrDisableEveShadows),
		};

		public static void Load(ConfigNode node)
		{
			foreach (string name in boolSettingNames)
			{
				FieldInfo field = typeof(VrModSwitches).GetField(name);
				bool value = (bool)field.GetValue(null);
				if (node.TryGetValue(name, ref value)) field.SetValue(null, value);
			}
			node.TryGetValue(nameof(vrCloudUpscaling), ref vrCloudUpscaling);
			node.TryGetValue(nameof(vrParallaxMaxTessellation), ref vrParallaxMaxTessellation);
			node.TryGetValue(nameof(vrParallaxScatterRange), ref vrParallaxScatterRange);
		}

		// --- state ---
		static bool vrOn;
		static bool rebuiltForStereo;

		static bool realWindowsOff;
		static bool realWindowsSwitchedOffByUs;
		static object realWindowsSavedStartEnabled;
		static bool tufxOff;
		static bool godraysOff;
		static bool sunflareOff;
		static bool oceanLow;
		static bool reflectionsOff;
		static bool ssrOff;
		static object cloudSavedUpscaling;
		static bool cloudUpscalingChanged;
		static object parallaxSavedTessellation;
		static object parallaxSavedScatterRange;
		static bool parallaxScaledShadowsOff;

		/// <summary>
		/// Called when VR starts or stops, and again whenever the settings change or a scene has loaded while VR is on.
		/// Every step looks at the current state, so calling this repeatedly is fine.
		/// </summary>
		public static void Apply(bool running)
		{
			bool changed = running != vrOn;
			vrOn = running;

			if (changed)
			{
				Step("RealWindows stereo", () => RealWindowsStereo.OnVrChanged(running));
				if (running) VrAudio.ScheduleReset();
			}
			Step("World and hand scale", VrScale.Apply);
			Step("RealWindows", () => RealWindows(running && (vrDisableRealWindows || RealWindowsStereo.Failed)));
			Step("TUFX", () => Tufx(running && vrDisableTufx));
			Step("TUFX anti-aliasing", () => TufxTaa(running && vrDisableTufxTaa));
			Step("Scatterer anti-aliasing", () => ScattererTaa(running && vrDisableScattererTaa));
			Step("Scatterer godrays", () => Godrays(running && vrDisableGodrays));
			Step("Scatterer sunflare", () => Sunflare(running && vrDisableSunflare));
			Step("Scatterer ocean", () => Ocean(running && vrLowOcean));
			Step("Reflection probe", () => ReflectionProbe(running && vrDisableReflectionUpdates));
			Step("Deferred SSR", () => DeferredSSR(running && vrDisableSSR));
			Step("Parallax", () => Parallax(running));
			Step("EVE clouds", () => Clouds(running, changed));
			Step("EVE shadows", () => EveShadows(running && vrDisableEveShadows));

			if (running && changed && !rebuiltForStereo)
			{
				// Scatterer decides whether to create its right-eye resources when each planet is set up.  If that happened
				// before the VR device was loaded (VR was started on demand) they are missing, so rebuild them once.
				rebuiltForStereo = true;
				Step("Scatterer stereo rebuild", ScattererRebuildBodies);

				// the rebuilt planets come back with everything switched on, so go over them again once they exist
				VrQuality.ReapplySoon();
			}
		}

		/// <summary>
		/// Things that are rebuilt by their own mods on a scene change come back in their normal state.
		/// </summary>
		public static void OnSceneLoaded()
		{
			oceanLow = false;
			RealWindowsStereo.OnSceneLoaded();
		}

		static void Step(string name, Action action)
		{
			try
			{
				action();
			}
			catch (Exception e)
			{
				Utils.LogError($"VR switch for {name} failed: {e}");
			}
		}

		static Type FindType(string name)
		{
			return AccessTools.TypeByName(name);
		}

		static void SetBehavioursEnabled(Type type, bool enabled)
		{
			foreach (UnityEngine.Object obj in Resources.FindObjectsOfTypeAll(type))
			{
				if (obj is Behaviour behaviour && behaviour.gameObject.scene.IsValid())
				{
					behaviour.enabled = enabled;
				}
			}
		}

		// ---------------- RealWindows ----------------

		static void RealWindows(bool off)
		{
			Type settingsType = FindType("RealWindows.RWSettings");
			Type flightType = FindType("RealWindows.RealWindowsFlight");
			if (settingsType == null || flightType == null) return;

			Traverse startEnabled = Traverse.Create(settingsType).Field("startEnabled");

			if (off)
			{
				if (!realWindowsOff)
				{
					realWindowsSavedStartEnabled = startEnabled.GetValue();
					realWindowsOff = true;
				}
				startEnabled.SetValue(false);

				UnityEngine.Object instance = UnityEngine.Object.FindObjectOfType(flightType);
				if (instance != null)
				{
					Traverse flight = Traverse.Create(instance);
					if (flight.Field("ok").GetValue<bool>() && flight.Field("pipeline").GetValue() != null && flight.Field("switchedOn").GetValue<bool>())
					{
						flight.Field("switchedOn").SetValue(false);
						flight.Method("SwitchOff").GetValue();
						realWindowsSwitchedOffByUs = true;
						Utils.Log("RealWindows switched off for VR");
					}
				}
			}
			else if (realWindowsOff)
			{
				realWindowsOff = false;
				startEnabled.SetValue(realWindowsSavedStartEnabled);

				UnityEngine.Object instance = UnityEngine.Object.FindObjectOfType(flightType);
				bool switchedOffByUs = realWindowsSwitchedOffByUs;
				realWindowsSwitchedOffByUs = false;

				// don't turn it on if the player had switched it off themselves before VR started
				if (instance != null && switchedOffByUs)
				{
					Traverse.Create(instance).Field("switchedOn").SetValue(true);
					Utils.Log("RealWindows switched back on");
				}
			}
		}

		// ---------------- TUFX ----------------

		static void Tufx(bool off)
		{
			if (off == tufxOff && !off) return;

			Type layerType = FindType("UnityEngine.Rendering.PostProcessing.PostProcessLayer");
			if (layerType == null) return;

			if (off)
			{
				tufxOff = true;
				SetBehavioursEnabled(layerType, false);
			}
			else
			{
				tufxOff = false;
				SetBehavioursEnabled(layerType, true);

				Type loaderType = FindType("TUFX.TexturesUnlimitedFXLoader");
				object loader = loaderType == null ? null : Traverse.Create(loaderType).Field("INSTANCE").GetValue();
				if (loader != null)
				{
					Traverse.Create(loader).Method("RefreshCameras").GetValue();
				}
				Utils.Log("TUFX switched back on");
			}
		}

		// TUFX puts its profile back on scene loads and camera changes, so this is also called every few seconds while VR is on
		const int TufxTemporalAntialiasing = 3;
		const int TufxFastApproximateAntialiasing = 1;
		static readonly Dictionary<UnityEngine.Object, object> tufxSavedAntialiasing = new Dictionary<UnityEngine.Object, object>();

		static void TufxTaa(bool off)
		{
			if (!off && tufxSavedAntialiasing.Count == 0) return;

			Type layerType = FindType("UnityEngine.Rendering.PostProcessing.PostProcessLayer");
			FieldInfo modeField = layerType == null ? null : AccessTools.Field(layerType, "antialiasingMode");
			if (modeField == null) return;

			if (off)
			{
				foreach (UnityEngine.Object layer in Resources.FindObjectsOfTypeAll(layerType))
				{
					object mode = modeField.GetValue(layer);
					if (Convert.ToInt32(mode) != TufxTemporalAntialiasing) continue;

					if (!tufxSavedAntialiasing.ContainsKey(layer)) tufxSavedAntialiasing[layer] = mode;
					modeField.SetValue(layer, Enum.ToObject(modeField.FieldType, TufxFastApproximateAntialiasing));
					Utils.Log($"TUFX temporal anti-aliasing replaced by FXAA on {layer.name} for VR");
				}
			}
			else
			{
				foreach (var pair in tufxSavedAntialiasing)
				{
					if (pair.Key != null) modeField.SetValue(pair.Key, pair.Value);
				}
				tufxSavedAntialiasing.Clear();
				Utils.Log("TUFX anti-aliasing restored");
			}
		}

		/// <summary>Called every few seconds while VR is on, for things other mods put back by themselves.</summary>
		public static void Enforce()
		{
			if (!vrOn) return;
			Step("TUFX anti-aliasing", () => TufxTaa(vrDisableTufxTaa));
			Step("Scatterer anti-aliasing", () => ScattererTaa(vrDisableScattererTaa));
			Step("EVE shadows", () => EveShadows(vrDisableEveShadows));
			Step("EVE cloud buffers", CloudsFollowEyeSize);
		}

		// ---------------- Scatterer ----------------

		static bool scattererTaaOff;

		// The components are switched off rather than Scatterer's setting changed, because Scatterer saves its settings
		// to its own config file on every scene change.  It adds a new one to the cockpit camera on camera changes, so
		// this is repeated every few seconds while VR is on.
		static void ScattererTaa(bool off)
		{
			if (!off && !scattererTaaOff) return;

			Type type = FindType("Scatterer.TemporalAntiAliasing");
			if (type == null) return;

			if (off && !scattererTaaOff) Utils.Log("Scatterer temporal anti-aliasing switched off for VR");
			if (!off) Utils.Log("Scatterer temporal anti-aliasing restored");

			scattererTaaOff = off;
			SetBehavioursEnabled(type, !off);
		}

		static object ScattererInstance()
		{
			Type type = FindType("Scatterer.Scatterer");
			if (type == null) return null;
			object instance = Traverse.Create(type).Property("Instance").GetValue();
			if (instance is UnityEngine.Object unityObject && unityObject == null) return null;
			return instance;
		}

		static void Godrays(bool off)
		{
			if (off == godraysOff && !off) return;

			Type type = FindType("Scatterer.RaymarchedGodraysRenderer");
			if (type == null) return;

			godraysOff = off;
			SetBehavioursEnabled(type, !off);
			if (off)
			{
				Shader.SetGlobalTexture("_godrayDepthTexture", Texture2D.blackTexture);
			}
		}

		static void Sunflare(bool off)
		{
			if (off == sunflareOff && !off) return;

			object scatterer = ScattererInstance();
			if (scatterer == null) return;

			object manager = Traverse.Create(scatterer).Field("sunflareManager").GetValue();
			if (manager == null) return;

			if (!(Traverse.Create(manager).Field("scattererSunFlares").GetValue() is IDictionary flares)) return;

			sunflareOff = off;
			foreach (object flare in flares.Values)
			{
				if (flare == null) continue;
				var gameObject = Traverse.Create(flare).Field("sunflareGameObject").GetValue() as GameObject;
				if (gameObject != null) gameObject.SetActive(!off);
			}
		}

		static readonly string[] oceanBoolFields = { "oceanCaustics", "oceanLightRays", "oceanFoam" };

		static void Ocean(bool low)
		{
			if (low == oceanLow) return;

			object scatterer = ScattererInstance();
			if (scatterer == null) return;

			object settings = Traverse.Create(scatterer).Field("mainSettings").GetValue();
			if (settings == null) return;
			if (!Traverse.Create(settings).Field("useOceanShaders").GetValue<bool>()) return;

			oceanLow = low;

			if (low)
			{
				// Scatterer writes its settings back to disk when they differ from what it loaded, so only change them
				// for as long as it takes to rebuild the ocean, then put them straight back.
				Traverse settingsTraverse = Traverse.Create(settings);
				var saved = new Dictionary<string, object>();
				try
				{
					foreach (string name in oceanBoolFields)
					{
						saved[name] = settingsTraverse.Field(name).GetValue();
						settingsTraverse.Field(name).SetValue(false);
					}
					saved["m_fourierGridSize"] = settingsTraverse.Field("m_fourierGridSize").GetValue();
					int gridSize = Convert.ToInt32(saved["m_fourierGridSize"]);
					if (gridSize > 128)
					{
						settingsTraverse.Field("m_fourierGridSize").SetValue(Convert.ChangeType(128, saved["m_fourierGridSize"].GetType()));
					}

					Traverse.Create(scatterer).Method("OnRenderTexturesLost").GetValue();
				}
				finally
				{
					foreach (var pair in saved)
					{
						settingsTraverse.Field(pair.Key).SetValue(pair.Value);
					}
				}
				Utils.Log("Scatterer ocean rebuilt at low quality for VR");
			}
			else
			{
				Traverse.Create(scatterer).Method("OnRenderTexturesLost").GetValue();
				Utils.Log("Scatterer ocean rebuilt at normal quality");
			}
		}

		static void ScattererRebuildBodies()
		{
			object scatterer = ScattererInstance();
			if (scatterer == null) return;

			Type managerType = FindType("Scatterer.ScattererCelestialBodiesManager");
			if (managerType == null) return;

			foreach (FieldInfo field in scatterer.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
			{
				if (!managerType.IsAssignableFrom(field.FieldType)) continue;

				object manager = field.GetValue(scatterer);
				if (manager == null) continue;

				Traverse.Create(manager).Method("Cleanup").GetValue();
				Utils.Log("Scatterer planets rebuilt for stereo rendering");
				return;
			}
		}

		// ---------------- stock reflection probe ----------------

		static void ReflectionProbe(bool off)
		{
			if (off == reflectionsOff && !off) return;
			if (FlightCamera.fetch == null) return;

			var probe = Traverse.Create(FlightCamera.fetch).Field("reflectionProbe").GetValue() as Behaviour;
			if (probe == null) return;

			reflectionsOff = off;
			probe.enabled = !off;
		}

		// ---------------- Deferred ----------------

		static void DeferredSSR(bool off)
		{
			if (off == ssrOff && !off) return;

			Type type = FindType("Deferred.ScreenSpaceReflections");
			if (type == null) return;

			ssrOff = off;
			SetBehavioursEnabled(type, !off);
			if (off)
			{
				Shader.SetGlobalInt("useSSROnCurrentCamera", 0);
			}
		}

		// ---------------- Parallax Continued ----------------

		static object GetStructField(object owner, string structName, string fieldName, out object boxedStruct, out FieldInfo structField, out FieldInfo valueField)
		{
			structField = AccessTools.Field(owner.GetType(), structName);
			boxedStruct = structField?.GetValue(owner);
			valueField = boxedStruct == null ? null : AccessTools.Field(boxedStruct.GetType(), fieldName);
			return valueField?.GetValue(boxedStruct);
		}

		static void SetStructField(object owner, object boxedStruct, FieldInfo structField, FieldInfo valueField, object value)
		{
			valueField.SetValue(boxedStruct, Convert.ChangeType(value, valueField.FieldType));
			structField.SetValue(owner, boxedStruct);
		}

		static void Parallax(bool running)
		{
			Type loaderType = FindType("Parallax.ConfigLoader");
			Type menuType = FindType("Parallax.ToolbarMenu");
			if (loaderType == null || menuType == null) return;

			object settings = Traverse.Create(loaderType).Field("parallaxGlobalSettings").GetValue();
			if (settings == null) return;

			// tessellation (cheap to change)
			{
				object current = GetStructField(settings, "terrainGlobalSettings", "maxTessellation", out object box, out FieldInfo structField, out FieldInfo valueField);
				if (current != null)
				{
					bool want = running && vrParallaxMaxTessellation > 0;
					object normal = parallaxSavedTessellation ?? current;
					float target = want ? Mathf.Min(vrParallaxMaxTessellation, Convert.ToSingle(normal)) : Convert.ToSingle(normal);

					if (want && parallaxSavedTessellation == null) parallaxSavedTessellation = current;
					if (!want) parallaxSavedTessellation = null;

					if (!Mathf.Approximately(Convert.ToSingle(current), target))
					{
						SetStructField(settings, box, structField, valueField, target);
						Traverse.Create(menuType).Method("UpdateTerrainMaterials").GetValue();
						Utils.Log($"Parallax max tessellation set to {target}");
					}
				}
			}

			// scatter range (rebuilds the terrain, which causes a hitch)
			{
				object current = GetStructField(settings, "scatterGlobalSettings", "rangeMultiplier", out object box, out FieldInfo structField, out FieldInfo valueField);
				if (current != null)
				{
					bool want = running && vrParallaxScatterRange > 0 && vrParallaxScatterRange < 0.999f;
					object normal = parallaxSavedScatterRange ?? current;
					float target = want ? Convert.ToSingle(normal) * vrParallaxScatterRange : Convert.ToSingle(normal);

					if (want && parallaxSavedScatterRange == null) parallaxSavedScatterRange = current;
					if (!want) parallaxSavedScatterRange = null;

					if (!Mathf.Approximately(Convert.ToSingle(current), target))
					{
						SetStructField(settings, box, structField, valueField, target);
						if (HighLogic.LoadedSceneIsFlight && FlightGlobals.currentMainBody != null && FlightGlobals.currentMainBody.pqsController != null)
						{
							Traverse.Create(menuType).Method("UpdateScatterSettings").GetValue();
						}
						Utils.Log($"Parallax scatter range multiplier set to {target}");
					}
				}
			}

			// scaled space (from orbit) raymarched shadows
			{
				// the renderer lives for the whole session, so go by its own state rather than ours
				bool off = running && vrDisableParallaxScaledShadows;
				Type rendererType = FindType("Parallax.Scaled_System.RaymarchedShadowsRenderer");
				var renderer = rendererType == null ? null : Traverse.Create(rendererType).Field("Instance").GetValue() as Behaviour;

				if (renderer != null)
				{
					if (off && renderer.enabled)
					{
						Traverse.Create(renderer).Method("Disable").GetValue();
						parallaxScaledShadowsOff = true;
					}
					else if (!off && parallaxScaledShadowsOff)
					{
						// only turn it back on if we were the ones who turned it off
						parallaxScaledShadowsOff = false;
						if (!renderer.enabled)
						{
							Traverse.Create(renderer).Method("Enable").GetValue();
						}
					}
				}
			}
		}

		// ---------------- EVE volumetric clouds ----------------

		static void Clouds(bool running, bool vrChanged)
		{
			Type qualityType = FindType("Atmosphere.RaymarchedCloudsQualityManager");
			Type rendererType = FindType("Atmosphere.DeferredRaymarchedVolumetricCloudsRenderer");
			if (qualityType == null || rendererType == null) return;

			bool needReinit = vrChanged; // its per-eye buffers are only set up for the mode that was active when it initialized

			Traverse upscaling = Traverse.Create(qualityType).Field("temporalUpscaling");
			object current = upscaling.GetValue();
			if (current != null)
			{
				bool want = running && vrCloudUpscaling >= 0;
				if (want && !cloudUpscalingChanged)
				{
					cloudSavedUpscaling = current;
					cloudUpscalingChanged = true;
				}

				object target = want ? Enum.ToObject(current.GetType(), vrCloudUpscaling) : (cloudUpscalingChanged ? cloudSavedUpscaling : current);
				if (!want) cloudUpscalingChanged = false;

				if (!Equals(current, target))
				{
					upscaling.SetValue(target);
					needReinit = true;
					Utils.Log($"EVE cloud upscaling set to {target}");
				}
			}

			if (needReinit)
			{
				Traverse.Create(rendererType).Method("ReinitAll").GetValue();
				cloudEyeWidth = UnityEngine.XR.XRSettings.eyeTextureWidth;
				cloudEyeHeight = UnityEngine.XR.XRSettings.eyeTextureHeight;
			}
		}

		static int cloudEyeWidth, cloudEyeHeight;

		// The clouds keep last frame's picture at the size the eye picture had when they were set up, and never resize
		// it.  The eye picture changes size after VR starts (SteamVR's resolution arrives a few seconds late, and the
		// resolution settings change it), so set the clouds up again whenever it does.
		static void CloudsFollowEyeSize()
		{
			int width = UnityEngine.XR.XRSettings.eyeTextureWidth, height = UnityEngine.XR.XRSettings.eyeTextureHeight;
			if (width <= 0 || (width == cloudEyeWidth && height == cloudEyeHeight)) return;

			Type rendererType = FindType("Atmosphere.DeferredRaymarchedVolumetricCloudsRenderer");
			if (rendererType == null) return;
			Utils.Log($"EVE clouds set up again for the eye picture size {width}x{height} (was {cloudEyeWidth}x{cloudEyeHeight})");
			cloudEyeWidth = width;
			cloudEyeHeight = height;
			Traverse.Create(rendererType).Method("ReinitAll").GetValue();
		}

		// ---------------- EVE shadows on the ground ----------------

		static bool eveShadowsOff;

		// EVE draws the shadows of clouds (and eclipses) onto the ground as a full-screen layer on each camera.  It is
		// only switched off, never changed, and EVE saves nothing about it.  EVE adds one to new cameras, so this is
		// repeated every few seconds while VR is on.
		static void EveShadows(bool off)
		{
			if (!off && !eveShadowsOff) return;
			Type type = FindType("Atmosphere.ScreenSpaceShadowsRenderer");
			if (type == null) return;

			if (off && !eveShadowsOff) Utils.Log("EVE cloud shadows on the ground switched off for VR");
			if (!off) Utils.Log("EVE cloud shadows on the ground restored");
			eveShadowsOff = off;
			SetBehavioursEnabled(type, !off);
		}
	}
}
