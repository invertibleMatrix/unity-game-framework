namespace AK.Entities.Navigation
{
	/// <summary>Bits of a flow field's per-cell flags.</summary>
	internal static class FlowFlags
	{
		public const byte Reachable   = 1;
		public const byte LineOfSight = 2;

		// Scratch for the recompute: open ground line of sight may cross.
		public const byte Open = 4;
	}
}
