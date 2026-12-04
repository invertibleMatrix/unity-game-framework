using UnityEngine;

namespace AK.Utilities.Audio
{
	/// <summary>
	/// One play of a voice, for whoever started it and keeps it going: a loop it stops once it is done with it, a sound it
	/// moves or turns down as it plays. A pooled voice goes back to its pool as its play ends, and may be handed out again
	/// for another play; a handle knows its own play from any later one, and once that play has ended reaches nothing: it
	/// reports nothing playing, and its calls do nothing. The default handle, and one of no voice, have no play.
	///
	/// Main thread only, as voices are.
	/// </summary>
	public readonly struct VoiceHandle
	{
		private readonly AudioComponent _voice;
		private readonly int            _play;

		/// <summary>
		/// The play <paramref name="voice"/> is in now, as <see cref="IAudioSpawner.PlayAudio(AudioConfig, Vector3?)"/>
		/// returns it: none for null, or for a voice that is not playing.
		/// </summary>
		public VoiceHandle(AudioComponent voice)
		{
			_voice = voice;
			_play  = voice != null ? voice.PlayNumber : 0;
		}

		/// <summary>Its play goes on: from its start until it ends, its start delay and fade-out included.</summary>
		public bool IsPlaying => Reaches;

		/// <summary>Its play fades out to its end, after <see cref="Stop"/> or at its stop-after time.</summary>
		public bool IsStopping => Reaches && _voice.IsStopping;

		/// <summary>Stops its play as <see cref="AudioComponent.Stop"/> does, while it goes on.</summary>
		public void Stop()
		{
			if (Reaches) _voice.Stop();
		}

		/// <summary>Sets the share of its volume its play sounds at (<see cref="AudioComponent.Level"/>), while it goes on.</summary>
		public void SetLevel(float level)
		{
			if (Reaches) _voice.Level = level;
		}

		/// <summary>Moves where its play sounds from, while it goes on: a sound that follows what makes it.</summary>
		public void MoveTo(Vector3 position)
		{
			if (Reaches) _voice.transform.position = position;
		}

		// Its voice is there and still in the play it started: neither bound, started again nor ended since.
		private bool Reaches => _voice != null && _voice.PlayNumber == _play && _voice.IsPlaying;
	}
}
