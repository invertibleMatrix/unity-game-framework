using System.Runtime.CompilerServices;

namespace AK.Entities.Navigation
{
	/// <summary>
	/// The byte per cell of a <see cref="NavGrid"/>'s cost field. 0 and 255 block the cell; 1 to 254
	/// make it walkable, the value multiplying the distance travelled through it, so 1 is open
	/// ground and higher values are ground to avoid. Line of sight in a <see cref="FlowField"/>
	/// passes only through cost-1 cells. Stateless constants; safe anywhere, Burst included.
	/// </summary>
	public static class NavCost
	{
		/// <summary>No walkable surface: what the rasterizer leaves where no triangle covers a cell.</summary>
		public const byte None = 0;

		/// <summary>Open ground, the cheapest walkable cost.</summary>
		public const byte Plain = 1;

		/// <summary>Walkable surface taken by an obstacle.</summary>
		public const byte Blocked = 255;

		/// <summary>Whether a cell with <paramref name="cost"/> can be walked on.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static bool IsWalkable(byte cost) => cost != None && cost != Blocked;
	}
}
