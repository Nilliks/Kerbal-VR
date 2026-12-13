using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace KerbalVR
{
	/// <summary>
	/// Makes the RealWindows mod (transparent windows showing part interiors) draw correctly in VR.
	///
	/// RealWindows prepares one picture per frame from the flight camera's mono view (window masks, the interior
	/// seen through them, and the screen area they cover) in Camera.onPreCull, and then pastes that picture into
	/// whatever the flight camera renders.  In VR the flight camera renders twice, once per eye, each with its own
	/// view and an off-centre projection, so the same mono picture lands in the wrong place in both eyes.
	///
	/// Here its per-frame preparation is run once for each eye instead, with the flight camera temporarily
	/// reporting that eye's position, view and projection:
	///   - the run RealWindows does itself in onPreCull is turned into the left eye's run;
	///   - just before the right eye renders (Camera.onPreRender) the preparation is run again for the right eye.
	/// RealWindows caches the interior picture between frames; that cache is kept per eye.
	///
	/// Everything goes through reflection.  If anything here throws a few times, it gives up for the session and
	/// RealWindows is switched off while VR is on (see VrModSwitches).
	/// </summary>
	static class RealWindowsStereo
	{
		const int MaxFailures = 3;

		static bool patched;
		static int failures;

		/// <summary>Set once this has given up; RealWindows is then switched off in VR.</summary>
		public static bool Failed { get; private set; }

		/// <summary>True if RealWindows is installed and was patched.</summary>
		public static bool Available => patched;

		static bool Active => patched && !Failed && VrModSwitches.vrRealWindowsStereo && !VrModSwitches.vrDisableRealWindows && Core.IsVrRunning;

		// RealWindows.PortalPipeline members
		static FieldInfo f_main, f_intCam, f_behindCam, f_rendering, f_wantActive, f_interiors, f_matComposite, f_matFix;
		static FieldInfo f_staticColorRT, f_staticDepthRT, f_staticAt, f_staticRect, f_staticProj, f_staticHash, f_staticPos, f_staticRot;
		static MethodInfo m_RenderPasses, m_DisableCovers, m_RestoreShadows;
		static readonly int PID_DrawRect = Shader.PropertyToID("_RW_DrawRect");

		// state
		static object pipeline;
		static int preparedFrame = -1;
		static Camera.StereoscopicEye preparedEye;
		static bool inPass;

		static Camera overrideCam;
		static Vector3 savedLocalPosition;
		static Quaternion savedLocalRotation;
		static bool overrideDuringRender;
		static Matrix4x4 savedView, savedProj;
		static Camera pendingMatrixReset;

		static int diagFrames, diagLeft, diagRight, diagPasses;
		static bool diagLogged;

		class EyeCache
		{
			public RenderTexture color, depth;
			public float at = -1f;
			public Rect rect;
			public Matrix4x4 proj;
			public int hash;
			public readonly List<Vector3> pos = new List<Vector3>();
			public readonly List<Quaternion> rot = new List<Quaternion>();
		}
		static readonly EyeCache rightCache = new EyeCache();
		static readonly EyeCache leftHold = new EyeCache();

		public static void Patch(Harmony harmony)
		{
			try
			{
				Type type = AccessTools.TypeByName("RealWindows.PortalPipeline");
				if (type == null) return;

				f_main = Need(type, "main");
				f_intCam = Need(type, "intCam");
				f_rendering = Need(type, "rendering");
				f_wantActive = Need(type, "wantActive");
				f_interiors = Need(type, "interiors");
				f_matComposite = Need(type, "matComposite");
				f_staticColorRT = Need(type, "staticColorRT");
				f_staticDepthRT = Need(type, "staticDepthRT");
				f_staticAt = Need(type, "staticAt");
				f_staticRect = Need(type, "staticRect");
				f_staticProj = Need(type, "staticProj");
				f_staticHash = Need(type, "staticHash");
				f_staticPos = Need(type, "staticPos");
				f_staticRot = Need(type, "staticRot");
				// not in every version
				f_behindCam = AccessTools.Field(type, "behindCam");
				f_matFix = AccessTools.Field(type, "matFix");

				m_RenderPasses = NeedMethod(type, "RenderPasses");
				m_DisableCovers = NeedMethod(type, "DisableCovers");
				m_RestoreShadows = NeedMethod(type, "RestoreShadows");
				MethodInfo preCull = NeedMethod(type, "OnPreCullAny");

				if (m_RenderPasses.ReturnType != typeof(bool) || m_RenderPasses.GetParameters().Length != 0)
				{
					throw new Exception("RenderPasses has an unexpected signature");
				}

				harmony.Patch(preCull,
					prefix: new HarmonyMethod(AccessTools.Method(typeof(RealWindowsStereo), nameof(PreCullPrefix))),
					finalizer: new HarmonyMethod(AccessTools.Method(typeof(RealWindowsStereo), nameof(PreCullFinalizer))));

				Camera.onPreRender += OnPreRender;
				Camera.onPreCull += OnPreCull;
				patched = true;
				Utils.Log("Patched RealWindows to draw once per eye in VR");
			}
			catch (Exception e)
			{
				Utils.LogError("Could not patch RealWindows for VR (it can still be switched off in VR): " + e);
			}
		}

		static FieldInfo Need(Type type, string name)
		{
			FieldInfo field = AccessTools.Field(type, name);
			if (field == null) throw new MissingFieldException(type.FullName, name);
			return field;
		}

		static MethodInfo NeedMethod(Type type, string name)
		{
			MethodInfo method = AccessTools.Method(type, name);
			if (method == null) throw new MissingMethodException(type.FullName, name);
			return method;
		}

		/// <summary>Called when VR starts or stops and after scene loads.</summary>
		public static void OnVrChanged(bool running)
		{
			if (!running)
			{
				ClearPendingMatrixReset();
				ReleaseRightCache();
				pipeline = null;
				preparedFrame = -1;
			}
			else
			{
				diagLogged = false;
				diagFrames = diagLeft = diagRight = diagPasses = 0;
			}
		}

		public static void OnSceneLoaded()
		{
			ReleaseRightCache();
			pipeline = null;
			preparedFrame = -1;
		}

		// ------------------------------------------------------------------
		// left eye: RealWindows' own run in onPreCull
		// ------------------------------------------------------------------

		static void PreCullPrefix(object __instance, Camera cam, ref bool __state)
		{
			__state = false;
			if (!Active || inPass) return;

			try
			{
				if ((bool)f_rendering.GetValue(__instance)) return;

				Camera main = f_main.GetValue(__instance) as Camera;
				if (main == null || cam != main || !main.stereoEnabled) return;

				if (!ReferenceEquals(pipeline, __instance))
				{
					ReleaseRightCache();
					pipeline = __instance;
				}

				FixHelperCamera(f_intCam);
				FixHelperCamera(f_behindCam);

				BeginEye(main, Camera.StereoscopicEye.Left, false);
				preparedEye = Camera.StereoscopicEye.Left;
				preparedFrame = Time.frameCount;
				__state = true;
			}
			catch (Exception e)
			{
				EndEye();
				Fail(e);
			}
		}

		static void PreCullFinalizer(bool __state)
		{
			if (__state) EndEye();
		}

		// RealWindows' own cameras render into textures and must never be treated as headset cameras
		static void FixHelperCamera(FieldInfo field)
		{
			if (field == null) return;
			Camera camera = field.GetValue(pipeline) as Camera;
			if (camera != null && camera.stereoTargetEye != StereoTargetEyeMask.None)
			{
				camera.stereoTargetEye = StereoTargetEyeMask.None;
			}
		}

		// ------------------------------------------------------------------
		// the other eye: just before it renders
		// ------------------------------------------------------------------

		static void OnPreRender(Camera cam)
		{
			if (!Active || inPass || pipeline == null || preparedFrame != Time.frameCount) return;

			try
			{
				Camera main = f_main.GetValue(pipeline) as Camera;
				if (main == null || (f_intCam.GetValue(pipeline) as Camera) == null)
				{
					// the pipeline was disposed of (RealWindows switched off, or the scene is going away)
					ReleaseRightCache();
					pipeline = null;
					return;
				}
				if (cam != main || !cam.stereoEnabled) return;

				Camera.MonoOrStereoscopicEye active = cam.stereoActiveEye;
				if (active == Camera.MonoOrStereoscopicEye.Mono) return;

				Camera.StereoscopicEye eye = active == Camera.MonoOrStereoscopicEye.Left ? Camera.StereoscopicEye.Left : Camera.StereoscopicEye.Right;
				if (eye == Camera.StereoscopicEye.Left) diagLeft++; else diagRight++;

				if (eye != preparedEye)
				{
					RenderEye(main, eye);
					diagPasses++;
				}

				Diagnostics();
			}
			catch (Exception e)
			{
				Fail(e);
			}
		}

		static void RenderEye(Camera main, Camera.StereoscopicEye eye)
		{
			bool ok = false;
			bool swapped = false;
			inPass = true;
			try
			{
				// the cut-outs were switched on by the previous run; its bookkeeping must be undone before the next
				m_DisableCovers.Invoke(pipeline, null);
				f_rendering.SetValue(pipeline, true);

				swapped = eye == Camera.StereoscopicEye.Right && LoadRightCache();
				BeginEye(main, eye, true);

				bool wanted = (bool)f_wantActive.GetValue(pipeline) && ((ICollection)f_interiors.GetValue(pipeline)).Count > 0;
				ok = wanted && (bool)m_RenderPasses.Invoke(pipeline, null);
			}
			finally
			{
				try { m_RestoreShadows.Invoke(pipeline, null); } catch (Exception) { }
				f_rendering.SetValue(pipeline, false);
				EndEye();
				if (swapped) StoreRightCache(ok);
				inPass = false;
			}

			if (!ok)
			{
				// nothing to draw for this eye: same as RealWindows does for a frame without windows
				Material composite = f_matComposite.GetValue(pipeline) as Material;
				if (composite != null) composite.SetVector(PID_DrawRect, Vector4.zero);
				Material fix = f_matFix != null ? f_matFix.GetValue(pipeline) as Material : null;
				if (fix != null) fix.SetVector(PID_DrawRect, Vector4.zero);
			}

			preparedEye = eye;
		}

		// ------------------------------------------------------------------
		// making the flight camera report one eye
		// ------------------------------------------------------------------

		// duringRender: called from onPreRender, when Unity has already set the camera up for the eye it is about to
		// draw.  The camera's matrices must then be handed back exactly as they were; resetting them there made Unity
		// draw that eye from the middle of the head with the wrong projection.
		static void BeginEye(Camera main, Camera.StereoscopicEye eye, bool duringRender)
		{
			overrideDuringRender = duringRender;
			savedView = main.worldToCameraMatrix;
			savedProj = main.projectionMatrix;

			Matrix4x4 view = main.GetStereoViewMatrix(eye);
			Matrix4x4 proj = main.GetStereoProjectionMatrix(eye);
			Matrix4x4 eyeToWorld = view.inverse;

			Transform t = main.transform;
			savedLocalPosition = t.localPosition;
			savedLocalRotation = t.localRotation;
			overrideCam = main;

			// view space looks down -Z
			Vector3 forward = -(Vector3)eyeToWorld.GetColumn(2);
			Vector3 up = eyeToWorld.GetColumn(1);
			t.SetPositionAndRotation(eyeToWorld.MultiplyPoint3x4(Vector3.zero), Quaternion.LookRotation(forward, up));

			main.worldToCameraMatrix = view;
			main.projectionMatrix = proj;
		}

		static void EndEye()
		{
			Camera main = overrideCam;
			if (main == null) return;
			overrideCam = null;

			if (overrideDuringRender)
			{
				main.worldToCameraMatrix = savedView;
				main.projectionMatrix = savedProj;
				// assigning makes them fixed values; release them before the next frame is set up
				pendingMatrixReset = main;
			}
			else
			{
				main.ResetWorldToCameraMatrix();
				main.ResetProjectionMatrix();
			}
			main.transform.localPosition = savedLocalPosition;
			main.transform.localRotation = savedLocalRotation;
		}

		// Only the flight camera's own next frame releases its matrices: another camera rendered in between
		// (by another mod, from its own pre-render handler) must not, or the eye being drawn loses its view again.
		static void OnPreCull(Camera cam)
		{
			if (pendingMatrixReset != null && cam == pendingMatrixReset && !inPass) ClearPendingMatrixReset();
		}

		static void ClearPendingMatrixReset()
		{
			Camera camera = pendingMatrixReset;
			pendingMatrixReset = null;
			if (camera != null)
			{
				camera.ResetWorldToCameraMatrix();
				camera.ResetProjectionMatrix();
			}
		}

		// ------------------------------------------------------------------
		// RealWindows' cached interior picture, one per eye
		// ------------------------------------------------------------------

		static RenderTexture Clone(RenderTexture source, string suffix)
		{
			var texture = new RenderTexture(source.descriptor)
			{
				name = source.name + suffix,
				filterMode = source.filterMode,
				wrapMode = source.wrapMode,
			};
			texture.Create();
			return texture;
		}

		static bool SameShape(RenderTexture a, RenderTexture b)
		{
			return a != null && a.IsCreated() && a.width == b.width && a.height == b.height && a.format == b.format;
		}

		static void Read(EyeCache cache, bool withTextures)
		{
			if (withTextures)
			{
				cache.color = f_staticColorRT.GetValue(pipeline) as RenderTexture;
				cache.depth = f_staticDepthRT.GetValue(pipeline) as RenderTexture;
			}
			cache.at = (float)f_staticAt.GetValue(pipeline);
			cache.rect = (Rect)f_staticRect.GetValue(pipeline);
			cache.proj = (Matrix4x4)f_staticProj.GetValue(pipeline);
			cache.hash = (int)f_staticHash.GetValue(pipeline);
			cache.pos.Clear();
			cache.pos.AddRange((List<Vector3>)f_staticPos.GetValue(pipeline));
			cache.rot.Clear();
			cache.rot.AddRange((List<Quaternion>)f_staticRot.GetValue(pipeline));
		}

		static void Write(EyeCache cache)
		{
			f_staticColorRT.SetValue(pipeline, cache.color);
			f_staticDepthRT.SetValue(pipeline, cache.depth);
			f_staticAt.SetValue(pipeline, cache.at);
			f_staticRect.SetValue(pipeline, cache.rect);
			f_staticProj.SetValue(pipeline, cache.proj);
			f_staticHash.SetValue(pipeline, cache.hash);
			var pos = (List<Vector3>)f_staticPos.GetValue(pipeline);
			pos.Clear();
			pos.AddRange(cache.pos);
			var rot = (List<Quaternion>)f_staticRot.GetValue(pipeline);
			rot.Clear();
			rot.AddRange(cache.rot);
		}

		// Puts the right eye's cache in place of the left eye's.  False if RealWindows isn't caching at all.
		static bool LoadRightCache()
		{
			var leftColor = f_staticColorRT.GetValue(pipeline) as RenderTexture;
			var leftDepth = f_staticDepthRT.GetValue(pipeline) as RenderTexture;
			if (leftColor == null || leftDepth == null) return false;

			if (!SameShape(rightCache.color, leftColor) || !SameShape(rightCache.depth, leftDepth))
			{
				ReleaseRightCache();
				rightCache.color = Clone(leftColor, " (right eye)");
				rightCache.depth = Clone(leftDepth, " (right eye)");
				rightCache.at = -1f; // nothing drawn into it yet
			}

			Read(leftHold, true);
			Write(rightCache);
			return true;
		}

		static void StoreRightCache(bool rendered)
		{
			var nowColor = f_staticColorRT.GetValue(pipeline) as RenderTexture;
			if (!ReferenceEquals(nowColor, rightCache.color))
			{
				// RealWindows replaced its render textures during the pass (the picture size changed).  It destroyed
				// ours in the process and the new ones stay with it; the left eye's old ones are now nobody's.
				DestroyTexture(leftHold.color);
				DestroyTexture(leftHold.depth);
				leftHold.color = leftHold.depth = null;
				rightCache.color = rightCache.depth = null;
				rightCache.at = -1f;
				f_staticAt.SetValue(pipeline, -1f);
				return;
			}

			Read(rightCache, false);
			if (!rendered) rightCache.at = -1f;
			Write(leftHold);
			leftHold.color = leftHold.depth = null;
		}

		static void ReleaseRightCache()
		{
			DestroyTexture(rightCache.color);
			DestroyTexture(rightCache.depth);
			rightCache.color = rightCache.depth = null;
			rightCache.at = -1f;
		}

		static void DestroyTexture(RenderTexture texture)
		{
			if (texture == null) return;
			texture.Release();
			UnityEngine.Object.Destroy(texture);
		}

		// ------------------------------------------------------------------

		// One line in the log shortly after VR starts, to tell whether Unity really calls us once per eye.
		static void Diagnostics()
		{
			if (diagLogged) return;
			if (++diagFrames < 400) return;
			diagLogged = true;
			Utils.Log($"RealWindows in VR: pre-render calls left eye {diagLeft}, right eye {diagRight}, extra eye passes {diagPasses}");
		}

		static void Fail(Exception e)
		{
			failures++;
			Utils.LogError($"RealWindows two-eye drawing failed ({failures} of {MaxFailures}): {e}");
			if (failures < MaxFailures) return;

			Failed = true;
			ReleaseRightCache();
			pipeline = null;
			Utils.LogError("RealWindows two-eye drawing gave up for this session; RealWindows will be switched off while VR is on");
			ScreenMessages.PostScreenMessage("KerbalVR: could not draw RealWindows for both eyes, switching it off in VR", 8.0f, ScreenMessageStyle.UPPER_CENTER);

			// switch it off from Update, not from inside a camera callback
			VrQuality.ReapplySoon();
		}
	}
}
