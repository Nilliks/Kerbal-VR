using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace KerbalVR
{
	/// <summary>
	/// On a spacewalk the game only shows the few part menu items marked as usable from outside.  With vrEvaPartMenus
	/// the kerbal gets the items of the craft's own menu as well, on parts within reach.  What the game shows by itself
	/// always stays.
	/// Known risks, not handled here: the items were written for the craft being flown, so a module that looks at
	/// FlightGlobals.ActiveVessel finds the kerbal instead (control points, science and crew transfers, mod windows).
	/// </summary>
	internal static class EvaPartMenus
	{
		// KerbalVRConfig node in settings.cfg
		public const int Stock = 0, Safe = 1, Everything = 2;
		public static int vrEvaPartMenus = Safe;
		public static readonly string[] Labels =
		{
			"As the game does it",
			"Your craft's full menus, no staging/engines/decouplers",
			"Your craft's full menus, everything",
		};

		const float Reach = 5.0f; // metres from the kerbal to the part

		// left out in Safe: modules whose every button and slider is left out (part of the class name, lower case) ...
		static readonly string[] RiskyModules =
		{
			"engine", "rcs", "decoupl", "separat", "chute", "fairing", "jettison", "clamp", "firework", "testsubject",
			"warhead", "weapon", "missile", "hover", "airpark",
		};
		// ... and buttons and sliders of any module (part of the name in the code or on the button, lower case)
		static readonly string[] RiskyNames =
		{
			"stage", "staging", "decouple", "undock", "detach", "separate", "release", "setloose", "jettison", "chute",
			"ignite", "ignition", "launch", "throttle", "thrust", "detonate", "explode", "destruct", "abort",
		};
		static readonly Dictionary<System.Type, bool> s_riskyTypes = new Dictionary<System.Type, bool>();

		static Part s_part;
		static int s_partFrame = -1;
		static bool s_partInReach;

		/// <summary>The kerbal is outside and this part is one of the player's own craft's, within reach.</summary>
		static bool InReach(Part part)
		{
			if (vrEvaPartMenus == Stock || part == null || !Core.IsVrRunning || !HighLogic.LoadedSceneIsFlight) return false;
			// asked for every item of a menu, every frame
			if (s_partFrame == Time.frameCount && ReferenceEquals(s_part, part)) return s_partInReach;
			s_part = part;
			s_partFrame = Time.frameCount;
			s_partInReach = FindInReach(part);
			return s_partInReach;
		}

		static bool FindInReach(Part part)
		{
			Vessel kerbal = FlightGlobals.ActiveVessel, craft = part.vessel;
			if (kerbal == null || !kerbal.isEVA || craft == null || craft == kerbal || !craft.loaded || craft.isEVA) return false;
			if (craft.DiscoveryInfo == null || craft.DiscoveryInfo.Level != DiscoveryLevels.Owned) return false;
			switch (craft.vesselType)
			{
				case VesselType.Debris:
				case VesselType.SpaceObject:
				case VesselType.Unknown:
				case VesselType.Flag:
					return false;
			}
			Vector3 from = kerbal.transform.position;
			float distance = (part.transform.position - from).sqrMagnitude;
			// the middle of a long tank can be far from its skin
			if (part.collider != null) distance = Mathf.Min(distance, part.collider.bounds.SqrDistance(from));
			return distance < Reach * Reach;
		}

		static bool Contains(string text, string[] words)
		{
			if (string.IsNullOrEmpty(text)) return false;
			foreach (string word in words)
			{
				if (text.IndexOf(word, System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
			}
			return false;
		}

		static bool Risky(PartModule module, string name, string shownName)
		{
			if (Contains(name, RiskyNames) || Contains(shownName, RiskyNames)) return true;
			if (module == null) return false;
			System.Type type = module.GetType();
			if (!s_riskyTypes.TryGetValue(type, out bool risky))
			{
				risky = module is IEngineStatus || module is ModuleRCS || module is ModuleDecouplerBase || module is ModuleParachute;
				for (System.Type t = type; !risky && t != null && t != typeof(PartModule); t = t.BaseType) risky = Contains(t.Name, RiskyModules);
				s_riskyTypes[type] = risky;
			}
			return risky;
		}

		/// <summary>An item of the craft's own menu that the game leaves out because the kerbal is being flown.</summary>
		public static bool Allows(BaseEvent item, Part part)
		{
			if (item == null || !item.guiActive || !item.active || item.EventIsDisabledByVariant) return false;
			if (item.advancedTweakable && !GameSettings.ADVANCED_TWEAKABLES) return false;
			if (!InReach(part)) return false;
			return vrEvaPartMenus == Everything || !Risky(item.listParent != null ? item.listParent.module : null, item.name, item.guiName);
		}

		public static bool Allows(BaseField item, Part part)
		{
			if (item == null || !item.guiActive) return false;
			if (item.advancedTweakable && !GameSettings.ADVANCED_TWEAKABLES) return false;
			if (!InReach(part)) return false;
			// a plain reading is harmless whatever it is of
			if (vrEvaPartMenus == Everything || item.uiControlFlight == null || item.uiControlFlight is UI_Label) return true;
			return !Risky(item.host as PartModule, item.name, item.guiName);
		}

		// one line in the log each time a menu is opened with items added
		public static int Added;
		static readonly Dictionary<int, int> s_seen = new Dictionary<int, int>(); // menu -> the frame it was last filled in

		public static void Filled(UIPartActionWindow window)
		{
			if (Added == 0 || window == null || window.part == null) return;
			int id = window.GetInstanceID();
			bool open = s_seen.TryGetValue(id, out int frame) && Time.frameCount - frame < 120;
			if (!open && s_seen.Count > 50) s_seen.Clear();
			s_seen[id] = Time.frameCount;
			if (!open) Utils.Log($"Part menu of {window.part.name} widened for the spacewalk: {Added} items added (vrEvaPartMenus = {vrEvaPartMenus})");
		}
	}

	[HarmonyPatch(typeof(UIPartActionWindow), nameof(UIPartActionWindow.CreatePartList))]
	class EvaPartMenus_CreatePartList_Patch
	{
		static void Prefix() { EvaPartMenus.Added = 0; }
		static void Postfix(UIPartActionWindow __instance) { EvaPartMenus.Filled(__instance); }
	}

	[HarmonyPatch(typeof(UIPartActionWindow), nameof(UIPartActionWindow.CanActivateField))]
	class EvaPartMenus_CanActivateField_Patch
	{
		static void Postfix(BaseField fld, Part p, UI_Scene scene, ref bool __result)
		{
			if (__result || scene != UI_Scene.Flight || !EvaPartMenus.Allows(fld, p)) return;
			EvaPartMenus.Added++;
			__result = true;
		}
	}

	// The craft doesn't have to have control (a pod is without it once its only kerbal has climbed out): the kerbal is there.
	[HarmonyPatch(typeof(UIPartActionWindow), nameof(UIPartActionWindow.CanActivateEvent))]
	class EvaPartMenus_CanActivateEvent_Patch
	{
		static void Postfix(BaseEvent evt, Part p, UI_Scene scene, ref bool __result)
		{
			if (__result || scene != UI_Scene.Flight || !EvaPartMenus.Allows(evt, p)) return;
			// the locks the game goes by for things done from outside, and for items that need full control
			if (!InputLockManager.IsUnlocked(ControlTypes.ACTIONS_EXTERNAL)) return;
			if (evt.requireFullControl && !InputLockManager.IsUnlocked(ControlTypes.TWEAKABLES_FULLONLY)) return;
			EvaPartMenus.Added++;
			__result = true;
		}
	}

	// Every frame the game throws out the items that no longer belong, by a check of their own.  Without these two an
	// added item would be thrown out and made again each frame, and could never be clicked.
	[HarmonyPatch(typeof(UIPartActionFieldItem), nameof(UIPartActionFieldItem.IsItemValid))]
	class EvaPartMenus_FieldItemValid_Patch
	{
		static void Postfix(UIPartActionFieldItem __instance, ref bool __result)
		{
			if (__result || __instance.Scene != UI_Scene.Flight || !EvaPartMenus.Allows(__instance.Field, __instance.Part)) return;
			__result = __instance.Part.State != PartStates.DEAD && (!__instance.IsModule || (__instance.PartModule != null && __instance.PartModule.isEnabled));
		}
	}

	[HarmonyPatch(typeof(UIPartActionEventItem), nameof(UIPartActionEventItem.IsItemValid))]
	class EvaPartMenus_EventItemValid_Patch
	{
		static void Postfix(UIPartActionEventItem __instance, ref bool __result)
		{
			if (__result || __instance.Scene != UI_Scene.Flight || !EvaPartMenus.Allows(__instance.Evt, __instance.Part)) return;
			__result = __instance.Part.State != PartStates.DEAD && (!__instance.IsModule || (__instance.PartModule != null && __instance.PartModule.isEnabled));
		}
	}
}
