using System;
using Unity.Mathematics;

namespace AK.Entities.Animation
{
	/// <summary>
	/// One baked clip: where its frames sit in a <see cref="VatAnimationSet"/>'s textures and how fast they play.
	/// Blittable, so the same value lives in the asset, in the <see cref="VatClipSetBlob"/> Burst code reads, and in the
	/// argument of <see cref="VatPlayback.Play"/>.
	///
	/// A looping clip of length L is baked as N frames at t = i·L/N (i &lt; N). Frame N would be frame 0 again, so
	/// playback wraps from the last frame to the first and the loop closes exactly. A clip that plays once is baked as
	/// N frames at t = i·L/(N−1), the last at L, where playback holds. Either way <see cref="FramesPerSecond"/> is the
	/// rate that spreads the frames exactly over L, within half a frame of the bake rate.
	/// </summary>
	[Serializable]
	public struct VatClip
	{
		/// <summary>The clip's first frame, counted from the set's first frame; the texture row is this times the rows per frame.</summary>
		public int   FirstFrame;

		/// <summary>Frames baked for the clip, at least 1.</summary>
		public int   FrameCount;

		/// <summary>The source clip's length in seconds; 0 for a single pose.</summary>
		public float Length;

		/// <summary>Frames per second at speed 1: FrameCount / Length looping, (FrameCount − 1) / Length once.</summary>
		public float FramesPerSecond;

		/// <summary>True to wrap from the last frame to the first, false to hold the last frame.</summary>
		public bool  Loop;

		/// <summary>The clip's last frame, counted like <see cref="FirstFrame"/>.</summary>
		public int LastFrame => FirstFrame + FrameCount - 1;

		/// <summary>
		/// The frames a clip of <paramref name="length"/> seconds takes at <paramref name="frameRate"/>, placed at
		/// <paramref name="firstFrame"/>: round(L·R) looping, round(L·R) + 1 once (both ends kept), never fewer than
		/// one interval for a clip with any length, and a single frame for a clip of length 0.
		/// </summary>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="frameRate"/> is not above zero, or <paramref name="firstFrame"/> is negative.</exception>
		public static VatClip Plan(int firstFrame, float length, bool loop, float frameRate)
		{
			if (frameRate <= 0f) throw new ArgumentOutOfRangeException(nameof(frameRate), frameRate, "above zero");
			if (firstFrame < 0)  throw new ArgumentOutOfRangeException(nameof(firstFrame), firstFrame, "0 or more");

			if (!(length > 0f))
			{
				// a pose: one frame, and a rate that keeps the frame math finite
				return new VatClip { FirstFrame = firstFrame, FrameCount = 1, Length = 0f, FramesPerSecond = frameRate, Loop = loop };
			}

			int intervals = math.max(1, (int)math.round(length * frameRate));
			return new VatClip
			{
				FirstFrame      = firstFrame,
				FrameCount      = loop ? intervals : intervals + 1,
				Length          = length,
				FramesPerSecond = intervals / length,
				Loop            = loop,
			};
		}

		/// <summary>The time in the source clip that frame <paramref name="frame"/> (0 = the clip's first) was sampled at.</summary>
		public float SampleTime(int frame)
		{
			int intervals = Loop ? FrameCount : FrameCount - 1;
			return intervals > 0 ? frame * Length / intervals : 0f;
		}
	}
}
