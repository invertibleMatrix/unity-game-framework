using System;
using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace AK.Entities
{
	/// <summary>
	/// A bounded uniform grid on the world XZ plane: <see cref="Size"/> square cells of
	/// <see cref="CellSize"/> metres, the first one's minimum corner at <see cref="Origin"/>.
	/// Cell (x, z) covers [Origin + (x, z) · CellSize, Origin + (x + 1, z + 1) · CellSize) and has
	/// the index z · Size.x + x, so a row of cells is contiguous.
	///
	/// Plane positions are <c>float2</c> in (x, z) order: pass <c>position.xz</c>.
	/// Positions outside the bounds map to the nearest edge cell: <see cref="CellOf(float2)"/>
	/// clamps, so every position, infinite and NaN ones included, has a cell in range.
	///
	/// A pure value: blittable, immutable, allocation-free, usable from any thread and in Burst.
	/// </summary>
	public readonly struct CellGrid
	{
		/// <summary>World (x, z) of the minimum corner of cell (0, 0).</summary>
		public readonly float2 Origin;

		/// <summary>Edge length of a cell, in metres. Always positive.</summary>
		public readonly float CellSize;

		/// <summary>1 / <see cref="CellSize"/>.</summary>
		public readonly float InverseCellSize;

		/// <summary>Cells along x (width) and z (height). Both at least 1.</summary>
		public readonly int2 Size;

		/// <summary>
		/// A grid of <paramref name="size"/> cells of <paramref name="cellSize"/> metres from
		/// <paramref name="origin"/>. Throws when the cell size isn't positive and finite or a
		/// dimension is below 1.
		/// </summary>
		public CellGrid(float2 origin, float cellSize, int2 size)
		{
			if (!(cellSize > 0f) || float.IsInfinity(cellSize)) throw new ArgumentException("CellGrid: the cell size must be positive and finite.");
			if (size.x < 1 || size.y < 1) throw new ArgumentException("CellGrid: both dimensions must be at least 1.");

			Origin          = origin;
			CellSize        = cellSize;
			InverseCellSize = 1f / cellSize;
			Size            = size;
		}

		/// <summary>
		/// The smallest grid of <paramref name="cellSize"/> cells from <paramref name="min"/> that
		/// covers <paramref name="max"/>; at least one cell each way.
		/// </summary>
		public static CellGrid FromBounds(float2 min, float2 max, float cellSize)
		{
			if (!(cellSize > 0f)) throw new ArgumentException("CellGrid: the cell size must be positive.");

			int2 size = (int2)math.max(math.ceil((max - min) / cellSize), 1f);
			return new CellGrid(min, cellSize, size);
		}

		/// <summary>Size.x · Size.y.</summary>
		public int CellCount => Size.x * Size.y;

		/// <summary>World (x, z) of the maximum corner of the last cell.</summary>
		public float2 Max => Origin + (float2)Size * CellSize;

		/// <summary>Whether <paramref name="cell"/> lies in the grid.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public bool Contains(int2 cell) => math.all(cell >= 0 & cell < Size);

		/// <summary>The cell containing world (x, z) <paramref name="xz"/>, clamped into the grid.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public int2 CellOf(float2 xz)
		{
			// Clamping the float before the cast keeps infinities and huge values from overflowing int.
			return (int2)math.clamp(math.floor((xz - Origin) * InverseCellSize), 0f, (float2)(Size - 1));
		}

		/// <summary>The cell under <paramref name="position"/>; its y is ignored.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public int2 CellOf(float3 position) => CellOf(position.xz);

		/// <summary>The index of <paramref name="cell"/>, z · Size.x + x. No range check.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public int IndexOf(int2 cell) => cell.y * Size.x + cell.x;

		/// <summary>The cell with this <paramref name="index"/>. No range check.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public int2 CellAt(int index) => new(index % Size.x, index / Size.x);

		/// <summary>World (x, z) of the centre of <paramref name="cell"/>.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public float2 CenterOf(int2 cell) => Origin + ((float2)cell + 0.5f) * CellSize;

		/// <summary><paramref name="cell"/> clamped into the grid.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public int2 Clamp(int2 cell) => math.clamp(cell, 0, Size - 1);

		// ---------------------------------------------------------------- one axis

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		internal int ColumnOf(float x) => (int)math.clamp(math.floor((x - Origin.x) * InverseCellSize), 0f, Size.x - 1);

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		internal int RowOf(float z) => (int)math.clamp(math.floor((z - Origin.y) * InverseCellSize), 0f, Size.y - 1);

		/// <summary>
		/// The z distance from <paramref name="z"/> to row <paramref name="row"/>'s band. The edge
		/// rows' bands reach to infinity outward, because positions beyond the bounds clamp into them.
		/// </summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		internal float RowGap(int row, float z)
		{
			float low  = row == 0          ? float.NegativeInfinity : Origin.y + row * CellSize;
			float high = row == Size.y - 1 ? float.PositiveInfinity : Origin.y + (row + 1) * CellSize;
			return math.max(0f, math.max(low - z, z - high));
		}

		/// <summary>Row <paramref name="row"/>'s z band, its edge rows open outward as in <see cref="RowGap"/>.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		internal float2 RowBand(int row)
		{
			return new float2(row == 0          ? float.NegativeInfinity : Origin.y + row * CellSize,
			                  row == Size.y - 1 ? float.PositiveInfinity : Origin.y + (row + 1) * CellSize);
		}
	}
}
