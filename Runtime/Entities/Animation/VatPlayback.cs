using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;

namespace AK.Entities.Animation
{
	/// <summary>
	/// What an entity's vertex shader plays: the material property <c>_VatPlayback</c>, read by AKVat.hlsl.
	///
	///   x  the clip's first frame, counted from the set's first frame (<see cref="VatClip.FirstFrame"/>)
	///   y  the clip's frame count: positive loops, negative plays once and holds the last frame, 0 shows the rest pose
	///   z  the start time on the <see cref="VatClock"/>, the phase already taken off
	///   w  frames per second: the clip's rate times the speed
	///
	/// The shader turns these and the clock into a frame every frame, so the CPU writes this component only when a clip
	/// starts or its speed changes, and Entities Graphics uploads only the chunks where it was written. Keep it that
	/// way: a job that takes it by <c>ref</c> marks its whole chunk changed even when it writes nothing, so read it with
	/// <c>in</c> and write it through a ComponentLookup or the chunk's array only when the clip really changes.
	///
	/// Every member is Burst-compatible and allocation-free. <see cref="FrameAt"/> is the C# mirror of the shader's
	/// frame math; the tests hold the two to the same rules.
	/// </summary>
	[MaterialProperty("_VatPlayback")]
	public struct VatPlayback : IComponentData
	{
		/// <summary>The four packed values above, as the GPU reads them.</summary>
		public float4 Value;

		/// <summary>Shows the mesh's rest pose (the first frame of the first clip, as the baker wrote the mesh).</summary>
		public static VatPlayback Off => default;

		/// <summary>True when the shader shows the rest pose rather than a clip.</summary>
		public bool IsOff => math.abs(Value.y) < 0.5f;

		/// <summary>True when the clip wraps at its end, false when it holds its last frame.</summary>
		public bool IsLooping => Value.y > 0f;

		/// <summary>The playing clip's first frame (<see cref="VatClip.FirstFrame"/>).</summary>
		public int FirstFrame => (int)Value.x;

		/// <summary>The playing clip's frame count, 0 when off.</summary>
		public int FrameCount => (int)math.abs(Value.y);

		/// <summary>The clock time at which the clip was at its start, phase included.</summary>
		public float StartTime => Value.z;

		/// <summary>Frames per second: the clip's rate times the speed.</summary>
		public float FramesPerSecond => Value.w;

		// ---------------------------------------------------------------- starting a clip

		/// <summary>
		/// Starts <paramref name="clip"/> at clock time <paramref name="now"/>, <paramref name="phase"/> seconds of clip
		/// time in, at <paramref name="speed"/> times its rate. A phase spreads a crowd that starts together; a speed of
		/// 0 holds the first frame, and a negative speed plays a loop backwards.
		/// </summary>
		public static VatPlayback Play(in VatClip clip, float now, float speed = 1f, float phase = 0f)
		{
			float rate  = clip.FramesPerSecond * speed;
			float start = speed != 0f ? now - phase / speed : now;
			return new VatPlayback { Value = new float4(clip.FirstFrame, clip.Loop ? clip.FrameCount : -clip.FrameCount, start, rate) };
		}

		/// <summary>
		/// The same clip at a new <paramref name="speed"/>, continuing from the frame it shows at <paramref name="now"/>
		/// instead of jumping. A speed of 0 holds the clip's first frame.
		/// </summary>
		public VatPlayback WithSpeed(in VatClip clip, float speed, float now)
		{
			float rate = clip.FramesPerSecond * speed;
			if (rate == 0f)
			{
				return new VatPlayback { Value = new float4(Value.x, Value.y, now, 0f) };
			}

			return new VatPlayback { Value = new float4(Value.x, Value.y, now - FramePositionAt(now) / rate, rate) };
		}

		/// <summary>True when this plays <paramref name="clip"/>, at whatever speed and phase: the test to make before writing.</summary>
		public bool IsPlaying(in VatClip clip)
		{
			return FirstFrame == clip.FirstFrame && FrameCount == clip.FrameCount && !IsOff;
		}

		// ---------------------------------------------------------------- reading the frame

		/// <summary>
		/// The continuous frame position at <paramref name="now"/>, from 0 at the clip's first frame: wrapped into
		/// [0, count] for a loop, held at count − 1 for a clip played once, 0 before the start and when off.
		/// </summary>
		public float FramePositionAt(float now)
		{
			float count = math.abs(Value.y);
			if (count < 0.5f)
			{
				return 0f;
			}

			float f = math.max(now - Value.z, 0f) * Value.w;
			f = Value.y > 0f ? f - count * math.floor(f / count) : math.min(f, count - 1f);
			return math.max(f, 0f);
		}

		/// <summary>The two frames the shader blends at <paramref name="now"/>, and the blend; all zero when off.</summary>
		public VatFrame FrameAt(float now)
		{
			float count = math.abs(Value.y);
			if (count < 0.5f)
			{
				return default;
			}

			float f      = FramePositionAt(now);
			float frame0 = math.min(math.floor(f), count - 1f);
			float blend  = math.saturate(f - frame0);
			float frame1 = frame0 + 1f;
			frame1 = Value.y > 0f ? (frame1 >= count ? 0f : frame1) : math.min(frame1, count - 1f);
			return new VatFrame((int)frame0, (int)frame1, blend);
		}

		/// <summary>
		/// Seconds into <paramref name="clip"/> (which must be the one playing) at <paramref name="now"/>, wrapped for a
		/// loop: what to compare with a moment in the clip, such as an attack's hit.
		/// </summary>
		public float ClipTimeAt(in VatClip clip, float now)
		{
			return clip.FramesPerSecond > 0f ? FramePositionAt(now) / clip.FramesPerSecond : 0f;
		}

		/// <summary>True when a clip played once has reached its last frame at <paramref name="now"/>; never for a loop or when off.</summary>
		public bool IsFinishedAt(float now)
		{
			return Value.y < 0f && FramePositionAt(now) >= math.abs(Value.y) - 1f;
		}
	}
}
