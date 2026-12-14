using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalVR
{
	/// <summary>
	/// The glass of the headset helmet (see KerbalVR_EvaBody), seen from the inside.
	///
	/// Glass is recognised by what it reflects, not by a tint, so this draws no tint at all: only light is added.
	///  - nearly nothing where you look straight through it, more toward the rim (the way real glass reflects more
	///    at a shallow angle, helped along near the edge of the visor)
	///  - a faint reflection of the sky and the ground that moves across the glass as the head turns
	///  - a glint and a soft glare from the sun
	///  - smudges, fine scratches and dust that only show where light falls on them
	///
	/// The game has no shader for this and a mod cannot compile one, so the light is worked out here on the CPU for
	/// each corner of the visor's mesh, every frame, and drawn with the game's plain "add this colour" shader.  The
	/// visor is fixed to the head, so the mesh never changes; only its colours do.  Two layers: the smooth shine,
	/// and the smudges (the same mesh with a generated smudge picture on it).
	/// </summary>
	public class HelmetGlass : MonoBehaviour
	{
		// shaders that add the corner colours to the picture, best first; the last one blends instead of adding
		static readonly string[] AdditiveShaders = { "KSP/Particles/Additive", "Legacy Shaders/Particles/Additive", "Particles/Additive", "Mobile/Particles/Additive", "Sprites/Default" };
		const int MaxCorners = 6000;

		// Tuned against pictures from a simulated headset (overnight test, 2026-12-14).
		const float Gain = 1.5f;            // overall
		const float Base = 0.012f;          // reflection straight ahead: next to nothing, or the middle gets a blue veil
		const float FresnelWeight = 2.5f;
		const float RimWeight = 0.5f, RimReach = 0.12f; // near the visor's edge (reach as a share of its size)
		// The visor's edge is mostly outside what a headset shows, so the glass also brightens toward the sides of the
		// view itself: from SideStart to SideFull degrees off straight ahead, with a soft arc in the upper half.
		const float SideStart = 30.0f, SideFull = 54.0f, SideWeight = 0.55f, ArcWeight = 0.28f;
		const float GlintSharp = 1.6f, GlintWide = 0.22f;
		const float Glare = 0.06f, GlareRim = 0.20f, Streak = 0.12f;
		const float SmudgeGlare = 0.55f, SmudgeStreak = 0.6f, SmudgeGlint = 0.5f, SmudgeAmbient = 0.03f, SmudgeRim = 0.05f, SmudgeSide = 0.10f;
		// Drawn with the last of the solid things, not with the see-through ones: on a deferred camera with Scatterer
		// and EVE, see-through things this close to the eye (nearer than about 0.2 m) were measured not to be drawn at
		// all from queue 2501 up, which is why the first versions of the glass never showed.
		const int ShineQueue = 2500, SmudgeQueue = 2500;

		static Texture2D s_smudges;

		Vector3[] m_positions, m_normals;
		float[] m_edge;       // distance from the edge of the visor, as a share of the visor's size (1 if it has no edge)
		Color32[] m_shineColours, m_smudgeColours;
		Mesh m_shineMesh, m_smudgeMesh;
		MeshRenderer m_shineRenderer, m_smudgeRenderer;
		Material m_shineMaterial, m_smudgeMaterial;
		bool m_logged;
		// Sprites/Default blends instead of adding: there the brightness goes in the alpha and the hue in the colour,
		// or the full alpha would paint the visor solid
		bool m_blends;
		int m_failures;

		/// <summary>Turns the visor piece into glass.  False if it could not (the caller then hides the piece).</summary>
		public bool Setup(Mesh visor, MeshFilter filter, MeshRenderer renderer)
		{
			try
			{
				Shader shader = null;
				string shaderName = null;
				foreach (string name in AdditiveShaders)
				{
					shader = Shader.Find(name);
					if (shader != null) { shaderName = name; m_blends = name == "Sprites/Default"; break; }
				}
				if (shader == null)
				{
					Utils.LogWarning("Headset helmet: no shader found for the glass, it is left out");
					return false;
				}

				if (!BuildGeometry(visor, out int[] triangles, out Vector2[] uv)) return false;

				m_shineMesh = MakeMesh("KerbalVR helmet glass shine", triangles, uv);
				m_smudgeMesh = MakeMesh("KerbalVR helmet glass smudges", triangles, uv);
				m_shineColours = new Color32[m_positions.Length];
				m_smudgeColours = new Color32[m_positions.Length];

				m_shineMaterial = MakeMaterial(shader, Texture2D.whiteTexture, ShineQueue);
				m_smudgeMaterial = MakeMaterial(shader, SmudgeTexture(m_blends), SmudgeQueue);

				filter.sharedMesh = m_shineMesh;
				m_shineRenderer = renderer;
				Prepare(m_shineRenderer, m_shineMaterial);

				var smudges = new GameObject("smudges");
				smudges.layer = gameObject.layer;
				smudges.transform.SetParent(transform, false);
				smudges.AddComponent<MeshFilter>().sharedMesh = m_smudgeMesh;
				m_smudgeRenderer = smudges.AddComponent<MeshRenderer>();
				Prepare(m_smudgeRenderer, m_smudgeMaterial);

				Utils.Log($"Headset helmet: glass built with {m_positions.Length} corners, shader '{shaderName}' " +
					$"({(m_blends ? "blends instead of adding, " : "")}has _TintColor {m_shineMaterial.HasProperty("_TintColor")}, has _MainTex {m_shineMaterial.HasProperty("_MainTex")})");
				return true;
			}
			catch (Exception e)
			{
				Utils.LogError("Headset helmet: the glass could not be built: " + e);
				return false;
			}
		}

		static void Prepare(MeshRenderer renderer, Material material)
		{
			renderer.sharedMaterials = new[] { material };
			renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			renderer.receiveShadows = false;
			renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
			renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
		}

		static Material MakeMaterial(Shader shader, Texture texture, int queue)
		{
			var material = new Material(shader);
			material.mainTexture = texture;
			// the particle shaders double the colour and multiply by this; half grey makes that come out as "times one"
			if (material.HasProperty("_TintColor")) material.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f));
			if (material.HasProperty("_Color")) material.SetColor("_Color", Color.white);
			if (material.HasProperty("_InvFade")) material.SetFloat("_InvFade", 1.0f);
			material.DisableKeyword("SOFTPARTICLES_ON");
			material.renderQueue = queue;
			return material;
		}

		Mesh MakeMesh(string name, int[] triangles, Vector2[] uv)
		{
			var mesh = new Mesh { name = name };
			if (m_positions.Length > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
			mesh.vertices = m_positions;
			mesh.normals = m_normals;
			mesh.uv = uv;
			mesh.triangles = triangles;
			mesh.MarkDynamic(); // the colours are set again every frame
			mesh.RecalculateBounds();
			return mesh;
		}

		void OnDestroy()
		{
			if (m_shineMesh != null) Destroy(m_shineMesh);
			if (m_smudgeMesh != null) Destroy(m_smudgeMesh);
			if (m_shineMaterial != null) Destroy(m_shineMaterial);
			if (m_smudgeMaterial != null) Destroy(m_smudgeMaterial);
		}

		// ---------------- the mesh ----------------

		/// <summary>
		/// One corner per place (the game's mesh repeats corners along seams), cut finer so that a glint is round
		/// instead of a blob per triangle, with the distance of each corner from the visor's edge.
		/// </summary>
		bool BuildGeometry(Mesh visor, out int[] triangles, out Vector2[] uv)
		{
			triangles = null;
			uv = null;
			Vector3[] sourcePositions = visor.vertices;
			Vector3[] sourceNormals = visor.normals;
			int[] sourceTriangles = visor.triangles;
			if (sourcePositions.Length < 3 || sourceTriangles.Length < 3) return false;
			bool haveNormals = sourceNormals != null && sourceNormals.Length == sourcePositions.Length;

			Bounds box = new Bounds(sourcePositions[0], Vector3.zero);
			foreach (Vector3 p in sourcePositions) box.Encapsulate(p);
			float size = Mathf.Max(box.size.magnitude, 1.0e-5f);

			// weld corners that are in the same place
			float cell = size * 1.0e-4f;
			var placeToCorner = new Dictionary<Vector3Int, int>();
			var positions = new List<Vector3>();
			var normals = new List<Vector3>();
			var remap = new int[sourcePositions.Length];
			for (int i = 0; i < sourcePositions.Length; i++)
			{
				Vector3 p = sourcePositions[i];
				var key = new Vector3Int(Mathf.RoundToInt(p.x / cell), Mathf.RoundToInt(p.y / cell), Mathf.RoundToInt(p.z / cell));
				if (!placeToCorner.TryGetValue(key, out int corner))
				{
					corner = positions.Count;
					placeToCorner[key] = corner;
					positions.Add(p);
					normals.Add(Vector3.zero);
				}
				if (haveNormals) normals[corner] += sourceNormals[i];
				remap[i] = corner;
			}

			var tris = new List<int>(sourceTriangles.Length);
			for (int t = 0; t + 2 < sourceTriangles.Length; t += 3)
			{
				int a = remap[sourceTriangles[t]], b = remap[sourceTriangles[t + 1]], c = remap[sourceTriangles[t + 2]];
				if (a == b || b == c || a == c) continue; // collapsed by the weld
				tris.Add(a); tris.Add(b); tris.Add(c);
			}
			if (tris.Count < 3) return false;

			if (!haveNormals)
			{
				// no normals in the mesh: from the triangles
				for (int t = 0; t < tris.Count; t += 3)
				{
					Vector3 n = Vector3.Cross(positions[tris[t + 1]] - positions[tris[t]], positions[tris[t + 2]] - positions[tris[t]]);
					normals[tris[t]] += n; normals[tris[t + 1]] += n; normals[tris[t + 2]] += n;
				}
			}
			for (int i = 0; i < normals.Count; i++)
			{
				normals[i] = normals[i].sqrMagnitude > 1.0e-12f ? normals[i].normalized : Vector3.up;
			}

			// cut each triangle into four, up to twice, while the mesh stays small
			for (int level = 0; level < 2 && positions.Count * 4 <= MaxCorners; level++)
			{
				var middle = new Dictionary<long, int>();
				var finer = new List<int>(tris.Count * 4);
				for (int t = 0; t < tris.Count; t += 3)
				{
					int a = tris[t], b = tris[t + 1], c = tris[t + 2];
					int ab = Middle(a, b, middle, positions, normals);
					int bc = Middle(b, c, middle, positions, normals);
					int ca = Middle(c, a, middle, positions, normals);
					finer.Add(a); finer.Add(ab); finer.Add(ca);
					finer.Add(ab); finer.Add(b); finer.Add(bc);
					finer.Add(ca); finer.Add(bc); finer.Add(c);
					finer.Add(ab); finer.Add(bc); finer.Add(ca);
				}
				tris = finer;
			}

			// the edge of the visor: sides that belong to one triangle only
			var sideCount = new Dictionary<long, int>();
			for (int t = 0; t < tris.Count; t += 3)
			{
				for (int k = 0; k < 3; k++)
				{
					long key = SideKey(tris[t + k], tris[t + (k + 1) % 3]);
					sideCount.TryGetValue(key, out int count);
					sideCount[key] = count + 1;
				}
			}
			var edge = new List<Vector3>();
			var onEdge = new HashSet<int>();
			foreach (var pair in sideCount)
			{
				if (pair.Value != 1) continue;
				int a = (int)(pair.Key >> 32), b = (int)(pair.Key & 0xffffffffL);
				if (onEdge.Add(a)) edge.Add(positions[a]);
				if (onEdge.Add(b)) edge.Add(positions[b]);
			}

			m_positions = positions.ToArray();
			m_normals = normals.ToArray();
			m_edge = new float[m_positions.Length];
			for (int i = 0; i < m_edge.Length; i++) m_edge[i] = 1.0f;
			if (edge.Count > 0)
			{
				// at most a few hundred edge points against a few thousand corners, once
				int step = Mathf.Max(1, edge.Count / 400);
				for (int i = 0; i < m_positions.Length; i++)
				{
					float nearest = float.MaxValue;
					for (int e = 0; e < edge.Count; e += step)
					{
						float d = (edge[e] - m_positions[i]).sqrMagnitude;
						if (d < nearest) nearest = d;
					}
					m_edge[i] = Mathf.Sqrt(nearest) / size;
				}
			}

			// where the smudge picture lies: flat across the visor's two widest directions, repeated about twice
			Vector3 extent = box.size;
			int u = 0, v = 1;
			if (extent.z > extent.x && extent.z > extent.y) { u = 2; v = extent.x > extent.y ? 0 : 1; }
			else if (extent.x >= extent.y) { u = 0; v = extent.y > extent.z ? 1 : 2; }
			else { u = 1; v = extent.x > extent.z ? 0 : 2; }
			float scale = 2.0f / Mathf.Max(extent[u], 1.0e-5f);
			uv = new Vector2[m_positions.Length];
			for (int i = 0; i < m_positions.Length; i++)
			{
				uv[i] = new Vector2((m_positions[i][u] - box.min[u]) * scale, (m_positions[i][v] - box.min[v]) * scale);
			}

			triangles = tris.ToArray();
			return true;
		}

		static long SideKey(int a, int b)
		{
			return a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
		}

		static int Middle(int a, int b, Dictionary<long, int> middle, List<Vector3> positions, List<Vector3> normals)
		{
			long key = SideKey(a, b);
			if (middle.TryGetValue(key, out int index)) return index;
			index = positions.Count;
			positions.Add((positions[a] + positions[b]) * 0.5f);
			Vector3 n = normals[a] + normals[b];
			normals.Add(n.sqrMagnitude > 1.0e-12f ? n.normalized : normals[a]);
			middle[key] = index;
			return index;
		}

		// ---------------- the smudge picture ----------------

		/// <summary>Greasy patches, hairline scratches and dust, as brightness; the same picture every time.</summary>
		static Texture2D SmudgeTexture(bool blends)
		{
			if (s_smudges != null) return s_smudges;

			const int size = 256;
			var random = new System.Random(20261213);
			var value = new float[size * size];

			// soft patches: a few layers of smooth noise, only the tops of it
			const int grid = 8;
			var lattice = new float[4][];
			for (int layer = 0; layer < 4; layer++)
			{
				int cells = grid << layer;
				lattice[layer] = new float[cells * cells];
				for (int i = 0; i < lattice[layer].Length; i++) lattice[layer][i] = (float)random.NextDouble();
			}
			for (int y = 0; y < size; y++)
			{
				for (int x = 0; x < size; x++)
				{
					float noise = 0.0f, weight = 0.5f;
					for (int layer = 0; layer < 4; layer++)
					{
						int cells = grid << layer;
						float fx = (float)x / size * cells, fy = (float)y / size * cells;
						int x0 = (int)fx, y0 = (int)fy;
						float tx = fx - x0, ty = fy - y0;
						tx = tx * tx * (3.0f - 2.0f * tx);
						ty = ty * ty * (3.0f - 2.0f * ty);
						int x1 = (x0 + 1) % cells, y1 = (y0 + 1) % cells;
						float[] l = lattice[layer];
						float top = Mathf.Lerp(l[y0 * cells + x0], l[y0 * cells + x1], tx);
						float bottom = Mathf.Lerp(l[y1 * cells + x0], l[y1 * cells + x1], tx);
						noise += Mathf.Lerp(top, bottom, ty) * weight;
						weight *= 0.5f;
					}
					value[y * size + x] = Mathf.SmoothStep(0.52f, 0.72f, noise) * 0.35f;
				}
			}

			// hairline scratches: short, nearly straight, mostly faint
			for (int s = 0; s < 46; s++)
			{
				float x = (float)random.NextDouble() * size, y = (float)random.NextDouble() * size;
				float angle = (float)random.NextDouble() * Mathf.PI * 2.0f;
				float bend = ((float)random.NextDouble() - 0.5f) * 0.02f;
				int length = 12 + random.Next(70);
				float strength = 0.25f + (float)random.NextDouble() * 0.6f;
				for (int i = 0; i < length; i++)
				{
					float fade = Mathf.Sin(Mathf.PI * i / length); // thin at both ends
					int px = ((int)x % size + size) % size, py = ((int)y % size + size) % size;
					int at = py * size + px;
					value[at] = Mathf.Max(value[at], strength * fade);
					x += Mathf.Cos(angle);
					y += Mathf.Sin(angle);
					angle += bend;
				}
			}

			// dust: single bright points
			for (int d = 0; d < 320; d++)
			{
				int at = random.Next(size * size);
				value[at] = Mathf.Max(value[at], 0.35f + (float)random.NextDouble() * 0.65f);
			}

			var pixels = new Color32[size * size];
			for (int i = 0; i < pixels.Length; i++)
			{
				byte b = (byte)Mathf.RoundToInt(Mathf.Clamp01(value[i]) * 255.0f);
				// The adding shader multiplies colour by alpha, so brightness in both would come out squared: it goes in
				// the colour there, and in the alpha for the shader that blends.
				pixels[i] = blends ? new Color32(255, 255, 255, b) : new Color32(b, b, b, 255);
			}
			s_smudges = new Texture2D(size, size, TextureFormat.RGBA32, true) { name = "KerbalVR helmet glass smudges" };
			s_smudges.wrapMode = TextureWrapMode.Repeat;
			s_smudges.filterMode = FilterMode.Trilinear;
			s_smudges.anisoLevel = 4;
			s_smudges.SetPixels32(pixels);
			s_smudges.Apply(true, false);
			return s_smudges;
		}

		// ---------------- the light, every frame ----------------

		void LateUpdate()
		{
			if (m_shineRenderer == null || m_positions == null || m_failures > 3) return;

			float strength = Mathf.Clamp(KerbalVR_EvaBody.vrHelmetGlassShine, 0.0f, KerbalVR_EvaBody.MaxHelmetGlassShine);
			bool show = strength > 0.005f;
			if (m_shineRenderer.enabled != show) m_shineRenderer.enabled = show;
			if (m_smudgeRenderer != null && m_smudgeRenderer.enabled != show) m_smudgeRenderer.enabled = show;
			if (!show) return;

			try
			{
				Shade(strength);
			}
			catch (Exception e)
			{
				// never let the glass break the frame: after a few failures it is simply left dark
				m_failures++;
				Utils.LogError("Headset helmet: the glass could not be lit: " + e);
				if (m_failures > 3)
				{
					m_shineRenderer.enabled = false;
					if (m_smudgeRenderer != null) m_smudgeRenderer.enabled = false;
				}
			}
		}

		void Shade(float strength)
		{
			Camera camera = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
			if (camera == null) camera = Camera.main;
			if (camera == null) return;

			// everything is turned into the visor's own space once, instead of moving every corner into the world
			Transform t = transform;
			Vector3 eye = t.InverseTransformPoint(camera.transform.position);
			Vector3 worldUp = (Vector3)FlightGlobals.upAxis;
			if (worldUp.sqrMagnitude < 0.5f) worldUp = camera.transform.up;
			Vector3 up = t.InverseTransformDirection(worldUp).normalized;

			// the sun: where it is, and whether it shines on the kerbal at all (not at night, not in a planet's shadow)
			Vector3 sun = up;
			float sunlight = 0.0f;
			CelestialBody star = Planetarium.fetch != null ? Planetarium.fetch.Sun : null;
			if (star != null)
			{
				Vector3d toSun = star.position - (Vector3d)camera.transform.position;
				if (toSun.sqrMagnitude > 1.0)
				{
					sun = t.InverseTransformDirection((Vector3)toSun.normalized).normalized;
					Vessel vessel = FlightGlobals.ActiveVessel;
					sunlight = vessel == null || vessel.directSunlight ? 1.0f : 0.0f;
				}
			}

			// under a sky there is blue above to reflect; in space only the dark, with the ground body below
			float sky = 0.12f;
			{
				Vessel vessel = FlightGlobals.ActiveVessel;
				CelestialBody body = vessel != null ? vessel.mainBody : null;
				if (body != null && body.atmosphere && vessel.altitude < body.atmosphereDepth)
				{
					// fades out through the upper half of the atmosphere, and with the daylight
					float depth = Mathf.Clamp01((float)(1.0 - vessel.altitude / body.atmosphereDepth) * 2.0f);
					sky = Mathf.Lerp(0.12f, Mathf.Lerp(0.2f, 1.0f, sunlight), depth);
				}
			}
			Vector3 skyColour = new Vector3(0.42f, 0.60f, 1.00f) * sky;
			Vector3 groundColour = new Vector3(0.20f, 0.17f, 0.14f) * Mathf.Lerp(0.25f, 1.0f, sunlight);
			Vector3 sunColour = new Vector3(1.00f, 0.95f, 0.85f) * sunlight;
			Vector3 arcColour = (skyColour + sunColour * 0.6f) * ArcWeight;

			// the view's own middle and up, for the brightening toward its sides
			Vector3 ahead = t.InverseTransformDirection(camera.transform.forward).normalized;
			Vector3 headUp = t.InverseTransformDirection(camera.transform.up).normalized;
			float sideStart = Mathf.Cos(SideStart * Mathf.Deg2Rad), sideFull = Mathf.Cos(SideFull * Mathf.Deg2Rad);
			float sideSpan = Mathf.Max(1.0e-4f, sideStart - sideFull);
			strength *= Gain;

			for (int i = 0; i < m_positions.Length; i++)
			{
				Vector3 view = m_positions[i] - eye; // from the eye to this corner of the glass
				float distance = view.magnitude;
				if (distance < 1.0e-6f) { m_shineColours[i] = default(Color32); m_smudgeColours[i] = default(Color32); continue; }
				view /= distance;

				Vector3 normal = m_normals[i];
				float facing = -(view.x * normal.x + view.y * normal.y + view.z * normal.z);
				if (facing < 0.0f) { normal = -normal; facing = -facing; } // the side of the glass that faces the eye

				// how much the glass reflects here: little head-on, much at a shallow angle, and more near the rim
				float shallow = 1.0f - Mathf.Clamp01(facing);
				float shallow2 = shallow * shallow;
				float fresnel = shallow2 * shallow2 * shallow;
				float rim = 1.0f - Mathf.Clamp01(m_edge[i] / RimReach);
				rim *= rim;
				float side = Mathf.Clamp01((sideStart - (view.x * ahead.x + view.y * ahead.y + view.z * ahead.z)) / sideSpan);
				side = side * side * (3.0f - 2.0f * side);
				float above = Mathf.Clamp01((view.x * headUp.x + view.y * headUp.y + view.z * headUp.z) * 2.0f + 0.2f);
				float reflect = Base + fresnel * FresnelWeight + rim * RimWeight + side * SideWeight;

				// the direction that is mirrored into the eye at this corner
				float twice = 2.0f * (view.x * normal.x + view.y * normal.y + view.z * normal.z);
				Vector3 mirrored = new Vector3(view.x - twice * normal.x, view.y - twice * normal.y, view.z - twice * normal.z);

				// sky above, ground below, a soft horizon between
				float height = mirrored.x * up.x + mirrored.y * up.y + mirrored.z * up.z;
				float h = Mathf.Clamp01((height + 0.25f) / 0.5f);
				h = h * h * (3.0f - 2.0f * h);
				Vector3 surroundings = groundColour + (skyColour - groundColour) * h;

				// the sun: a sharp glint and a wider glow where it is mirrored, and a glare when looking toward it
				float mirroredSun = Mathf.Max(0.0f, mirrored.x * sun.x + mirrored.y * sun.y + mirrored.z * sun.z);
				float towardSun = Mathf.Max(0.0f, view.x * sun.x + view.y * sun.y + view.z * sun.z);
				float m2 = mirroredSun * mirroredSun, m4 = m2 * m2, m8 = m4 * m4, m16 = m8 * m8, m64 = m16 * m16 * m16 * m16;
				float glint = m64 * m64 * GlintSharp + m16 * GlintWide;
				float t2 = towardSun * towardSun, t4 = t2 * t2;
				float glare = t4 * t2;       // wide
				float streak = t4 * t4 * t4; // tighter, round the sun itself

				Vector3 shine = surroundings * reflect + arcColour * (side * above) + sunColour * (glint + glare * (Glare + rim * GlareRim) + streak * Streak);
				// smudges scatter the light that falls on them: bright toward the sun, barely there otherwise
				Vector3 smudge = sunColour * (glare * SmudgeGlare + streak * SmudgeStreak + glint * SmudgeGlint) + surroundings * (SmudgeAmbient + rim * SmudgeRim + side * SmudgeSide);

				m_shineColours[i] = ToColour(shine, strength, m_blends);
				m_smudgeColours[i] = ToColour(smudge, strength, m_blends);
			}

			m_shineMesh.colors32 = m_shineColours;
			m_smudgeMesh.colors32 = m_smudgeColours;

			if (!m_logged)
			{
				m_logged = true;
				Color32 middle = m_shineColours[m_shineColours.Length / 2];
				Utils.Log($"Headset helmet: glass lit, strength {strength:0.00}, sunlight {sunlight:0}, sky {sky:0.00}, a corner's colour {middle.r},{middle.g},{middle.b}");
			}
		}

		static Color32 ToColour(Vector3 light, float strength, bool blends)
		{
			if (blends)
			{
				// brightness in the alpha, hue in the colour (see m_blends)
				float r = Mathf.Clamp01(light.x * strength), g = Mathf.Clamp01(light.y * strength), b = Mathf.Clamp01(light.z * strength);
				float brightest = Mathf.Max(r, Mathf.Max(g, b));
				if (brightest < 1.0f / 255.0f) return default(Color32);
				return new Color32((byte)(r / brightest * 255.0f), (byte)(g / brightest * 255.0f), (byte)(b / brightest * 255.0f), (byte)(brightest * 255.0f));
			}
			return new Color32(
				(byte)Mathf.Clamp(light.x * strength * 255.0f, 0.0f, 255.0f),
				(byte)Mathf.Clamp(light.y * strength * 255.0f, 0.0f, 255.0f),
				(byte)Mathf.Clamp(light.z * strength * 255.0f, 0.0f, 255.0f),
				255);
		}
	}
}
