using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;

namespace AK.Entities.Spatial
{
	/// <summary>
	/// Read-only queries over one build of a <see cref="SpatialHash"/>, for Burst jobs and the main
	/// thread. Every query is allocation-free; the collecting ones append to a list the caller owns.
	///
	/// All geometry is on the XZ plane: positions are <c>float2</c> in (x, z) order and distances
	/// ignore height. Agents are points; give a query the agent radius added to its own.
	///
	/// Validity: a view reads the containers of the hash that made it, so use it only in jobs that
	/// depend on <see cref="SpatialHash.BuildHandle"/> (or on the main thread after completing it),
	/// and only until the next build is scheduled; register those jobs with
	/// <see cref="SpatialHash.AddReader"/> so that build waits for them. Take a fresh view each frame:
	/// a build that has to grow the hash reallocates, and the safety system rejects stale views.
	/// Put it in a job as <c>[ReadOnly] public SpatialHashView Hash;</c>; any number of jobs may read
	/// one view at once, from any index.
	///
	/// Results come row by row and, within a cell, by agent index, so they are deterministic for
	/// a given build.
	/// </summary>
	public struct SpatialHashView
	{
		[ReadOnly] private NativeArray<int>    _cellStart;
		[ReadOnly] private NativeArray<int>    _sortedAgent;
		[ReadOnly] private NativeArray<float2> _sortedPosition;

		private CellGrid _grid;

		internal SpatialHashView(CellGrid grid, NativeArray<int> cellStart, NativeArray<int> sortedAgent, NativeArray<float2> sortedPosition)
		{
			_grid           = grid;
			_cellStart      = cellStart;
			_sortedAgent    = sortedAgent;
			_sortedPosition = sortedPosition;
		}

		/// <summary>False for a default view.</summary>
		public readonly bool IsCreated => _cellStart.IsCreated;

		/// <summary>The grid the agents are bucketed in.</summary>
		public readonly CellGrid Grid => _grid;

		/// <summary>Agents in the build. Reads the build's output, so only where the view may be read.</summary>
		public readonly int Count => _cellStart[_cellStart.Length - 1];

		// ---------------------------------------------------------------- raw access

		/// <summary>
		/// The slots [<paramref name="start"/>, <paramref name="end"/>) holding <paramref name="cell"/>'s
		/// agents, for <see cref="AgentAt"/> and <see cref="PositionAt"/>. The cells of one row are
		/// contiguous: x0..x1 of row z is [start of (x0, z), end of (x1, z)). The cell must be in the grid.
		/// </summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public readonly void GetCellSlots(int2 cell, out int start, out int end)
		{
			int index = _grid.IndexOf(cell);
			start = _cellStart[index];
			end   = _cellStart[index + 1];
		}

		/// <summary>The agent index stored in <paramref name="slot"/>.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public readonly int AgentAt(int slot) => _sortedAgent[slot];

		/// <summary>The (x, z) position stored in <paramref name="slot"/>, copied at build time.</summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		public readonly float2 PositionAt(int slot) => _sortedPosition[slot];

		// ---------------------------------------------------------------- radius

		/// <summary>
		/// Calls <paramref name="visitor"/> for every agent within <paramref name="radius"/> metres of
		/// <paramref name="center"/> (boundary included) until it returns false. Returns the number of
		/// calls. A negative or NaN radius finds nothing; an infinite one finds every agent.
		/// </summary>
		public readonly int ForEachInRadius<TVisitor>(float2 center, float radius, ref TVisitor visitor) where TVisitor : struct, ISpatialVisitor
		{
			if (!(radius >= 0f)) return 0;

			float r2      = radius * radius;
			int   width   = _grid.Size.x;
			int   lastRow = _grid.RowOf(center.y + radius);
			int   visited = 0;

			for (int z = _grid.RowOf(center.y - radius); z <= lastRow; z++)
			{
				// Only the chord of the circle across this row's band can hold an agent within the radius.
				float gap  = _grid.RowGap(z, center.y);
				float rest = r2 - gap * gap;
				if (rest < 0f) continue;

				float half  = math.sqrt(rest);
				int   row   = z * width;
				int   start = _cellStart[row + _grid.ColumnOf(center.x - half)];
				int   end   = _cellStart[row + _grid.ColumnOf(center.x + half) + 1];

				for (int slot = start; slot < end; slot++)
				{
					float2 position = _sortedPosition[slot];
					float  d2       = math.distancesq(position, center);
					if (d2 > r2) continue;

					visited++;
					if (!visitor.Visit(new SpatialHit(_sortedAgent[slot], position, d2, 0f))) return visited;
				}
			}

			return visited;
		}

		/// <summary>
		/// Appends the index of every agent within <paramref name="radius"/> of <paramref name="center"/>
		/// to <paramref name="agents"/>, which the caller owns and which grows as needed. Returns how
		/// many were appended.
		/// </summary>
		public readonly int CollectInRadius(float2 center, float radius, NativeList<int> agents)
		{
			var collector = new IndexCollector { Agents = agents };
			return ForEachInRadius(center, radius, ref collector);
		}

		// ---------------------------------------------------------------- nearest

		/// <summary>The agent nearest <paramref name="center"/> within <paramref name="maxRadius"/>; false when none is.</summary>
		public readonly bool TryFindNearest(float2 center, float maxRadius, out SpatialHit nearest)
		{
			var all = new AcceptAll();
			return TryFindNearest(center, maxRadius, ref all, out nearest);
		}

		/// <summary>
		/// The agent nearest <paramref name="center"/> within <paramref name="maxRadius"/> (boundary
		/// included) that <paramref name="filter"/> accepts; equal distances go to the lower agent
		/// index. False when there is none. Searches rings of cells outward from the centre and stops
		/// as soon as no farther ring can hold anything nearer, so the cost follows the distance to
		/// the answer, not the radius.
		/// </summary>
		public readonly bool TryFindNearest<TFilter>(float2 center, float maxRadius, ref TFilter filter, out SpatialHit nearest) where TFilter : struct, ISpatialFilter
		{
			nearest = default;
			if (!(maxRadius >= 0f)) return false;

			int2 home = _grid.CellOf(center);
			int2 low  = _grid.CellOf(center - maxRadius);
			int2 high = _grid.CellOf(center + maxRadius);
			int  last = math.cmax(math.max(home - low, high - home));

			// Every cell of ring k lies at least (k - 1) cells plus the centre's margin inside its
			// own cell away, for agents clamped in from outside the bounds too.
			float2 local  = center - _grid.Origin - (float2)home * _grid.CellSize;
			float  margin = math.all(local >= 0f & local <= _grid.CellSize)
				? math.cmin(math.min(local, _grid.CellSize - local))
				: 0f;

			float  bestD2       = maxRadius * maxRadius;
			int    bestAgent    = -1;
			float2 bestPosition = default;

			for (int ring = 0; ring <= last; ring++)
			{
				if (bestAgent >= 0 && ring > 0)
				{
					float bound = (ring - 1) * _grid.CellSize + margin;
					if (bound * bound > bestD2) break;
				}

				int zFirst = math.max(low.y, home.y - ring);
				int zLast  = math.min(high.y, home.y + ring);
				for (int z = zFirst; z <= zLast; z++)
				{
					if (z == home.y - ring || z == home.y + ring)
					{
						ScanNearest(z, math.max(low.x, home.x - ring), math.min(high.x, home.x + ring), center, ref filter, ref bestD2, ref bestAgent, ref bestPosition);
					}
					else
					{
						if (home.x - ring >= low.x) ScanNearest(z, home.x - ring, home.x - ring, center, ref filter, ref bestD2, ref bestAgent, ref bestPosition);
						if (home.x + ring <= high.x) ScanNearest(z, home.x + ring, home.x + ring, center, ref filter, ref bestD2, ref bestAgent, ref bestPosition);
					}
				}
			}

			if (bestAgent < 0) return false;

			nearest = new SpatialHit(bestAgent, bestPosition, bestD2, 0f);
			return true;
		}

		private readonly void ScanNearest<TFilter>(int z, int x0, int x1, float2 center, ref TFilter filter, ref float bestD2, ref int bestAgent, ref float2 bestPosition) where TFilter : struct, ISpatialFilter
		{
			if (x0 > x1) return;

			int row   = z * _grid.Size.x;
			int start = _cellStart[row + x0];
			int end   = _cellStart[row + x1 + 1];

			for (int slot = start; slot < end; slot++)
			{
				float2 position = _sortedPosition[slot];
				float  d2       = math.distancesq(position, center);
				if (d2 > bestD2) continue;

				int agent = _sortedAgent[slot];
				if (d2 == bestD2 && bestAgent >= 0 && agent > bestAgent) continue;
				if (!filter.Accept(agent)) continue;

				bestD2       = d2;
				bestAgent    = agent;
				bestPosition = position;
			}
		}

		// ---------------------------------------------------------------- segment

		/// <summary>
		/// Calls <paramref name="visitor"/> for every agent within <paramref name="radius"/> of the
		/// segment <paramref name="from"/> → <paramref name="to"/> (a capsule; radius 0 is a plain
		/// segment) until it returns false. Returns the number of calls. Hits come in grid order;
		/// collect and sort them (<see cref="SpatialHit.CompareTo"/>) for the order along the segment.
		/// A zero-length segment is a radius query around <paramref name="from"/>.
		/// </summary>
		public readonly int ForEachAlongSegment<TVisitor>(float2 from, float2 to, float radius, ref TVisitor visitor) where TVisitor : struct, ISpatialVisitor
		{
			if (!(radius >= 0f)) return 0;

			float2 delta = to - from;
			float  dd    = math.lengthsq(delta);
			if (dd <= 1e-12f) return ForEachInRadius(from, radius, ref visitor);

			float r2      = radius * radius;
			float inverse = 1f / dd;
			int   width   = _grid.Size.x;
			int   lastRow = _grid.RowOf(math.max(from.y, to.y) + radius);
			int   visited = 0;

			for (int z = _grid.RowOf(math.min(from.y, to.y) - radius); z <= lastRow; z++)
			{
				// The part of the segment within the radius of this row's band bounds the columns
				// that can hold a hit: an agent's nearest point on the segment is in that part.
				float2 band = _grid.RowBand(z) + new float2(-radius, radius);
				float  t0   = 0f;
				float  t1   = 1f;
				if (delta.y != 0f)
				{
					float ta = (band.x - from.y) / delta.y;
					float tb = (band.y - from.y) / delta.y;
					t0 = math.max(t0, math.min(ta, tb));
					t1 = math.min(t1, math.max(ta, tb));
					if (t0 > t1) continue;
				}
				else if (from.y < band.x || from.y > band.y)
				{
					continue;
				}

				float xa    = from.x + t0 * delta.x;
				float xb    = from.x + t1 * delta.x;
				int   row   = z * width;
				int   start = _cellStart[row + _grid.ColumnOf(math.min(xa, xb) - radius)];
				int   end   = _cellStart[row + _grid.ColumnOf(math.max(xa, xb) + radius) + 1];

				for (int slot = start; slot < end; slot++)
				{
					float2 position = _sortedPosition[slot];
					float  along    = math.dot(position - from, delta) * inverse;
					float  d2       = math.distancesq(position, from + math.saturate(along) * delta);
					if (d2 > r2) continue;

					visited++;
					var hit = new SpatialHit(_sortedAgent[slot], position, d2, EntryFraction(position, from, delta, inverse, along, r2));
					if (!visitor.Visit(hit)) return visited;
				}
			}

			return visited;
		}

		/// <summary>
		/// Appends every agent within <paramref name="radius"/> of the segment to <paramref name="hits"/>,
		/// which the caller owns and which grows as needed; returns how many were appended. Call
		/// <c>hits.Sort()</c> for the order along the segment.
		/// </summary>
		public readonly int CollectAlongSegment(float2 from, float2 to, float radius, NativeList<SpatialHit> hits)
		{
			var collector = new HitCollector { Hits = hits };
			return ForEachAlongSegment(from, to, radius, ref collector);
		}

		/// <summary>The first agent the swept circle touches along the segment; false when none.</summary>
		public readonly bool TryFindFirstAlongSegment(float2 from, float2 to, float radius, out SpatialHit first)
		{
			var all = new AcceptAll();
			return TryFindFirstAlongSegment(from, to, radius, ref all, out first);
		}

		/// <summary>
		/// The agent <paramref name="filter"/> accepts that the circle of <paramref name="radius"/>
		/// swept from <paramref name="from"/> to <paramref name="to"/> touches first, by
		/// <see cref="SpatialHit.Fraction"/>, then distance, then agent index. False when none.
		/// </summary>
		public readonly bool TryFindFirstAlongSegment<TFilter>(float2 from, float2 to, float radius, ref TFilter filter, out SpatialHit first) where TFilter : struct, ISpatialFilter
		{
			var finder = new FirstHitFinder<TFilter> { Filter = filter, Found = false };
			ForEachAlongSegment(from, to, radius, ref finder);
			filter = finder.Filter;
			first  = finder.Best;
			return finder.Found;
		}

		/// <summary>
		/// Where along the segment the circle of radius √r2 around it first reaches
		/// <paramref name="position"/>: 0 when the start is already within reach.
		/// </summary>
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private static float EntryFraction(float2 position, float2 from, float2 delta, float inverseLengthSq, float along, float r2)
		{
			if (math.distancesq(position, from) <= r2) return 0f;

			float perpendicular2 = math.distancesq(position, from + along * delta);
			return math.saturate(along - math.sqrt(math.max(0f, r2 - perpendicular2) * inverseLengthSq));
		}

		// ---------------------------------------------------------------- visitors

		private struct AcceptAll : ISpatialFilter
		{
			public bool Accept(int agent) => true;
		}

		private struct IndexCollector : ISpatialVisitor
		{
			public NativeList<int> Agents;

			public bool Visit(in SpatialHit hit)
			{
				Agents.Add(hit.Agent);
				return true;
			}
		}

		private struct HitCollector : ISpatialVisitor
		{
			public NativeList<SpatialHit> Hits;

			public bool Visit(in SpatialHit hit)
			{
				Hits.Add(hit);
				return true;
			}
		}

		private struct FirstHitFinder<TFilter> : ISpatialVisitor where TFilter : struct, ISpatialFilter
		{
			public TFilter    Filter;
			public SpatialHit Best;
			public bool       Found;

			public bool Visit(in SpatialHit hit)
			{
				if (Found && hit.CompareTo(Best) >= 0) return true;
				if (!Filter.Accept(hit.Agent)) return true;

				Best  = hit;
				Found = true;
				return true;
			}
		}
	}
}
