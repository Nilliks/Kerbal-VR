using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace KerbalVR
{
	/// <summary>
	/// Keeps the tablets (flat screens pinned to a ship) in the saved game, so they are still where they were put
	/// after going outside and coming back, after switching ships, and after loading the game again.
	/// </summary>
	[KSPScenario(ScenarioCreationOptions.AddToAllGames, GameScenes.FLIGHT)]
	public class KerbalVR_WristTabletStore : ScenarioModule
	{
		public override void OnAwake()
		{
			base.OnAwake();
			KerbalVR_WristComputer.ForgetAllTablets(); // another saved game's tablets are not this one's
		}

		public override void OnLoad(ConfigNode node)
		{
			base.OnLoad(node);
			try { KerbalVR_WristComputer.LoadTablets(node); }
			catch (Exception e) { Utils.LogWarning("Wrist tablets could not be read from the saved game: " + e.Message); }
		}

		public override void OnSave(ConfigNode node)
		{
			base.OnSave(node);
			try { KerbalVR_WristComputer.SaveTablets(node); }
			catch (Exception e) { Utils.LogWarning("Wrist tablets could not be written to the saved game: " + e.Message); }
		}
	}

	public partial class KerbalVR_WristComputer
	{
		// One tablet as it is kept: which part it is fixed to (inside that part's cabin, or to its outside), where,
		// and which piece of the monitor it shows.
		class Tablet
		{
			public uint part;
			public bool inside;
			public Vector3 position, scale = Vector3.one;
			public Quaternion rotation = Quaternion.identity;
			public float pixels = 1000;
			public Vector2 centre = new Vector2(0.5f, 0.5f);
			public Panel panel; // the flat screen showing it now, if any
		}

		static readonly List<Tablet> s_tablets = new List<Tablet>();
		const int MaxKeptTablets = 40;
		float m_nextTabletSync;

		// Room for one more.  Tablets of ships that are long gone stay in the list, so the oldest that isn't showing
		// makes way when it is full.
		static bool TabletRoom()
		{
			if (s_tablets.Count < MaxKeptTablets) return true;
			int oldest = s_tablets.FindIndex(tablet => tablet.panel == null || tablet.panel.fx == null);
			if (oldest < 0) return false;
			s_tablets.RemoveAt(oldest);
			return true;
		}

		internal static void ForgetAllTablets()
		{
			s_tablets.Clear();
		}

		static string Numbers(params float[] values)
		{
			var parts = new string[values.Length];
			for (int i = 0; i < values.Length; i++) parts[i] = values[i].ToString("R", CultureInfo.InvariantCulture);
			return string.Join(",", parts);
		}

		static bool ReadNumbers(ConfigNode node, string name, int count, out float[] values)
		{
			values = new float[count];
			string text = node.GetValue(name);
			if (string.IsNullOrEmpty(text)) return false;
			string[] parts = text.Split(',');
			if (parts.Length != count) return false;
			for (int i = 0; i < count; i++)
			{
				if (!float.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out values[i])) return false;
				if (float.IsNaN(values[i]) || float.IsInfinity(values[i])) return false;
			}
			return true;
		}

		internal static void SaveTablets(ConfigNode node)
		{
			foreach (Tablet tablet in s_tablets)
			{
				ConfigNode item = node.AddNode("TABLET");
				item.AddValue("part", tablet.part.ToString(CultureInfo.InvariantCulture));
				item.AddValue("inside", tablet.inside ? "True" : "False");
				item.AddValue("position", Numbers(tablet.position.x, tablet.position.y, tablet.position.z));
				item.AddValue("rotation", Numbers(tablet.rotation.x, tablet.rotation.y, tablet.rotation.z, tablet.rotation.w));
				item.AddValue("scale", Numbers(tablet.scale.x, tablet.scale.y, tablet.scale.z));
				item.AddValue("pixels", Numbers(tablet.pixels));
				item.AddValue("centre", Numbers(tablet.centre.x, tablet.centre.y));
			}
		}

		internal static void LoadTablets(ConfigNode node)
		{
			s_tablets.Clear();
			foreach (ConfigNode item in node.GetNodes("TABLET"))
			{
				var tablet = new Tablet();
				if (!uint.TryParse(item.GetValue("part"), NumberStyles.Integer, CultureInfo.InvariantCulture, out tablet.part) || tablet.part == 0) continue;
				tablet.inside = string.Equals(item.GetValue("inside"), "True", StringComparison.OrdinalIgnoreCase);
				if (!ReadNumbers(item, "position", 3, out float[] p) || !ReadNumbers(item, "rotation", 4, out float[] r) || !ReadNumbers(item, "scale", 3, out float[] s)) continue;
				tablet.position = new Vector3(p[0], p[1], p[2]);
				tablet.rotation = new Quaternion(r[0], r[1], r[2], r[3]);
				if (tablet.rotation.x * tablet.rotation.x + tablet.rotation.y * tablet.rotation.y + tablet.rotation.z * tablet.rotation.z + tablet.rotation.w * tablet.rotation.w < 0.5f) continue;
				tablet.scale = new Vector3(s[0], s[1], s[2]);
				if (Mathf.Abs(tablet.scale.x) < 1e-5f || Mathf.Abs(tablet.scale.y) < 1e-5f) continue;
				if (ReadNumbers(item, "pixels", 1, out float[] px)) tablet.pixels = Mathf.Clamp(px[0], MinMirrorPixels, MaxMirrorPixels);
				if (ReadNumbers(item, "centre", 2, out float[] c)) tablet.centre = new Vector2(Mathf.Clamp01(c[0]), Mathf.Clamp01(c[1]));
				s_tablets.Add(tablet);
				if (s_tablets.Count >= MaxKeptTablets) break;
			}
			if (s_tablets.Count > 0) Utils.Log("Wrist tablets in this saved game: " + s_tablets.Count);
		}

		// Which part a thing a tablet is fixed to belongs to: a part's cabin, or the part itself.
		static bool TabletHome(Transform anchor, out uint id, out bool inside)
		{
			id = 0;
			inside = false;
			foreach (Vessel vessel in FlightGlobals.VesselsLoaded)
			{
				if (vessel == null) continue;
				foreach (Part part in vessel.parts)
				{
					if (part == null) continue;
					if (part.internalModel != null && part.internalModel.transform == anchor) { id = part.flightID; inside = true; return id != 0; }
					if (part.transform == anchor) { id = part.flightID; return id != 0; }
				}
			}
			return false;
		}

		// The thing a kept tablet is fixed to, when that part is here now (and, for one inside, its cabin exists).
		static Transform TabletAnchor(Tablet tablet)
		{
			foreach (Vessel vessel in FlightGlobals.VesselsLoaded)
			{
				if (vessel == null) continue;
				foreach (Part part in vessel.parts)
				{
					if (part == null || part.flightID != tablet.part) continue;
					if (!tablet.inside) return part.transform;
					return part.internalModel != null ? part.internalModel.transform : null;
				}
			}
			return null;
		}

		// The X or PUT AWAY took it away for good.
		void ForgetTablet(Panel panel)
		{
			if (panel == null || panel.record == null) return;
			s_tablets.Remove(panel.record);
			panel.record = null;
		}

		// Twice a second: tablets that are showing write down where they are, and kept ones whose ship (and cabin)
		// is here again are put back.
		void UpdateTablets()
		{
			if (Time.unscaledTime < m_nextTabletSync) return;
			m_nextTabletSync = Time.unscaledTime + 0.5f;
			bool inCabin = Scene.IsInIVA();

			foreach (Panel panel in m_panels)
			{
				if (panel.fx == null) continue;
				if (panel.record != null && !s_tablets.Contains(panel.record)) panel.record = null; // the list was read anew
				if (!panel.pinned)
				{
					ForgetTablet(panel); // unpinned: carried again
					continue;
				}
				if (panel == m_grabPanel) continue; // in a hand for the moment
				Transform fx = panel.fx.transform;
				if (fx.parent == null) continue;
				if (panel.record == null || panel.recordHome != fx.parent)
				{
					// newly pinned, or moved to another ship
					if (!TabletHome(fx.parent, out uint id, out bool inside))
					{
						ForgetTablet(panel); // fixed to the ground: stays for this visit only
						continue;
					}
					if (panel.record == null)
					{
						if (!TabletRoom()) continue;
						panel.record = new Tablet { panel = panel };
						s_tablets.Add(panel.record);
					}
					panel.record.part = id;
					panel.record.inside = inside;
					panel.recordHome = fx.parent;
				}
				Tablet kept = panel.record;
				kept.position = fx.localPosition;
				kept.rotation = fx.localRotation;
				kept.scale = fx.localScale;
				kept.pixels = panel.pixels;
				kept.centre = panel.centre;
				// back in the cabin it is drawn by whatever draws the hands there now
				if (kept.inside == inCabin && m_layer >= 0 && panel.fx.layer != m_layer) Utils.SetLayer(panel.fx, m_layer);
			}

			if (m_layer < 0) return;
			foreach (Tablet kept in s_tablets)
			{
				if (kept.panel != null && kept.panel.fx != null && m_panels.Contains(kept.panel)) continue;
				kept.panel = null;
				if (m_panels.Count >= MaxPanels) break;
				if (kept.inside != inCabin) continue;
				Transform home = TabletAnchor(kept);
				if (home == null) continue;

				var panel = new Panel { pixels = kept.pixels, centre = kept.centre };
				m_panels.Add(panel);
				BuildPanelFx(panel);
				panel.detached = true;
				panel.pinned = true;
				if (panel.beam != null) panel.beam.SetActive(false);
				Transform fx = panel.fx.transform;
				fx.SetParent(home, false);
				fx.localPosition = kept.position;
				fx.localRotation = kept.rotation;
				fx.localScale = kept.scale;
				panel.record = kept;
				panel.recordHome = home;
				kept.panel = panel;
				m_signature = null;
				Utils.Log("Wrist tablet put back " + (kept.inside ? "inside " : "on ") + home.name);
			}
		}
	}
}
