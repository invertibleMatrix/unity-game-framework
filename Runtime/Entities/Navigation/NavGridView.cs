using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;

namespace AK.Entities.Navigation
{
	/// <summary>
	/// Read-only access to a <see cref="NavGrid"/>'s fields for Burst jobs and the main thread:
	/// cost, ground height and allowed moves per cell, and ground height sampled anywhere.
	/// Allocation-free.
	///
	/// Validity: it reads the grid's containers, so use it while the grid lives and nothing writes
	/// them (after a bake or cost change completes). Put it in a job as
	/// <c>[ReadOnly] public NavGridView Ground;</c>; any number of jobs may read it at once.
	/// </summary>
	public struct NavGridView
	{
		[ReadOnly] private NativeArray<byte>  _costs;
		[ReadOnly] private NativeArray<float> _heights;
		[ReadOnly] private NativeArray<byte>  _links;

		private CellGrid _layout;

		internal NavGridView(CellGrid layout, NativeArray<byte> costs, NativeArray<float> heights, NativeArray<byte> links)
		{
			_layout  = layout;
			_costs   = costs;
			_heights = heights;
			_links   = links;
		}

		/// <summary>False for a default view.</summary>
		public readonly bool IsCreated => _costs.IsCreated;

		/// <summary>The grid's cells.</summary>
		public readonly CellGrid Layout => _layout;

		/// <summary>The cost byte of <paramref name="cell"/>, which must be in the grid; see <see cref="NavCost"/>.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public readonly byte CostAt(int2 cell) => _costs[_layout.IndexOf(cell)];

		/// <summary>Whether <paramref name="cell"/> is in the grid and walkable.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public readonly bool IsWalkable(int2 cell) => _layout.Contains(cell) && NavCost.IsWalkable(_costs[_layout.IndexOf(cell)]);

		/// <summary>Ground height at the centre of <paramref name="cell"/>, in metres; 0 where nothing is walkable.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public readonly float HeightAt(int2 cell) => _heights[_layout.IndexOf(cell)];

		/// <summary>Whether an agent may move from <paramref name="cell"/> in <paramref name="direction"/> (see <see cref="NavDirections"/>).</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public readonly bool CanMove(int2 cell, int direction) => _layout.Contains(cell) && (_links[_layout.IndexOf(cell)] & (1 << (direction & 7))) != 0;

		/// <summary>
		/// Ground height under world (x, z) <paramref name="xz"/>: bilinear between the centres of the
		/// four nearest cells, over the walkable ones only, so an agent follows ramps and steps
		/// smoothly and walls don't drag it down. Where none of the four is walkable, the height of the
		/// cell under the point.
		/// </summary>
		public readonly float SampleHeight(float2 xz)
		{
			float2 u      = (xz - _layout.Origin) * _layout.InverseCellSize - 0.5f;
			float2 corner = math.clamp(math.floor(u), -1f, (float2)_layout.Size);
			float2 t      = math.saturate(u - corner);
			int2   first  = (int2)corner;

			float sum    = 0f;
			float weight = 0f;
			for (int k = 0; k < 4; k++)
			{
				int2 cell = first + new int2(k & 1, k >> 1);
				if (!_layout.Contains(cell)) continue;

				int index = _layout.IndexOf(cell);
				if (!NavCost.IsWalkable(_costs[index])) continue;

				float w = ((k & 1) != 0 ? t.x : 1f - t.x) * ((k >> 1) != 0 ? t.y : 1f - t.y);
				sum    += w * _heights[index];
				weight += w;
			}

			return weight > 0f ? sum / weight : _heights[_layout.IndexOf(_layout.CellOf(xz))];
		}

		// ---------------------------------------------------------------- by index, for the jobs

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		internal readonly byte CostOf(int index) => _costs[index];

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		internal readonly byte LinksOf(int index) => _links[index];
	}
}
