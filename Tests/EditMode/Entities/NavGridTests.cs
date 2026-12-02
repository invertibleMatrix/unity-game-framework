using AK.Entities;
using AK.Entities.Navigation;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;

namespace AK.Tests.Entities
{
	public class NavGridTests
	{
		// ---------------------------------------------------------------- rasterizer

		[Test]
		public void Rasterize_AQuad_MakesTheCellsUnderItWalkable_AtItsHeight()
		{
			NavGrid grid = Rasterize(new int2(8, 6), Quad(new float3(1f, 2f, 1f), new float3(5f, 2f, 4f)));
			try
			{
				NavGridView view = grid.View;
				for (int z = 0; z < 6; z++)
				{
					for (int x = 0; x < 8; x++)
					{
						var  cell  = new int2(x, z);
						bool under = x >= 1 && x <= 4 && z >= 1 && z <= 3;

						Assert.AreEqual(under ? NavCost.Plain : NavCost.None, view.CostAt(cell), $"cell {cell}");
						Assert.AreEqual(under ? 2f : 0f, view.HeightAt(cell), 1e-5f, $"cell {cell}");
					}
				}
			}
			finally
			{
				grid.Dispose();
			}
		}

		[Test]
		public void Rasterize_ARamp_TakesTheSurfaceHeightAtEachCentre_AndLinksAlongIt()
		{
			// 4 m of rise over 8 m: about 26.6°, within the default 45°.
			NavGrid grid = Rasterize(new int2(8, 2), Ramp(8f, 4f, 2f));
			try
			{
				NavGridView view = grid.View;
				for (int x = 0; x < 8; x++)
				{
					var cell = new int2(x, 0);
					Assert.AreEqual(NavCost.Plain, view.CostAt(cell));
					Assert.AreEqual((x + 0.5f) * 0.5f, view.HeightAt(cell), 1e-4f, $"cell {cell}");
					if (x < 7) Assert.IsTrue(view.CanMove(cell, 0), $"cell {cell} links up the ramp");
				}

				Assert.AreEqual(1.5f, view.SampleHeight(new float2(3f, 1f)), 1e-4f);
			}
			finally
			{
				grid.Dispose();
			}
		}

		[Test]
		public void Rasterize_SkipsTrianglesSteeperThanTheSlopeLimit()
		{
			// 4 m of rise over 2 m: about 63°.
			NavGrid grid = Rasterize(new int2(4, 2), Ramp(2f, 4f, 2f));
			try
			{
				for (int i = 0; i < grid.Layout.CellCount; i++)
				{
					Assert.AreEqual(NavCost.None, grid.Costs[i]);
				}
			}
			finally
			{
				grid.Dispose();
			}
		}

		[Test]
		public void Rasterize_OverlappingTriangles_KeepTheHighest()
		{
			var low  = Quad(new float3(0f, 0f, 0f), new float3(4f, 0f, 4f));
			var high = Quad(new float3(1f, 3f, 1f), new float3(3f, 3f, 3f));
			NavGrid grid = Rasterize(new int2(4, 4), Merge(low, high));
			try
			{
				Assert.AreEqual(0f, grid.View.HeightAt(new int2(0, 0)), 1e-5f);
				Assert.AreEqual(3f, grid.View.HeightAt(new int2(1, 1)), 1e-5f);
				Assert.AreEqual(3f, grid.View.HeightAt(new int2(2, 2)), 1e-5f);
			}
			finally
			{
				grid.Dispose();
			}
		}

		// ---------------------------------------------------------------- obstacles

		[Test]
		public void Obstacles_BlockTheCellsUnderThem_ButNotOverheadOrStepOverOnes()
		{
			NavGrid grid      = Rasterize(new int2(12, 12), Quad(new float3(0f, 0f, 0f), new float3(12f, 0f, 12f)));
			var     obstacles = new NativeArray<NavObstacle>(4, Allocator.Persistent);
			try
			{
				obstacles[0] = NavObstacle.Box(new float3(2f, 1f, 2f), new float3(1f, 1f, 1f));
				// A thin wall turned 45° about y, running through (5, 5) along (1, -1).
				obstacles[1] = new NavObstacle(new float3(5f, 1f, 5f), new float3(2f, 1f, 0.3f), quaternion.RotateY(math.radians(45f)));
				// Above the agents' heads.
				obstacles[2] = NavObstacle.Box(new float3(9.5f, 5f, 9.5f), new float3(1f, 1f, 1f));
				// Lower than a step.
				obstacles[3] = NavObstacle.Box(new float3(9.5f, 0.1f, 2.5f), new float3(1f, 0.1f, 1f));

				grid.ScheduleBlockObstacles(obstacles, default).Complete();
				NavGridView view = grid.View;

				Assert.AreEqual(NavCost.Blocked, view.CostAt(new int2(1, 1)));
				Assert.AreEqual(NavCost.Blocked, view.CostAt(new int2(2, 2)));
				Assert.AreEqual(NavCost.Plain, view.CostAt(new int2(3, 3)));

				Assert.AreEqual(NavCost.Blocked, view.CostAt(new int2(4, 5)), "on the turned wall's line");
				Assert.AreEqual(NavCost.Blocked, view.CostAt(new int2(5, 4)), "on the turned wall's line");
				Assert.AreEqual(NavCost.Plain, view.CostAt(new int2(5, 5)), "beside the turned wall");
				Assert.AreEqual(NavCost.Plain, view.CostAt(new int2(4, 4)), "beside the turned wall");

				Assert.AreEqual(NavCost.Plain, view.CostAt(new int2(9, 9)), "overhead");
				Assert.AreEqual(NavCost.Plain, view.CostAt(new int2(9, 2)), "a step");
			}
			finally
			{
				obstacles.Dispose();
				grid.Dispose();
			}
		}

		// ---------------------------------------------------------------- links

		[Test]
		public void Links_JoinSteps_AndSplitLedges()
		{
			var grid = new NavGrid(new CellGrid(float2.zero, 1f, new int2(4, 1)), NavGridSettings.Default, Allocator.Persistent);
			try
			{
				// Default rules over 1 m cells: a rise up to max(0.3 m step, 1 m at 45°) links.
				NativeArray<byte>  costs   = grid.Costs;
				NativeArray<float> heights = grid.Heights;
				float[]            ground  = { 0f, 0.25f, 1.05f, 3f };
				for (int x = 0; x < 4; x++)
				{
					costs[x]   = NavCost.Plain;
					heights[x] = ground[x];
				}

				grid.ScheduleBuildLinks(default).Complete();
				NavGridView view = grid.View;

				Assert.IsTrue(view.CanMove(new int2(0, 0), 0), "0.25 m is a step");
				Assert.IsTrue(view.CanMove(new int2(1, 0), 4), "links run both ways");
				Assert.IsTrue(view.CanMove(new int2(1, 0), 0), "0.8 m over 1 m is within 45°");
				Assert.IsFalse(view.CanMove(new int2(2, 0), 0), "1.95 m over 1 m is a ledge");
				Assert.IsFalse(view.CanMove(new int2(3, 0), 4), "and it splits both ways");
			}
			finally
			{
				grid.Dispose();
			}
		}

		[Test]
		public void Links_NeverLeaveTheGrid_OrEnterBlockedCells()
		{
			var grid = new NavGrid(new CellGrid(float2.zero, 1f, new int2(3, 3)), NavGridSettings.Default, Allocator.Persistent);
			try
			{
				NativeArray<byte> costs = grid.Costs;
				for (int i = 0; i < 9; i++)
				{
					costs[i] = i == 4 ? NavCost.Blocked : NavCost.Plain;
				}

				grid.ScheduleBuildLinks(default).Complete();
				NavGridView view = grid.View;

				Assert.AreEqual(0, grid.Links[4], "a blocked cell has no moves");
				Assert.IsFalse(view.CanMove(new int2(0, 0), 4), "nothing west of the grid");
				Assert.IsFalse(view.CanMove(new int2(1, 0), 2), "nothing into the blocked centre");
				Assert.IsFalse(view.CanMove(new int2(0, 1), 7), "no corner cut past the blocked centre");
				Assert.IsTrue(view.CanMove(new int2(0, 0), 0));
			}
			finally
			{
				grid.Dispose();
			}
		}

		// ---------------------------------------------------------------- helpers

		private static NavGrid Rasterize(int2 size, (float3[] Vertices, int[] Indices) mesh)
		{
			var grid     = new NavGrid(new CellGrid(float2.zero, 1f, size), NavGridSettings.Default, Allocator.Persistent);
			var vertices = new NativeArray<float3>(mesh.Vertices, Allocator.Persistent);
			var indices  = new NativeArray<int>(mesh.Indices, Allocator.Persistent);
			try
			{
				grid.ScheduleRasterize(vertices, indices, default).Complete();
				grid.ScheduleBuildLinks(default).Complete();
			}
			finally
			{
				vertices.Dispose();
				indices.Dispose();
			}

			return grid;
		}

		// A flat rectangle from min to max (x, z) at min.y, as two triangles of opposite winding.
		private static (float3[], int[]) Quad(float3 min, float3 max)
		{
			return (new[]
			{
				new float3(min.x, min.y, min.z),
				new float3(max.x, min.y, min.z),
				new float3(max.x, min.y, max.z),
				new float3(min.x, min.y, max.z),
			}, new[] { 0, 1, 2, 0, 3, 2 });
		}

		// A ramp rising along +x from height 0 at x = 0 to rise at x = run, depth metres deep.
		private static (float3[], int[]) Ramp(float run, float rise, float depth)
		{
			return (new[]
			{
				new float3(0f, 0f, 0f),
				new float3(run, rise, 0f),
				new float3(run, rise, depth),
				new float3(0f, 0f, depth),
			}, new[] { 0, 1, 2, 0, 2, 3 });
		}

		private static (float3[], int[]) Merge((float3[] Vertices, int[] Indices) a, (float3[] Vertices, int[] Indices) b)
		{
			var vertices = new float3[a.Vertices.Length + b.Vertices.Length];
			var indices  = new int[a.Indices.Length + b.Indices.Length];
			a.Vertices.CopyTo(vertices, 0);
			b.Vertices.CopyTo(vertices, a.Vertices.Length);
			a.Indices.CopyTo(indices, 0);
			for (int i = 0; i < b.Indices.Length; i++)
			{
				indices[a.Indices.Length + i] = b.Indices[i] + a.Vertices.Length;
			}

			return (vertices, indices);
		}
	}
}
