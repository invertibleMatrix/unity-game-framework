using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;

namespace AK.Entities.Navigation
{
	/// <summary>
	/// Read-only access to one finished <see cref="FlowField"/>: per cell, the distance to the
	/// nearest goal and the unit (x, z) direction to walk, plus a bilinear sample anywhere. For
	/// Burst jobs and the main thread; allocation-free.
	///
	/// Distances are horizontal metres along the cost-weighted path, or the straight distance to
	/// the goal for cells with line of sight. Unreachable cells (blocked, cut off, or not linked to
	/// any goal) have distance +∞ and direction zero.
	///
	/// Validity: a view reads the buffer that was current when it was taken. That buffer stays
	/// untouched while the field computes the next one, so it can be read across frames, until the
	/// field computes into it again: two recomputes later. Register the jobs that read it with
	/// <see cref="FlowField.AddReader"/> and take a fresh view each frame. Put it in a job as
	/// <c>[ReadOnly] public FlowFieldView Flow;</c>; any number of jobs may read it at once.
	/// </summary>
	public struct FlowFieldView
	{
		[ReadOnly] private NativeArray<float>  _distance;
		[ReadOnly] private NativeArray<float2> _direction;
		[ReadOnly] private NativeArray<byte>   _flags;

		private CellGrid _layout;

		internal FlowFieldView(CellGrid layout, NativeArray<float> distance, NativeArray<float2> direction, NativeArray<byte> flags)
		{
			_layout    = layout;
			_distance  = distance;
			_direction = direction;
			_flags     = flags;
		}

		/// <summary>False for a default view.</summary>
		public readonly bool IsCreated => _distance.IsCreated;

		/// <summary>The grid's cells.</summary>
		public readonly CellGrid Layout => _layout;

		/// <summary>Distance from <paramref name="cell"/>'s centre to the nearest goal, in metres; +∞ when unreachable. The cell must be in the grid.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public readonly float DistanceAt(int2 cell) => _distance[_layout.IndexOf(cell)];

		/// <summary>The unit (x, z) direction to walk from <paramref name="cell"/>; zero when unreachable or at the goal point.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public readonly float2 DirectionAt(int2 cell) => _direction[_layout.IndexOf(cell)];

		/// <summary>Whether a goal can be reached from <paramref name="cell"/>, which must be in the grid.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public readonly bool IsReachable(int2 cell) => (_flags[_layout.IndexOf(cell)] & FlowFlags.Reachable) != 0;

		/// <summary>
		/// Whether <paramref name="cell"/> has a clear straight line to its goal through open ground
		/// (cost 1, no ledges), in which case its direction points straight at the goal.
		/// </summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public readonly bool HasLineOfSight(int2 cell) => (_flags[_layout.IndexOf(cell)] & FlowFlags.LineOfSight) != 0;

		/// <summary>The (x, z) sample at <paramref name="position"/>; its y is ignored.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public readonly bool TrySample(float3 position, out float2 direction, out float distance) => TrySample(position.xz, out direction, out distance);

		/// <summary>
		/// Direction and distance at world (x, z) <paramref name="xz"/>, interpolated bilinearly
		/// between the four nearest cell centres. Only reachable cells take part, so the result never
		/// leans on a wall's zero vector; the direction is renormalized. False, with a zero direction
		/// and +∞ distance, when no reachable cell is near. Positions outside the grid use the
		/// nearest edge cell.
		/// </summary>
		public readonly bool TrySample(float2 xz, out float2 direction, out float distance)
		{
			float2 u      = (xz - _layout.Origin) * _layout.InverseCellSize - 0.5f;
			float2 corner = math.clamp(math.floor(u), -1f, (float2)_layout.Size);
			float2 t      = math.saturate(u - corner);
			int2   first  = (int2)corner;

			float2 directionSum = float2.zero;
			float  distanceSum  = 0f;
			float  weightSum    = 0f;
			int    strongest    = -1;
			float  strongestW   = -1f;

			for (int k = 0; k < 4; k++)
			{
				int2 cell = first + new int2(k & 1, k >> 1);
				if (!_layout.Contains(cell)) continue;

				int index = _layout.IndexOf(cell);
				if ((_flags[index] & FlowFlags.Reachable) == 0) continue;

				float w = ((k & 1) != 0 ? t.x : 1f - t.x) * ((k >> 1) != 0 ? t.y : 1f - t.y);
				directionSum += w * _direction[index];
				distanceSum  += w * _distance[index];
				weightSum    += w;

				if (w > strongestW)
				{
					strongestW = w;
					strongest  = index;
				}
			}

			if (strongest < 0)
			{
				// Nothing reachable around a point between centres; outside the grid, the edge cell.
				int own = _layout.IndexOf(_layout.CellOf(xz));
				if ((_flags[own] & FlowFlags.Reachable) == 0)
				{
					direction = float2.zero;
					distance  = float.PositiveInfinity;
					return false;
				}

				direction = _direction[own];
				distance  = _distance[own];
				return true;
			}

			if (weightSum <= 0f)
			{
				direction = _direction[strongest];
				distance  = _distance[strongest];
				return true;
			}

			distance = distanceSum / weightSum;

			// Opposite directions can cancel out on a ridge between two ways round; take the
			// nearest cell's then.
			float length2 = math.lengthsq(directionSum);
			direction = length2 > 1e-10f ? directionSum * math.rsqrt(length2) : _direction[strongest];
			return true;
		}
	}
}
