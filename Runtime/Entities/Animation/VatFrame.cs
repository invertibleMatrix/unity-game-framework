namespace AK.Entities.Animation
{
	/// <summary>
	/// The two baked frames a vertex shader blends at one moment, counted from the clip's first frame:
	/// lerp(<see cref="Frame0"/>, <see cref="Frame1"/>, <see cref="Blend"/>). What <see cref="VatPlayback.FrameAt"/>
	/// returns, and what AKVat.hlsl computes from the same numbers.
	/// </summary>
	public readonly struct VatFrame
	{
		/// <summary>The frame at or before the moment.</summary>
		public readonly int   Frame0;

		/// <summary>The frame after it: the first again past the end of a loop, the last again at the end of a clip played once.</summary>
		public readonly int   Frame1;

		/// <summary>How far the moment is from <see cref="Frame0"/> to <see cref="Frame1"/>, in [0, 1].</summary>
		public readonly float Blend;

		/// <summary>A frame pair and the blend between them.</summary>
		public VatFrame(int frame0, int frame1, float blend)
		{
			Frame0 = frame0;
			Frame1 = frame1;
			Blend  = blend;
		}

		/// <inheritdoc/>
		public override string ToString() => $"{Frame0}->{Frame1} @{Blend:0.###}";
	}
}
