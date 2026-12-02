using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace AK.Entities.Navigation
{
	/// <summary>
	/// Crowd navigation toward one or a few goals over a <see cref="NavGrid"/>: one field, computed on
	/// a worker thread, tells every agent on the level which way to walk and how far it has to go.
	/// Thousands of agents then steer with one bilinear lookup each (<see cref="FlowFieldView"/>).
	///
	/// A recompute, one Burst job on one worker:
	/// 1. Integration: Dijkstra over the eight links of each cell, seeded at every goal's cell. A
	///    step costs its length (one cell, or √2 diagonally) times the mean of the two cells' costs,
	///    so on open ground distances are metres. Unreachable cells stay at +∞.
	/// 2. Line of sight, per goal: an exact shadowcast from the goal's cell marks every cell whose
	///    centre sees it along a line touching only open cells (cost 1, no ledge). Those point
	///    straight at the goal and take the straight distance, so agents in the open walk straight
	///    rather than along the grid's eight directions. Lines touching a blocked cell's corner count
	///    as blocked, matching the no-corner-cutting rule of the links.
	/// 3. Every other reachable cell points at its lowest-distance linked neighbour, so following the
	///    directions always descends the distance and ends at a goal.
	/// Dijkstra rather than a fast-marching wavefront: its distances are exact on the link graph, so
	/// the descent property holds with costs and ledges, while line of sight gives the open areas
	/// straight directions and bilinear sampling smooths the rest. Cost O(C log C) for C cells.
	///
	/// Double buffering: agents read the last finished field while the next one computes into the
	/// other buffer, over as many frames as it takes. Drive it from the owning system, every frame:
	/// <code>
	/// flow.TryCompleteRecompute();                         // swaps in a finished field, if any
	/// flow.TryScheduleRecompute(heroPosition, default);    // starts the next one, if idle
	/// var steer = new SteerJob { Flow = flow.View, ... }.ScheduleParallel(state.Dependency);
	/// flow.AddReader(steer);                               // the buffer it reads is reused two recomputes on
	/// state.Dependency = steer;
	/// </code>
	/// Keep the recompute out of <c>state.Dependency</c>: it touches no component, and making the
	/// frame wait for it would undo the point. A goal in a blocked cell snaps to the nearest walkable
	/// cell within <see cref="GoalSnapRadius"/> cells; a goal with none is ignored.
	///
	/// Ownership: whoever constructs the field disposes it, before the grid it reads. It owns two
	/// buffers and its scratch, allocated up front; the scratch lists may grow during the first
	/// recomputes, then nothing allocates. It is a value that owns containers, like
	/// <c>PhysicsWorld</c>: keep one instance (a system's field), call its methods on that instance,
	/// never on a copy, and don't declare it in a <c>using</c> statement. Methods are main-thread only.
	/// </summary>
	public struct FlowField : IDisposable
	{
		/// <summary>How far, in cells, a goal in a blocked cell looks for a walkable one.</summary>
		public const int GoalSnapRadius = 4;

		private NavGridView            _grid;
		private FieldBuffer            _front;
		private FieldBuffer            _back;
		private NativeList<HeapNode>   _heap;
		private NativeList<double2>    _lit;
		private NativeList<double2>    _litNext;
		private NativeList<float3>     _goals;
		private JobHandle              _inFlight;
		private JobHandle              _frontReaders;
		private JobHandle              _backReaders;
		private bool                   _computing;
		private int                    _version;

		/// <summary>
		/// A field over <paramref name="grid"/>, which must outlive it and keep its links built. Its
		/// containers come from <paramref name="allocator"/> (use <c>Allocator.Persistent</c>).
		/// Until the first recompute finishes, every cell reads as unreachable.
		/// </summary>
		public FlowField(in NavGrid grid, Allocator allocator)
		{
			if (!grid.IsCreated) throw new ArgumentException("FlowField: the grid is not created.");

			int cells = grid.Layout.CellCount;

			_grid         = grid.View;
			_front        = FieldBuffer.Create(cells, allocator);
			_back         = FieldBuffer.Create(cells, allocator);
			_heap         = new NativeList<HeapNode>(1024, allocator);
			_lit          = new NativeList<double2>(64, allocator);
			_litNext      = new NativeList<double2>(64, allocator);
			_goals        = new NativeList<float3>(4, allocator);
			_inFlight     = default;
			_frontReaders = default;
			_backReaders  = default;
			_computing    = false;
			_version      = 0;

			for (int i = 0; i < cells; i++)
			{
				_front.Distance[i] = float.PositiveInfinity;
			}
		}

		/// <summary>False for a default or disposed field.</summary>
		public readonly bool IsCreated => _goals.IsCreated;

		/// <summary>The grid's cells.</summary>
		public readonly CellGrid Layout => _grid.Layout;

		/// <summary>Finished recomputes so far; 0 until the first one is swapped in.</summary>
		public readonly int Version => _version;

		/// <summary>Whether a recompute is scheduled and not yet swapped in.</summary>
		public readonly bool IsComputing => _computing;

		/// <summary>The last finished field; see <see cref="FlowFieldView"/> for how long it stays valid.</summary>
		public readonly FlowFieldView View => new(_grid.Layout, _front.Distance, _front.Direction, _front.Flags);

		/// <summary>
		/// Starts a recompute toward <paramref name="goal"/> (its y is ignored) after
		/// <paramref name="dependsOn"/> and the readers of the buffer it writes. Returns false, and
		/// does nothing, while the previous one hasn't been swapped in.
		/// </summary>
		public bool TryScheduleRecompute(float3 goal, JobHandle dependsOn)
		{
			if (!IsCreated) throw new InvalidOperationException("FlowField: the field is not created or was disposed.");
			if (_computing) return false;

			_goals.Clear();
			_goals.Add(goal);
			Schedule(dependsOn);
			return true;
		}

		/// <summary>
		/// Starts a recompute toward the nearest of <paramref name="goals"/>, copied now, so the
		/// array is free again on return. Returns false, and does nothing, while the previous one
		/// hasn't been swapped in. With no goals every cell becomes unreachable.
		/// </summary>
		public bool TryScheduleRecompute(NativeArray<float3> goals, JobHandle dependsOn)
		{
			if (!IsCreated) throw new InvalidOperationException("FlowField: the field is not created or was disposed.");
			if (_computing) return false;

			_goals.Clear();
			for (int i = 0; i < goals.Length; i++)
			{
				_goals.Add(goals[i]);
			}

			Schedule(dependsOn);
			return true;
		}

		/// <summary>
		/// Swaps in the recompute if it has finished, without waiting; returns whether it did.
		/// Call it once per frame before taking <see cref="View"/>.
		/// </summary>
		public bool TryCompleteRecompute()
		{
			if (!_computing || !_inFlight.IsCompleted) return false;

			Finish();
			return true;
		}

		/// <summary>Waits for the recompute, if one is running, and swaps it in. For loading screens and tests.</summary>
		public void CompleteRecompute()
		{
			if (_computing)
			{
				Finish();
			}
		}

		/// <summary>Registers jobs reading <see cref="View"/>, so no recompute writes their buffer before they finish.</summary>
		public void AddReader(JobHandle readers)
		{
			_frontReaders = JobHandle.CombineDependencies(_frontReaders, readers);
		}

		/// <summary>Waits for the recompute and every registered reader, then frees the containers. Safe to call twice.</summary>
		public void Dispose()
		{
			if (!IsCreated) return;

			JobHandle.CombineDependencies(_inFlight, _frontReaders, _backReaders).Complete();

			_front.Dispose();
			_back.Dispose();
			_heap.Dispose();
			_lit.Dispose();
			_litNext.Dispose();
			_goals.Dispose();

			_inFlight     = default;
			_frontReaders = default;
			_backReaders  = default;
			_computing    = false;
		}

		private void Schedule(JobHandle dependsOn)
		{
			JobHandle after = JobHandle.CombineDependencies(dependsOn, _backReaders);
			_backReaders = default;

			_inFlight = new RecomputeJob
			{
				Grid       = _grid,
				Goals      = _goals.AsArray(),
				SnapRadius = GoalSnapRadius,
				Distance   = _back.Distance,
				Direction  = _back.Direction,
				Flags      = _back.Flags,
				Heap       = _heap,
				Lit        = _lit,
				LitNext    = _litNext,
			}.Schedule(after);

			_computing = true;
		}

		private void Finish()
		{
			_inFlight.Complete();
			_inFlight  = default;
			_computing = false;

			FieldBuffer buffer = _front;
			_front = _back;
			_back  = buffer;

			JobHandle readers = _frontReaders;
			_frontReaders = _backReaders;
			_backReaders  = readers;

			_version++;
		}

		// ---------------------------------------------------------------- storage

		private struct FieldBuffer
		{
			public NativeArray<float>  Distance;
			public NativeArray<float2> Direction;
			public NativeArray<byte>   Flags;

			public static FieldBuffer Create(int cells, Allocator allocator)
			{
				return new FieldBuffer
				{
					Distance  = new NativeArray<float>(cells, allocator, NativeArrayOptions.UninitializedMemory),
					Direction = new NativeArray<float2>(cells, allocator),
					Flags     = new NativeArray<byte>(cells, allocator),
				};
			}

			public void Dispose()
			{
				Distance.Dispose();
				Direction.Dispose();
				Flags.Dispose();
			}
		}

		private struct HeapNode
		{
			public float Distance;
			public int   Cell;
		}

		// ---------------------------------------------------------------- recompute

		[BurstCompile]
		private struct RecomputeJob : IJob
		{
			// Slopes are rationals with denominators below 2 · 256 + 1, so two different ones differ by
			// far more than this; it only turns the closed shadows into a margin floats can't miss.
			private const double SlopeEpsilon = 1e-9;

			[ReadOnly] public NavGridView         Grid;
			[ReadOnly] public NativeArray<float3> Goals;
			public            int                 SnapRadius;

			public NativeArray<float>   Distance;
			public NativeArray<float2>  Direction;
			public NativeArray<byte>    Flags;
			public NativeList<HeapNode> Heap;
			public NativeList<double2>  Lit;
			public NativeList<double2>  LitNext;

			public void Execute()
			{
				for (int i = 0; i < Distance.Length; i++)
				{
					Distance[i]  = float.PositiveInfinity;
					Direction[i] = float2.zero;
					Flags[i]     = 0;
				}

				CellGrid layout = Grid.Layout;

				Heap.Clear();
				for (int g = 0; g < Goals.Length; g++)
				{
					if (!TryResolveGoal(Goals[g], out int cell, out float2 point)) continue;

					float seed = math.distance(point, layout.CenterOf(layout.CellAt(cell)));
					if (seed < Distance[cell])
					{
						Distance[cell] = seed;
						Push(cell, seed);
					}
				}

				Integrate();
				MarkCells();

				for (int g = 0; g < Goals.Length; g++)
				{
					if (TryResolveGoal(Goals[g], out int cell, out float2 point))
					{
						CastLineOfSight(cell, point);
					}
				}

				PointDownhill();
			}

			// ------------------------------------------------------------ goals

			// The goal's own cell when walkable, the goal point kept inside it; otherwise the nearest
			// walkable cell's centre within the snap radius.
			private bool TryResolveGoal(float3 goal, out int cell, out float2 point)
			{
				CellGrid layout = Grid.Layout;
				int2     home   = layout.CellOf(goal.xz);
				int      index  = layout.IndexOf(home);

				if (NavCost.IsWalkable(Grid.CostOf(index)))
				{
					float2 min = layout.Origin + (float2)home * layout.CellSize;
					cell  = index;
					point = math.clamp(goal.xz, min, min + layout.CellSize);
					return true;
				}

				cell = -1;
				float best = float.PositiveInfinity;
				for (int z = home.y - SnapRadius; z <= home.y + SnapRadius; z++)
				{
					for (int x = home.x - SnapRadius; x <= home.x + SnapRadius; x++)
					{
						var candidate = new int2(x, z);
						if (!layout.Contains(candidate)) continue;

						int at = layout.IndexOf(candidate);
						if (!NavCost.IsWalkable(Grid.CostOf(at))) continue;

						float d2 = math.distancesq(layout.CenterOf(candidate), goal.xz);
						if (d2 < best)
						{
							best = d2;
							cell = at;
						}
					}
				}

				point = cell >= 0 ? layout.CenterOf(layout.CellAt(cell)) : float2.zero;
				return cell >= 0;
			}

			// ------------------------------------------------------------ integration

			private void Integrate()
			{
				CellGrid layout = Grid.Layout;

				// Neighbour index offsets, and half of each step's length: a step costs its length
				// times the mean of the two cells' costs.
				var offset = new FixedList64Bytes<int>();
				var half   = new FixedList64Bytes<float>();
				for (int d = 0; d < NavDirections.Count; d++)
				{
					int2 o = NavDirections.Offset(d);
					offset.Add(o.y * layout.Size.x + o.x);
					half.Add(0.5f * layout.CellSize * (NavDirections.IsDiagonal(d) ? math.SQRT2 : 1f));
				}

				while (Heap.Length > 0)
				{
					HeapNode node = Pop();

					// The heap keeps superseded entries rather than decreasing keys in place.
					if (node.Distance > Distance[node.Cell]) continue;

					int links = Grid.LinksOf(node.Cell);
					if (links == 0) continue;

					float cost = Grid.CostOf(node.Cell);
					for (int d = 0; d < NavDirections.Count; d++)
					{
						if ((links & (1 << d)) == 0) continue;

						int   next      = node.Cell + offset[d];
						float candidate = node.Distance + half[d] * (cost + Grid.CostOf(next));
						if (candidate < Distance[next])
						{
							Distance[next] = candidate;
							Push(next, candidate);
						}
					}
				}
			}

			private void Push(int cell, float distance)
			{
				int i = Heap.Length;
				Heap.Add(default);

				while (i > 0)
				{
					int      parent = (i - 1) >> 1;
					HeapNode above  = Heap[parent];
					if (above.Distance <= distance) break;

					Heap[i] = above;
					i       = parent;
				}

				Heap[i] = new HeapNode { Distance = distance, Cell = cell };
			}

			private HeapNode Pop()
			{
				HeapNode top    = Heap[0];
				int      last   = Heap.Length - 1;
				HeapNode moving = Heap[last];
				Heap.RemoveAtSwapBack(last);

				if (last == 0) return top;

				int i = 0;
				while (true)
				{
					int child = 2 * i + 1;
					if (child >= last) break;
					if (child + 1 < last && Heap[child + 1].Distance < Heap[child].Distance) child++;
					if (Heap[child].Distance >= moving.Distance) break;

					Heap[i] = Heap[child];
					i       = child;
				}

				Heap[i] = moving;
				return top;
			}

			// Reachable, and open: cost 1 with every walkable orthogonal neighbour linked, so a
			// straight line through open cells crosses no ledge and no costly ground.
			private void MarkCells()
			{
				CellGrid layout = Grid.Layout;
				for (int i = 0; i < Flags.Length; i++)
				{
					byte flags = 0;
					if (math.isfinite(Distance[i])) flags |= FlowFlags.Reachable;
					if (IsOpen(layout, i)) flags |= FlowFlags.Open;
					Flags[i] = flags;
				}
			}

			private bool IsOpen(CellGrid layout, int index)
			{
				if (Grid.CostOf(index) != NavCost.Plain) return false;

				int  links = Grid.LinksOf(index);
				int2 cell  = layout.CellAt(index);
				for (int d = 0; d < NavDirections.Count; d += 2)
				{
					int2 next = cell + NavDirections.Offset(d);
					if (layout.Contains(next) && NavCost.IsWalkable(Grid.CostOf(layout.IndexOf(next))) && (links & (1 << d)) == 0)
					{
						return false;
					}
				}

				return true;
			}

			// ------------------------------------------------------------ line of sight

			// Shadowcasting over four quadrants. In each, rows lie at increasing depth from the goal's
			// cell and the light is a set of slope intervals (column / depth, -1 to 1). A cell is seen
			// when its centre's slope is lit; then every closed square a row's lit rays touch, if not
			// open, removes its slopes from the light for the rows beyond. Exact for segments from the
			// goal cell's centre to cell centres, each cell visited a constant number of times.
			private void CastLineOfSight(int origin, float2 point)
			{
				CellGrid layout = Grid.Layout;
				int2     home   = layout.CellAt(origin);

				See(origin, point);

				for (int quadrant = 0; quadrant < 4; quadrant++)
				{
					Lit.Clear();
					Lit.Add(new double2(-1.0, 1.0));

					// The exact diagonals leave through the corners the goal cell shares with its two
					// neighbours beside the quadrant.
					if (IsOpaque(CellOf(quadrant, home, -1, 0))) Shade(-1.0);
					if (IsOpaque(CellOf(quadrant, home, 1, 0))) Shade(1.0);

					int deepest = quadrant == 0 ? layout.Size.y - 1 - home.y
						: quadrant == 1 ? home.y
						: quadrant == 2 ? layout.Size.x - 1 - home.x
						: home.x;

					for (int depth = 1; depth <= deepest && Lit.Length > 0; depth++)
					{
						RevealRow(quadrant, home, depth, point);
						ShadeRow(quadrant, home, depth);
					}
				}
			}

			private void RevealRow(int quadrant, int2 home, int depth, float2 point)
			{
				CellGrid layout = Grid.Layout;
				for (int k = 0; k < Lit.Length; k++)
				{
					double2 interval = Lit[k];
					int     first    = (int)math.ceil(interval.x * depth - SlopeEpsilon);
					int     last     = (int)math.floor(interval.y * depth + SlopeEpsilon);

					for (int column = first; column <= last; column++)
					{
						double slope = (double)column / depth;
						if (slope < interval.x || slope > interval.y) continue;

						int2 cell = CellOf(quadrant, home, column, depth);
						if (!layout.Contains(cell)) continue;

						int index = layout.IndexOf(cell);
						if ((Flags[index] & FlowFlags.Open) == 0) continue;

						// A line along a quadrant's diagonal passes through the corner this cell
						// shares with the one beside it in the same row.
						if (column == depth && IsOpaque(CellOf(quadrant, home, depth - 1, depth))) continue;
						if (column == -depth && IsOpaque(CellOf(quadrant, home, 1 - depth, depth))) continue;

						See(index, point);
					}
				}
			}

			private void ShadeRow(int quadrant, int2 home, int depth)
			{
				LitNext.Clear();

				double near = depth - 0.5;
				double far  = depth + 0.5;
				for (int k = 0; k < Lit.Length; k++)
				{
					double2 interval = Lit[k];

					// The columns whose closed squares the lit rays touch within this row's band.
					double low   = interval.x * (interval.x < 0.0 ? far : near);
					double high  = interval.y * (interval.y > 0.0 ? far : near);
					int    first = (int)math.ceil(low - 0.5 - 1e-12);
					int    last  = (int)math.floor(high + 0.5 + 1e-12);

					double start = interval.x;
					for (int column = first; column <= last; column++)
					{
						if (!IsOpaque(CellOf(quadrant, home, column, depth))) continue;

						double a = (column - 0.5) / near;
						double b = (column - 0.5) / far;
						double c = (column + 0.5) / near;
						double d = (column + 0.5) / far;
						double shadowLow  = math.min(math.min(a, b), math.min(c, d)) - SlopeEpsilon;
						double shadowHigh = math.max(math.max(a, b), math.max(c, d)) + SlopeEpsilon;

						if (shadowLow > start)
						{
							double end = math.min(shadowLow, interval.y);
							if (start <= end) LitNext.Add(new double2(start, end));
						}

						start = math.max(start, shadowHigh);
						if (start > interval.y) break;
					}

					if (start <= interval.y) LitNext.Add(new double2(start, interval.y));
				}

				SwapLight();
			}

			// Removes the single slope s, as a closed point, from the light.
			private void Shade(double s)
			{
				LitNext.Clear();

				double a = s - SlopeEpsilon;
				double b = s + SlopeEpsilon;
				for (int k = 0; k < Lit.Length; k++)
				{
					double2 interval = Lit[k];
					if (b < interval.x || a > interval.y)
					{
						LitNext.Add(interval);
						continue;
					}

					if (interval.x < a) LitNext.Add(new double2(interval.x, a));
					if (b < interval.y) LitNext.Add(new double2(b, interval.y));
				}

				SwapLight();
			}

			private void SwapLight()
			{
				NativeList<double2> lit = Lit;
				Lit     = LitNext;
				LitNext = lit;
			}

			private bool IsOpaque(int2 cell)
			{
				CellGrid layout = Grid.Layout;
				return !layout.Contains(cell) || (Flags[layout.IndexOf(cell)] & FlowFlags.Open) == 0;
			}

			private static int2 CellOf(int quadrant, int2 home, int column, int depth)
			{
				switch (quadrant)
				{
					case 0:  return home + new int2(column, depth);
					case 1:  return home + new int2(column, -depth);
					case 2:  return home + new int2(depth, column);
					default: return home + new int2(-depth, column);
				}
			}

			// A seen cell walks straight at the goal, unless another goal is nearer along a path.
			private void See(int index, float2 point)
			{
				if ((Flags[index] & FlowFlags.Reachable) == 0) return;

				CellGrid layout   = Grid.Layout;
				float2   toGoal   = point - layout.CenterOf(layout.CellAt(index));
				float    straight = math.length(toGoal);
				float    current  = Distance[index];
				if (straight > current + 1e-3f * layout.CellSize) return;

				Distance[index]  = math.min(current, straight);
				Direction[index] = straight > 1e-6f ? toGoal / straight : float2.zero;
				Flags[index]    |= FlowFlags.LineOfSight;
			}

			// ------------------------------------------------------------ directions

			private void PointDownhill()
			{
				CellGrid layout = Grid.Layout;

				var offset = new FixedList64Bytes<int>();
				for (int d = 0; d < NavDirections.Count; d++)
				{
					int2 o = NavDirections.Offset(d);
					offset.Add(o.y * layout.Size.x + o.x);
				}

				for (int i = 0; i < Flags.Length; i++)
				{
					byte flags = Flags[i];
					if ((flags & FlowFlags.Reachable) == 0 || (flags & FlowFlags.LineOfSight) != 0) continue;

					int   links = Grid.LinksOf(i);
					float best  = Distance[i];
					int   down  = -1;
					for (int d = 0; d < NavDirections.Count; d++)
					{
						if ((links & (1 << d)) == 0) continue;

						float next = Distance[i + offset[d]];
						if (next < best)
						{
							best = next;
							down = d;
						}
					}

					if (down >= 0)
					{
						Direction[i] = NavDirections.Unit(down);
					}
				}
			}
		}
	}
}
