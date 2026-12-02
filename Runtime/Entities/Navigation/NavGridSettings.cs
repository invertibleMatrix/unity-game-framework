namespace AK.Entities.Navigation
{
	/// <summary>
	/// What agents can walk, for a <see cref="NavGrid"/>: how steep a surface may be, how high a
	/// step, and how tall the agents are. A plain value; copy it freely.
	/// </summary>
	public struct NavGridSettings
	{
		/// <summary>
		/// The steepest walkable slope, in degrees. The rasterizer skips triangles steeper than this,
		/// and neighbouring cells link only when the rise between them is within this slope or
		/// <see cref="MaxStepHeight"/>. 90 or more allows any slope.
		/// </summary>
		public float MaxSlopeDegrees;

		/// <summary>
		/// The highest step agents climb, in metres, whatever the slope. Obstacles no taller than
		/// this above the ground don't block a cell either.
		/// </summary>
		public float MaxStepHeight;

		/// <summary>
		/// Agent height in metres: an obstacle blocks a cell when it overlaps the column from
		/// <see cref="MaxStepHeight"/> to this height above the ground, so overhangs above it don't.
		/// </summary>
		public float AgentHeight;

		/// <summary>45° slopes, 0.3 m steps, 2 m tall agents.</summary>
		public static NavGridSettings Default => new()
		{
			MaxSlopeDegrees = 45f,
			MaxStepHeight   = 0.3f,
			AgentHeight     = 2f,
		};
	}
}
