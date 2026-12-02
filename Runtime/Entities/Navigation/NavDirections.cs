using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace AK.Entities.Navigation
{
	/// <summary>
	/// The eight moves between neighbouring cells, numbered counter-clockwise from +x: 0 east (+x),
	/// 1 north-east, 2 north (+z), 3 north-west, 4 west, 5 south-west, 6 south, 7 south-east. Bit d
	/// of a cell's byte in <see cref="NavGrid.Links"/> is set when move d is allowed. Odd moves
	/// are diagonal. Stateless; safe anywhere, Burst included.
	/// </summary>
	public static class NavDirections
	{
		/// <summary>Number of moves.</summary>
		public const int Count = 8;

		private const float Diagonal = 0.70710678f;

		/// <summary>The cell offset of move <paramref name="direction"/> (0 to 7).</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static int2 Offset(int direction)
		{
			switch (direction & 7)
			{
				case 0:  return new int2(1, 0);
				case 1:  return new int2(1, 1);
				case 2:  return new int2(0, 1);
				case 3:  return new int2(-1, 1);
				case 4:  return new int2(-1, 0);
				case 5:  return new int2(-1, -1);
				case 6:  return new int2(0, -1);
				default: return new int2(1, -1);
			}
		}

		/// <summary>The unit (x, z) vector of move <paramref name="direction"/>.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static float2 Unit(int direction)
		{
			int2 offset = Offset(direction);
			return (direction & 1) != 0 ? (float2)offset * Diagonal : offset;
		}

		/// <summary>Whether move <paramref name="direction"/> is diagonal.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public static bool IsDiagonal(int direction) => (direction & 1) != 0;
	}
}
