using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine;
using Valve.VR;

namespace KerbalVR
{
	/// <summary>
	/// A wrist computer worn on the left arm while outside (EVA) in VR.  Its screen is touched with the right index
	/// fingertip.  It shows jetpack fuel, oxygen and suit power when the kerbal carries them (life-support mods put
	/// them on the kerbal), the kerbal's own actions, science actions, and a MODS page that lists whatever readouts
	/// and actions other mods add to the kerbal.
	///
	/// The device follows the left controller, so it works with the kerbal's body hidden or shown.  The model is read
	/// from GameData/KerbalVR/PluginData/WristComputer/eva_wrist_unit.obj; the screen is drawn here.
	/// </summary>
	[KSPAddon(KSPAddon.Startup.Flight, false)]
	public partial class KerbalVR_WristComputer : MonoBehaviour
	{
		// KerbalVRConfig node in settings.cfg
		public static bool vrWristComputer = true;
		public static float vrWristScale = 1.4f;      // 1 = sized for a real forearm
		public const float MinWristSize = 0.4f, MaxWristSize = 2.0f;
		public static float vrWristUpArm = 0.08f;     // metres from the wrist back toward the elbow
		public const float MinAlongArm = -0.45f, MaxAlongArm = 0.45f; // as far as the device can be locked on by hand, whichever way it is turned
		public static bool vrWristPredictArm = true;  // work out where the forearm is from the head and hand, instead of fixing the device to the hand
		public static float vrWristBrightness = 1.3f; // screen brightness; the screen glows by itself and isn't darkened by shadow
		public const float MinBrightness = 0.5f, MaxBrightness = 2.5f;
		public static bool vrWristLateDraw = true;    // screens are drawn after the game's shadow and haze passes, so shade can't darken them
		public static float vrWristFaceHead = 0.0f;   // degrees the screen may roll around the arm to face the eyes (0 = fixed to the arm)
		public static float vrWristArmFollow = 0.3f;  // 0 = turned exactly like the hand, 1 = turned fully like the predicted forearm
		public static float vrWristPitch = 0.0f;      // degrees: tips the hand end of the device up or down
		public static float vrWristYaw = -50.0f;      // degrees: swings the hand end of the device sideways
		public const float MinWristTilt = -180.0f, MaxWristTilt = 180.0f; // all the way round: the device can be set on the arm by hand at any angle
		public static float vrWristLift = -0.04f;     // metres off the arm, out of the screen
		public static float vrWristSide = -0.005f;    // metres sideways across the arm
		public const float MinWristOffset = -0.45f, MaxWristOffset = 0.45f;
		public static float vrWristTwist = 5.0f;      // degrees turned around the arm, like turning a bracelet
		public const float MinTwist = -180.0f, MaxTwist = 180.0f;

		public static void Load(ConfigNode node)
		{
			node.TryGetValue(nameof(vrWristComputer), ref vrWristComputer);
			node.TryGetValue(nameof(vrWristScale), ref vrWristScale);
			vrWristScale = Mathf.Clamp(vrWristScale, MinWristSize, MaxWristSize);
			node.TryGetValue(nameof(vrWristUpArm), ref vrWristUpArm);
			vrWristUpArm = Mathf.Clamp(vrWristUpArm, MinAlongArm, MaxAlongArm);
			node.TryGetValue(nameof(vrWristPredictArm), ref vrWristPredictArm);
			node.TryGetValue(nameof(vrWristBrightness), ref vrWristBrightness);
			vrWristBrightness = Mathf.Clamp(vrWristBrightness, MinBrightness, MaxBrightness);
			node.TryGetValue(nameof(vrWristLateDraw), ref vrWristLateDraw);
			node.TryGetValue(nameof(vrWristFaceHead), ref vrWristFaceHead);
			vrWristFaceHead = Mathf.Clamp(vrWristFaceHead, 0.0f, 90.0f);
			node.TryGetValue(nameof(vrWristArmFollow), ref vrWristArmFollow);
			vrWristArmFollow = Mathf.Clamp01(vrWristArmFollow);
			node.TryGetValue(nameof(vrWristPitch), ref vrWristPitch);
			vrWristPitch = Mathf.Clamp(vrWristPitch, MinWristTilt, MaxWristTilt);
			node.TryGetValue(nameof(vrWristYaw), ref vrWristYaw);
			vrWristYaw = Mathf.Clamp(vrWristYaw, MinWristTilt, MaxWristTilt);
			node.TryGetValue(nameof(vrWristLift), ref vrWristLift);
			vrWristLift = Mathf.Clamp(vrWristLift, MinWristOffset, MaxWristOffset);
			node.TryGetValue(nameof(vrWristSide), ref vrWristSide);
			vrWristSide = Mathf.Clamp(vrWristSide, MinWristOffset, MaxWristOffset);
			LoadHologram(node);
			LoadMirror(node);
			LoadInventoryHand(node);
			LoadGrab(node);
			node.TryGetValue(nameof(vrWristTwist), ref vrWristTwist);
			vrWristTwist = Mathf.Clamp(vrWristTwist, MinTwist, MaxTwist);
		}

		#region Layout constants

		// The screen is laid out in "pixels": 1024 x 640, origin at the top left, like the design picture.
		const float ScreenW = 1024, ScreenH = 640;
		const float ScreenMetres = 0.080f;                       // width of the screen on the model
		static readonly Vector3 ScreenCentre = new Vector3(-0.008f, 0.0628f, 0.003f); // in the model's space
		const float LayerStep = 1.5f;                            // pixels between drawn layers, toward the viewer

		// touch, in pixels along the screen's normal (negative is in front of the glass)
		const float PressDepth = -60.0f;     // about 5 mm in front of the glass counts as touching
		const float BehindDepth = 450.0f;    // a fingertip further behind than this is not a touch
		const float ReleaseDepth = -130.0f;  // the finger must come back out this far before the next touch
		const float HoverDepth = -1500.0f;   // the finger dot shows from here (about 12 cm), and the trigger clicks from here
		const float PressCooldown = 0.35f;

		static readonly Color32 BG = new Color32(22, 44, 78, 255);
		static readonly Color32 PANEL = new Color32(40, 70, 112, 255);
		static readonly Color32 LINE = new Color32(84, 130, 178, 255);
		static readonly Color32 CYAN = new Color32(96, 214, 235, 255);
		static readonly Color32 AMBER = new Color32(255, 176, 46, 255);
		static readonly Color32 ORANGE = new Color32(255, 120, 40, 255);
		static readonly Color32 GREEN = new Color32(120, 230, 140, 255);
		static readonly Color32 RED = new Color32(255, 84, 70, 255);
		static readonly Color32 TXT = new Color32(222, 236, 245, 255);
		static readonly Color32 DIM = new Color32(140, 170, 195, 255);
		static readonly Color32 ACTIVE = new Color32(52, 108, 150, 255);
		static readonly Color32 DARK = new Color32(8, 14, 26, 255);

		const float CaseGlow = 0.3f; // how much of its own colour the case gives off in the dark
		static readonly string[] TabNames = { "SUIT", "ACTIONS", "SCIENCE", "MODS", "SCREEN", "APPS" };
		const int ScreenPage = 4, AppsPage = 5;

		#endregion

		class TouchButton
		{
			public Rect area;       // pixels, top-left origin
			public Action onPress;
		}

		class EventEntry
		{
			public string group;    // which module it comes from
			public string label;
			public BaseEvent evt;
		}

		GameObject m_root;          // follows the left controller
		GameObject m_model;
		Transform m_screen;         // 1 unit = 1 screen pixel, x right, y up, the viewer is on the -z side
		Transform m_content;
		Transform m_fingerDot;
		TMP_FontAsset m_font;
		Material m_textMaterial;
		bool m_buildFailed;

		readonly List<TouchButton> m_buttons = new List<TouchButton>();
		readonly List<Action> m_updaters = new List<Action>();
		string m_signature;
		float m_nextRefresh;
		float m_nextLayerCheck;
		int m_layer = -1;

		int m_page;
		int m_listOffset;
		float m_faceRoll; // degrees the device is rolled around the arm toward the eyes
		bool m_confirmHelmet;
		float m_confirmShownAt;
		bool m_fingerDown;
		float m_lastPress;
		float m_flashUntil;
		Vector3 m_armAxis;
		bool m_dotFlashing;
		SteamVR_Action_Boolean_Source m_trigger;
		bool m_triggerFailed;

		KerbalEVA m_eva;
		bool m_evaKnown;
		readonly List<EventEntry> m_actionEvents = new List<EventEntry>();
		readonly List<EventEntry> m_scienceEvents = new List<EventEntry>();
		readonly List<EventEntry> m_modEvents = new List<EventEntry>();
		readonly List<PartResource> m_modResources = new List<PartResource>();

		static Mesh s_quad;
		static readonly Dictionary<long, Material> s_flat = new Dictionary<long, Material>();
		static Shader s_flatShader;
		float m_builtBrightness = -1;

		void OnDestroy()
		{
			try
			{
				if (m_hologramOn) StopHologram(InteractionSystem.Instance != null ? InteractionSystem.Instance.LeftHand : null);
			}
			catch (Exception e)
			{
				Utils.LogWarning("Wrist hologram could not be put away: " + e.Message);
			}
			if (s_current == this) s_current = null;
			DropHeldShape();
			DestroyDeviceHolder();
			try { DestroyMirror(); } catch (Exception e) { Utils.LogWarning("Wrist flat screen could not be put away: " + e.Message); }
			try { DestroyHologramPicture(); } catch (Exception e) { Utils.LogWarning("Wrist hologram picture could not be put away: " + e.Message); }
			if (m_root != null) Destroy(m_root);
			if (m_textMaterial != null) Destroy(m_textMaterial);
		}

		void LateUpdate()
		{
			try
			{
				Tick();
			}
			catch (Exception e)
			{
				// never let the wrist computer break the flight scene
				if (!m_buildFailed)
				{
					m_buildFailed = true;
					Utils.LogError("Wrist computer stopped: " + e);
					if (m_root != null) m_root.SetActive(false);
					// leave the game's menu canvas as it was found
					try
					{
						if (m_hologramOn) StopHologram(InteractionSystem.Instance != null ? InteractionSystem.Instance.LeftHand : null);
						if (m_mirrorShowing) HideMirror();
					}
					catch (Exception stopError)
					{
						Utils.LogError("Wrist hologram could not be put away: " + stopError);
					}
				}
			}
		}

		void Tick()
		{
			if (m_buildFailed) return;

			Hand leftHand = InteractionSystem.Instance != null ? InteractionSystem.Instance.LeftHand : null;
			Hand rightHand = InteractionSystem.Instance != null ? InteractionSystem.Instance.RightHand : null;
			KerbalEVA eva = null;
			bool show = vrWristComputer && Core.IsVrRunning && leftHand != null && leftHand.handObject != null &&
				leftHand.handObject.activeInHierarchy && FlightGlobals.ActiveVessel != null;
			if (show)
			{
				// outside it is the kerbal's suit computer; inside the ship only the flat screen page applies
				if (FlightGlobals.ActiveVessel.isEVA) eva = FlightGlobals.ActiveVessel.evaController;
				show = eva != null || (vrWristInCockpit && Scene.IsInIVA());
			}

			if (!show)
			{
				if (m_hologramOn) StopHologram(leftHand);
				if (m_mirrorShowing) HideMirror();
				if (m_root != null && m_root.activeSelf) m_root.SetActive(false);
				DropHeldShape();
				return;
			}

			if (m_root != null && !Mathf.Approximately(m_builtBrightness, vrWristBrightness))
			{
				// the brightness is in the colours, so everything is made again
				if (m_mirrorShowing) HideMirror();
				Destroy(m_root);
				m_root = null;
				s_flat.Clear();
			}
			if (m_root == null)
			{
				Build();
				DeviceBackOnArm(null); // a new device is on the arm
			}
			if (!m_root.activeSelf) m_root.SetActive(true);

			if (eva != m_eva || !m_evaKnown)
			{
				m_evaKnown = true;
				m_eva = eva;
				if (DeviceOffArm) DeviceBackOnArm("going in or out of the ship");
				m_page = eva != null ? 0 : ScreenPage;
				m_listOffset = 0;
				m_confirmHelmet = false;
				m_signature = null;
			}

			Place(leftHand);
			UpdateDeviceGrab(leftHand, rightHand);
			if (!DeviceOffArm && m_root.transform.parent != leftHand.transform) Place(leftHand); // it just came back
			MatchLayer(leftHand);

			if (m_confirmHelmet && Time.unscaledTime - m_confirmShownAt > 10.0f) m_confirmHelmet = false;

			if (Time.unscaledTime >= m_nextRefresh || m_signature == null)
			{
				m_nextRefresh = Time.unscaledTime + 0.25f;
				Gather();
				string signature = Signature();
				if (signature != m_signature)
				{
					m_signature = signature;
					Rebuild();
				}
				for (int i = 0; i < m_updaters.Count; i++) m_updaters[i]();
			}

			UpdateHologram(leftHand, rightHand);
			UpdateHeldItem(rightHand);
			UpdateMirror(rightHand);
			if (rightHand != null) Touch(rightHand);
		}

		#region Placement

		// the camera that is the player's head: the ship's inside camera when inside, the flight camera outside
		static Camera HeadCamera()
		{
			if (Scene.IsInIVA() && InternalCamera.Instance != null)
			{
				Camera inside = InternalCamera.Instance.GetComponent<Camera>();
				if (inside != null) return inside;
			}
			return FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
		}

		void Place(Hand leftHand)
		{
			Transform hand = leftHand.transform;
			Transform space = hand.parent; // the play space: real metres, y up

			// The model's own axes: +x toward the hand, +y out of the screen, +z away from the wearer when the arm
			// is held across the chest.  In the controller's space +z points forward out of the hand, +y is the
			// thumb side and, for the left hand, -x is the back of the hand.
			Quaternion handRotation = hand.localRotation;
			Vector3 wrist = hand.localPosition + handRotation * new Vector3(0.0f, -0.03f, -0.15f);
			try
			{
				// the wrist is where the tracked hand's wrist bone is; the controller's own origin is out in front of the hand
				Transform bone = leftHand.handSkeleton != null ? leftHand.handSkeleton.wrist : null;
				if (bone != null && space != null) wrist = space.InverseTransformPoint(bone.position);
				else if (bone != null) wrist = bone.position;
			}
			catch (Exception)
			{
				// the skeleton isn't ready yet
			}

			Vector3 towardHand = handRotation * Vector3.forward;
			Vector3 backOfHand = handRotation * Vector3.left;

			Camera head = HeadCamera();
			if (vrWristPredictArm && head != null && space != null)
			{
				// Work out where the arm is, the way a game character's arm is posed: the shoulder hangs below and to
				// the left of the head, the elbow is where an upper arm and a forearm of normal length meet between
				// the shoulder and the wrist, bending down and outward.
				Vector3 headPosition = space.InverseTransformPoint(head.transform.position);
				Vector3 headForward = space.InverseTransformDirection(head.transform.forward);
				headForward.y = 0;
				if (headForward.sqrMagnitude < 0.0001f)
				{
					headForward = space.InverseTransformDirection(head.transform.up);
					headForward.y = 0;
				}
				headForward.Normalize();
				Vector3 headRight = Vector3.Cross(Vector3.up, headForward);

				Vector3 shoulder = headPosition - Vector3.up * 0.22f - headRight * 0.19f - headForward * 0.07f;
				const float upperArm = 0.30f, forearm = 0.27f;

				Vector3 reach = wrist - shoulder;
				float distance = reach.magnitude;
				if (distance > 0.001f)
				{
					Vector3 direction = reach / distance;
					Vector3 elbow;
					if (distance >= upperArm + forearm - 0.005f)
					{
						// arm out straight
						elbow = wrist - direction * forearm;
					}
					else
					{
						distance = Mathf.Max(distance, Mathf.Abs(upperArm - forearm) + 0.005f);
						float along = (upperArm * upperArm - forearm * forearm + distance * distance) / (2 * distance);
						float out2 = upperArm * upperArm - along * along;
						Vector3 bend = Vector3.down * 0.5f - headRight - headForward * 0.2f;
						bend -= direction * Vector3.Dot(bend, direction);
						if (bend.sqrMagnitude < 0.0001f) bend = Vector3.down - direction * Vector3.Dot(Vector3.down, direction);
						elbow = shoulder + direction * along + bend.normalized * Mathf.Sqrt(Mathf.Max(out2, 0));
					}

					Vector3 predicted = wrist - elbow;
					if (predicted.sqrMagnitude > 0.0001f)
					{
						predicted.Normalize();
						// a little smoothing, so small head movements don't shake the device
						if (m_armAxis.sqrMagnitude < 0.5f) m_armAxis = predicted;
						m_armAxis = Vector3.Slerp(m_armAxis, predicted, 1 - Mathf.Exp(-Time.unscaledDeltaTime * 25)).normalized;
						// A wrist can only bend so far, and the hand is the part that is really tracked: the device turns
						// mostly with the hand and is only pulled part of the way toward the predicted forearm.
						Vector3 pulled = Vector3.Slerp(towardHand, m_armAxis, vrWristArmFollow);
						towardHand = Vector3.RotateTowards(towardHand, pulled, 35.0f * Mathf.Deg2Rad, 0.0f).normalized;
					}
				}
			}
			else
			{
				m_armAxis = Vector3.zero;
			}

			// the screen faces the way the back of the hand faces, as far as the arm's direction allows
			Vector3 screenOut = backOfHand - towardHand * Vector3.Dot(backOfHand, towardHand);
			if (screenOut.sqrMagnitude < 0.0001f) screenOut = Vector3.up - towardHand * Vector3.Dot(Vector3.up, towardHand);
			screenOut.Normalize();
			Vector3 away = Vector3.Cross(towardHand, screenOut);

			Quaternion onArm = Quaternion.LookRotation(away, screenOut);
			Quaternion rotation = onArm * Quaternion.AngleAxis(vrWristTwist, Vector3.right) *
				Quaternion.AngleAxis(vrWristYaw, Vector3.up) * Quaternion.AngleAxis(vrWristPitch, Vector3.forward);
			// The screen rolls around the arm toward the eyes, like a watch pushed round the wrist, so it can be read
			// without holding the arm just so.  Only so far, and smoothly.
			if (vrWristFaceHead > 0.5f && head != null && space != null)
			{
				Vector3 arm = towardHand; // the arm's own line, whatever way the device is turned on it
				Vector3 outOfScreen = rotation * Vector3.up;
				outOfScreen -= arm * Vector3.Dot(outOfScreen, arm);
				Vector3 toHead = space.InverseTransformPoint(head.transform.position) - wrist;
				toHead -= arm * Vector3.Dot(toHead, arm);
				// with the head nearly in line with the arm (an arm hanging down) there is no side to turn to: ease off
				float offLine = toHead.magnitude;
				float weight = Mathf.Clamp01((offLine - 0.05f) / 0.10f);
				float wanted = 0;
				if (weight > 0 && outOfScreen.sqrMagnitude > 0.0001f)
				{
					float angle = Vector3.SignedAngle(outOfScreen, toHead, arm);
					// with the head behind the screen the shortest way round flips from side to side: stay on the side it is on
					if (Mathf.Abs(angle) > 120.0f && Mathf.Abs(m_faceRoll) > 1.0f) angle = Mathf.Sign(m_faceRoll) * Mathf.Abs(angle);
					wanted = Mathf.Clamp(angle, -vrWristFaceHead, vrWristFaceHead) * weight;
				}
				m_faceRoll = Mathf.Lerp(m_faceRoll, wanted, 1 - Mathf.Exp(-Time.unscaledDeltaTime * 8));
				rotation = Quaternion.AngleAxis(m_faceRoll, arm) * rotation;
			}
			else m_faceRoll = 0;

			// the sliders move it in its own directions: x up the arm, y off the arm (out of the screen), z sideways
			Vector3 position = wrist + rotation * new Vector3(-vrWristUpArm, vrWristLift, vrWristSide);

			// remembered for a device set on the arm by hand (see UpdateDeviceGrab)
			m_placeWrist = wrist;
			m_placeToward = towardHand;
			m_placeBase = Quaternion.AngleAxis(m_faceRoll, towardHand) * onArm;
			m_placeKnown = space != null;
			if (DeviceOffArm) return; // in a hand or lying somewhere

			if (m_root.transform.parent != hand) m_root.transform.SetParent(hand, false);

			// kept relative to the hand, so it moves with the hand when the hand is updated again just before drawing
			m_root.transform.localRotation = Quaternion.Inverse(handRotation) * rotation;
			m_root.transform.localPosition = Quaternion.Inverse(handRotation) * (position - hand.localPosition);
			m_root.transform.localScale = Vector3.one * vrWristScale;
		}

		void MatchLayer(Hand leftHand)
		{
			// draw with whichever camera draws the glove
			if (Time.unscaledTime < m_nextLayerCheck) return;
			m_nextLayerCheck = Time.unscaledTime + 1.0f;

			int layer = leftHand.gameObject.layer;
			GameObject handObject = leftHand.CurrentHandObject;
			if (handObject != null)
			{
				Renderer renderer = handObject.GetComponentInChildren<Renderer>();
				layer = renderer != null ? renderer.gameObject.layer : handObject.layer;
			}
			if (layer != m_layer)
			{
				m_layer = layer;
				Utils.SetLayer(m_root, layer);
				Utils.Log("Wrist computer drawn on layer " + layer);
			}
		}

		#endregion

		#region Building

		void Build()
		{
			m_root = new GameObject("KVR_WristComputer");
			m_builtBrightness = vrWristBrightness;

			m_font = AssetLoader.Instance != null ? AssetLoader.Instance.GetTmpFont("Futura_Medium_BT") : null;
			if (m_font == null) m_font = UISkinManager.TMPFont;
			if (m_font != null && m_font.material != null)
			{
				// The words are drawn before anything see-through.  Otherwise the helmet's glass, which is see-through and
				// right in front of the eyes, can be drawn first and hide the words when the device is close to the face.
				m_textMaterial = new Material(m_font.material);
				m_textMaterial.renderQueue = Late(2450);
			}

			m_model = new GameObject("Model");
			m_model.transform.SetParent(m_root.transform, false);
			try
			{
				LoadModel(m_model.transform);
			}
			catch (Exception e)
			{
				Utils.LogError("Wrist computer model could not be loaded, showing the screen alone: " + e.Message);
			}

			var screen = new GameObject("Screen");
			m_screen = screen.transform;
			m_screen.SetParent(m_root.transform, false);
			m_screen.localPosition = ScreenCentre;
			// x stays along the arm, y is the top of the text, the viewer looks along +z at the glass
			m_screen.localRotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);
			m_screen.localScale = Vector3.one * (ScreenMetres / ScreenW);

			// the glass itself, always there
			Quad(m_screen, 0, 0, ScreenW, ScreenH, BG, 0);

			m_content = new GameObject("Content").transform;
			m_content.SetParent(m_screen, false);

			m_fingerDot = Quad(m_screen, 0, 0, 22, 22, CYAN, 8).transform;
			m_fingerDot.gameObject.SetActive(false);

			m_layer = -1;
			m_nextLayerCheck = 0;
			m_signature = null;
			Utils.Log("Wrist computer built");
		}

		static Mesh QuadMesh()
		{
			if (s_quad != null) return s_quad;
			s_quad = new Mesh { name = "KVR_WristQuad" };
			s_quad.vertices = new[]
			{
				new Vector3(-0.5f, -0.5f, 0), new Vector3(0.5f, -0.5f, 0), new Vector3(0.5f, 0.5f, 0), new Vector3(-0.5f, 0.5f, 0),
			};
			s_quad.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
			s_quad.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
			// both sides, so it shows whichever way the game culls
			s_quad.triangles = new[] { 0, 3, 2, 0, 2, 1, 0, 2, 3, 0, 1, 2 };
			s_quad.RecalculateBounds();
			return s_quad;
		}

		// A material that draws one flat colour that glows by itself: no lighting, no shadow.  The colour is in a 1x1
		// texture so it works with any shader that has a main texture.  Each drawn layer gets its own place in the
		// drawing order, so the layers stack the same way whether or not the shader keeps track of depth.
		static Material Flat(Color32 colour, int layer)
		{
			return FlatAt(colour, 2400 + Mathf.Clamp(layer, 0, 40));
		}

		// queue: the place in the drawing order (see-through things are 3000 and up)
		// The screens glow by themselves, but anything drawn with the solid things (up to 2500 in the drawing order)
		// is still darkened afterwards by the passes that lay shadow and haze over the finished solid picture: in
		// shade the whole screen went nearly black.  So everything self-lit is moved, in the same order, to just
		// after those passes.
		static int Late(int queue)
		{
			return vrWristLateDraw && queue >= 2400 && queue <= 2500 ? queue + 600 : queue;
		}

		static Material FlatAt(Color32 colour, int queue)
		{
			queue = Late(queue);
			colour = Lit(colour);
			long key = ((long)queue << 32) | ((long)colour.a << 24) | ((long)colour.r << 16) | ((long)colour.g << 8) | colour.b;
			if (s_flat.TryGetValue(key, out Material material) && material != null) return material;

			if (s_flatShader == null)
			{
				// Unity's own unlit shaders first: the game's "unlit" one can be swapped by graphics mods for one that isn't
				s_flatShader = Shader.Find("Unlit/Texture") ?? Shader.Find("Unlit/Transparent") ?? Shader.Find("KSP/Unlit");
				Utils.Log("Wrist computer screen uses shader: " + (s_flatShader != null ? s_flatShader.name : "none"));
			}
			material = new Material(s_flatShader);
			material.mainTexture = Pixel(colour);
			material.renderQueue = queue;
			s_flat[key] = material;
			return material;
		}

		// the screen's brightness setting, applied to a colour
		static Color32 Lit(Color32 colour)
		{
			float k = vrWristBrightness;
			return new Color32((byte)Mathf.Min(colour.r * k, 255), (byte)Mathf.Min(colour.g * k, 255), (byte)Mathf.Min(colour.b * k, 255), colour.a);
		}

		static Texture2D Pixel(Color32 colour)
		{
			var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
			texture.SetPixel(0, 0, colour);
			texture.Apply();
			return texture;
		}

		// x, y: top-left corner in screen pixels
		GameObject Quad(Transform parent, float x, float y, float w, float h, Color32 colour, int layer)
		{
			var quad = new GameObject("Quad");
			quad.transform.SetParent(parent, false);
			quad.transform.localPosition = new Vector3(x + w * 0.5f - ScreenW * 0.5f, ScreenH * 0.5f - (y + h * 0.5f), -layer * LayerStep);
			quad.transform.localScale = new Vector3(w, h, 1);
			quad.AddComponent<MeshFilter>().sharedMesh = QuadMesh();
			var renderer = quad.AddComponent<MeshRenderer>();
			renderer.sharedMaterial = Flat(colour, layer);
			renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			renderer.receiveShadows = false;
			if (m_layer >= 0) quad.layer = m_layer;
			return quad;
		}

		void Frame(Transform parent, float x, float y, float w, float h, Color32 fill, Color32 border, float thickness, int layer)
		{
			Quad(parent, x, y, w, h, border, layer);
			Quad(parent, x + thickness, y + thickness, w - 2 * thickness, h - 2 * thickness, fill, layer + 1);
		}

		// The text is sized to fill the height of its box, and shrinks to fit the width.
		TextMeshPro Label(Transform parent, float x, float y, float w, float h, string text, Color32 colour, TextAlignmentOptions alignment, int layer)
		{
			var go = new GameObject("Label");
			go.transform.SetParent(parent, false);
			var label = go.AddComponent<TextMeshPro>();
			if (m_font != null) label.font = m_font;
			if (m_textMaterial != null) label.fontSharedMaterial = m_textMaterial;
			label.richText = false;
			label.enableWordWrapping = false;
			label.enableAutoSizing = true;
			label.fontSizeMin = 1.0f;
			label.fontSizeMax = 4000.0f;
			label.alignment = alignment;
			label.color = Lit(colour);
			label.rectTransform.pivot = new Vector2(0.5f, 0.5f);
			label.rectTransform.sizeDelta = new Vector2(w, h);
			go.transform.localPosition = new Vector3(x + w * 0.5f - ScreenW * 0.5f, ScreenH * 0.5f - (y + h * 0.5f), -layer * LayerStep);
			label.text = text ?? "";
			var renderer = go.GetComponent<MeshRenderer>();
			if (renderer != null)
			{
				renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
				renderer.receiveShadows = false;
			}
			if (m_layer >= 0) go.layer = m_layer;
			return label;
		}

		void Button(float x, float y, float w, float h, string label, string sub, Color32 subColour, bool lit, bool enabled, Action onPress)
		{
			Frame(m_content, x, y, w, h, lit ? ACTIVE : PANEL, lit ? CYAN : LINE, lit ? 4 : 2, 2);
			Color32 colour = enabled ? TXT : DIM;
			if (string.IsNullOrEmpty(sub))
			{
				Label(m_content, x + 12, y + h * 0.28f, w - 24, h * 0.44f, label, colour, TextAlignmentOptions.Center, 4);
			}
			else
			{
				Label(m_content, x + 12, y + h * 0.16f, w - 24, h * 0.42f, label, colour, TextAlignmentOptions.Center, 4);
				Label(m_content, x + 12, y + h * 0.62f, w - 24, h * 0.24f, sub, subColour, TextAlignmentOptions.Center, 4);
			}
			if (enabled && onPress != null) m_buttons.Add(new TouchButton { area = new Rect(x, y, w, h), onPress = onPress });
		}

		#endregion

		#region Model loading

		// Reads the model written by Blender (exported with Blender's own axes: x toward the hand, y away from the
		// wearer, z out of the screen) and turns it to Unity's: (x, z, y), with the triangle order reversed.
		static void LoadModel(Transform parent)
		{
			string folder = Path.Combine(KSPUtil.ApplicationRootPath, "GameData", "KerbalVR", "PluginData", "WristComputer");
			string objPath = Path.Combine(folder, "eva_wrist_unit.obj");
			string mtlPath = Path.Combine(folder, "eva_wrist_unit.mtl");

			var colours = new Dictionary<string, Color>();
			if (File.Exists(mtlPath))
			{
				string current = null;
				foreach (string raw in File.ReadAllLines(mtlPath))
				{
					string line = raw.Trim();
					if (line.StartsWith("newmtl ")) current = line.Substring(7).Trim();
					else if (line.StartsWith("Kd ") && current != null)
					{
						string[] parts = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
						if (parts.Length >= 4) colours[current] = new Color(Number(parts[1]), Number(parts[2]), Number(parts[3]), 1);
					}
				}
			}

			var positions = new List<Vector3>();
			var normals = new List<Vector3>();
			var groups = new Dictionary<string, MeshBuilder>();
			MeshBuilder builder = null;
			bool skip = false;

			foreach (string raw in File.ReadAllLines(objPath))
			{
				if (raw.Length < 2) continue;
				string[] parts = raw.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
				if (parts.Length == 0) continue;
				switch (parts[0])
				{
					case "o":
						// the screen is drawn by the code
						skip = parts.Length > 1 && parts[1].StartsWith("Screen");
						break;
					case "v":
						positions.Add(new Vector3(Number(parts[1]), Number(parts[3]), Number(parts[2])));
						break;
					case "vn":
						normals.Add(new Vector3(Number(parts[1]), Number(parts[3]), Number(parts[2])));
						break;
					case "usemtl":
						string name = parts.Length > 1 ? parts[1] : "default";
						if (!groups.TryGetValue(name, out builder)) groups[name] = builder = new MeshBuilder();
						break;
					case "f":
						if (skip) break;
						if (builder == null && !groups.TryGetValue("default", out builder)) groups["default"] = builder = new MeshBuilder();
						// a fan, in reversed order
						for (int i = 2; i + 1 < parts.Length; i++)
						{
							builder.Add(parts[1], positions, normals);
							builder.Add(parts[i + 1], positions, normals);
							builder.Add(parts[i], positions, normals);
						}
						break;
				}
			}

			// The case is lit by the sun like any part, but it also glows a little by itself, so in the kerbal's own
			// shadow (an arm hanging at the side) the device doesn't go black around its screen.
			Shader glowing = Shader.Find("KSP/Emissive/Diffuse");
			Shader lit = glowing ?? Shader.Find("KSP/Diffuse");
			Utils.Log("Wrist computer case uses shader: " + (lit != null ? lit.name : "none"));
			int triangles = 0;
			foreach (var pair in groups)
			{
				if (pair.Value.vertices.Count == 0) continue;
				Color colour;
				if (!colours.TryGetValue(pair.Key, out colour)) colour = Color.gray;

				var mesh = new Mesh { name = "KVR_Wrist_" + pair.Key };
				mesh.SetVertices(pair.Value.vertices);
				if (pair.Value.normals.Count == pair.Value.vertices.Count) mesh.SetNormals(pair.Value.normals);
				mesh.SetTriangles(pair.Value.indices, 0);
				if (pair.Value.normals.Count != pair.Value.vertices.Count) mesh.RecalculateNormals();
				mesh.RecalculateBounds();
				triangles += pair.Value.indices.Count / 3;

				var go = new GameObject(pair.Key);
				go.transform.SetParent(parent, false);
				go.AddComponent<MeshFilter>().sharedMesh = mesh;
				var renderer = go.AddComponent<MeshRenderer>();
				bool glows = pair.Key.StartsWith("LED_");
				if (glows || lit == null)
				{
					renderer.sharedMaterial = Flat(glows ? (Color32)Color.Lerp(colour, Color.white, 0.35f) : (Color32)colour, 0);
				}
				else
				{
					var material = new Material(lit);
					material.mainTexture = Pixel(colour);
					if (glowing != null && material.HasProperty("_EmissiveColor")) material.SetColor("_EmissiveColor", colour * CaseGlow);
					renderer.sharedMaterial = material;
				}
				renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			}
			Utils.Log($"Wrist computer model loaded: {groups.Count} materials, {triangles} triangles");
		}

		class MeshBuilder
		{
			public readonly List<Vector3> vertices = new List<Vector3>();
			public readonly List<Vector3> normals = new List<Vector3>();
			public readonly List<int> indices = new List<int>();

			// corner: "v", "v/vt", "v//vn" or "v/vt/vn", counted from 1
			public void Add(string corner, List<Vector3> allPositions, List<Vector3> allNormals)
			{
				string[] ids = corner.Split('/');
				int v = int.Parse(ids[0], CultureInfo.InvariantCulture);
				vertices.Add(allPositions[v > 0 ? v - 1 : allPositions.Count + v]);
				if (ids.Length >= 3 && ids[2].Length > 0)
				{
					int n = int.Parse(ids[2], CultureInfo.InvariantCulture);
					normals.Add(allNormals[n > 0 ? n - 1 : allNormals.Count + n]);
				}
				indices.Add(vertices.Count - 1);
			}
		}

		static float Number(string text)
		{
			return float.Parse(text, CultureInfo.InvariantCulture);
		}

		#endregion

		#region What the kerbal has

		static readonly Regex s_tags = new Regex("<[^>]+>");

		void Gather()
		{
			m_actionEvents.Clear();
			m_scienceEvents.Clear();
			m_modEvents.Clear();
			m_modResources.Clear();
			if (m_eva == null || m_eva.part == null) return;

			Assembly stock = typeof(Part).Assembly;
			Assembly ours = typeof(KerbalVR_WristComputer).Assembly;

			foreach (PartModule module in m_eva.part.Modules)
			{
				if (module == null || module.Events == null) continue;
				Assembly from = module.GetType().Assembly;
				if (from == ours) continue;

				List<EventEntry> list;
				if (module is ModuleScienceExperiment || module is ModuleScienceContainer) list = m_scienceEvents;
				else if (from == stock) list = m_actionEvents;
				else list = m_modEvents;

				foreach (BaseEvent evt in module.Events)
				{
					if (evt == null || !evt.active || !evt.guiActive || string.IsNullOrEmpty(evt.guiName)) continue;
					list.Add(new EventEntry
					{
						group = from == stock ? "" : Spaced(module.GetType().Name).ToUpperInvariant(),
						label = s_tags.Replace(evt.guiName, "").Trim(),
						evt = evt,
					});
				}
			}

			foreach (PartResource resource in m_eva.part.Resources)
			{
				if (resource == null || resource == m_eva.propellantResource) continue;
				if (resource.resourceName == "Oxygen" || resource.resourceName == "ElectricCharge") continue;
				m_modResources.Add(resource);
			}
		}

		static string Spaced(string typeName)
		{
			if (typeName.StartsWith("Module") && typeName.Length > 6) typeName = typeName.Substring(6);
			var result = new StringBuilder();
			for (int i = 0; i < typeName.Length; i++)
			{
				if (i > 0 && char.IsUpper(typeName[i]) && !char.IsUpper(typeName[i - 1])) result.Append(' ');
				result.Append(typeName[i]);
			}
			return result.ToString();
		}

		PartResource Resource(string name)
		{
			if (m_eva == null || m_eva.part == null) return null;
			foreach (PartResource resource in m_eva.part.Resources)
			{
				if (resource != null && resource.resourceName == name) return resource;
			}
			return null;
		}

		BaseEvent FindEvent(Predicate<PartModule> whichModule, string nameContains)
		{
			if (m_eva == null || m_eva.part == null) return null;
			foreach (PartModule module in m_eva.part.Modules)
			{
				if (module == null || module.Events == null || !whichModule(module)) continue;
				foreach (BaseEvent evt in module.Events)
				{
					if (evt != null && evt.name != null && evt.name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) >= 0 &&
						evt.name.IndexOf("Neck", StringComparison.OrdinalIgnoreCase) < 0)
					{
						return evt;
					}
				}
			}
			return null;
		}

		const BindingFlags AnyMember = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

		// null when the game has no such member
		bool? EvaBool(string member)
		{
			if (m_eva == null) return null;
			try
			{
				Type type = typeof(KerbalEVA);
				FieldInfo field = type.GetField(member, AnyMember);
				if (field != null && field.FieldType == typeof(bool)) return (bool)field.GetValue(m_eva);
				PropertyInfo property = type.GetProperty(member, AnyMember);
				if (property != null && property.PropertyType == typeof(bool)) return (bool)property.GetValue(m_eva, null);
				MethodInfo method = type.GetMethod(member, AnyMember, null, Type.EmptyTypes, null);
				if (method != null && method.ReturnType == typeof(bool)) return (bool)method.Invoke(m_eva, null);
			}
			catch (Exception e)
			{
				Utils.LogWarning("Wrist computer could not read " + member + ": " + e.Message);
			}
			return null;
		}

		bool? HelmetOn() { return EvaBool("isHelmetEnabled"); }

		BaseEvent HelmetEvent() { return FindEvent(module => module is KerbalEVA, "Helmet"); }

		bool HelmetAvailable()
		{
			BaseEvent evt = HelmetEvent();
			if (evt != null) return evt.active && evt.guiActive;
			return typeof(KerbalEVA).GetMethod("ToggleHelmet", AnyMember, null, Type.EmptyTypes, null) != null;
		}

		void ToggleHelmet()
		{
			try
			{
				BaseEvent evt = HelmetEvent();
				if (evt != null)
				{
					evt.Invoke();
					return;
				}
				MethodInfo method = typeof(KerbalEVA).GetMethod("ToggleHelmet", AnyMember, null, Type.EmptyTypes, null);
				if (method != null) method.Invoke(m_eva, null);
				else Utils.PostScreenMessage("The helmet can't be changed here");
			}
			catch (Exception e)
			{
				Utils.LogError("Wrist computer could not change the helmet: " + e);
			}
		}

		BaseEvent ChuteEvent() { return FindEvent(module => module.GetType().Name == "ModuleEvaChute", "Deploy"); }

		void OpenKerbalMenu()
		{
			// The kerbal's own part menu holds the inventory, and whatever inventory mods (KIS, KAS) add to the
			// kerbal.  It opens like any part menu, so it shows as the hologram above the screen.
			try
			{
				var controller = UIPartActionController.Instance;
				if (controller == null || m_eva == null || m_eva.part == null)
				{
					Utils.PostScreenMessage("The inventory can't be opened right now");
					return;
				}
				controller.SelectPart(m_eva.part, false, false);
				m_scrollToInventory = Time.unscaledTime + 2.0f;

				bool kis = false;
				foreach (PartModule module in m_eva.part.Modules)
				{
					if (module != null && module.GetType().Name.IndexOf("KISInventory", StringComparison.OrdinalIgnoreCase) >= 0) kis = true;
				}
				Utils.Log("Wrist computer opened the kerbal's menu for the inventory; KIS inventory on the kerbal: " + (kis ? "yes" : "no"));
			}
			catch (Exception e)
			{
				Utils.LogError("Wrist computer could not open the kerbal's menu: " + e);
			}
		}

		#endregion

		#region Pages

		string Signature()
		{
			var s = new StringBuilder();
			s.Append(m_page).Append('|').Append(m_confirmHelmet).Append('|').Append(m_listOffset).Append('|');
			s.Append(MirrorState()).Append('|').Append(m_eva != null).Append('|');
			if (m_page == AppsPage) AppendApps(s);
			Vessel active = FlightGlobals.ActiveVessel;
			if (m_eva == null) return s.Append(active != null ? active.vesselName : "").ToString();
			s.Append(m_eva.vessel != null ? m_eva.vessel.vesselName : "").Append('|');

			if (m_confirmHelmet)
			{
				s.Append(EvaBool("CanSafelyRemoveHelmet"));
				return s.ToString();
			}

			switch (m_page)
			{
				case 0:
					BaseEvent chute = ChuteEvent();
					s.Append(HelmetOn()).Append(HelmetAvailable()).Append(m_eva.lampOn).Append(m_eva.JetpackDeployed)
						.Append(chute != null && chute.active).Append(m_eva.CanPlantFlag())
						.Append(Scene.IsFirstPersonEVA()).Append(Resource("Oxygen") != null).Append(Resource("ElectricCharge") != null);
					break;
				case 1: AppendEvents(s, m_actionEvents); break;
				case 2: AppendEvents(s, m_scienceEvents); break;
				case 3:
					AppendEvents(s, m_modEvents);
					foreach (PartResource resource in m_modResources) s.Append(resource.resourceName).Append(';');
					break;
			}
			return s.ToString();
		}

		static void AppendEvents(StringBuilder s, List<EventEntry> events)
		{
			foreach (EventEntry entry in events) s.Append(entry.group).Append(':').Append(entry.label).Append(';');
		}

		void Rebuild()
		{
			for (int i = m_content.childCount - 1; i >= 0; i--) Destroy(m_content.GetChild(i).gameObject);
			m_buttons.Clear();
			m_updaters.Clear();
			if (m_eva == null && m_page != AppsPage) m_page = ScreenPage;

			BuildHeader();
			if (m_confirmHelmet && m_eva != null)
			{
				BuildHelmetConfirm();
			}
			else
			{
				switch (m_page)
				{
					case 0: BuildSuitPage(); break;
					case 1: BuildListPage(m_actionEvents, "Nothing to do right now", 22, 980, 2); break;
					case 2: BuildListPage(m_scienceEvents, "No science to do right now", 22, 980, 2); break;
					case 3: BuildModsPage(); break;
					case ScreenPage: BuildScreenPage(); break;
					case AppsPage: BuildAppsPage(); break;
				}
				BuildTabs();
			}

			if (m_layer >= 0) Utils.SetLayer(m_content.gameObject, m_layer);
		}

		void BuildHeader()
		{
			Quad(m_content, 0, 0, ScreenW, 62, PANEL, 1);
			Quad(m_content, 0, 62, ScreenW, 3, ORANGE, 1);

			Vessel vessel = m_eva != null ? m_eva.vessel : FlightGlobals.ActiveVessel;
			string name = vessel != null ? vessel.vesselName : "";
			string trait = "";
			if (m_eva != null && m_eva.part.protoModuleCrew != null && m_eva.part.protoModuleCrew.Count > 0 && m_eva.part.protoModuleCrew[0].experienceTrait != null)
			{
				trait = m_eva.part.protoModuleCrew[0].experienceTrait.Title ?? "";
			}
			Label(m_content, 22, 12, 420, 38, name.ToUpperInvariant(), TXT, TextAlignmentOptions.Left, 3);
			Label(m_content, 452, 20, 200, 26, trait.ToUpperInvariant(), DIM, TextAlignmentOptions.Left, 3);
			TextMeshPro clock = Label(m_content, 690, 16, 312, 32, "", CYAN, TextAlignmentOptions.Right, 3);
			m_updaters.Add(() =>
			{
				Vessel current = m_eva != null ? m_eva.vessel : FlightGlobals.ActiveVessel;
				if (current != null) clock.text = "MET " + Clock(current.missionTime);
			});
		}

		static string Clock(double seconds)
		{
			if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
			long total = (long)seconds;
			return (total / 3600).ToString("00") + ":" + (total / 60 % 60).ToString("00") + ":" + (total % 60).ToString("00");
		}

		void BuildTabs()
		{
			Quad(m_content, 0, 564, ScreenW, 2, LINE, 1);
			Quad(m_content, 0, 566, ScreenW, 74, PANEL, 1);
			// the suit pages are for outside; inside the ship only the two that work there are drawn
			int first = m_eva != null ? 0 : ScreenPage;
			float width = ScreenW / (TabNames.Length - first);
			for (int page0 = first; page0 < TabNames.Length; page0++)
			{
				int page = page0, i = page0 - first;
				if (page == m_page)
				{
					Quad(m_content, i * width, 566, width, 74, ACTIVE, 2);
					Quad(m_content, i * width, 566, width, 6, ORANGE, 3);
				}
				Label(m_content, i * width + 10, 586, width - 20, 34, TabNames[page], page == m_page ? TXT : DIM, TextAlignmentOptions.Center, 4);
				m_buttons.Add(new TouchButton
				{
					area = new Rect(i * width, 560, width, 80),
					onPress = () =>
					{
						m_page = page;
						m_listOffset = 0;
					},
				});
			}
		}

		// A bar that follows a resource on the kerbal.
		void Gauge(float x, float y, float w, float h, string title, Func<PartResource> resource, Color32 colour)
		{
			Frame(m_content, x, y, w, h, PANEL, LINE, 2, 2);
			Label(m_content, x + 16, y + h * 0.08f, w * 0.6f, h * 0.26f, title, DIM, TextAlignmentOptions.Left, 4);
			TextMeshPro value = Label(m_content, x + w * 0.55f, y + h * 0.05f, w * 0.45f - 16, h * 0.34f, "", TXT, TextAlignmentOptions.Right, 4);
			float barX = x + 16, barY = y + h * 0.46f, barW = w - 32, barH = h * 0.26f;
			Frame(m_content, barX, barY, barW, barH, DARK, LINE, 2, 4);
			GameObject fill = Quad(m_content, barX + 5, barY + 5, barW - 10, barH - 10, colour, 6);
			GameObject low = Quad(m_content, barX + 5, barY + 5, barW - 10, barH - 10, RED, 6);
			TextMeshPro detail = Label(m_content, x + 16, y + h * 0.76f, w - 32, h * 0.18f, "", DIM, TextAlignmentOptions.Left, 4);

			float fullWidth = barW - 10;
			float left = barX + 5 - ScreenW * 0.5f;
			m_updaters.Add(() =>
			{
				PartResource current = resource();
				double amount = current != null ? current.amount : 0, max = current != null ? current.maxAmount : 0;
				float fraction = max > 0 ? Mathf.Clamp01((float)(amount / max)) : 0;
				bool isLow = fraction < 0.2f;
				value.text = Mathf.RoundToInt(fraction * 100) + "%";
				detail.text = amount.ToString("0.00", CultureInfo.InvariantCulture) + " / " + max.ToString("0.00", CultureInfo.InvariantCulture) + (isLow ? "   LOW" : "");
				GameObject shown = isLow ? low : fill, hidden = isLow ? fill : low;
				hidden.SetActive(false);
				shown.SetActive(fraction > 0.001f);
				Vector3 scale = shown.transform.localScale;
				scale.x = Mathf.Max(fullWidth * fraction, 0.01f);
				shown.transform.localScale = scale;
				Vector3 position = shown.transform.localPosition;
				position.x = left + scale.x * 0.5f;
				shown.transform.localPosition = position;
			});
		}

		void BuildSuitPage()
		{
			bool hasOxygen = Resource("Oxygen") != null;
			bool hasPower = Resource("ElectricCharge") != null;
			int gauges = 1 + (hasOxygen ? 1 : 0) + (hasPower ? 1 : 0);

			// left column: gauges, then a row of readings
			float y = 82, gaugeH = gauges == 1 ? 180 : 118;
			Gauge(22, y, 448, gaugeH, "JETPACK FUEL", () => m_eva != null ? m_eva.propellantResource : null, CYAN);
			y += gaugeH + 12;
			if (hasOxygen)
			{
				Gauge(22, y, 448, gaugeH, "OXYGEN", () => Resource("Oxygen"), GREEN);
				y += gaugeH + 12;
			}
			if (hasPower)
			{
				Gauge(22, y, 448, gaugeH, "SUIT POWER", () => Resource("ElectricCharge"), AMBER);
				y += gaugeH + 12;
			}

			Frame(m_content, 22, 472, 448, 76, PANEL, LINE, 2, 2);
			string[] titles = { "PRESS", "TEMP", "G" };
			var readings = new TextMeshPro[3];
			for (int i = 0; i < 3; i++)
			{
				Label(m_content, 40 + i * 148, 480, 130, 20, titles[i], DIM, TextAlignmentOptions.Left, 4);
				readings[i] = Label(m_content, 40 + i * 148, 504, 130, 34, "", TXT, TextAlignmentOptions.Left, 4);
			}
			m_updaters.Add(() =>
			{
				Vessel vessel = m_eva != null ? m_eva.vessel : null;
				if (vessel == null) return;
				readings[0].text = vessel.staticPressurekPa.ToString("0", CultureInfo.InvariantCulture) + " kPa";
				readings[1].text = (vessel.externalTemperature - 273.15).ToString("0", CultureInfo.InvariantCulture) + " C";
				readings[2].text = vessel.geeForce.ToString("0.0", CultureInfo.InvariantCulture);
			});

			// right column: 2 x 3 buttons
			bool? helmetOn = HelmetOn();
			bool helmetAvailable = HelmetAvailable();
			BaseEvent chute = ChuteEvent();
			bool chuteReady = chute != null && chute.active;
			bool canFlag = m_eva.CanPlantFlag();

			const float bx = 494, by = 82, bw = 248, bh = 108, gap = 11;
			Button(bx, by, bw, bh, "HELMET", !helmetAvailable ? "LOCKED" : helmetOn == null ? "" : helmetOn.Value ? "ON" : "OFF",
				helmetOn == true ? CYAN : AMBER, helmetOn == true, helmetAvailable, PressHelmet);
			Button(bx + bw + gap, by, bw, bh, "INVENTORY", "", TXT, false, true, OpenKerbalMenu);
			Button(bx, by + bh + gap, bw, bh, "LAMP", m_eva.lampOn ? "ON" : "OFF", m_eva.lampOn ? CYAN : DIM, m_eva.lampOn, true, () => m_eva.ToggleLamp());
			Button(bx + bw + gap, by + bh + gap, bw, bh, "JETPACK", m_eva.JetpackDeployed ? "ON" : "OFF", m_eva.JetpackDeployed ? CYAN : DIM, m_eva.JetpackDeployed, true, () => m_eva.ToggleJetpack());
			Button(bx, by + 2 * (bh + gap), bw, bh, "CHUTE", chuteReady ? "READY" : "N/A", chuteReady ? TXT : DIM, false, chuteReady, () =>
			{
				BaseEvent deploy = ChuteEvent();
				if (deploy != null && deploy.active) deploy.Invoke();
			});
			Button(bx + bw + gap, by + 2 * (bh + gap), bw, bh, "PLANT FLAG", canFlag ? "" : "N/A", DIM, false, canFlag, () =>
			{
				if (m_eva.CanPlantFlag()) m_eva.PlantFlag();
			});
			// the same as the C key: look out of the kerbal's eyes, or from outside
			bool firstPerson = Scene.IsFirstPersonEVA();
			Button(bx, by + 3 * (bh + gap), bw, bh, "VIEW", firstPerson ? "EYES" : "OUTSIDE", firstPerson ? CYAN : AMBER, false, true, ToggleView);
			Button(bx + bw + gap, by + 3 * (bh + gap), bw, bh, "RECENTRE", "", TXT, false, true, () => Core.ResetVRPosition());
		}

		void ToggleView()
		{
			try
			{
				var manager = FirstPerson.FirstPersonEVA.instance != null ? FirstPerson.FirstPersonEVA.instance.fpCameraManager : null;
				if (manager == null) return;
				if (manager.isFirstPerson)
				{
					// leave first person the way Through The Eyes does it
					MethodInfo reset = manager.GetType().GetMethod("resetCamera", AnyMember, null, new[] { typeof(Vessel) }, null);
					if (reset != null) reset.Invoke(manager, new object[] { FlightGlobals.ActiveVessel });
					else Utils.PostScreenMessage("The view can't be switched from the wrist computer with this version of Through The Eyes");
				}
				else
				{
					Scene.EnterFirstPerson();
				}
				Core.ResetVRPosition();
			}
			catch (Exception e)
			{
				Utils.LogError("Wrist computer could not switch the view: " + e);
			}
		}

		void PressHelmet()
		{
			// taking the helmet off always asks first; putting it on never does
			if (HelmetOn() == false)
			{
				ToggleHelmet();
			}
			else
			{
				m_confirmHelmet = true;
				m_confirmShownAt = Time.unscaledTime;
			}
		}

		void BuildHelmetConfirm()
		{
			bool? safe = EvaBool("CanSafelyRemoveHelmet");
			Quad(m_content, 0, 65, ScreenW, ScreenH - 65, BG, 1);
			Frame(m_content, 40, 90, ScreenW - 80, 250, safe == false ? new Color32(70, 16, 14, 255) : PANEL, safe == false ? RED : AMBER, 5, 2);
			Label(m_content, 70, 112, ScreenW - 140, 78, "TAKE HELMET OFF?", TXT, TextAlignmentOptions.Center, 4);
			string warning = safe == false ? "WARNING: THE AIR HERE IS NOT SAFE TO BREATHE"
				: safe == true ? "The air here is safe to breathe"
				: "Check that the air is safe to breathe first";
			Label(m_content, 70, 214, ScreenW - 140, 44, warning, safe == false ? RED : safe == true ? GREEN : AMBER, TextAlignmentOptions.Center, 4);
			Label(m_content, 70, 280, ScreenW - 140, 30, "This screen closes by itself after 10 seconds", DIM, TextAlignmentOptions.Center, 4);

			// the two answers are far apart, and the safe one is the big one
			Button(40, 370, 560, 230, "CANCEL", "keep helmet on", DIM, true, true, () => m_confirmHelmet = false);
			Button(700, 420, 284, 180, "YES", "take it off", RED, false, true, () =>
			{
				// a poke that is still going from the HELMET button can't also answer this
				if (Time.unscaledTime - m_confirmShownAt < 0.8f) return;
				m_confirmHelmet = false;
				if (HelmetOn() != false) ToggleHelmet();
			});
		}

		// Buttons for a list of actions, in columns; when there are more than fit, the last slot turns the page.
		void BuildListPage(List<EventEntry> events, string emptyText, float x, float width, int columns)
		{
			const float top = 82, rowH = 86, gap = 10;
			const int rows = 5;
			int slots = rows * columns;
			float colW = (width - gap * (columns - 1)) / columns;

			if (events.Count == 0)
			{
				Label(m_content, x, 280, width, 40, emptyText, DIM, TextAlignmentOptions.Center, 4);
				return;
			}

			bool paged = events.Count > slots;
			int perPage = paged ? slots - 1 : slots;
			if (m_listOffset >= events.Count) m_listOffset = 0;

			for (int i = 0; i < perPage && m_listOffset + i < events.Count; i++)
			{
				EventEntry entry = events[m_listOffset + i];
				float bx = x + (i / rows) * (colW + gap), by = top + (i % rows) * (rowH + gap);
				ListButton(bx, by, colW, rowH, entry.group, entry.label, () =>
				{
					if (entry.evt != null && entry.evt.active) entry.evt.Invoke();
				});
			}

			if (paged)
			{
				int last = slots - 1;
				float bx = x + (last / rows) * (colW + gap), by = top + (last % rows) * (rowH + gap);
				int count = events.Count;
				ListButton(bx, by, colW, rowH, "", "MORE...", () =>
				{
					m_listOffset += perPage;
					if (m_listOffset >= count) m_listOffset = 0;
				});
			}
		}

		void ListButton(float x, float y, float w, float h, string group, string label, Action onPress)
		{
			Frame(m_content, x, y, w, h, PANEL, LINE, 2, 2);
			if (string.IsNullOrEmpty(group))
			{
				Label(m_content, x + 18, y + h * 0.26f, w - 36, h * 0.48f, label, TXT, TextAlignmentOptions.Left, 4);
			}
			else
			{
				Label(m_content, x + 18, y + h * 0.10f, w - 36, h * 0.24f, group, ORANGE, TextAlignmentOptions.Left, 4);
				Label(m_content, x + 18, y + h * 0.42f, w - 36, h * 0.46f, label, TXT, TextAlignmentOptions.Left, 4);
			}
			m_buttons.Add(new TouchButton { area = new Rect(x, y, w, h), onPress = onPress });
		}

		void BuildModsPage()
		{
			// left: what mods put on the kerbal (food, water and so on); right: what mods let the kerbal do
			Frame(m_content, 22, 82, 448, 466, PANEL, LINE, 2, 2);
			Label(m_content, 38, 92, 300, 28, "MOD READOUTS", ORANGE, TextAlignmentOptions.Left, 4);
			if (m_modResources.Count == 0)
			{
				Label(m_content, 38, 290, 416, 30, "Nothing from mods on this kerbal", DIM, TextAlignmentOptions.Center, 4);
			}
			for (int i = 0; i < m_modResources.Count && i < 5; i++)
			{
				PartResource resource = m_modResources[i];
				float y = 136 + i * 80;
				string title = resource.info != null && !string.IsNullOrEmpty(resource.info.displayName) ? resource.info.displayName : resource.resourceName;
				Label(m_content, 38, y, 250, 28, title, TXT, TextAlignmentOptions.Left, 4);
				TextMeshPro value = Label(m_content, 290, y, 164, 28, "", TXT, TextAlignmentOptions.Right, 4);
				Frame(m_content, 38, y + 36, 416, 20, DARK, LINE, 2, 4);
				GameObject fill = Quad(m_content, 42, y + 40, 408, 12, GREEN, 6);
				float left = 42 - ScreenW * 0.5f;
				m_updaters.Add(() =>
				{
					float fraction = resource.maxAmount > 0 ? Mathf.Clamp01((float)(resource.amount / resource.maxAmount)) : 0;
					value.text = resource.amount.ToString("0.00", CultureInfo.InvariantCulture);
					fill.SetActive(fraction > 0.001f);
					Vector3 scale = fill.transform.localScale;
					scale.x = Mathf.Max(408 * fraction, 0.01f);
					fill.transform.localScale = scale;
					Vector3 position = fill.transform.localPosition;
					position.x = left + scale.x * 0.5f;
					fill.transform.localPosition = position;
				});
			}

			BuildListPage(m_modEvents, "No mod actions for this kerbal", 494, 508, 1);
		}

		#endregion

		#region Touch

		void Touch(Hand rightHand)
		{
			if (m_deviceHand == rightHand)
			{
				// the hand that carries the device doesn't press its buttons
				if (m_fingerDot.gameObject.activeSelf) m_fingerDot.gameObject.SetActive(false);
				m_fingerDown = true;
				return;
			}

			// the spot is where the hand points, or the fingertip itself once it is close to the glass
			bool pointing = PointAt(rightHand, m_screen, out Vector3 finger, out float tipMetres, out bool byLine);
			float depth = m_screen.InverseTransformPoint(rightHand.FingertipPosition).z; // the fingertip, in screen pixels
			float x = finger.x + ScreenW * 0.5f, y = ScreenH * 0.5f - finger.y;
			bool over = pointing && x >= 0 && x <= ScreenW && y >= 0 && y <= ScreenH;

			// a hand pointing at the hologram above the screen isn't pointing at the screen
			bool hovering = over && (byLine || (depth > HoverDepth && depth < BehindDepth)) && !Fresh(s_overHologramFrame);
			if (hovering) s_overScreenFrame = Time.frameCount;
			if (m_fingerDot.gameObject.activeSelf != hovering) m_fingerDot.gameObject.SetActive(hovering);
			if (hovering) m_fingerDot.localPosition = new Vector3(finger.x, finger.y, -8 * LayerStep);

			// the dot turns orange for a moment when a press is taken
			bool flashing = Time.unscaledTime < m_flashUntil;
			if (flashing != m_dotFlashing)
			{
				m_dotFlashing = flashing;
				m_fingerDot.GetComponent<MeshRenderer>().sharedMaterial = Flat(flashing ? ORANGE : CYAN, 8);
			}

			// pulling the right trigger while the dot is on the screen clicks what the dot is over
			bool triggered = false;
			if (hovering && !m_triggerFailed)
			{
				try
				{
					if (m_trigger == null) m_trigger = SteamVR_Input.GetBooleanAction("default", "PinchIndex")[SteamVR_Input_Sources.RightHand];
					triggered = m_trigger.stateDown;
				}
				catch (Exception e)
				{
					m_triggerFailed = true;
					Utils.LogWarning("Wrist computer can't read the trigger: " + e.Message);
				}
			}

			// pushing the fingertip onto the glass also clicks
			bool touching = hovering && !byLine && depth >= PressDepth;
			bool touched = false;
			if (m_fingerDown)
			{
				// wait for the finger to come away again
				if (!over || depth < ReleaseDepth || depth >= BehindDepth) m_fingerDown = false;
			}
			else if (touching)
			{
				m_fingerDown = true;
				touched = true;
			}

			if (!triggered && !touched) return;
			if (Time.unscaledTime - m_lastPress < PressCooldown) return;
			m_lastPress = Time.unscaledTime;
			m_flashUntil = Time.unscaledTime + 0.2f;

			int hit = -1;
			for (int i = 0; i < m_buttons.Count; i++)
			{
				if (m_buttons[i].area.Contains(new Vector2(x, y)))
				{
					hit = i;
					break;
				}
			}
			Utils.Log($"Wrist computer {(triggered ? "trigger" : "touch")} at {x:0},{y:0}, finger {-depth * ScreenMetres / ScreenW * 1000:0} mm off the glass, {(hit < 0 ? "no button there" : "button " + hit)}");
			if (hit < 0) return;

			HapticUtils.Light(SteamVR_Input_Sources.RightHand);
			try
			{
				m_buttons[hit].onPress();
			}
			catch (Exception e)
			{
				Utils.LogError("Wrist computer button failed: " + e);
			}
			m_signature = null; // redraw at once
		}

		#endregion
	}
}
