using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace AK.Entities.Spatial
{
	/// <summary>
	/// A uniform grid over a bounded world rectangle on XZ, rebuilt from scratch every frame for N
	/// moving agents, and the owner of the native containers behind its <see cref="View"/>.
	///
	/// Build: a counting sort. A parallel job finds each agent's cell, one job counts the agents per
	/// cell, turns the counts into a prefix sum and scatters the agent indices, and a parallel job
	/// copies the positions into that sorted order. Each cell's agents then sit in one contiguous
	/// range, and a row of cells is one range too, so a query streams through memory instead of
	/// chasing buckets. Agents keep their index order within a cell, so builds are deterministic.
	/// O(N + cells); the scatter is single-threaded because at a few thousand agents it costs less
	/// than scheduling it in parallel would.
	///
	/// Bounds: agents outside <see cref="Grid"/> are stored in the nearest edge cell, with their
	/// true positions, so every query still sees them and measures them correctly; they only cost
	/// more to search when many pile up there. Size the grid to the level.
	///
	/// Ownership: whoever constructs the hash disposes it. It is a value that owns containers, like
	/// <c>PhysicsWorld</c>: keep one instance (a system's field) and call its methods on that
	/// instance. A copy shares the containers but not the bookkeeping, so never build or dispose
	/// through a copy, and don't declare it in a <c>using</c> statement (that makes calls on a
	/// read-only copy). Jobs get a <see cref="View"/>.
	///
	/// Capacity: the per-cell array is sized once from the grid. The per-agent arrays start at the
	/// given capacity and, when a build has more agents, grow to the larger of that count and twice
	/// the capacity, disposing the old arrays after the jobs that read them; once the agent count
	/// has peaked, builds allocate nothing. They never shrink.
	///
	/// Threading: the methods are main-thread only (a Burst-compiled <c>ISystem.OnUpdate</c> counts).
	/// </summary>
	public struct SpatialHash : IDisposable
	{
		private const int BatchSize       = 128;
		private const int MinimumCapacity = 16;

		private CellGrid            _grid;
		private Allocator           _allocator;
		private NativeArray<int>    _cellStart;
		private NativeArray<int>    _agentCell;
		private NativeArray<int>    _sortedAgent;
		private NativeArray<float2> _sortedPosition;
		private JobHandle           _build;
		private JobHandle           _readers;
		private int                 _count;

		/// <summary>
		/// A hash over <paramref name="grid"/> with room for <paramref name="initialCapacity"/>
		/// agents before it grows, its containers from <paramref name="allocator"/> (use
		/// <c>Allocator.Persistent</c> for a hash that lives across frames). Empty until built.
		/// </summary>
		public SpatialHash(CellGrid grid, int initialCapacity, Allocator allocator)
		{
			if (grid.CellCount <= 0) throw new ArgumentException("SpatialHash: the grid has no cells.");
			if (initialCapacity < 0) throw new ArgumentException("SpatialHash: the capacity can't be negative.");

			int capacity = math.max(initialCapacity, MinimumCapacity);

			_grid           = grid;
			_allocator      = allocator;
			_cellStart      = new NativeArray<int>(grid.CellCount + 1, allocator);
			_agentCell      = new NativeArray<int>(capacity, allocator, NativeArrayOptions.UninitializedMemory);
			_sortedAgent    = new NativeArray<int>(capacity, allocator, NativeArrayOptions.UninitializedMemory);
			_sortedPosition = new NativeArray<float2>(capacity, allocator, NativeArrayOptions.UninitializedMemory);
			_build          = default;
			_readers        = default;
			_count          = 0;
		}

		/// <summary>False for a default or disposed hash.</summary>
		public readonly bool IsCreated => _cellStart.IsCreated;

		/// <summary>The grid agents are bucketed in.</summary>
		public readonly CellGrid Grid => _grid;

		/// <summary>Agents the per-agent arrays hold before the next growth.</summary>
		public readonly int Capacity => _sortedAgent.Length;

		/// <summary>Agents in the last scheduled build.</summary>
		public readonly int Count => _count;

		/// <summary>The last scheduled build. Jobs reading <see cref="View"/> must depend on it.</summary>
		public readonly JobHandle BuildHandle => _build;

		/// <summary>Read-only queries over the last scheduled build; see <see cref="SpatialHashView"/> for when it is valid.</summary>
		public readonly SpatialHashView View => new(_grid, _cellStart, _sortedAgent, _sortedPosition);

		/// <summary>
		/// Schedules a rebuild from <paramref name="positions"/> (agent i at <c>positions[i]</c>; y is
		/// ignored), after <paramref name="dependsOn"/>, the previous build and every job registered
		/// with <see cref="AddReader"/>. Pass a sub-array for fewer agents than the array holds. The
		/// positions must stay unchanged until the returned handle completes; afterwards the hash
		/// keeps its own copy. Allocates only when the agents outnumber <see cref="Capacity"/>.
		/// </summary>
		public JobHandle ScheduleBuild(NativeArray<float3> positions, JobHandle dependsOn)
		{
			if (!IsCreated) throw new InvalidOperationException("SpatialHash: the hash is not created or was disposed.");

			int       count = positions.Length;
			JobHandle after = JobHandle.CombineDependencies(dependsOn, _build, _readers);
			_readers = default;

			if (count > _sortedAgent.Length)
			{
				Grow(count, after);
			}

			_count = count;

			JobHandle assigned = new AssignCellsJob
			{
				Grid      = _grid,
				Positions = positions,
				AgentCell = _agentCell,
			}.Schedule(count, BatchSize, after);

			JobHandle sorted = new CountingSortJob
			{
				Count       = count,
				AgentCell   = _agentCell,
				CellStart   = _cellStart,
				SortedAgent = _sortedAgent,
			}.Schedule(assigned);

			_build = new GatherPositionsJob
			{
				Positions      = positions,
				SortedAgent    = _sortedAgent,
				SortedPosition = _sortedPosition,
			}.Schedule(count, BatchSize, sorted);

			return _build;
		}

		/// <summary>
		/// Registers jobs that read <see cref="View"/>, so the next build waits for them. Inside ECS a
		/// reader's handle usually reaches the next build through the systems' own dependencies; this
		/// covers readers ECS doesn't track.
		/// </summary>
		public void AddReader(JobHandle readers)
		{
			_readers = JobHandle.CombineDependencies(_readers, readers);
		}

		/// <summary>Completes the last build and its registered readers, then frees the containers. Safe to call twice.</summary>
		public void Dispose()
		{
			if (!IsCreated) return;

			JobHandle.CombineDependencies(_build, _readers).Complete();

			_cellStart.Dispose();
			_agentCell.Dispose();
			_sortedAgent.Dispose();
			_sortedPosition.Dispose();

			_build   = default;
			_readers = default;
			_count   = 0;
		}

		// The old arrays go once everything that might still read them is done; the new ones are
		// only touched by jobs scheduled after the same handle.
		private void Grow(int count, JobHandle after)
		{
			int capacity = math.max(count, _sortedAgent.Length * 2);

			_agentCell.Dispose(after);
			_sortedAgent.Dispose(after);
			_sortedPosition.Dispose(after);

			_agentCell      = new NativeArray<int>(capacity, _allocator, NativeArrayOptions.UninitializedMemory);
			_sortedAgent    = new NativeArray<int>(capacity, _allocator, NativeArrayOptions.UninitializedMemory);
			_sortedPosition = new NativeArray<float2>(capacity, _allocator, NativeArrayOptions.UninitializedMemory);
		}

		// ---------------------------------------------------------------- jobs

		[BurstCompile]
		private struct AssignCellsJob : IJobParallelFor
		{
			public CellGrid Grid;

			[ReadOnly]  public NativeArray<float3> Positions;
			[WriteOnly] public NativeArray<int>    AgentCell;

			public void Execute(int index)
			{
				AgentCell[index] = Grid.IndexOf(Grid.CellOf(Positions[index].xz));
			}
		}

		[BurstCompile]
		private struct CountingSortJob : IJob
		{
			public int Count;

			[ReadOnly]  public NativeArray<int> AgentCell;
			public             NativeArray<int> CellStart;
			[WriteOnly] public NativeArray<int> SortedAgent;

			public void Execute()
			{
				int cells = CellStart.Length - 1;
				for (int c = 0; c < cells; c++)
				{
					CellStart[c] = 0;
				}

				for (int i = 0; i < Count; i++)
				{
					CellStart[AgentCell[i]]++;
				}

				// Each cell's entry becomes the end of its range...
				int running = 0;
				for (int c = 0; c < cells; c++)
				{
					running     += CellStart[c];
					CellStart[c] = running;
				}

				CellStart[cells] = Count;

				// ...and walking the agents backwards while decrementing it leaves it at the start,
				// with each cell's agents in ascending index order.
				for (int i = Count - 1; i >= 0; i--)
				{
					int slot = --CellStart[AgentCell[i]];
					SortedAgent[slot] = i;
				}
			}
		}

		[BurstCompile]
		private struct GatherPositionsJob : IJobParallelFor
		{
			[ReadOnly]  public NativeArray<float3> Positions;
			[ReadOnly]  public NativeArray<int>    SortedAgent;
			[WriteOnly] public NativeArray<float2> SortedPosition;

			public void Execute(int slot)
			{
				SortedPosition[slot] = Positions[SortedAgent[slot]].xz;
			}
		}
	}
}
