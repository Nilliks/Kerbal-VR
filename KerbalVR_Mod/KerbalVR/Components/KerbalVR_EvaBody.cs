using System;
using System.Collections.Generic;
using HarmonyLib;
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
		public static bool vrHideEvaBody = true;
		public static bool vrRealisticHelmet = true;
		public static float vrHelmetScale = 0.35f; // a kerbal's helmet is roughly twice the size of a real one

		public const float MinHelmetScale = 0.3f, MaxHelmetScale = 1.0f;

		public static bool vrEvaKeepUpright = true;  // don't let the walking and running animation tilt the view
		public static float vrEvaWalkSpeed = 3f;   // multipliers on the kerbal's own speeds, first-person VR only
		public static float vrEvaRunSpeed = 3f;
		public static bool vrEvaNoFalling = true;    // the kerbal doesn't tumble over (ragdoll) from bumps and trips
		public static float vrEvaExtraHeight = 0.2f; // metres added to your eye height while standing on the ground
		public const float MaxExtraHeight = 1.5f;
		public static bool vrEvaSmoothWalking = true; // the view moves every drawn frame instead of only on physics steps
		public static bool vrEvaInstantJump = true;   // the jump happens when the button is pressed, without the crouch first
		public static bool vrEvaInstantMovingJump = true; // also while walking or running (needs vrEvaGroundUnderFeetOnly)
		public static bool vrEvaGroundUnderFeetOnly = true; // touching the side of a landed craft does not count as standing on the ground
		public static bool vrEvaQuickStop = true;     // the kerbal stops when the stick is let go instead of coasting on
		public static bool vrStockLadderGrab = false; // the sprint button grabs a ladder in reach, for the game's own ladder climbing
		public static bool vrBoardWithSprint = true;  // at a hatch, the sprint button boards (the B key)
		public static bool vrBoardWithTrigger = false; // at a hatch, the trigger boards, unless a part menu is open or something is under the fingers
		public static bool vrLadderGripStock = true;  // gripping a ladder starts the game's own ladder climbing instead of hand-over-hand
		public const float MinSpeedScale = 0.5f, MaxSpeedScale = 4.0f;

		// The helmet copy is head-sized, so its face opening ends up beside and behind the eyes, outside what a headset
		// shows.  This slides it forward until the rim of the opening comes into the edge of the view.
		public static float vrHelmetForward = 0.10f;
		public const float MinHelmetForward = -0.05f, MaxHelmetForward = 0.20f;
		public static float vrHelmetUp = 0.05f;
		public const float MinHelmetUp = -0.15f, MaxHelmetUp = 0.15f;
		// How strongly the glass in front of your face shows its reflections, glints and smudges (0: no glass drawn).
		// The kerbal's own visor is a solid mirror from outside, so the headset helmet draws its own: see HelmetGlass.
		public static float vrHelmetGlassShine = 0.5f;
		public const float MaxHelmetGlassShine = 1.5f;
		public static float vrHelmetTilt = 21f; // degrees; above 0 tips the top of the helmet forward
		public const float MinHelmetTilt = -45.0f, MaxHelmetTilt = 45.0f;
		float m_builtForward = float.NaN;
		float m_builtUp = float.NaN;
		float m_builtTilt = float.NaN;
		bool m_helmetPlacementLogged;

		// where the middle of a head is, seen from between the eyes (metres: right, up, forward)
		static readonly Vector3 HeadCentreFromEyes = new Vector3(0.0f, -0.02f, -0.09f);
		// the flight camera normally doesn't draw anything this close
		// nearest distance the flight camera draws while you look out of the kerbal (the game's own is about 0.21 m)
		public static float vrEvaNearClip = 0.03f;
		public const float MinNearClip = 0.03f, MaxNearClip = 0.21f;
		static float HelmetNearClip
		{
			get
			{
				float near = Mathf.Clamp(vrEvaNearClip, MinNearClip, MaxNearClip);
				// The camera draws out to 750 km.  Numbers that size are only kept to about 6 cm, so a nearest distance
				// under half of that (3.125 cm) vanishes when the two are added: the picture's depth then can't be turned
				// back into distance and the lighting comes out black (seen at 0.03 and 0.031, gone at 0.032).
				// Keep the nearest distance above the smallest step the furthest distance can hold.
				Camera camera = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
				if (camera != null) near = Mathf.Max(near, camera.farClipPlane * 6.2e-8f);
				return Mathf.Min(near, MaxNearClip);
			}
		}
		float m_setNearClip;

		public static void Load(ConfigNode node)
		{
			node.TryGetValue(nameof(vrHideEvaBody), ref vrHideEvaBody);
			node.TryGetValue(nameof(vrRealisticHelmet), ref vrRealisticHelmet);
			node.TryGetValue(nameof(vrHelmetScale), ref vrHelmetScale);
			vrHelmetScale = Mathf.Clamp(vrHelmetScale, MinHelmetScale, MaxHelmetScale);
			node.TryGetValue(nameof(vrHelmetForward), ref vrHelmetForward);
			vrHelmetForward = Mathf.Clamp(vrHelmetForward, MinHelmetForward, MaxHelmetForward);
			node.TryGetValue(nameof(vrHelmetUp), ref vrHelmetUp);
			vrHelmetUp = Mathf.Clamp(vrHelmetUp, MinHelmetUp, MaxHelmetUp);
			node.TryGetValue(nameof(vrHelmetGlassShine), ref vrHelmetGlassShine);
			vrHelmetGlassShine = Mathf.Clamp(vrHelmetGlassShine, 0.0f, MaxHelmetGlassShine);
			node.TryGetValue(nameof(vrHelmetTilt), ref vrHelmetTilt);
			vrHelmetTilt = Mathf.Clamp(vrHelmetTilt, MinHelmetTilt, MaxHelmetTilt);
			node.TryGetValue(nameof(vrEvaKeepUpright), ref vrEvaKeepUpright);
			node.TryGetValue(nameof(vrEvaNoFalling), ref vrEvaNoFalling);
			node.TryGetValue(nameof(HeadUpDisplay.vrHudFuelBar), ref HeadUpDisplay.vrHudFuelBar);
			node.TryGetValue(nameof(HeadUpDisplay.vrHudFollowHead), ref HeadUpDisplay.vrHudFollowHead);
			node.TryGetValue(nameof(HeadUpDisplay.vrHudDistance), ref HeadUpDisplay.vrHudDistance);
			HeadUpDisplay.vrHudDistance = Mathf.Clamp(HeadUpDisplay.vrHudDistance, HeadUpDisplay.MinHudDistance, HeadUpDisplay.MaxHudDistance);
			node.TryGetValue(nameof(HeadUpDisplay.vrCompassSide), ref HeadUpDisplay.vrCompassSide);
			node.TryGetValue(nameof(HeadUpDisplay.vrCompassUp), ref HeadUpDisplay.vrCompassUp);
			node.TryGetValue(nameof(HeadUpDisplay.vrCompassSize), ref HeadUpDisplay.vrCompassSize);
			node.TryGetValue(nameof(vrEvaSmoothWalking), ref vrEvaSmoothWalking);
			node.TryGetValue(nameof(vrEvaQuickStop), ref vrEvaQuickStop);
			node.TryGetValue(nameof(VRBaseInputModule.vrMouseTakesOver), ref VRBaseInputModule.vrMouseTakesOver);
			node.TryGetValue(nameof(UISystem.vrMenusOnMonitorHeadsetOff), ref UISystem.vrMenusOnMonitorHeadsetOff);
			node.TryGetValue(nameof(UISystem.vrEscMenuOnMonitor), ref UISystem.vrEscMenuOnMonitor);
			node.TryGetValue(nameof(vrEvaNearClip), ref vrEvaNearClip);
			node.TryGetValue(nameof(InternalModules.VRSwitch.vrSwitchGuard), ref InternalModules.VRSwitch.vrSwitchGuard);
			node.TryGetValue(nameof(EvaPartMenus.vrEvaPartMenus), ref EvaPartMenus.vrEvaPartMenus);
			EvaPartMenus.vrEvaPartMenus = Mathf.Clamp(EvaPartMenus.vrEvaPartMenus, EvaPartMenus.Stock, EvaPartMenus.Everything);
			node.TryGetValue(nameof(vrEvaInstantJump), ref vrEvaInstantJump);
			node.TryGetValue(nameof(vrEvaInstantMovingJump), ref vrEvaInstantMovingJump);
			node.TryGetValue(nameof(vrEvaGroundUnderFeetOnly), ref vrEvaGroundUnderFeetOnly);
			node.TryGetValue(nameof(vrStockLadderGrab), ref vrStockLadderGrab);
			node.TryGetValue(nameof(vrLadderGripStock), ref vrLadderGripStock);
			node.TryGetValue(nameof(vrBoardWithSprint), ref vrBoardWithSprint);
			node.TryGetValue(nameof(vrBoardWithTrigger), ref vrBoardWithTrigger);
			node.TryGetValue(nameof(vrEvaExtraHeight), ref vrEvaExtraHeight);
			vrEvaExtraHeight = Mathf.Clamp(vrEvaExtraHeight, 0.0f, MaxExtraHeight);
			node.TryGetValue(nameof(vrEvaWalkSpeed), ref vrEvaWalkSpeed);
			node.TryGetValue(nameof(vrEvaRunSpeed), ref vrEvaRunSpeed);
			vrEvaWalkSpeed = Mathf.Clamp(vrEvaWalkSpeed, MinSpeedScale, MaxSpeedScale);
			vrEvaRunSpeed = Mathf.Clamp(vrEvaRunSpeed, MinSpeedScale, MaxSpeedScale);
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
		bool m_helmetFailed;

		Camera m_nearClipCamera;
		float m_savedNearClip;

		// the kerbal's own speeds, as they were before we touched them
		bool m_speedsSaved, m_speedsChanged;
		float m_walkSpeed, m_strafeSpeed, m_runSpeed, m_boundSpeed;
		bool m_uprightHooked;
		bool m_activeNow;

		void Awake()
		{
			m_eva = GetComponent<KerbalEVA>();
		}

		void OnEnable()
		{
			if (!m_uprightHooked)
			{
				m_uprightHooked = true;
				Camera.onPreCull += OnCameraPreCull;
			}
		}

		bool m_stumbleChanged;
		float m_stumbleThreshold;

		// The game knocks the kerbal over when it hits something harder than stumbleThreshold.  In the headset that
		// throws the whole view around, so while this option is on the threshold is out of reach.
		void UpdateNoFalling(bool active)
		{
			bool change = active && vrEvaNoFalling;
			if (change && !m_stumbleChanged)
			{
				m_stumbleChanged = true;
				m_stumbleThreshold = m_eva.stumbleThreshold;
				m_eva.stumbleThreshold = 1.0e9f;
				Utils.Log($"EVA: falling over switched off for this kerbal (stumble threshold was {m_stumbleThreshold})");
			}
			else if (!change && m_stumbleChanged)
			{
				m_stumbleChanged = false;
				m_eva.stumbleThreshold = m_stumbleThreshold;
			}
		}

		// The game waits before the upward push of a jump: 0.2 s standing, the length of the run-up animation when
		// moving.  It sets that wait again every time a jump starts (in the jump state's own start), so a value set
		// beforehand is overwritten; FixedUpdate below cuts it short while the kerbal is in the jump state instead.
		// Nothing needs restoring: the game writes its own value again at the next jump.
		void UpdateInstantJump(bool active)
		{
			m_instantJump = active && vrEvaInstantJump && m_eva.On_jump_complete != null;
		}
		bool m_instantJump;
		const double TakeOffSeconds = 0.2;

		// Called right after the game has set its own wait for this jump, so the push comes on the very next frame.
		internal void JumpStarted()
		{
			if (!m_activeNow || !m_instantJump || m_eva == null || m_eva.On_jump_complete == null) return;
			bool standing = System.Math.Abs(m_eva.On_jump_complete.TimerDuration - 0.2) < 0.001;
			if (standing || (vrEvaInstantMovingJump && vrEvaGroundUnderFeetOnly)) m_eva.On_jump_complete.TimerDuration = 0.0;
			m_standUpInJump = false;
			if (!m_takeOffWrapped && m_eva.On_jump_complete.OnEvent != null)
			{
				m_takeOffWrapped = true;
				var stockPush = m_eva.On_jump_complete.OnEvent;
				m_eva.On_jump_complete.OnEvent = () =>
				{
					if (this != null) LevelTakeOff();
					stockPush();
				};
			}
		}

		// The stock run-up also straightens the body and its speed.  Without it a sprinting kerbal takes off as it
		// runs: leaning, with its speed pointing down into the ground (5 m/s down at 5 m/s along), so it trips, and
		// the game answers a touch-down that far over with the getting-up state instead of a landing.  So right before
		// the push the body is stood up on its feet, the speed is laid along the ground, and it is kept standing
		// until it lands.
		bool m_takeOffWrapped;
		bool m_standUpInJump;

		void LevelTakeOff()
		{
			if (!m_activeNow || !m_instantJump || m_eva == null || m_eva.vessel == null || m_eva.vessel.packed) return;
			if (m_eva.On_jump_complete.TimerDuration > 0.0) return; // the stock run-up has done it
			Rigidbody body = m_eva.part != null ? m_eva.part.rb : null;
			if (body == null) return;
			Vector3 up = FlightGlobals.getUpAxis(m_eva.vessel.mainBody, m_eva.transform.position);
			Vector3 before = body.velocity;
			Vector3 along = Vector3.ProjectOnPlane(before, up);
			if (along.sqrMagnitude < 0.25f) return; // standing

			float lean = Vector3.Angle(m_eva.transform.up, up);
			Transform feet = m_eva.footPivot;
			Vector3 feetBefore = feet != null ? feet.position : Vector3.zero;
			m_eva.transform.rotation = Quaternion.FromToRotation(m_eva.transform.up, up) * m_eva.transform.rotation;
			if (feet != null) m_eva.transform.position += feetBefore - feet.position;

			// uphill the speed follows the slope, so the kerbal doesn't run into it; never downwards
			float rise = 0.0f;
			Vector3 ground = m_eva.vessel.HeightFromSurfaceHit.normal;
			float steep = Vector3.Dot(ground, up);
			if (steep > 0.5f) rise = Mathf.Max(0.0f, -Vector3.Dot(along, ground) / steep);
			body.velocity = along + up * rise;
			body.angularVelocity = Vector3.zero;
			m_standUpInJump = true;
			Utils.Log($"EVA jump: levelled at take-off, lean {lean:0} degrees, against gravity {Vector3.Dot(before, up):0.0} -> {rise:0.0} m/s, along the ground {along.magnitude:0.0} m/s");
		}

		// Between that take-off and the landing, without the jetpack.  Every other state ends it.
		void KeepStandingInJump(KFSMState state)
		{
			if (!m_standUpInJump || state == m_eva.st_jump) return;
			if (state != m_eva.st_idle_fl || m_eva.JetpackDeployed || m_eva.vessel == null || m_eva.vessel.packed || m_eva.part == null || m_eva.part.rb == null)
			{
				m_standUpInJump = false;
				return;
			}
			Vector3 up = FlightGlobals.getUpAxis(m_eva.vessel.mainBody, m_eva.transform.position);
			m_eva.transform.rotation = Quaternion.FromToRotation(m_eva.transform.up, up) * m_eva.transform.rotation;
			m_eva.part.rb.angularVelocity = Vector3.zero;
		}

		// Once per kerbal: what the other mods draw over the finished solid things on the camera we look through
		// (shadow, haze, clouds).  Anything drawn with the solid things is under these.
		bool m_passesLogged;
		void LogPasses(Camera camera)
		{
			if (m_passesLogged || FlightCamera.fetch == null || camera != FlightCamera.fetch.mainCamera) return;
			if (camera.stereoActiveEye != Camera.MonoOrStereoscopicEye.Right) return; // by the second eye all of them are on
			m_passesLogged = true;
			var names = new List<string>();
			foreach (var when in new[] { UnityEngine.Rendering.CameraEvent.AfterForwardOpaque, UnityEngine.Rendering.CameraEvent.BeforeImageEffectsOpaque, UnityEngine.Rendering.CameraEvent.BeforeForwardAlpha })
				foreach (var buffer in camera.GetCommandBuffers(when)) names.Add(when + ": " + buffer.name);
			Utils.Log($"Camera '{camera.name}' draws by {camera.actualRenderingPath}; passes over the solid things: {(names.Count > 0 ? string.Join("; ", names.ToArray()) : "none")}");
		}

		// A few log lines per jump (each change of state for 1.5 s after the jump starts), to see from a play session
		// what the game does with a jump: which states it goes through and when the upward speed comes and goes.
		KFSMState m_jumpLogState;
		float m_jumpLogStart = -10.0f;

		void LogJump(KFSMState state)
		{
			if (state == m_jumpLogState) return;
			bool jumpStarts = state == m_eva.st_jump;
			if (jumpStarts) m_jumpLogStart = Time.time;
			m_jumpLogState = state;
			if (!jumpStarts && Time.time - m_jumpLogStart > 1.5f) return;

			Vector3 velocity = m_eva.part != null && m_eva.part.rb != null ? m_eva.part.rb.velocity : Vector3.zero;
			float up = Vector3.Dot(velocity, m_eva.transform.up);
			Vector3 gravityUp = FlightGlobals.getUpAxis(m_eva.vessel.mainBody, m_eva.transform.position);
			Utils.Log($"EVA jump: +{Time.time - m_jumpLogStart:0.00} s state '{(state != null ? state.name : "none")}', speed up {up:0.0} m/s, along the ground {(float)m_eva.vessel.horizontalSrfSpeed:0.0} m/s, " +
				$"landed {m_eva.vessel.Landed}, wait {(m_eva.On_jump_complete != null ? m_eva.On_jump_complete.TimerDuration : -1):0.00} s, instant jump {m_instantJump}, " +
				$"lean {Vector3.Angle(m_eva.transform.up, gravityUp):0} degrees, against gravity {Vector3.Dot(velocity, gravityUp):0.0} m/s");
		}

		void UpdateSpeeds(bool active)
		{
			bool change = active && (!Mathf.Approximately(vrEvaWalkSpeed, 1.0f) || !Mathf.Approximately(vrEvaRunSpeed, 1.0f));
			if (change)
			{
				if (!m_speedsSaved)
				{
					m_speedsSaved = true;
					m_walkSpeed = m_eva.walkSpeed;
					m_strafeSpeed = m_eva.strafeSpeed;
					m_runSpeed = m_eva.runSpeed;
					m_boundSpeed = m_eva.boundSpeed;
					Utils.Log($"EVA speeds of this kerbal: walk {m_walkSpeed}, strafe {m_strafeSpeed}, run {m_runSpeed}, bound {m_boundSpeed}");
				}
				m_eva.walkSpeed = m_walkSpeed * vrEvaWalkSpeed;
				m_eva.strafeSpeed = m_strafeSpeed * vrEvaWalkSpeed;
				m_eva.runSpeed = m_runSpeed * vrEvaRunSpeed;
				m_eva.boundSpeed = m_boundSpeed * vrEvaRunSpeed;
				m_speedsChanged = true;
			}
			else if (m_speedsChanged)
			{
				m_speedsChanged = false;
				m_eva.walkSpeed = m_walkSpeed;
				m_eva.strafeSpeed = m_strafeSpeed;
				m_eva.runSpeed = m_runSpeed;
				m_eva.boundSpeed = m_boundSpeed;
			}
		}

		// In first person both cameras (the world one and the one that draws the hands and helmet) hang off one anchor
		// that Through The Eyes fixes to the kerbal's root, not to a bone.  What leans when walking and running is the
		// root itself: the game pushes the kerbal along and only stands it back up against gravity once per physics
		// step.  So while the kerbal is on the ground the anchor is turned to stand along gravity instead of along the
		// kerbal.  Turning left and right is untouched, and so is everything off the ground (jetpack, ladders, seats),
		// where the kerbal's own attitude is the one the player steers.
		Transform m_eyeAnchor;
		bool m_eyeAnchorTurned;

		bool OnTheGround()
		{
			KFSMState state = m_eva.fsm != null ? m_eva.fsm.CurrentState : null;
			if (state == null || m_eva.vessel == null) return false;
			if (state == m_eva.st_idle_gr || state == m_eva.st_idle_b_gr || state == m_eva.st_heading_acquire ||
				state == m_eva.st_walk_acd || state == m_eva.st_walk_fps || state == m_eva.st_run_acd || state == m_eva.st_run_fps ||
				state == m_eva.st_bound_gr_acd || state == m_eva.st_bound_gr_fps || state == m_eva.st_land)
			{
				return true;
			}
			// knocked over or getting up again, on a surface: the body tumbles but the view stays level
			if (state == m_eva.st_ragdoll || state == m_eva.st_recover)
			{
				return m_eva.vessel.LandedOrSplashed || (m_eva.vessel.heightFromTerrain >= 0.0f && m_eva.vessel.heightFromTerrain < 10.0f);
			}
			return false;
		}

		Vector3 m_eyeAnchorLocalPosition;
		float m_heightNow; // eased, so stepping on and off the ground doesn't snap the view

		void KeepUpright()
		{
			bool turn = m_activeNow && (vrEvaKeepUpright || vrEvaSmoothWalking || vrEvaExtraHeight > 0.0f || m_heightNow > 0.0f) && m_eva != null && FlightCamera.fetch != null;
			if (turn)
			{
				Transform anchor = FlightCamera.fetch.transform.parent;
				bool onGround = false, grounded = false;
				turn = anchor != null && anchor != m_eva.transform && anchor.parent == m_eva.transform;
				if (turn)
				{
					onGround = OnTheGround();
					// taller eyes only on the ground; off it the extra height fades out before the anchor is let go
					// a jump or a small drop is off the ground for a moment: keep the height through those
					if (onGround) m_lastGroundTime = Time.unscaledTime;
					float targetHeight = (onGround || Time.unscaledTime - m_lastGroundTime < 2.0f) ? vrEvaExtraHeight : 0.0f;
					if (Time.frameCount != m_heightFrame)
					{
						m_heightFrame = Time.frameCount;
						m_heightNow = Mathf.MoveTowards(m_heightNow, targetHeight, Time.unscaledDeltaTime * 2.0f);
					}
					// a jump or a short drop counts as still on the ground, so the view doesn't snap as the feet leave it
					grounded = onGround || Time.unscaledTime - m_lastGroundTime < 2.0f;
					turn = (grounded && (vrEvaKeepUpright || vrEvaSmoothWalking)) || m_heightNow > 0.0f;
				}
				if (turn)
				{
					if (m_eyeAnchor != anchor)
					{
						ReleaseEyeAnchor();
						m_eyeAnchor = anchor;
						m_eyeAnchorLocalPosition = anchor.localPosition;
					}
					m_eyeAnchorTurned = true;
					Vector3 up = FlightGlobals.getUpAxis(m_eva.vessel.mainBody, m_eva.transform.position);
					if (grounded && vrEvaKeepUpright)
					{
						anchor.rotation = Quaternion.FromToRotation(m_eva.transform.up, up) * m_eva.transform.rotation;
					}
					else
					{
						anchor.localRotation = Quaternion.identity;
					}
					anchor.position = m_eva.transform.TransformPoint(m_eyeAnchorLocalPosition) + up * m_heightNow + (grounded ? StepAhead() : Vector3.zero);
				}
			}
			if (!turn) ReleaseEyeAnchor();
		}

		// The kerbal only moves on physics steps (50 a second), and the headset draws at its own rate, so a drawn frame
		// holds one step, two, or none: the whole world judders as you walk, worst for things close by.  Carry the view
		// on by the kerbal's speed for the time since the last physics step, so it moves a little every drawn frame.
		Vector3 StepAhead()
		{
			if (!vrEvaSmoothWalking || m_eva.part == null) return Vector3.zero;
			Rigidbody body = m_eva.part.rb;
			if (body == null || Krakensbane.GetFrameVelocity().sqrMagnitude > 0.0) return Vector3.zero;
			Vector3 velocity = body.velocity;
			if (velocity.sqrMagnitude > 100.0f) return Vector3.zero; // not walking any more
			return velocity * Mathf.Clamp(Time.time - Time.fixedTime, 0.0f, Time.fixedDeltaTime);
		}

		int m_heightFrame;
		float m_lastGroundTime = -100.0f;

		void ReleaseEyeAnchor()
		{
			if (m_eyeAnchorTurned && m_eyeAnchor != null)
			{
				m_eyeAnchor.localRotation = Quaternion.identity;
				m_eyeAnchor.localPosition = m_eyeAnchorLocalPosition;
			}
			m_eyeAnchorTurned = false;
			m_eyeAnchor = null;
			m_heightNow = 0.0f;
		}

		// Stock counts a kerbal as standing on the ground while it touches any part of a landed craft, even sideways.
		// Then it stops the fall on every physics step and allows another jump in mid-air.
		float m_lastSupport = -1;
		void OnCollisionStay(Collision collision)
		{
			if (!Core.IsVrRunning || m_eva == null) return;
			Vector3 up = FlightGlobals.getUpAxis(m_eva.transform.position);
			for (int i = 0; i < collision.contactCount; i++)
				if (Vector3.Dot(collision.GetContact(i).normal, up) > 0.35f) { m_lastSupport = Time.fixedTime; return; }
		}

		internal bool OnlyTouchesSideways()
		{
			if (!vrEvaGroundUnderFeetOnly || !Core.IsVrRunning || m_eva == null || m_eva.vessel == null || m_eva.vessel.packed || m_eva.vessel.Splashed) return false;
			Rigidbody body = m_eva.part != null ? m_eva.part.rb : null;
			if (body == null || m_eva.fsm == null) return false;
			Vector3 up = FlightGlobals.getUpAxis(m_eva.transform.position);
			if (m_eva.fsm.CurrentState == m_eva.st_idle_fl)
			{
				if (Vector3.Dot(body.velocity, up) > 0.5f) return true;
				// just pushed off: the push only works from the next physics step on, and the craft or slope beside it
				// can slow the first ones, so for a moment no touch counts as having landed again
				if (m_eva.fsm.LastEvent == m_eva.On_jump_complete && m_eva.fsm.TimeAtCurrentState < TakeOffSeconds) return true;
			}
			if (m_lastSupport < 0 || body.IsSleeping()) return false;
			return Time.fixedTime - m_lastSupport > 0.1f;
		}

		void FixedUpdate()
		{
			if (!m_activeNow || m_eva == null || m_eva.fsm == null) return;
			KFSMState state = m_eva.fsm.CurrentState;

			// Instant jump: the push comes on the next physics step instead of after the wind-up.  A jump from standing
			// has a wait of exactly 0.2 s; a jump while walking or running has the run-up's length (0.3 s).  Cutting the
			// second one used to stop those jumps from working; the likely reason is that the game "landed" the kerbal
			// again while it was still touching the ground on the way up, which vrEvaGroundUnderFeetOnly now prevents.
			if (m_instantJump && state == m_eva.st_jump && m_eva.On_jump_complete != null && m_eva.On_jump_complete.TimerDuration > 0.0 &&
				(System.Math.Abs(m_eva.On_jump_complete.TimerDuration - 0.2) < 0.001 || (vrEvaInstantMovingJump && vrEvaGroundUnderFeetOnly)))
			{
				m_eva.On_jump_complete.TimerDuration = 0.0;
			}
			LogJump(state);
			KeepStandingInJump(state);

			// The game sets the kerbal's speed itself every physics step, and on stopping it runs the speed down from
			// full over 0.3 s (so twice the walking speed coasts twice as far).  It starts that run-down from this
			// value, so with it at zero the kerbal stands still as soon as the stick is let go.
			if (vrEvaQuickStop && (state == m_eva.st_idle_gr || state == m_eva.st_idle_b_gr))
			{
				m_eva.lastTgtSpeed = 0f;
			}

			// Off the ground without the jetpack nothing steers the kerbal, so whatever turn it had at take-off keeps
			// going and carries the view round with it.  Stop that turn for the short time the view is held upright.
			if (vrEvaKeepUpright && state == m_eva.st_idle_fl && !m_eva.JetpackDeployed &&
				Time.unscaledTime - m_lastGroundTime < 2.0f && m_eva.part != null && m_eva.part.rb != null)
			{
				m_eva.part.rb.angularVelocity = Vector3.zero;
			}
		}

		void OnCameraPreCull(Camera camera)
		{
			if (m_activeNow && !m_passesLogged)
			{
				try { LogPasses(camera); } catch (Exception) { m_passesLogged = true; }
			}

			// again right before each camera draws, in case the kerbal moved after our LateUpdate
			if (m_activeNow || m_eyeAnchorTurned)
			{
				try { KeepUpright(); } catch (Exception) { }
			}
		}

		void LateUpdate()
		{
			try
			{
				bool active = Core.IsVrRunning && m_eva != null && Scene.IsFirstPersonEVA() && Scene.GetKerbalEVA() == m_eva;
				bool hideBody = active && vrHideEvaBody;
				bool realisticHelmet = active && vrRealisticHelmet && !m_helmetFailed;

				if (active != m_activeNow || active) VrScale.SetFirstPersonEva(active);
				m_activeNow = active;
				UpdateSpeeds(active);
				UpdateNoFalling(active);
				UpdateInstantJump(active);
				KeepUpright();
				// also in third person on a spacewalk: the hands and what they hold come close to the camera there too
				UpdateNearClip(Core.IsVrRunning && m_eva != null && Scene.GetKerbalEVA() == m_eva);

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
			// The VR hands and our own helmet hang off the camera, which is a child of the kerbal in first person:
			// they are not part of the body and must stay visible.
			Transform hands = InteractionSystem.Instance != null ? InteractionSystem.Instance.transform : null;
			var list = new List<Renderer>();
			foreach (Renderer renderer in GetComponentsInChildren<Renderer>(true))
			{
				Transform t = renderer.transform;
				if (hands != null && t.IsChildOf(hands)) continue;
				if (m_helmet != null && t.IsChildOf(m_helmet.transform)) continue;
				if (t.GetComponentInParent<Hand>() != null) continue;
				list.Add(renderer);
			}
			m_renderers = list.ToArray();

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
			if (m_helmet.transform.parent != camera.transform || !Mathf.Approximately(m_builtScale, vrHelmetScale) || !Mathf.Approximately(m_builtCameraScale, cameraScale) || m_builtForward != vrHelmetForward || m_builtUp != vrHelmetUp || m_builtTilt != vrHelmetTilt)
			{
				m_builtScale = vrHelmetScale;
				m_builtCameraScale = cameraScale;
				m_builtForward = vrHelmetForward;
				m_builtUp = vrHelmetUp;
				m_builtTilt = vrHelmetTilt;
				Transform t = m_helmet.transform;
				t.SetParent(camera.transform, false);
				// tilt about the camera's left-right axis; the position below keeps the helmet's centre where it was
				t.localRotation = Quaternion.Euler(vrHelmetTilt, 0.0f, 0.0f) * m_helmetRotation;
				t.localScale = Vector3.one * (vrHelmetScale / cameraScale);
				Vector3 centre = HeadCentreFromEyes + Vector3.forward * vrHelmetForward + Vector3.up * vrHelmetUp;
				t.localPosition = centre / cameraScale - t.localRotation * Vector3.Scale(t.localScale, m_helmetCentre);

				if (!m_helmetPlacementLogged)
				{
					m_helmetPlacementLogged = true;
					var text = new System.Text.StringBuilder();
					foreach (Renderer piece in m_helmet.GetComponentsInChildren<Renderer>())
					{
						// in the camera's own axes and in real metres: right, up, forward of the eyes
						Bounds b = piece.bounds;
						Vector3 c = camera.transform.InverseTransformPoint(b.center) * cameraScale;
						text.Append($" {piece.name}: middle ({c.x:0.00}, {c.y:0.00}, {c.z:0.00}) m from the eyes, about {b.size.x:0.00} x {b.size.y:0.00} x {b.size.z:0.00} m, layer {piece.gameObject.layer}, shader {(piece.sharedMaterial != null && piece.sharedMaterial.shader != null ? piece.sharedMaterial.shader.name : "none")};");
					}
					Utils.Log($"Headset helmet placed on camera '{camera.name}' (near clip {camera.nearClipPlane:0.###}, draws layer 0: {(camera.cullingMask & 1) != 0}), size {vrHelmetScale:0.00}, forward {vrHelmetForward:0.00} m, up {vrHelmetUp:0.00} m, tilt {vrHelmetTilt:0} deg:{text}");
				}
			}

			if (!m_helmet.activeSelf) m_helmet.SetActive(true);

		}

		// The flight camera normally cuts away anything nearer than about 20 cm, which makes the hands vanish when they
		// come up to the face or the helmet.  While looking out of the kerbal in VR it draws from 3 cm.
		void UpdateNearClip(bool active)
		{
			Camera camera = active && FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
			if (camera == null)
			{
				RestoreNearClip();
				return;
			}
			if (m_nearClipCamera != null && m_nearClipCamera != camera) RestoreNearClip();

			// TUFX's anti-aliasing tells Unity to draw see-through things with a second projection, and only refreshes
			// that one while it runs. With it off in VR the second one keeps the old near clip, so flags and other
			// see-through things are depth tested as if several times nearer and show through parts in front of them.
			if (VrModSwitches.vrDisableTufxTaa && !camera.useJitteredProjectionMatrixForTransparentRendering)
			{
				Matrix4x4 old = camera.GetStereoNonJitteredProjectionMatrix(Camera.StereoscopicEye.Left);
				Utils.Log($"Camera '{camera.name}' drew see-through things with their own projection (nearest distance {old.m23 / (old.m22 - 1.0f):0.####}, the rest {camera.nearClipPlane:0.####}); now the same for both");
				camera.useJitteredProjectionMatrixForTransparentRendering = true;
			}

			// the setting was changed in the menu: start again from the game's value
			if (m_nearClipCamera == camera && !Mathf.Approximately(m_setNearClip, HelmetNearClip) && Mathf.Approximately(camera.nearClipPlane, m_setNearClip))
			{
				RestoreNearClip();
			}

			// anything above our own value means the game set it again (it does on a view change): remember that one
			if (camera.nearClipPlane > HelmetNearClip)
			{
				m_setNearClip = HelmetNearClip;
				if (m_nearClipCamera == null || !Mathf.Approximately(camera.nearClipPlane, m_savedNearClip))
				{
					Utils.Log($"First-person EVA: near clip of camera '{camera.name}' {camera.nearClipPlane} -> {HelmetNearClip}");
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
			return FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
		}

		// the coordinate axis (plus or minus x, y or z) closest to a direction
		static Vector3 NearestAxis(Vector3 direction)
		{
			float x = Mathf.Abs(direction.x), y = Mathf.Abs(direction.y), z = Mathf.Abs(direction.z);
			if (x >= y && x >= z) return new Vector3(Mathf.Sign(direction.x), 0.0f, 0.0f);
			if (y >= z) return new Vector3(0.0f, Mathf.Sign(direction.y), 0.0f);
			return new Vector3(0.0f, 0.0f, Mathf.Sign(direction.z));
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

			var copies = new List<Renderer>();
			var visorCopies = new List<Renderer>();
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
				// the wearer looks at the helmet from the inside, where an ordinary mesh has no surface
				bool isVisor = renderer.name.IndexOf("visor", StringComparison.OrdinalIgnoreCase) >= 0;
				Mesh visorMesh = isVisor ? mesh : null; // the glass is drawn from the plain mesh, seen from either side
				if (!isVisor) mesh = WithInsideFaces(mesh, renderer is SkinnedMeshRenderer);

				var piece = new GameObject(renderer.name);
				// the same layer and camera as the hands, so a hand in front of the helmet is drawn in front of it
				piece.layer = 0;
				piece.transform.position = renderer.transform.position;
				piece.transform.rotation = renderer.transform.rotation;
				// a baked skinned mesh already includes the scale of its bones
				piece.transform.localScale = renderer is SkinnedMeshRenderer ? Vector3.one : renderer.transform.lossyScale;
				piece.transform.SetParent(root.transform, true);

				MeshFilter copyFilter = piece.AddComponent<MeshFilter>();
				copyFilter.sharedMesh = mesh;
				MeshRenderer copy = piece.AddComponent<MeshRenderer>();
				copy.sharedMaterials = renderer.sharedMaterials;
				if (isVisor)
				{
					// from inside, the visor lies across the whole view: clear glass that only shows by what it reflects,
					// in place of the kerbal's mirror
					if (!piece.AddComponent<HelmetGlass>().Setup(visorMesh, copyFilter, copy))
					{
						copy.enabled = false; // better no glass than a mirror over the eyes
					}
					else if (renderer is SkinnedMeshRenderer)
					{
						Destroy(visorMesh); // the baked copy was only needed to build the glass from
					}
				}
				copy.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
				if (!isVisor) copy.receiveShadows = renderer.receiveShadows;

				copies.Add(copy);
				if (isVisor) visorCopies.Add(copy);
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

			// Everything from here is worked out in the helmet's own space (the copy stood at the origin, unturned), so the
			// result is the same on every load.  It used to be taken from where the kerbal's head happened to be turned
			// at the moment of copying, and the head moves with the idle animation, so the helmet sat differently each time.
			Vector3 kerbalUp = Quaternion.Inverse(source.rotation) * m_eva.transform.up;
			Vector3 kerbalForward = Quaternion.Inverse(source.rotation) * m_eva.transform.forward;
			// The kerbal's "up" seen from the helmet still moves with the animation (the spine sways, the head nods), which
			// would tip the helmet a little differently on each load.  The helmet's own axis nearest to it does not move.
			Vector3 measuredUp = kerbalUp;
			Vector3 axisUp = NearestAxis(kerbalUp);
			float upOff = Vector3.Angle(kerbalUp, axisUp);
			bool upFromAxis = upOff < 30.0f;
			if (upFromAxis) kerbalUp = axisUp;
			root.transform.position = Vector3.zero;
			root.transform.rotation = Quaternion.identity;

			// measured on the copies: a skinned renderer's own bounds are only a loose box around its bones
			Bounds bounds = copies[0].bounds;
			foreach (Renderer copy in copies) bounds.Encapsulate(copy.bounds);
			m_helmetCentre = bounds.center;

			// straight ahead is from the middle of the helmet to the middle of its visor, which is the same on every load;
			// only without a visor piece does it fall back on the way the kerbal faces
			Vector3 forward = kerbalForward;
			string facing = "the kerbal's facing (no visor piece)";
			if (visorCopies.Count > 0)
			{
				Bounds visor = visorCopies[0].bounds;
				foreach (Renderer copy in visorCopies) visor.Encapsulate(copy.bounds);
				Vector3 toVisor = visor.center - bounds.center;
				if (toVisor.magnitude > 0.01f * bounds.size.magnitude)
				{
					// the visor's middle sits above or below the helmet's middle by a fixed amount; only the level part counts
					Vector3 level = Vector3.ProjectOnPlane(toVisor, kerbalUp);
					forward = level.sqrMagnitude > 1.0e-8f ? level.normalized : toVisor.normalized;
					facing = "the visor";
				}
			}
			Vector3 up = Vector3.ProjectOnPlane(kerbalUp, forward);
			if (up.sqrMagnitude < 1.0e-6f) up = Vector3.up;
			m_helmetRotation = Quaternion.Inverse(Quaternion.LookRotation(forward, up.normalized));
			Utils.Log($"Headset helmet: straight ahead taken from {facing}; up taken from {(upFromAxis ? "the helmet's own axis" : "the kerbal's stance (changes between loads)")} " +
				$"{axisUp.ToString("0")}, {upOff:0.0} deg from the kerbal's up {measuredUp.ToString("0.000")}; " +
				$"in the helmet's space: middle {bounds.center.ToString("0.000")}, size {bounds.size.ToString("0.000")}, straight ahead {forward.ToString("0.000")}");
			m_builtScale = -1;
			m_helmet = root;

			Utils.Log($"Headset helmet built from {copied} pieces; kerbal helmet size {bounds.size.x:0.00} x {bounds.size.y:0.00} x {bounds.size.z:0.00} m; layer {m_helmetLayer}; pieces: {names}");
		}

		static Mesh WithInsideFaces(Mesh source, bool ownsSource)
		{
			try
			{
				Mesh mesh = ownsSource ? source : Instantiate(source);
				Vector3[] vertices = mesh.vertices;
				Vector3[] normals = mesh.normals;
				int n = vertices.Length;
				if (n == 0) return source;
				if (n * 2 > 65000 && mesh.indexFormat == UnityEngine.Rendering.IndexFormat.UInt16)
				{
					mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
				}

				var allVertices = new Vector3[n * 2];
				var allNormals = normals.Length == n ? new Vector3[n * 2] : null;
				for (int i = 0; i < n; i++)
				{
					allVertices[i] = allVertices[i + n] = vertices[i];
					if (allNormals != null) { allNormals[i] = normals[i]; allNormals[i + n] = -normals[i]; }
				}

				var uv = new List<Vector2>(); mesh.GetUVs(0, uv);
				var tangents = mesh.tangents;
				var colors = mesh.colors32;
				int subMeshes = mesh.subMeshCount;
				var triangles = new int[subMeshes][];
				for (int sub = 0; sub < subMeshes; sub++) triangles[sub] = mesh.GetTriangles(sub);

				mesh.vertices = allVertices;
				if (allNormals != null) mesh.normals = allNormals;
				if (uv.Count == n) { uv.AddRange(uv.GetRange(0, n)); mesh.SetUVs(0, uv); }
				if (tangents.Length == n)
				{
					var allTangents = new Vector4[n * 2];
					for (int i = 0; i < n; i++) { allTangents[i] = allTangents[i + n] = tangents[i]; }
					mesh.tangents = allTangents;
				}
				if (colors.Length == n)
				{
					var allColors = new Color32[n * 2];
					for (int i = 0; i < n; i++) { allColors[i] = allColors[i + n] = colors[i]; }
					mesh.colors32 = allColors;
				}
				mesh.subMeshCount = subMeshes;
				for (int sub = 0; sub < subMeshes; sub++)
				{
					int[] tris = triangles[sub];
					var both = new int[tris.Length * 2];
					Array.Copy(tris, both, tris.Length);
					for (int i = 0; i + 2 < tris.Length; i += 3)
					{
						// the same triangle seen from behind
						both[tris.Length + i] = tris[i] + n;
						both[tris.Length + i + 1] = tris[i + 2] + n;
						both[tris.Length + i + 2] = tris[i + 1] + n;
					}
					mesh.SetTriangles(both, sub);
				}
				mesh.RecalculateBounds();
				return mesh;
			}
			catch (Exception e)
			{
				Utils.LogWarning("Headset helmet: could not add inside faces to a piece (" + e.Message + "); it may only be visible from outside");
				return source;
			}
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
			if (m_activeNow) VrScale.SetFirstPersonEva(false);
			m_activeNow = false;
			ReleaseEyeAnchor();
			if (m_eva != null) { UpdateSpeeds(false); UpdateNoFalling(false); UpdateInstantJump(false); }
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
			if (m_uprightHooked) { m_uprightHooked = false; Camera.onPreCull -= OnCameraPreCull; }
			if (m_helmet != null) Destroy(m_helmet);
		}
	}

	[HarmonyPatch(typeof(KerbalEVA), "jump_OnEnter")]
	class KerbalEVA_JumpOnEnter_Patch
	{
		static void Postfix(KerbalEVA __instance)
		{
			if (!Core.IsVrRunning) return;
			var body = __instance.GetComponent<KerbalVR_EvaBody>();
			if (body != null) body.JumpStarted();
		}
	}

	[HarmonyPatch]
	class KerbalEVA_SurfaceContact_Patch
	{
		static IEnumerable<System.Reflection.MethodBase> TargetMethods()
		{
			yield return AccessTools.DeclaredMethod(typeof(KerbalEVA), "SurfaceContact");
			yield return AccessTools.DeclaredMethod(typeof(KerbalEVA), "SurfaceOrSplashed");
		}

		static void Postfix(KerbalEVA __instance, ref bool __result)
		{
			if (!__result || !Core.IsVrRunning) return;
			var body = __instance.GetComponent<KerbalVR_EvaBody>();
			if (body != null && body.OnlyTouchesSideways()) __result = false;
		}
	}
}
