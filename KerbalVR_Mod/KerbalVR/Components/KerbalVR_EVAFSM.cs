using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace KerbalVR
{
	internal class KerbalVR_EVAFSM : MonoBehaviour
	{

		KFSMState m_vrOnLadderState;
		KerbalEVA m_kerbalEVA;

		/// <summary>True while the kerbal hangs from a hand the VR way: only then may the hand move the kerbal.</summary>
		internal bool HoldingOn => m_kerbalEVA != null && m_kerbalEVA.fsm != null && m_kerbalEVA.fsm.CurrentState == m_vrOnLadderState;
		public KFSMEvent m_vrGrabLadderEvent;
		public KFSMEvent m_vrReleaseLadderEvent;

		void Awake()
		{
			var kerbalEVA = GetComponent<KerbalEVA>();
			m_kerbalEVA = kerbalEVA;

			m_vrOnLadderState = new KFSMState("VR_ladder");
			m_vrOnLadderState.OnEnter = (KFSMState s) =>
			{
				kerbalEVA.vessel.gravityMultiplier = 0;
				kerbalEVA._rigidbody.detectCollisions = false;
			};
			m_vrOnLadderState.OnLeave = (KFSMState s) => { kerbalEVA.vessel.gravityMultiplier = 1; };

			m_vrGrabLadderEvent = new KFSMEvent("VR Ladder Grab Start");
			m_vrGrabLadderEvent.GoToStateOnEvent = m_vrOnLadderState;

			m_vrReleaseLadderEvent = new KFSMEvent("VR Ladder Release");
			m_vrReleaseLadderEvent.GoToStateOnEvent = kerbalEVA.st_idle_fl;

			kerbalEVA.fsm.AddState(m_vrOnLadderState);

			// add the VR ladder grab event to the same states that the default ladder grab event is PLUS ladder idle
			kerbalEVA.fsm.AddEvent(m_vrGrabLadderEvent, kerbalEVA.st_idle_fl, kerbalEVA.st_idle_gr, kerbalEVA.st_idle_b_gr, kerbalEVA.st_swim_idle, kerbalEVA.st_ladder_idle);
			// ...and while moving: a grab made mid-step, mid-jump or mid-climb used to be ignored by the kerbal, which then
			// fought the hand with its own walking, gravity and collisions
			kerbalEVA.fsm.AddEvent(m_vrGrabLadderEvent, kerbalEVA.st_walk_acd, kerbalEVA.st_walk_fps, kerbalEVA.st_run_acd, kerbalEVA.st_run_fps,
				kerbalEVA.st_bound_gr_acd, kerbalEVA.st_bound_gr_fps, kerbalEVA.st_bound_fl, kerbalEVA.st_heading_acquire,
				kerbalEVA.st_jump, kerbalEVA.st_land, kerbalEVA.st_ladder_climb, kerbalEVA.st_ladder_descend, kerbalEVA.st_ladder_lean);
			kerbalEVA.fsm.AddEvent(m_vrReleaseLadderEvent, m_vrOnLadderState, kerbalEVA.st_ladder_idle);
		}
	}
}
