using UnityEngine;

namespace KerbalVR
{
	/// <summary>
	/// How big the world and the hands look in VR.
	///
	/// Unity moves a VR camera inside its parent transform, and the distance between the eyes follows the parent's
	/// scale too.  Shrinking the parent therefore makes head movement and eye distance smaller compared with the
	/// world, which is exactly what makes the world look bigger.  The hands live under the same parent, so they
	/// keep their size relative to the player.
	/// </summary>
	static class VrScale
	{
		// KerbalVRConfig node in settings.cfg
		public static float vrWorldScale = 1.0f; // above 1 the world looks bigger (you feel smaller)
		public static float vrHandScale = 1.0f;  // size of the hand models

		public const float MinWorldScale = 0.5f, MaxWorldScale = 2.0f;
		public const float MinHandScale = 0.5f, MaxHandScale = 1.5f;

		static bool flightCameraScaled;

		public static void Load(ConfigNode node)
		{
			node.TryGetValue(nameof(vrWorldScale), ref vrWorldScale);
			node.TryGetValue(nameof(vrHandScale), ref vrHandScale);
			vrWorldScale = Mathf.Clamp(vrWorldScale, MinWorldScale, MaxWorldScale);
			vrHandScale = Mathf.Clamp(vrHandScale, MinHandScale, MaxHandScale);
			KerbalVR_EvaBody.Load(node);
		}

		/// <summary>Scale of the transforms the VR cameras and hands sit under.</summary>
		public static float RigScale => Core.IsVrRunning ? 1.0f / Mathf.Clamp(vrWorldScale, MinWorldScale, MaxWorldScale) : 1.0f;

		/// <summary>
		/// Safe to call at any time: when VR starts or stops, when the camera mode changes, and when a setting changes.
		/// Only the flight scene is covered.
		/// </summary>
		public static void Apply()
		{
			float rigScale = RigScale;

			// outside view and EVA: the flight cameras and the hands are children of the flight camera's pivot
			if (FlightCamera.fetch != null)
			{
				if (rigScale != 1.0f || flightCameraScaled)
				{
					FlightCamera.fetch.transform.localScale = Vector3.one * rigScale;
					flightCameraScaled = rigScale != 1.0f;
				}
			}

			// cockpit: the internal camera sits under an anchor that cancels whatever scale the seat has
			if (Core.IsVrRunning && HighLogic.LoadedSceneIsFlight && InternalCamera.Instance != null && Scene.IsInIVA())
			{
				Transform anchor = InternalCamera.Instance.transform.parent;
				if (anchor != null && anchor.name.EndsWith("VRAnchor"))
				{
					Vector3 parentScale = anchor.parent != null ? anchor.parent.lossyScale : Vector3.one;
					if (parentScale.x != 0 && parentScale.y != 0 && parentScale.z != 0)
					{
						anchor.localScale = new Vector3(rigScale / parentScale.x, rigScale / parentScale.y, rigScale / parentScale.z);
					}
				}
			}

			InteractionSystem system = InteractionSystem.Instance;
			if (system != null)
			{
				if (system.LeftHand != null) system.LeftHand.ApplyHandScale();
				if (system.RightHand != null) system.RightHand.ApplyHandScale();
			}
		}
	}
}
