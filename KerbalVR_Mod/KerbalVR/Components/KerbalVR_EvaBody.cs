using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalVR
{
	/// <summary>
	/// First-person EVA options, on the kerbal the player is looking out of:
	///   - hide the kerbal's own body, which is animated by the game and doesn't follow the player;
	///   - a helmet sized for a human head that is fixed to the headset, in place of the kerbal's own helmet,
	///     which is far bigger than a head and follows the kerbal's skeleton rather than the player's head.
	/// Nothing is removed from the kerbal: its renderers are only told not to draw, and that is undone whenever the
	/// options are off, VR is off, or the view isn't first person.
	/// </summary>
	internal class KerbalVR_EvaBody : MonoBehaviour
	{
		// KerbalVRConfig node in settings.cfg
		public static bool vrHideEvaBody = false;
		public static bool vrRealisticHelmet = false;
		public static float vrHelmetScale = 0.5f; // a kerbal's helmet is roughly twice the size of a real one

		public const float MinHelmetScale = 0.3f, MaxHelmetScale = 1.0f;

		// where the middle of a head is, seen from between the eyes (metres: right, up, forward)
		static readonly Vector3 HeadCentreFromEyes = new Vector3(0.0f, -0.02f, -0.09f);
		// the flight camera normally doesn't draw anything this close
		const float HelmetNearClip = 0.03f;

		public static void Load(ConfigNode node)
		{
			node.TryGetValue(nameof(vrHideEvaBody), ref vrHideEvaBody);
			node.TryGetValue(nameof(vrRealisticHelmet), ref vrRealisticHelmet);
			node.TryGetValue(nameof(vrHelmetScale), ref vrHelmetScale);
			vrHelmetScale = Mathf.Clamp(vrHelmetScale, MinHelmetScale, MaxHelmetScale);
		}

		KerbalEVA m_eva;
		Renderer[] m_renderers = new Renderer[0];
		readonly HashSet<Renderer> m_helmetRenderers = new HashSet<Renderer>();
		readonly HashSet<Renderer> m_forcedOff = new HashSet<Renderer>();
		float m_nextRefresh;

		GameObject m_helmet;          // our copy, a child of the headset camera
		Vector3 m_helmetCentre;       // middle of the helmet in the copy's own space
		Quaternion m_helmetRotation;
		float m_builtScale = -1;
		float m_builtCameraScale = -1;
		int m_helmetLayer;
		bool m_layerWarned;
		bool m_helmetFailed;

		Camera m_nearClipCamera;
		float m_savedNearClip;

		void Awake()
		{
			m_eva = GetComponent<KerbalEVA>();
		}

		void LateUpdate()
		{
			try
			{
				bool active = Core.IsVrRunning && m_eva != null && Scene.IsFirstPersonEVA() && Scene.GetKerbalEVA() == m_eva;
				bool hideBody = active && vrHideEvaBody;
				bool realisticHelmet = active && vrRealisticHelmet && !m_helmetFailed;

				if (!hideBody && !realisticHelmet && m_forcedOff.Count == 0 && m_helmet == null && m_nearClipCamera == null) return;

				if (Time.unscaledTime >= m_nextRefresh)
				{
					m_nextRefresh = Time.unscaledTime + 2.0f;
					RefreshRenderers();
				}

				bool helmetWorn = HelmetWorn();
				UpdateHelmetCopy(realisticHelmet && helmetWorn);

				foreach (Renderer renderer in m_renderers)
				{
					if (renderer == null) continue;

					bool off = hideBody || (realisticHelmet && m_helmet != null && m_helmetRenderers.Contains(renderer));
					if (off)
					{
						if (!renderer.forceRenderingOff)
						{
							renderer.forceRenderingOff = true;
							m_forcedOff.Add(renderer);
						}
					}
					else if (m_forcedOff.Remove(renderer))
					{
						renderer.forceRenderingOff = false;
					}
				}
			}
			catch (Exception e)
			{
				Utils.LogError("EVA body options failed and are off for this kerbal: " + e);
				Restore();
				enabled = false;
			}
		}

		void RefreshRenderers()
		{
			m_renderers = GetComponentsInChildren<Renderer>(true);

			m_helmetRenderers.Clear();
			Transform helmet = m_eva.helmetTransform;
			if (helmet != null)
			{
				foreach (Renderer renderer in helmet.GetComponentsInChildren<Renderer>(true))
				{
					m_helmetRenderers.Add(renderer);
				}
			}
		}

		bool HelmetWorn()
		{
			foreach (Renderer renderer in m_helmetRenderers)
			{
				if (renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy) return true;
			}
			return false;
		}

		// ---------------- the helmet on the headset ----------------

		void UpdateHelmetCopy(bool show)
		{
			if (!show)
			{
				if (m_helmet != null && m_helmet.activeSelf) m_helmet.SetActive(false);
				RestoreNearClip();
				return;
			}

			if (m_helmet == null)
			{
				try
				{
					BuildHelmetCopy();
				}
				catch (Exception e)
				{
					m_helmetFailed = true;
					Utils.LogError("Could not build the headset helmet: " + e);
					return;
				}
				if (m_helmet == null) return;
			}

			Camera camera = PickCamera();
			if (camera == null) return;

			// the camera's parents carry the VR world size setting; cancel it so the helmet keeps its real size
			float cameraScale = Mathf.Max(0.0001f, camera.transform.lossyScale.x);
			if (m_helmet.transform.parent != camera.transform || !Mathf.Approximately(m_builtScale, vrHelmetScale) || !Mathf.Approximately(m_builtCameraScale, cameraScale))
			{
				m_builtScale = vrHelmetScale;
				m_builtCameraScale = cameraScale;
				Transform t = m_helmet.transform;
				t.SetParent(camera.transform, false);
				t.localRotation = m_helmetRotation;
				t.localScale = Vector3.one * (vrHelmetScale / cameraScale);
				t.localPosition = HeadCentreFromEyes / cameraScale - t.localRotation * Vector3.Scale(t.localScale, m_helmetCentre);
			}

			if (!m_helmet.activeSelf) m_helmet.SetActive(true);

			if (m_nearClipCamera != null && m_nearClipCamera != camera) RestoreNearClip();

			// anything above our own value means the game set it again (it does on a view change): remember that one
			if (camera.nearClipPlane > HelmetNearClip)
			{
				if (m_nearClipCamera == null || !Mathf.Approximately(camera.nearClipPlane, m_savedNearClip))
				{
					Utils.Log($"Headset helmet: near clip of camera '{camera.name}' {camera.nearClipPlane} -> {HelmetNearClip}");
				}
				m_nearClipCamera = camera;
				m_savedNearClip = camera.nearClipPlane;
				camera.nearClipPlane = HelmetNearClip;
			}
		}

		// Through The Eyes moves the kerbal to a layer that the cockpit camera draws in first person, so the camera
		// that has to see the helmet is whichever one draws the layer the copy is on.
		Camera PickCamera()
		{
			int layerBit = 1 << m_helmetLayer;
			Camera internalCamera = InternalCamera.Instance != null ? InternalCamera.Instance.GetComponent<Camera>() : null;
			if (internalCamera != null && internalCamera.isActiveAndEnabled && (internalCamera.cullingMask & layerBit) != 0) return internalCamera;

			Camera flightCamera = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
			if (flightCamera != null && (flightCamera.cullingMask & layerBit) == 0 && !m_layerWarned)
			{
				m_layerWarned = true;
				Utils.LogWarning($"Headset helmet: no camera found that draws layer {m_helmetLayer}; using the flight camera");
			}
			return flightCamera;
		}

		void BuildHelmetCopy()
		{
			Transform source = m_eva.helmetTransform;
			if (source == null || m_helmetRenderers.Count == 0)
			{
				m_helmetFailed = true;
				Utils.LogWarning("Headset helmet: this kerbal has no helmet to copy");
				return;
			}

			var root = new GameObject("KerbalVR headset helmet");
			root.transform.position = source.position;
			root.transform.rotation = source.rotation;

			bool haveBounds = false;
			Bounds bounds = new Bounds();
			int copied = 0;
			var names = new System.Text.StringBuilder();

			foreach (Renderer renderer in m_helmetRenderers)
			{
				if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;

				Mesh mesh = null;
				if (renderer is SkinnedMeshRenderer skinned)
				{
					if (skinned.sharedMesh == null) continue;
					mesh = new Mesh();
					skinned.BakeMesh(mesh); // the pose it has right now, as a plain mesh
				}
				else if (renderer is MeshRenderer)
				{
					MeshFilter filter = renderer.GetComponent<MeshFilter>();
					mesh = filter != null ? filter.sharedMesh : null;
				}
				if (mesh == null) continue; // particles, lines and so on are not part of the helmet shell

				var piece = new GameObject(renderer.name);
				piece.layer = renderer.gameObject.layer;
				piece.transform.position = renderer.transform.position;
				piece.transform.rotation = renderer.transform.rotation;
				// a baked skinned mesh already includes the scale of its bones
				piece.transform.localScale = renderer is SkinnedMeshRenderer ? Vector3.one : renderer.transform.lossyScale;
				piece.transform.SetParent(root.transform, true);

				piece.AddComponent<MeshFilter>().sharedMesh = mesh;
				MeshRenderer copy = piece.AddComponent<MeshRenderer>();
				copy.sharedMaterials = renderer.sharedMaterials;
				copy.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
				copy.receiveShadows = renderer.receiveShadows;

				if (haveBounds) bounds.Encapsulate(renderer.bounds); else { bounds = renderer.bounds; haveBounds = true; }
				copied++;
				m_helmetLayer = piece.layer;
				names.Append(renderer.name).Append(renderer is SkinnedMeshRenderer ? " (skinned), " : ", ");
			}

			if (copied == 0)
			{
				Destroy(root);
				m_helmetFailed = true;
				Utils.LogWarning("Headset helmet: found nothing to copy on the kerbal's helmet");
				return;
			}

			m_helmetCentre = root.transform.InverseTransformPoint(bounds.center);
			// the helmet faces the way the kerbal faces; on the headset that becomes straight ahead
			m_helmetRotation = Quaternion.Inverse(m_eva.transform.rotation) * source.rotation;
			m_builtScale = -1;
			m_helmet = root;

			Utils.Log($"Headset helmet built from {copied} pieces; kerbal helmet size {bounds.size.x:0.00} x {bounds.size.y:0.00} x {bounds.size.z:0.00} m; layer {m_helmetLayer}; pieces: {names}");
		}

		// ---------------- putting things back ----------------

		void RestoreNearClip()
		{
			if (m_nearClipCamera != null)
			{
				m_nearClipCamera.nearClipPlane = m_savedNearClip;
				m_nearClipCamera = null;
			}
		}

		void Restore()
		{
			foreach (Renderer renderer in m_forcedOff)
			{
				if (renderer != null) renderer.forceRenderingOff = false;
			}
			m_forcedOff.Clear();
			RestoreNearClip();
			if (m_helmet != null) m_helmet.SetActive(false);
		}

		void OnDisable()
		{
			Restore();
		}

		void OnDestroy()
		{
			Restore();
			if (m_helmet != null) Destroy(m_helmet);
		}
	}
}
