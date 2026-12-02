using AK.Entities;
using AK.Entities.Navigation;
using AK.Entities.Spatial;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Transforms;

namespace AK.Tests.Entities
{
	// The wiring the module's README describes, run for real in a hosted world: an owner system
	// builds the spatial hash and drives the flow field, publishing their views in a singleton; a
	// steering system reads them in a parallel job. If a dependency is missing, the job safety
	// system throws on scheduling.
	public class CrowdWiringTests
	{
		// Read by the Burst jobs below, so constants.
		internal const float Step            = 0.3f;
		internal const float NeighbourRadius = 1.5f;

		private const float EdgeSlack = 1e-3f;

		private static readonly float3 Goal = new(17.5f, 0f, 3.5f);

		[Test]
		public void Crowd_DrivenBySystems_WalksThroughTheGap_AndCountsNeighboursLikeBruteForce()
		{
			var host = new EntityWorldHost("AK.Tests.Crowd", extraSystems: new[] { typeof(CrowdNavSystem), typeof(CrowdSteerSystem) }, systemFilter: _ => false);
			try
			{
				EntityManager entities = host.World.EntityManager;
				entities.CreateSingleton(new CrowdGoal { Position = Goal });
				for (int i = 0; i < 16; i++)
				{
					Entity agent = entities.CreateEntity(typeof(LocalTransform), typeof(CrowdAgent));
					entities.SetComponentData(agent, LocalTransform.FromPosition(new float3(2.5f + i % 4, 0f, 2.5f + i / 4)));
				}

				for (int frame = 0; frame < 200; frame++)
				{
					host.World.Update();
					entities.CompleteAllTrackedJobs();    // the end of a frame
				}

				CrowdNav nav = entities.CreateEntityQuery(typeof(CrowdNav)).GetSingleton<CrowdNav>();
				Assert.GreaterOrEqual(nav.FlowVersion, 2, "the field was recomputed while agents read the last one");

				EntityQuery                 query      = entities.CreateEntityQuery(typeof(LocalTransform), typeof(CrowdAgent));
				NativeArray<LocalTransform> transforms = query.ToComponentDataArray<LocalTransform>(Allocator.Persistent);
				NativeArray<CrowdAgent>     agents     = query.ToComponentDataArray<CrowdAgent>(Allocator.Persistent);
				try
				{
					Assert.AreEqual(16, agents.Length);
					for (int i = 0; i < agents.Length; i++)
					{
						Assert.Less(math.distance(transforms[i].Position.xz, Goal.xz), 1.5f, $"agent {i} arrived");
						// They start below z = 6 and so does the goal: only the way through the gap goes higher.
						Assert.Greater(agents[i].HighestZ, 12f, $"agent {i} went round the wall");

						int surely = 0;
						int maybe  = 0;
						for (int j = 0; j < agents.Length; j++)
						{
							if (j == i) continue;

							float d = math.distance(agents[i].Seen, agents[j].Seen);
							if (d < NeighbourRadius - EdgeSlack) surely++;
							if (d <= NeighbourRadius + EdgeSlack) maybe++;
						}

						Assert.That(agents[i].Neighbours, Is.InRange(surely, maybe), $"agent {i}'s neighbours");
					}
				}
				finally
				{
					transforms.Dispose();
					agents.Dispose();
				}
			}
			finally
			{
				host.Dispose();
			}
		}
	}

	// ---------------------------------------------------------------- the game side of the sketch

	internal struct CrowdAgent : IComponentData
	{
		public float2 Seen;          // where the last steering pass found it, before moving it
		public int    Neighbours;    // other agents within NeighbourRadius of Seen
		public float  HighestZ;
	}

	internal struct CrowdGoal : IComponentData
	{
		public float3 Position;
	}

	// Published by the owner every frame. Readers chain on the owner's jobs because they read this
	// component type, and the owner chains on theirs next frame because it writes it.
	internal struct CrowdNav : IComponentData
	{
		public SpatialHashView Agents;
		public FlowFieldView   Flow;
		public int             FlowVersion;
	}

	[DisableAutoCreation]
	[UpdateBefore(typeof(CrowdSteerSystem))]
	[BurstCompile]
	internal partial struct CrowdNavSystem : ISystem
	{
		private NavGrid     _grid;
		private FlowField   _flow;
		private SpatialHash _agents;
		private EntityQuery _query;

		public void OnCreate(ref SystemState state)
		{
			// 20 × 20 m, a wall along x = 10 with a gap at its top (z ≥ 15).
			var layout = new CellGrid(float2.zero, 1f, new int2(20, 20));
			_grid = new NavGrid(layout, NavGridSettings.Default, Allocator.Persistent);
			NativeArray<byte> costs = _grid.Costs;
			for (int i = 0; i < layout.CellCount; i++)
			{
				int2 cell = layout.CellAt(i);
				costs[i] = cell.x == 10 && cell.y < 15 ? NavCost.Blocked : NavCost.Plain;
			}

			_grid.ScheduleBuildLinks(default).Complete();

			_flow   = new FlowField(in _grid, Allocator.Persistent);
			_agents = new SpatialHash(layout, 64, Allocator.Persistent);
			_query  = new EntityQueryBuilder(Allocator.Temp).WithAll<LocalTransform, CrowdAgent>().Build(ref state);

			state.EntityManager.CreateSingleton<CrowdNav>();
		}

		public void OnDestroy(ref SystemState state)
		{
			// Steering jobs may still read the views; ECS tracks them.
			state.EntityManager.CompleteAllTrackedJobs();
			_agents.Dispose();
			_flow.Dispose();
			_grid.Dispose();
		}

		[BurstCompile]
		public void OnUpdate(ref SystemState state)
		{
			// Last frame's steering is in this dependency (it read CrowdNav, which this system
			// writes), and it read the field's current front buffer.
			_flow.AddReader(state.Dependency);
			RefRW<CrowdNav> nav = SystemAPI.GetSingletonRW<CrowdNav>();

			if (SystemAPI.TryGetSingleton(out CrowdGoal goal))
			{
				_flow.TryCompleteRecompute();
				if (_flow.TryScheduleRecompute(goal.Position, default) && _flow.Version == 0)
				{
					_flow.CompleteRecompute();    // the first field, before anyone moves
				}
			}

			int count     = _query.CalculateEntityCount();
			var positions = CollectionHelper.CreateNativeArray<float3>(count, state.WorldUpdateAllocator);

			JobHandle gathered = new GatherJob { Positions = positions }.ScheduleParallel(_query, state.Dependency);
			state.Dependency   = _agents.ScheduleBuild(positions, gathered);

			nav.ValueRW = new CrowdNav
			{
				Agents      = _agents.View,
				Flow        = _flow.View,
				FlowVersion = _flow.Version,
			};
		}
	}

	[DisableAutoCreation]
	[BurstCompile]
	internal partial struct CrowdSteerSystem : ISystem
	{
		public void OnCreate(ref SystemState state)
		{
			state.RequireForUpdate<CrowdNav>();
		}

		[BurstCompile]
		public void OnUpdate(ref SystemState state)
		{
			CrowdNav nav = SystemAPI.GetSingleton<CrowdNav>();
			if (!nav.Flow.IsCreated || !nav.Agents.IsCreated) return;

			state.Dependency = new SteerJob
			{
				Agents = nav.Agents,
				Flow   = nav.Flow,
			}.ScheduleParallel(state.Dependency);
		}
	}

	[BurstCompile]
	[WithAll(typeof(CrowdAgent))]
	internal partial struct GatherJob : IJobEntity
	{
		// Each entity writes only its own slot, at its index in the query.
		[NativeDisableParallelForRestriction] public NativeArray<float3> Positions;

		private void Execute([EntityIndexInQuery] int index, in LocalTransform transform)
		{
			Positions[index] = transform.Position;
		}
	}

	[BurstCompile]
	internal partial struct SteerJob : IJobEntity
	{
		[ReadOnly] public SpatialHashView Agents;
		[ReadOnly] public FlowFieldView   Flow;

		private void Execute([EntityIndexInQuery] int index, ref LocalTransform transform, ref CrowdAgent agent)
		{
			float2 at = transform.Position.xz;

			// Same query, same order: the hash's agent index is this entity's index.
			var counter = new NeighbourCounter { Self = index };
			Agents.ForEachInRadius(at, CrowdWiringTests.NeighbourRadius, ref counter);
			agent.Seen       = at;
			agent.Neighbours = counter.Count;
			agent.HighestZ   = math.max(agent.HighestZ, at.y);

			if (Flow.TrySample(at, out float2 direction, out float distance) && distance > 0.5f)
			{
				float2 step = direction * math.min(CrowdWiringTests.Step, distance);
				transform.Position += new float3(step.x, 0f, step.y);
			}
		}

		private struct NeighbourCounter : ISpatialVisitor
		{
			public int Self;
			public int Count;

			public bool Visit(in SpatialHit hit)
			{
				if (hit.Agent != Self) Count++;
				return true;
			}
		}
	}
}
