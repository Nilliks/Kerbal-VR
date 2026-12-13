using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalVR
{
	/// <summary>
	/// SteamVR makes the headset the default Windows sound device when it starts.  With VR started on demand that
	/// happens while the game is already playing sound, and Unity does not always follow the change, leaving the game
	/// on the monitor's speakers.  Restarting Unity's sound output makes it open the current default device.
	/// </summary>
	static class VrAudio
	{
		const float DelaySeconds = 5.0f; // SteamVR switches the default device a moment after it has started

		static float resetAt = -1;

		public static void ScheduleReset()
		{
			if (VrModSwitches.vrResetAudio) resetAt = Time.realtimeSinceStartup + DelaySeconds;
		}

		/// <summary>Called once per frame, whether VR is running or not.</summary>
		public static void Update()
		{
			if (resetAt < 0 || Time.realtimeSinceStartup < resetAt) return;
			resetAt = -1;
			ResetNow();
		}

		public static void ResetNow()
		{
			try
			{
				// a reset stops every sound, so remember what was playing and start it again where it was
				var playing = new List<KeyValuePair<AudioSource, int>>();
				foreach (AudioSource source in UnityEngine.Object.FindObjectsOfType<AudioSource>())
				{
					if (source.isPlaying && source.clip != null)
					{
						playing.Add(new KeyValuePair<AudioSource, int>(source, source.timeSamples));
					}
				}

				if (!AudioSettings.Reset(AudioSettings.GetConfiguration()))
				{
					Utils.LogWarning("Could not restart the sound output");
				}

				int resumed = 0;
				foreach (var pair in playing)
				{
					AudioSource source = pair.Key;
					if (source == null || source.clip == null) continue;
					try
					{
						source.Play();
						if (pair.Value < source.clip.samples) source.timeSamples = pair.Value;
						resumed++;
					}
					catch (Exception) { }
				}

				Utils.Log($"Restarted the sound output; resumed {resumed} playing sounds");
			}
			catch (Exception e)
			{
				Utils.LogError("Restarting the sound output failed: " + e);
			}
		}
	}
}
