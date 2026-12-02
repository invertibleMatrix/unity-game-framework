using System;
using System.Collections.Generic;
using AK.Entities;
using AK.Entities.Spatial;
using AK.Tests.Support;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Random = Unity.Mathematics.Random;

namespace AK.Tests.Entities
{
	public class SpatialHashTests
	{
		// A 100 m square in 2.5 m cells; agents are spread over 140 m, so some sit outside it.
		private static readonly CellGrid Grid = new(new float2(-50f, -50f), 2.5f, new int2(40, 40));

		private const int   Agents = 600;
		private const float Spread = 70f;

		// Agents this close to a query's edge are skipped in comparisons: float and double disagree there.
		private const float EdgeSlack = 1e-3f;

		private NativeArray<float3> _positions;
		private SpatialHash         _hash;

		[SetUp]
		public void SetUp()
		{
			_positions = RandomPositions(Agents, 12345u);
			_hash      = new SpatialHash(Grid, Agents, Allocator.Persistent);
			_hash.ScheduleBuild(_positions, default).Complete();
		}

		[TearDown]
		public void TearDown()
		{
			_hash.Dispose();
			if (_positions.IsCreated) _positions.Dispose();
		}

		// ---------------------------------------------------------------- radius

		[Test]
		public void RadiusQuery_OnRandomAgents_MatchesBruteForce()
		{
			SpatialHashView view    = _hash.View;
			var             found   = new NativeList<int>(64, Allocator.Persistent);
			var             random  = new Random(7u);
			try
			{
				for (int q = 0; q < 300; q++)
				{
					float2 center = random.NextFloat2(-Spread, Spread);
					float  radius = q % 50 == 0 ? float.PositiveInfinity : random.NextFloat(0f, 15f);

					found.Clear();
					int count = view.CollectInRadius(center, radius, found);
					Assert.AreEqual(found.Length, count);

					var expected = new HashSet<int>();
					var unsure   = new HashSet<int>();
					for (int i = 0; i < Agents; i++)
					{
						double d = Distance(_positions[i].xz, center);
						if (Math.Abs(d - radius) < EdgeSlack) unsure.Add(i);
						else if (d <= radius) expected.Add(i);
					}

					var actual = new HashSet<int>();
					for (int k = 0; k < found.Length; k++)
					{
						Assert.IsTrue(actual.Add(found[k]), "an agent was reported twice");
					}

					actual.ExceptWith(unsure);
					Assert.IsTrue(expected.SetEquals(actual), $"query {q}: centre {center}, radius {radius}");
				}
			}
			finally
			{
				found.Dispose();
			}
		}

		[Test]
		public void RadiusQuery_WithNegativeOrNaNRadius_FindsNothing()
		{
			var visitor = new CountingVisitor { Limit = int.MaxValue };
			Assert.AreEqual(0, _hash.View.ForEachInRadius(float2.zero, -1f, ref visitor));
			Assert.AreEqual(0, _hash.View.ForEachInRadius(float2.zero, float.NaN, ref visitor));
			Assert.AreEqual(0, visitor.Calls);
		}

		[Test]
		public void ForEachInRadius_StopsWhenTheVisitorReturnsFalse()
		{
			var visitor = new CountingVisitor { Limit = 5 };
			int visited = _hash.View.ForEachInRadius(float2.zero, float.PositiveInfinity, ref visitor);

			Assert.AreEqual(5, visited);
			Assert.AreEqual(5, visitor.Calls);
		}

		// ---------------------------------------------------------------- nearest

		[Test]
		public void Nearest_OnRandomAgents_MatchesBruteForce()
		{
			SpatialHashView view   = _hash.View;
			var             random = new Random(11u);
			for (int q = 0; q < 400; q++)
			{
				float2 center    = random.NextFloat2(-Spread - 20f, Spread + 20f);
				float  maxRadius = q % 4 == 0 ? float.PositiveInfinity : random.NextFloat(0f, 20f);

				// The radius is inclusive and equal distances go to the lowest index.
				int   expected = -1;
				float best     = maxRadius * maxRadius;
				for (int i = 0; i < Agents; i++)
				{
					float d2 = math.distancesq(_positions[i].xz, center);
					if (d2 < best || (d2 == best && expected < 0))
					{
						best     = d2;
						expected = i;
					}
				}

				bool found = view.TryFindNearest(center, maxRadius, out SpatialHit hit);
				Assert.AreEqual(expected >= 0, found, $"query {q}: centre {center}, radius {maxRadius}");
				if (found)
				{
					Assert.AreEqual(expected, hit.Agent, $"query {q}: centre {center}, radius {maxRadius}");
					Assert.AreEqual(best, hit.DistanceSq);
					Assert.AreEqual(_positions[hit.Agent].xz, hit.Position);
				}
			}
		}

		[Test]
		public void Nearest_WithAFilter_SkipsRejectedAgents()
		{
			SpatialHashView view   = _hash.View;
			var             random = new Random(13u);
			var             odd    = new OddAgents();
			for (int q = 0; q < 200; q++)
			{
				float2 center = random.NextFloat2(-Spread, Spread);

				int   expected = -1;
				float best     = float.PositiveInfinity;
				for (int i = 1; i < Agents; i += 2)
				{
					float d2 = math.distancesq(_positions[i].xz, center);
					if (d2 < best)
					{
						best     = d2;
						expected = i;
					}
				}

				Assert.IsTrue(view.TryFindNearest(center, float.PositiveInfinity, ref odd, out SpatialHit hit));
				Assert.AreEqual(expected, hit.Agent);
			}
		}

		// ---------------------------------------------------------------- segment

		[Test]
		public void SegmentQuery_OnRandomAgents_MatchesBruteForce()
		{
			SpatialHashView view   = _hash.View;
			var             hits   = new NativeList<SpatialHit>(64, Allocator.Persistent);
			var             random = new Random(17u);
			try
			{
				for (int q = 0; q < 300; q++)
				{
					float2 from   = random.NextFloat2(-Spread, Spread);
					float2 to     = q % 3 == 0 ? from + random.NextFloat2(-2f, 2f) : random.NextFloat2(-Spread, Spread);
					float  radius = random.NextFloat(0f, 3f);

					hits.Clear();
					view.CollectAlongSegment(from, to, radius, hits);

					var expected = new Dictionary<int, double>();
					var unsure   = new HashSet<int>();
					for (int i = 0; i < Agents; i++)
					{
						double d = SegmentDistance(_positions[i].xz, from, to);
						if (Math.Abs(d - radius) < EdgeSlack) unsure.Add(i);
						else if (d <= radius) expected.Add(i, EntryFraction(_positions[i].xz, from, to, radius));
					}

					var seen = new HashSet<int>();
					for (int k = 0; k < hits.Length; k++)
					{
						SpatialHit hit = hits[k];
						Assert.IsTrue(seen.Add(hit.Agent), "an agent was reported twice");
						if (unsure.Contains(hit.Agent)) continue;

						Assert.IsTrue(expected.TryGetValue(hit.Agent, out double fraction), $"query {q}: agent {hit.Agent} is not within reach");
						Assert.AreEqual(fraction, hit.Fraction, 1e-3, $"query {q}: agent {hit.Agent}'s entry point");
						Assert.That(hit.Fraction, Is.InRange(0f, 1f));
					}

					foreach (int agent in expected.Keys)
					{
						Assert.IsTrue(seen.Contains(agent), $"query {q}: agent {agent} was missed");
					}
				}
			}
			finally
			{
				hits.Dispose();
			}
		}

		[Test]
		public void FirstAlongSegment_IsTheHitWithTheSmallestFraction()
		{
			SpatialHashView view   = _hash.View;
			var             hits   = new NativeList<SpatialHit>(64, Allocator.Persistent);
			var             random = new Random(19u);
			try
			{
				for (int q = 0; q < 100; q++)
				{
					float2 from   = random.NextFloat2(-Spread, Spread);
					float2 to     = random.NextFloat2(-Spread, Spread);
					float  radius = random.NextFloat(0.2f, 2f);

					hits.Clear();
					view.CollectAlongSegment(from, to, radius, hits);
					bool found = view.TryFindFirstAlongSegment(from, to, radius, out SpatialHit first);

					Assert.AreEqual(hits.Length > 0, found);
					if (!found) continue;

					hits.Sort();
					Assert.AreEqual(hits[0].Agent, first.Agent);
					Assert.AreEqual(hits[0].Fraction, first.Fraction);
				}
			}
			finally
			{
				hits.Dispose();
			}
		}

		// ---------------------------------------------------------------- build

		[Test]
		public void AgentsOutsideTheBounds_AreFoundByEveryQuery()
		{
			var positions = new NativeArray<float3>(3, Allocator.Persistent);
			var hash      = new SpatialHash(Grid, 4, Allocator.Persistent);
			try
			{
				positions[0] = new float3(-400f, 0f, 12f);
				positions[1] = new float3(300f, 5f, 300f);
				positions[2] = new float3(0f, 0f, 0f);
				hash.ScheduleBuild(positions, default).Complete();
				SpatialHashView view = hash.View;

				Assert.IsTrue(view.TryFindNearest(new float2(-390f, 12f), 20f, out SpatialHit near));
				Assert.AreEqual(0, near.Agent);

				var visitor = new CountingVisitor { Limit = int.MaxValue };
				Assert.AreEqual(1, view.ForEachInRadius(new float2(305f, 305f), 10f, ref visitor));

				// The circle of radius 1 swept from x = -500 reaches the agent at x = -400 at x = -401.
				Assert.IsTrue(view.TryFindFirstAlongSegment(new float2(-500f, 12f), new float2(0f, 12f), 1f, out SpatialHit first));
				Assert.AreEqual(0, first.Agent);
				Assert.AreEqual(99f / 500f, first.Fraction, 1e-5f);
			}
			finally
			{
				hash.Dispose();
				positions.Dispose();
			}
		}

		[Test]
		public void Build_KeepsEachCellContiguous_InAscendingAgentOrder()
		{
			SpatialHashView view  = _hash.View;
			var             seen  = new bool[Agents];
			int             slots = 0;

			for (int z = 0; z < Grid.Size.y; z++)
			{
				for (int x = 0; x < Grid.Size.x; x++)
				{
					var cell = new int2(x, z);
					view.GetCellSlots(cell, out int start, out int end);
					Assert.AreEqual(slots, start, "cells follow each other without gaps");

					for (int slot = start; slot < end; slot++)
					{
						int agent = view.AgentAt(slot);
						Assert.IsFalse(seen[agent]);
						seen[agent] = true;

						Assert.AreEqual(cell, Grid.CellOf(_positions[agent].xz));
						Assert.AreEqual(_positions[agent].xz, view.PositionAt(slot));
						if (slot > start) Assert.Less(view.AgentAt(slot - 1), agent);
					}

					slots = end;
				}
			}

			Assert.AreEqual(Agents, slots);
			Assert.AreEqual(Agents, view.Count);
		}

		[Test]
		public void Build_PastItsCapacity_Grows_AndStillAnswersCorrectly()
		{
			var positions = RandomPositions(1000, 99u);
			var hash      = new SpatialHash(Grid, 16, Allocator.Persistent);
			try
			{
				hash.ScheduleBuild(positions.GetSubArray(0, 10), default).Complete();
				Assert.AreEqual(16, hash.Capacity);

				hash.ScheduleBuild(positions, default).Complete();
				Assert.GreaterOrEqual(hash.Capacity, 1000);
				Assert.AreEqual(1000, hash.Count);
				Assert.AreEqual(1000, hash.View.Count);

				int expected = -1;
				float best   = float.PositiveInfinity;
				for (int i = 0; i < 1000; i++)
				{
					float d2 = math.lengthsq(positions[i].xz);
					if (d2 < best)
					{
						best     = d2;
						expected = i;
					}
				}

				Assert.IsTrue(hash.View.TryFindNearest(float2.zero, float.PositiveInfinity, out SpatialHit hit));
				Assert.AreEqual(expected, hit.Agent);
			}
			finally
			{
				hash.Dispose();
				positions.Dispose();
			}
		}

		[Test]
		public void Build_OfNoAgents_LeavesEveryQueryEmpty()
		{
			_hash.ScheduleBuild(_positions.GetSubArray(0, 0), default).Complete();
			SpatialHashView view = _hash.View;

			Assert.AreEqual(0, view.Count);
			Assert.IsFalse(view.TryFindNearest(float2.zero, float.PositiveInfinity, out _));
			Assert.IsFalse(view.TryFindFirstAlongSegment(new float2(-60f, 0f), new float2(60f, 0f), 5f, out _));
		}

		// ---------------------------------------------------------------- jobs

		[Test]
		public void View_IsReadableFromParallelJobs()
		{
			var queries = RandomPositions(256, 23u);
			var found   = new NativeArray<int>(256, Allocator.Persistent);
			try
			{
				new NearestJob { Hash = _hash.View, Queries = queries, Found = found }.Schedule(256, 16, _hash.BuildHandle).Complete();

				for (int i = 0; i < 256; i++)
				{
					int expected = _hash.View.TryFindNearest(queries[i].xz, 10f, out SpatialHit hit) ? hit.Agent : -1;
					Assert.AreEqual(expected, found[i]);
				}
			}
			finally
			{
				found.Dispose();
				queries.Dispose();
			}
		}

		[Test]
		public void AddReader_MakesTheNextBuildWaitForTheReader()
		{
			var queries = RandomPositions(256, 29u);
			var found   = new NativeArray<int>(256, Allocator.Persistent);
			try
			{
				JobHandle reader = new NearestJob { Hash = _hash.View, Queries = queries, Found = found }.Schedule(256, 16, _hash.BuildHandle);
				_hash.AddReader(reader);

				// Without the reader registered, the safety system refuses to schedule a build
				// that writes what the reader still reads.
				Assert.DoesNotThrow(() => _hash.ScheduleBuild(_positions, default).Complete());
				Assert.IsTrue(reader.IsCompleted);
			}
			finally
			{
				found.Dispose();
				queries.Dispose();
			}
		}

		// ---------------------------------------------------------------- allocations

		[Test]
		public void Queries_DoNotAllocate_OnceWarm()
		{
			SpatialHashView view = _hash.View;
			var             list = new NativeList<int>(Agents, Allocator.Persistent);
			var             hits = new NativeList<SpatialHit>(Agents, Allocator.Persistent);
			try
			{
				Action queries = () =>
				{
					list.Clear();
					hits.Clear();
					var visitor = new CountingVisitor { Limit = int.MaxValue };
					var odd     = new OddAgents();
					view.ForEachInRadius(new float2(3f, -4f), 12f, ref visitor);
					view.CollectInRadius(new float2(-10f, 20f), 9f, list);
					view.TryFindNearest(new float2(1f, 2f), 30f, out _);
					view.TryFindNearest(new float2(1f, 2f), float.PositiveInfinity, ref odd, out _);
					view.CollectAlongSegment(new float2(-60f, -40f), new float2(55f, 35f), 1.5f, hits);
					view.TryFindFirstAlongSegment(new float2(-60f, 40f), new float2(55f, -35f), 0.5f, ref odd, out _);
				};

				queries();
				Assert.AreEqual(0, GcAllocations.Count(queries));
			}
			finally
			{
				list.Dispose();
				hits.Dispose();
			}
		}

		// ---------------------------------------------------------------- helpers

		private static NativeArray<float3> RandomPositions(int count, uint seed)
		{
			var random    = new Random(seed);
			var positions = new NativeArray<float3>(count, Allocator.Persistent);
			for (int i = 0; i < count; i++)
			{
				float2 xz = random.NextFloat2(-Spread, Spread);
				positions[i] = new float3(xz.x, random.NextFloat(-1f, 1f), xz.y);
			}

			return positions;
		}

		private static double Distance(float2 a, float2 b)
		{
			double dx = (double)a.x - b.x;
			double dz = (double)a.y - b.y;
			return Math.Sqrt(dx * dx + dz * dz);
		}

		private static double SegmentDistance(float2 p, float2 a, float2 b)
		{
			double dx = (double)b.x - a.x, dz = (double)b.y - a.y;
			double px = (double)p.x - a.x, pz = (double)p.y - a.y;
			double dd = dx * dx + dz * dz;
			double t  = dd > 0 ? Math.Max(0, Math.Min(1, (px * dx + pz * dz) / dd)) : 0;
			double ex = px - t * dx, ez = pz - t * dz;
			return Math.Sqrt(ex * ex + ez * ez);
		}

		// The smallest t in [0, 1] with |a + t(b - a) - p| = r, or 0 when a is within reach.
		private static double EntryFraction(float2 p, float2 a, float2 b, float r)
		{
			double dx = (double)b.x - a.x, dz = (double)b.y - a.y;
			double fx = (double)a.x - p.x, fz = (double)a.y - p.y;
			double qa = dx * dx + dz * dz;
			double qb = 2 * (dx * fx + dz * fz);
			double qc = fx * fx + fz * fz - (double)r * r;
			if (qc <= 0 || qa == 0) return 0;

			double root = (-qb - Math.Sqrt(Math.Max(0, qb * qb - 4 * qa * qc))) / (2 * qa);
			return Math.Max(0, Math.Min(1, root));
		}

		private struct CountingVisitor : ISpatialVisitor
		{
			public int Limit;
			public int Calls;

			public bool Visit(in SpatialHit hit)
			{
				Calls++;
				return Calls < Limit;
			}
		}

		private struct OddAgents : ISpatialFilter
		{
			public bool Accept(int agent) => (agent & 1) != 0;
		}

		[BurstCompile]
		private struct NearestJob : IJobParallelFor
		{
			[ReadOnly]  public SpatialHashView     Hash;
			[ReadOnly]  public NativeArray<float3> Queries;
			[WriteOnly] public NativeArray<int>    Found;

			public void Execute(int index)
			{
				Found[index] = Hash.TryFindNearest(Queries[index].xz, 10f, out SpatialHit hit) ? hit.Agent : -1;
			}
		}
	}
}
