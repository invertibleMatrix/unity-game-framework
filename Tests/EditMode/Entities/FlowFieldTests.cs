using System;
using AK.Entities;
using AK.Entities.Navigation;
using AK.Tests.Support;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Random = Unity.Mathematics.Random;

namespace AK.Tests.Entities
{
	public class FlowFieldTests
	{
		// Maps are drawn with row 0 at z = 0, 1 m cells from the origin: '.' open ground, '#' blocked,
		// a digit d a walkable cell of cost d.
		private static readonly string[] Maze =
		{
			"..............",
			".############.",
			".#..........#.",
			".#.########.#.",
			".#.#......#.#.",
			".#.#.####.#.#.",
			".#.#.#..#.#.#.",
			".#.#.#.##.#.#.",
			".#.#.#....#.#.",
			".#.#.######.#.",
			".#.#........#.",
			".#.##########.",
			".#............",
			".#############",
		};

		// ---------------------------------------------------------------- integration

		[Test]
		public void Directions_InAMaze_DescendTheDistanceToTheGoal()
		{
			NavGrid   grid = Map(Maze);
			FlowField flow = Solve(grid, Center(6, 6));
			try
			{
				FlowFieldView view = flow.View;
				CellGrid      layout = grid.Layout;
				int           reachable = 0;

				for (int index = 0; index < layout.CellCount; index++)
				{
					int2 cell = layout.CellAt(index);
					if (!view.IsReachable(cell)) continue;

					reachable++;
					float  distance  = view.DistanceAt(cell);
					float2 direction = view.DirectionAt(cell);
					Assert.IsTrue(math.isfinite(distance));

					if (view.HasLineOfSight(cell))
					{
						float2 toGoal = Center(6, 6).xz - layout.CenterOf(cell);
						Assert.AreEqual(math.length(toGoal), distance, 1e-4f, $"cell {cell}");
						if (math.lengthsq(toGoal) > 0f) AssertNear(math.normalize(toGoal), direction, $"cell {cell}");
						continue;
					}

					int move = MoveOf(direction);
					Assert.GreaterOrEqual(move, 0, $"cell {cell} points {direction}, not along a move");
					Assert.IsTrue(grid.View.CanMove(cell, move), $"cell {cell} points across a missing link");
					Assert.Less(view.DistanceAt(cell + NavDirections.Offset(move)), distance, $"cell {cell} points uphill");
				}

				// Every open cell of the maze is connected to the goal.
				Assert.AreEqual(Count(Maze, '.'), reachable);
			}
			finally
			{
				flow.Dispose();
				grid.Dispose();
			}
		}

		[Test]
		public void FollowingTheDirections_FromAnyCell_ReachesTheGoal()
		{
			NavGrid   grid = Map(Maze);
			FlowField flow = Solve(grid, Center(6, 6));
			try
			{
				FlowFieldView view   = flow.View;
				CellGrid      layout = grid.Layout;

				for (int index = 0; index < layout.CellCount; index++)
				{
					int2 cell = layout.CellAt(index);
					if (!view.IsReachable(cell)) continue;

					// Step along the moves until a cell sees the goal; then it is a straight walk.
					int steps = 0;
					while (!view.HasLineOfSight(cell))
					{
						cell += NavDirections.Offset(MoveOf(view.DirectionAt(cell)));
						Assert.Less(++steps, layout.CellCount, "the directions loop");
					}
				}
			}
			finally
			{
				flow.Dispose();
				grid.Dispose();
			}
		}

		[Test]
		public void Distances_AlongACorridor_AreLengthTimesTheMeanCost()
		{
			NavGrid   grid = Map(new[] { "13111" });
			FlowField flow = Solve(grid, Center(0, 0));
			try
			{
				FlowFieldView view = flow.View;

				Assert.AreEqual(0f, view.DistanceAt(new int2(0, 0)), 1e-5f);
				Assert.AreEqual(2f, view.DistanceAt(new int2(1, 0)), 1e-5f);
				Assert.AreEqual(4f, view.DistanceAt(new int2(2, 0)), 1e-5f);
				Assert.AreEqual(5f, view.DistanceAt(new int2(3, 0)), 1e-5f);
				Assert.AreEqual(6f, view.DistanceAt(new int2(4, 0)), 1e-5f);

				// The costly cell is not open ground, so nothing beyond it sees the goal.
				Assert.IsFalse(view.HasLineOfSight(new int2(3, 0)));
				AssertNear(new float2(-1f, 0f), view.DirectionAt(new int2(3, 0)), "corridor");
			}
			finally
			{
				flow.Dispose();
				grid.Dispose();
			}
		}

		[Test]
		public void Costs_AreWalkedAround_WhenTheDetourIsCheaper()
		{
			NavGrid grid = Map(new[]
			{
				".......",
				".......",
				"999999.",
				"999999.",
				".......",
			});
			FlowField flow = Solve(grid, Center(0, 0));
			try
			{
				// Straight through the mud costs 1 + 5 + 9 + 5 = 20; round by the gap at x = 6, about 14.2.
				float distance = flow.View.DistanceAt(new int2(0, 4));
				Assert.Less(distance, 15f);
				Assert.Greater(distance, 12f);
				AssertNear(new float2(1f, 0f), flow.View.DirectionAt(new int2(0, 4)), "heads for the gap");
			}
			finally
			{
				flow.Dispose();
				grid.Dispose();
			}
		}

		[Test]
		public void UnreachableCells_AreMarked()
		{
			NavGrid grid = Map(new[]
			{
				".......",
				".#####.",
				".#...#.",
				".#...#.",
				".#...#.",
				".#####.",
				".......",
			});
			FlowField flow = Solve(grid, Center(0, 0));
			try
			{
				FlowFieldView view = flow.View;
				for (int z = 1; z <= 5; z++)
				{
					for (int x = 1; x <= 5; x++)
					{
						var cell = new int2(x, z);
						Assert.IsFalse(view.IsReachable(cell), $"cell {cell}");
						Assert.IsTrue(float.IsPositiveInfinity(view.DistanceAt(cell)));
						Assert.AreEqual(float2.zero, view.DirectionAt(cell));
						Assert.IsFalse(view.HasLineOfSight(cell));
					}
				}

				Assert.IsFalse(view.TrySample(new float2(3.5f, 3.5f), out float2 direction, out float distance));
				Assert.AreEqual(float2.zero, direction);
				Assert.IsTrue(float.IsPositiveInfinity(distance));
				Assert.IsTrue(view.IsReachable(new int2(6, 6)));
			}
			finally
			{
				flow.Dispose();
				grid.Dispose();
			}
		}

		[Test]
		public void NoPath_CutsBetweenTwoDiagonallyBlockedCells()
		{
			// A diagonal wall, open only at its far end.
			NavGrid grid = Map(new[]
			{
				"#.....",
				".#....",
				"..#...",
				"...#..",
				"....#.",
				"......",
			});
			FlowField flow = Solve(grid, Center(1, 0));
			try
			{
				FlowFieldView view = flow.View;
				Assert.IsFalse(grid.View.CanMove(new int2(1, 0), 3), "no diagonal link across the wall's corner");

				// (0, 1) touches the goal's cell at a corner; it has to go round by (5, 5).
				Assert.Greater(view.DistanceAt(new int2(0, 1)), 8f);
				for (int z = 0; z < 6; z++)
				{
					for (int x = 0; x < z; x++)
					{
						Assert.IsFalse(view.HasLineOfSight(new int2(x, z)), $"cell ({x}, {z}) sees through the wall");
					}
				}
			}
			finally
			{
				flow.Dispose();
				grid.Dispose();
			}
		}

		[Test]
		public void LedgesHigherThanAStep_SplitTheGround()
		{
			NavGrid grid = Map(new[] { "......", "......", "......" });
			try
			{
				NativeArray<float> heights = grid.Heights;
				for (int z = 0; z < 3; z++)
				{
					for (int x = 3; x < 6; x++)
					{
						heights[z * 6 + x] = 2f;
					}
				}

				grid.ScheduleBuildLinks(default).Complete();
				FlowField flow = Solve(grid, Center(0, 1));
				try
				{
					Assert.IsTrue(flow.View.IsReachable(new int2(2, 1)));
					Assert.IsFalse(flow.View.IsReachable(new int2(3, 1)), "a 2 m ledge is neither a step nor a 45° slope over 1 m");
				}
				finally
				{
					flow.Dispose();
				}
			}
			finally
			{
				grid.Dispose();
			}
		}

		// ---------------------------------------------------------------- line of sight

		[Test]
		public void LineOfSight_InTheOpen_PointsStraightAtTheGoal()
		{
			NavGrid grid  = Map(Repeat(".", 16, 16));
			var     goal  = new float3(9.3f, 0f, 4.8f);
			FlowField flow = Solve(grid, goal);
			try
			{
				FlowFieldView view   = flow.View;
				CellGrid      layout = grid.Layout;
				for (int index = 0; index < layout.CellCount; index++)
				{
					int2   cell   = layout.CellAt(index);
					float2 toGoal = goal.xz - layout.CenterOf(cell);

					Assert.IsTrue(view.HasLineOfSight(cell), $"cell {cell}");
					Assert.AreEqual(math.length(toGoal), view.DistanceAt(cell), 1e-4f);
					AssertNear(math.normalize(toGoal), view.DirectionAt(cell), $"cell {cell}");
				}
			}
			finally
			{
				flow.Dispose();
				grid.Dispose();
			}
		}

		[Test]
		public void LineOfSight_BehindAWall_IsBlocked_AndBesideIt_IsClear()
		{
			string[] map = Repeat(".", 15, 15);
			for (int z = 5; z <= 9; z++)
			{
				map[z] = map[z].Substring(0, 7) + "#" + map[z].Substring(8);
			}

			NavGrid   grid = Map(map);
			FlowField flow = Solve(grid, Center(3, 7));
			try
			{
				FlowFieldView view   = flow.View;
				CellGrid      layout = grid.Layout;

				Assert.IsFalse(view.HasLineOfSight(new int2(11, 7)), "straight behind the wall");
				Assert.GreaterOrEqual(MoveOf(view.DirectionAt(new int2(11, 7))), 0, "shadowed cells follow the moves");
				Assert.IsTrue(view.HasLineOfSight(new int2(11, 1)), "the line passes under the wall");
				Assert.IsTrue(view.HasLineOfSight(new int2(5, 12)), "in front of the wall");

				// Every line of sight crosses open ground only.
				for (int index = 0; index < layout.CellCount; index++)
				{
					int2 cell = layout.CellAt(index);
					if (!view.HasLineOfSight(cell)) continue;

					float2 from = layout.CenterOf(cell);
					float2 to   = Center(3, 7).xz;
					for (int s = 0; s <= 400; s++)
					{
						int2 under = layout.CellOf(math.lerp(from, to, s / 400f));
						Assert.IsTrue(NavCost.IsWalkable(grid.View.CostAt(under)), $"cell {cell}'s line crosses {under}");
					}
				}
			}
			finally
			{
				flow.Dispose();
				grid.Dispose();
			}
		}

		// ---------------------------------------------------------------- goals

		[Test]
		public void SeveralGoals_EachCellHeadsForTheNearest()
		{
			NavGrid grid  = Map(Repeat(".", 20, 5));
			var     goals = new NativeArray<float3>(2, Allocator.Persistent);
			var     flow  = new FlowField(grid, Allocator.Persistent);
			try
			{
				goals[0] = Center(1, 2);
				goals[1] = Center(18, 2);
				Assert.IsTrue(flow.TryScheduleRecompute(goals, default));
				flow.CompleteRecompute();

				FlowFieldView view = flow.View;
				AssertNear(new float2(-1f, 0f), view.DirectionAt(new int2(5, 2)), "west half");
				AssertNear(new float2(1f, 0f), view.DirectionAt(new int2(14, 2)), "east half");
				Assert.AreEqual(4f, view.DistanceAt(new int2(5, 2)), 1e-4f);
				Assert.AreEqual(4f, view.DistanceAt(new int2(14, 2)), 1e-4f);
			}
			finally
			{
				flow.Dispose();
				goals.Dispose();
				grid.Dispose();
			}
		}

		[Test]
		public void GoalInABlockedCell_SnapsToTheNearestWalkableCell()
		{
			NavGrid   grid = Map(new[] { ".....", ".....", "..#..", ".....", "....." });
			FlowField flow = Solve(grid, Center(2, 2));
			try
			{
				FlowFieldView view = flow.View;
				Assert.IsTrue(view.IsReachable(new int2(0, 0)));
				Assert.AreEqual(0f, view.DistanceAt(new int2(2, 1)), 1e-5f, "the first nearest walkable cell takes the goal");
				Assert.IsFalse(view.IsReachable(new int2(2, 2)));
			}
			finally
			{
				flow.Dispose();
				grid.Dispose();
			}
		}

		[Test]
		public void BeforeTheFirstRecompute_EveryCellIsUnreachable()
		{
			NavGrid grid = Map(Repeat(".", 4, 4));
			var     flow = new FlowField(grid, Allocator.Persistent);
			try
			{
				Assert.AreEqual(0, flow.Version);
				Assert.IsFalse(flow.View.IsReachable(new int2(1, 1)));
				Assert.IsFalse(flow.View.TrySample(new float2(2f, 2f), out _, out _));
			}
			finally
			{
				flow.Dispose();
				grid.Dispose();
			}
		}

		// ---------------------------------------------------------------- double buffering

		[Test]
		public void Recompute_IsDoubleBuffered_AndSwapsOnlyWhenFinished()
		{
			NavGrid grid = Map(Repeat(".", 32, 32));
			var     flow = new FlowField(grid, Allocator.Persistent);
			try
			{
				Assert.IsTrue(flow.TryScheduleRecompute(Center(2, 2), default));
				Assert.IsTrue(flow.IsComputing);
				flow.CompleteRecompute();
				Assert.AreEqual(1, flow.Version);
				Assert.IsFalse(flow.IsComputing);

				Assert.IsTrue(flow.TryScheduleRecompute(Center(29, 29), default));
				Assert.IsFalse(flow.TryScheduleRecompute(Center(10, 10), default), "one recompute at a time");

				// Until the swap, readers see the finished field.
				Assert.AreEqual(1, flow.Version);
				Assert.AreEqual(0f, flow.View.DistanceAt(new int2(2, 2)), 1e-5f);

				flow.CompleteRecompute();
				Assert.AreEqual(2, flow.Version);
				Assert.AreEqual(0f, flow.View.DistanceAt(new int2(29, 29)), 1e-5f);
				Assert.IsFalse(flow.TryCompleteRecompute(), "nothing left to swap");
			}
			finally
			{
				flow.Dispose();
				grid.Dispose();
			}
		}

		[Test]
		public void AddReader_KeepsTheReadBufferUntilTheReaderFinishes()
		{
			NavGrid grid    = Map(Repeat(".", 32, 32));
			var     flow    = new FlowField(grid, Allocator.Persistent);
			var     samples = new NativeArray<float2>(64, Allocator.Persistent);
			try
			{
				flow.TryScheduleRecompute(Center(5, 5), default);
				flow.CompleteRecompute();

				JobHandle reader = new SampleJob { Flow = flow.View, Directions = samples }.Schedule(samples.Length, 8, default);
				flow.AddReader(reader);

				// The first recompute writes the other buffer; after the swap, the second writes the
				// buffer the reader may still be reading, which the safety system allows only
				// because the reader was registered.
				Assert.DoesNotThrow(() =>
				{
					flow.TryScheduleRecompute(Center(20, 20), default);
					flow.CompleteRecompute();
					flow.TryScheduleRecompute(Center(25, 6), default);
					flow.CompleteRecompute();
				});

				Assert.IsTrue(reader.IsCompleted);
				Assert.AreEqual(3, flow.Version);
			}
			finally
			{
				flow.Dispose();
				samples.Dispose();
				grid.Dispose();
			}
		}

		// ---------------------------------------------------------------- sampling

		[Test]
		public void Sample_InterpolatesBetweenCells_AndStaysNormalized()
		{
			NavGrid   grid = Map(Repeat(".", 24, 24));
			var       goal = new float3(12f, 0f, 12f);
			FlowField flow = Solve(grid, goal);
			try
			{
				var random = new Random(31u);
				for (int i = 0; i < 500; i++)
				{
					float2 p = random.NextFloat2(0f, 24f);
					if (math.distance(p, goal.xz) < 2f) continue;

					Assert.IsTrue(flow.View.TrySample(p, out float2 direction, out float distance));
					Assert.AreEqual(1f, math.length(direction), 1e-4f);
					Assert.Greater(math.dot(direction, math.normalize(goal.xz - p)), 0.95f, $"at {p}");
					// Bilinear blending of a cone's distances runs up to about 0.6 m long near its tip.
					Assert.AreEqual(math.distance(p, goal.xz), distance, 1f, $"at {p}");
				}
			}
			finally
			{
				flow.Dispose();
				grid.Dispose();
			}
		}

		[Test]
		public void Sampling_DoesNotAllocate_OnceWarm()
		{
			NavGrid   grid = Map(Maze);
			FlowField flow = Solve(grid, Center(6, 6));
			try
			{
				FlowFieldView flowView = flow.View;
				NavGridView   ground   = grid.View;
				Action sample = () =>
				{
					for (int i = 0; i < 64; i++)
					{
						var p = new float2(i * 0.21f, 13f - i * 0.19f);
						flowView.TrySample(p, out _, out _);
						ground.SampleHeight(p);
					}
				};

				sample();
				Assert.AreEqual(0, GcAllocations.Count(sample));
			}
			finally
			{
				flow.Dispose();
				grid.Dispose();
			}
		}

		// ---------------------------------------------------------------- helpers

		private static NavGrid Map(string[] rows)
		{
			int width  = rows[0].Length;
			int height = rows.Length;
			var grid   = new NavGrid(new CellGrid(float2.zero, 1f, new int2(width, height)), NavGridSettings.Default, Allocator.Persistent);

			NativeArray<byte> costs = grid.Costs;
			for (int z = 0; z < height; z++)
			{
				for (int x = 0; x < width; x++)
				{
					char c = rows[z][x];
					costs[z * width + x] = c == '.' ? NavCost.Plain : c == '#' ? NavCost.Blocked : (byte)(c - '0');
				}
			}

			grid.ScheduleBuildLinks(default).Complete();
			return grid;
		}

		private static FlowField Solve(NavGrid grid, float3 goal)
		{
			var flow = new FlowField(grid, Allocator.Persistent);
			Assert.IsTrue(flow.TryScheduleRecompute(goal, default));
			flow.CompleteRecompute();
			return flow;
		}

		private static float3 Center(int x, int z) => new(x + 0.5f, 0f, z + 0.5f);

		private static string[] Repeat(string cell, int width, int height)
		{
			var rows = new string[height];
			for (int z = 0; z < height; z++)
			{
				rows[z] = new string(cell[0], width);
			}

			return rows;
		}

		private static int Count(string[] rows, char c)
		{
			int count = 0;
			foreach (string row in rows)
			{
				foreach (char cell in row)
				{
					if (cell == c) count++;
				}
			}

			return count;
		}

		// The move a unit direction points along, or -1.
		private static int MoveOf(float2 direction)
		{
			for (int d = 0; d < NavDirections.Count; d++)
			{
				if (math.distancesq(direction, NavDirections.Unit(d)) < 1e-8f) return d;
			}

			return -1;
		}

		private static void AssertNear(float2 expected, float2 actual, string message)
		{
			Assert.Less(math.distance(expected, actual), 1e-4f, $"{message}: expected {expected}, got {actual}");
		}

		[BurstCompile]
		private struct SampleJob : IJobParallelFor
		{
			[ReadOnly]  public FlowFieldView       Flow;
			[WriteOnly] public NativeArray<float2> Directions;

			public void Execute(int index)
			{
				Flow.TrySample(new float2(index * 0.4f, 31f - index * 0.4f), out float2 direction, out _);
				Directions[index] = direction;
			}
		}
	}
}
