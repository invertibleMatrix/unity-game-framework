using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace AK.Entities.Navigation
{
	/// <summary>
	/// The static ground a <see cref="FlowField"/> navigates, one value per cell of
	/// <see cref="Layout"/>: a cost byte (<see cref="NavCost"/>), a ground height, and a byte of
	/// allowed moves to the eight neighbours (<see cref="NavDirections"/>).
	///
	/// Baking, all Burst jobs: <see cref="ScheduleRasterize"/> builds costs and heights from walkable
	/// triangles, <see cref="ScheduleBlockObstacles"/> marks the cells under boxes as blocked,
	/// <see cref="ScheduleBuildLinks"/> derives the moves from costs and heights, and
	/// <see cref="ScheduleCutLinks"/> then removes the moves walls cross. Costs and heights may also be
	/// written directly; run <see cref="ScheduleBuildLinks"/> (and the cut) after any change, because a
	/// flow field moves only along links. A fresh grid has no walkable cell.
	///
	/// Moves: two neighbours link when both are walkable and the rise between their centres is at
	/// most <see cref="NavGridSettings.MaxStepHeight"/> or within
	/// <see cref="NavGridSettings.MaxSlopeDegrees"/> over their distance. A diagonal move also needs
	/// both cells beside it walkable and linked to both ends, so paths never cut a blocked corner.
	///
	/// Ownership: whoever constructs the grid disposes it, after every job and flow field that reads
	/// it. Its arrays are allocated once; nothing it does allocates afterwards. Copies share the
	/// containers, and no method changes the struct, so copies are harmless; still dispose once.
	/// Methods are main-thread only.
	/// </summary>
	public struct NavGrid : IDisposable
	{
		private const int BatchSize = 256;

		private CellGrid           _layout;
		private NavGridSettings    _settings;
		private NativeArray<byte>  _costs;
		private NativeArray<float> _heights;
		private NativeArray<byte>  _links;

		/// <summary>A grid over <paramref name="layout"/>, every cell unwalkable, its arrays from <paramref name="allocator"/>.</summary>
		public NavGrid(CellGrid layout, NavGridSettings settings, Allocator allocator)
		{
			if (layout.CellCount <= 0) throw new ArgumentException("NavGrid: the layout has no cells.");

			_layout   = layout;
			_settings = settings;
			_costs    = new NativeArray<byte>(layout.CellCount, allocator);
			_heights  = new NativeArray<float>(layout.CellCount, allocator);
			_links    = new NativeArray<byte>(layout.CellCount, allocator);
		}

		/// <summary>False for a default or disposed grid.</summary>
		public readonly bool IsCreated => _costs.IsCreated;

		/// <summary>The grid's cells.</summary>
		public readonly CellGrid Layout => _layout;

		/// <summary>The walkability rules the bake uses.</summary>
		public readonly NavGridSettings Settings => _settings;

		/// <summary>Cost per cell, by <see cref="CellGrid.IndexOf"/>. Writable; rebuild the links after writing.</summary>
		public readonly NativeArray<byte> Costs => _costs;

		/// <summary>Ground height per cell centre, in metres; 0 where nothing is walkable. Writable; rebuild the links after writing.</summary>
		public readonly NativeArray<float> Heights => _heights;

		/// <summary>Allowed moves per cell, bit d for <see cref="NavDirections"/> move d. Written by <see cref="ScheduleBuildLinks"/>.</summary>
		public readonly NativeArray<byte> Links => _links;

		/// <summary>Read-only access for jobs.</summary>
		public readonly NavGridView View => new(_layout, _costs, _heights, _links);

		/// <summary>
		/// Schedules the triangle rasterizer: every cell becomes <see cref="NavCost.None"/>, then each
		/// cell whose centre lies under a walkable triangle (seen from above) becomes
		/// <see cref="NavCost.Plain"/>, its height the triangle's height at the centre. Triangles
		/// steeper than the max slope are skipped, as are ones with no area seen from above (walls).
		/// Where triangles overlap, the highest wins: the grid is one layer. <paramref name="vertices"/>
		/// are world positions, <paramref name="indices"/> three per triangle; both must stay
		/// unchanged until the job completes. Single-threaded: it is a load-time step, about the
		/// triangles' area in cells.
		/// </summary>
		public readonly JobHandle ScheduleRasterize(NativeArray<float3> vertices, NativeArray<int> indices, JobHandle dependsOn)
		{
			return new RasterizeTrianglesJob
			{
				Layout     = _layout,
				MinNormalY = MinNormalY(_settings.MaxSlopeDegrees),
				Vertices   = vertices,
				Indices    = indices,
				Costs      = _costs,
				Heights    = _heights,
			}.Schedule(dependsOn);
		}

		/// <summary>
		/// Schedules marking every walkable cell whose ground column, from
		/// <see cref="NavGridSettings.MaxStepHeight"/> (at least 1 cm) to
		/// <see cref="NavGridSettings.AgentHeight"/> above the cell's height, touches one of the
		/// boxes as <see cref="NavCost.Blocked"/>. Run it after rasterizing; the obstacles must stay
		/// unchanged until the job completes.
		/// </summary>
		public readonly JobHandle ScheduleBlockObstacles(NativeArray<NavObstacle> obstacles, JobHandle dependsOn)
		{
			float bottom = math.max(_settings.MaxStepHeight, 0.01f);

			return new BlockObstaclesJob
			{
				Layout      = _layout,
				ProbeBottom = bottom,
				ProbeTop    = math.max(_settings.AgentHeight, bottom),
				Obstacles   = obstacles,
				Heights     = _heights,
				Costs       = _costs,
			}.Schedule(dependsOn);
		}

		/// <summary>Schedules deriving <see cref="Links"/> from the costs and heights. Parallel over cells.</summary>
		public readonly JobHandle ScheduleBuildLinks(JobHandle dependsOn)
		{
			float slope = _settings.MaxSlopeDegrees >= 90f
				? float.PositiveInfinity
				: math.tan(math.radians(math.max(0f, _settings.MaxSlopeDegrees)));

			return new BuildLinksJob
			{
				Layout       = _layout,
				MaxStep      = math.max(0f, _settings.MaxStepHeight),
				MaxRise      = slope * _layout.CellSize,
				MaxRiseCross = slope * _layout.CellSize * math.SQRT2,
				Costs        = _costs,
				Heights      = _heights,
				Links        = _links,
			}.Schedule(_layout.CellCount, BatchSize, dependsOn);
		}

		/// <summary>
		/// Schedules cutting the moves walls cross. A link goes, both ways, when one of the triangles
		/// touches its path: the upright quad between the two cell centres, from
		/// <see cref="NavGridSettings.MaxStepHeight"/> (at least 1 cm) to
		/// <see cref="NavGridSettings.AgentHeight"/> above the ground at each end. So does every
		/// diagonal that a cut move stood beside (see the class summary).
		///
		/// Cells keep their costs: this is for walls given by their surfaces (a mesh, a box's faces),
		/// which stop a crowd where they stand however thin they are, without blocking the open
		/// cells around them as their bounds would. The inside of a closed mesh keeps its cells, but
		/// no move leads in. Run it after <see cref="ScheduleBuildLinks"/>, which would restore the
		/// moves. <paramref name="vertices"/> are world positions, <paramref name="indices"/> three
		/// per triangle; both must stay unchanged until the job completes. Single-threaded: it is a
		/// load-time step, about the triangles' area in cells.
		/// </summary>
		public readonly JobHandle ScheduleCutLinks(NativeArray<float3> vertices, NativeArray<int> indices, JobHandle dependsOn)
		{
			float bottom = math.max(_settings.MaxStepHeight, 0.01f);

			return new CutLinksJob
			{
				Layout      = _layout,
				ProbeBottom = bottom,
				ProbeTop    = math.max(_settings.AgentHeight, bottom),
				Vertices    = vertices,
				Indices     = indices,
				Heights     = _heights,
				Links       = _links,
			}.Schedule(dependsOn);
		}

		/// <summary>Frees the arrays. Complete every job using the grid first. Safe to call twice on the same instance.</summary>
		public void Dispose()
		{
			if (!IsCreated) return;

			_costs.Dispose();
			_heights.Dispose();
			_links.Dispose();
		}

		private static float MinNormalY(float maxSlopeDegrees)
		{
			return maxSlopeDegrees >= 90f ? 0f : math.cos(math.radians(math.max(0f, maxSlopeDegrees)));
		}

		// ---------------------------------------------------------------- jobs

		[BurstCompile]
		private struct RasterizeTrianglesJob : IJob
		{
			// Cells on an edge two triangles share are covered by both, never by neither.
			private const float Tolerance = 1e-5f;

			public CellGrid Layout;
			public float    MinNormalY;

			[ReadOnly] public NativeArray<float3> Vertices;
			[ReadOnly] public NativeArray<int>    Indices;
			public            NativeArray<byte>   Costs;
			public            NativeArray<float>  Heights;

			public void Execute()
			{
				for (int i = 0; i < Heights.Length; i++)
				{
					Heights[i] = float.NegativeInfinity;
				}

				int triangles = Indices.Length / 3;
				for (int t = 0; t < triangles; t++)
				{
					Rasterize(Vertices[Indices[t * 3]], Vertices[Indices[t * 3 + 1]], Vertices[Indices[t * 3 + 2]]);
				}

				for (int i = 0; i < Heights.Length; i++)
				{
					bool covered = Heights[i] > float.NegativeInfinity;
					Costs[i]   = covered ? NavCost.Plain : NavCost.None;
					Heights[i] = covered ? Heights[i] : 0f;
				}
			}

			private void Rasterize(float3 a, float3 b, float3 c)
			{
				float3 normal = math.cross(b - a, c - a);
				float  length = math.length(normal);
				if (!(length > 1e-12f) || math.abs(normal.y) < MinNormalY * length) return;

				float2 pa   = a.xz;
				float2 pb   = b.xz;
				float2 pc   = c.xz;
				float  area = Cross(pb - pa, pc - pa);
				if (math.abs(area) <= 1e-12f) return;

				float  inverse = 1f / area;
				float2 low     = math.min(pa, math.min(pb, pc));
				float2 high    = math.max(pa, math.max(pb, pc));

				// The cells whose centres lie inside the triangle's box.
				float2 limit = (float2)Layout.Size;
				int2   first = (int2)math.clamp(math.ceil((low - Layout.Origin) * Layout.InverseCellSize - 0.5f), 0f, limit);
				int2   last  = (int2)math.clamp(math.floor((high - Layout.Origin) * Layout.InverseCellSize - 0.5f), -1f, limit - 1f);

				for (int z = first.y; z <= last.y; z++)
				{
					for (int x = first.x; x <= last.x; x++)
					{
						var    cell   = new int2(x, z);
						float2 center = Layout.CenterOf(cell);
						float  wa     = Cross(pc - pb, center - pb) * inverse;
						float  wb     = Cross(pa - pc, center - pc) * inverse;
						float  wc     = 1f - wa - wb;
						if (wa < -Tolerance || wb < -Tolerance || wc < -Tolerance) continue;

						int   index  = Layout.IndexOf(cell);
						float height = wa * a.y + wb * b.y + wc * c.y;
						if (height > Heights[index])
						{
							Heights[index] = height;
						}
					}
				}
			}

			private static float Cross(float2 u, float2 v) => u.x * v.y - u.y * v.x;
		}

		[BurstCompile]
		private struct BlockObstaclesJob : IJob
		{
			public CellGrid Layout;
			public float    ProbeBottom;
			public float    ProbeTop;

			[ReadOnly] public NativeArray<NavObstacle> Obstacles;
			[ReadOnly] public NativeArray<float>       Heights;
			public            NativeArray<byte>        Costs;

			public void Execute()
			{
				for (int i = 0; i < Obstacles.Length; i++)
				{
					Block(Obstacles[i]);
				}
			}

			private void Block(NavObstacle obstacle)
			{
				var    rotation = new float3x3(math.normalizesafe(obstacle.Rotation));
				float3 extents  = math.abs(obstacle.Extents);
				float3 reach    = math.abs(rotation.c0) * extents.x + math.abs(rotation.c1) * extents.y + math.abs(rotation.c2) * extents.z;

				// The probe is the world up axis from bottom to top, expressed in the box's frame.
				float3x3 toLocal = math.transpose(rotation);
				float3   probe   = toLocal.c1 * (ProbeTop - ProbeBottom);

				float2 limit = (float2)Layout.Size;
				float2 low   = obstacle.Center.xz - reach.xz;
				float2 high  = obstacle.Center.xz + reach.xz;
				int2   first = (int2)math.clamp(math.ceil((low - Layout.Origin) * Layout.InverseCellSize - 0.5f), 0f, limit);
				int2   last  = (int2)math.clamp(math.floor((high - Layout.Origin) * Layout.InverseCellSize - 0.5f), -1f, limit - 1f);

				for (int z = first.y; z <= last.y; z++)
				{
					for (int x = first.x; x <= last.x; x++)
					{
						var cell  = new int2(x, z);
						int index = Layout.IndexOf(cell);
						if (!NavCost.IsWalkable(Costs[index])) continue;

						float2 center = Layout.CenterOf(cell);
						float3 start  = math.mul(toLocal, new float3(center.x, Heights[index] + ProbeBottom, center.y) - obstacle.Center);
						if (SegmentTouchesBox(start, probe, extents))
						{
							Costs[index] = NavCost.Blocked;
						}
					}
				}
			}

			// Slab test of start + t · direction, t in [0, 1], against the closed box [-extents, extents].
			private static bool SegmentTouchesBox(float3 start, float3 direction, float3 extents)
			{
				float enter = 0f;
				float exit  = 1f;
				for (int axis = 0; axis < 3; axis++)
				{
					float s = start[axis];
					float d = direction[axis];
					float e = extents[axis];
					if (math.abs(d) < 1e-9f)
					{
						if (s < -e || s > e) return false;
						continue;
					}

					float ta = (-e - s) / d;
					float tb = (e - s) / d;
					enter = math.max(enter, math.min(ta, tb));
					exit  = math.min(exit, math.max(ta, tb));
					if (enter > exit) return false;
				}

				return true;
			}
		}

		[BurstCompile]
		private struct BuildLinksJob : IJobParallelFor
		{
			public CellGrid Layout;
			public float    MaxStep;
			public float    MaxRise;
			public float    MaxRiseCross;

			[ReadOnly]  public NativeArray<byte>  Costs;
			[ReadOnly]  public NativeArray<float> Heights;
			[WriteOnly] public NativeArray<byte>  Links;

			public void Execute(int index)
			{
				int2 cell  = Layout.CellAt(index);
				int  links = 0;

				if (NavCost.IsWalkable(Costs[index]))
				{
					for (int direction = 0; direction < NavDirections.Count; direction += 2)
					{
						if (CanStep(cell, cell + NavDirections.Offset(direction), MaxRise))
						{
							links |= 1 << direction;
						}
					}

					for (int direction = 1; direction < NavDirections.Count; direction += 2)
					{
						int2 offset = NavDirections.Offset(direction);
						int2 across = cell + offset;
						int2 sideX  = cell + new int2(offset.x, 0);
						int2 sideZ  = cell + new int2(0, offset.y);

						if (CanStep(cell, across, MaxRiseCross)
						    && CanStep(cell, sideX, MaxRise) && CanStep(cell, sideZ, MaxRise)
						    && CanStep(sideX, across, MaxRise) && CanStep(sideZ, across, MaxRise))
						{
							links |= 1 << direction;
						}
					}
				}

				Links[index] = (byte)links;
			}

			private bool CanStep(int2 from, int2 to, float maxRise)
			{
				if (!Layout.Contains(from) || !Layout.Contains(to)) return false;

				int a = Layout.IndexOf(from);
				int b = Layout.IndexOf(to);
				if (!NavCost.IsWalkable(Costs[a]) || !NavCost.IsWalkable(Costs[b])) return false;

				return math.abs(Heights[a] - Heights[b]) <= math.max(MaxStep, maxRise);
			}
		}

		[BurstCompile]
		private struct CutLinksJob : IJob
		{
			// An axis u × v shorter than this share of |u|·|v| (squared) comes from near-parallel edges: its direction is
			// rounding noise, so it separates nothing.
			private const float MinAxisShare = 1e-10f;

			public CellGrid Layout;
			public float    ProbeBottom;
			public float    ProbeTop;

			[ReadOnly] public NativeArray<float3> Vertices;
			[ReadOnly] public NativeArray<int>    Indices;
			[ReadOnly] public NativeArray<float>  Heights;
			public            NativeArray<byte>   Links;

			public void Execute()
			{
				int triangles = Indices.Length / 3;
				for (int t = 0; t < triangles; t++)
				{
					Cut(Vertices[Indices[t * 3]], Vertices[Indices[t * 3 + 1]], Vertices[Indices[t * 3 + 2]]);
				}

				// A diagonal needs the four moves beside it; the cut may have taken one.
				for (int index = 0; index < Links.Length; index++)
				{
					int links = Links[index];
					if (links == 0) continue;

					int2 cell = Layout.CellAt(index);
					for (int direction = 1; direction < NavDirections.Count; direction += 2)
					{
						if ((links & (1 << direction)) == 0) continue;

						int2 offset = NavDirections.Offset(direction);
						int  alongX = offset.x > 0 ? 0 : 4;
						int  alongZ = offset.y > 0 ? 2 : 6;
						if (Has(cell, alongX) && Has(cell, alongZ)
						    && Has(cell + new int2(offset.x, 0), alongZ) && Has(cell + new int2(0, offset.y), alongX))
						{
							continue;
						}

						Remove(cell, direction);
					}
				}
			}

			// Each link once, from the cell it leaves eastward or northward (moves 0 to 3); a link's path lies
			// between two centres, so it can touch the triangle only if both lie within a cell of its bounds.
			private void Cut(float3 a, float3 b, float3 c)
			{
				float3 low  = math.min(a, math.min(b, c));
				float3 high = math.max(a, math.max(b, c));

				float2 limit = (float2)Layout.Size;
				int2   first = (int2)math.clamp(math.ceil((low.xz - Layout.Origin) * Layout.InverseCellSize - 1.5f), 0f, limit);
				int2   last  = (int2)math.clamp(math.floor((high.xz - Layout.Origin) * Layout.InverseCellSize + 0.5f), -1f, limit - 1f);

				for (int z = first.y; z <= last.y; z++)
				{
					for (int x = first.x; x <= last.x; x++)
					{
						var cell  = new int2(x, z);
						int index = Layout.IndexOf(cell);
						if (Links[index] == 0) continue;

						for (int direction = 0; direction < 4; direction++)
						{
							if ((Links[index] & (1 << direction)) == 0) continue;

							int2 across = cell + NavDirections.Offset(direction);
							if (Crosses(cell, index, across, a, b, c, low, high))
							{
								Remove(cell, direction);
							}
						}
					}
				}
			}

			// Whether triangle (a, b, c), with bounds low..high, touches the path from `cell` to `across`.
			private bool Crosses(int2 cell, int index, int2 across, float3 a, float3 b, float3 c, float3 low, float3 high)
			{
				float2 from    = Layout.CenterOf(cell);
				float2 to      = Layout.CenterOf(across);
				float  fromY   = Heights[index];
				float  toY     = Heights[Layout.IndexOf(across)];
				float3 pathLow  = new(math.min(from.x, to.x), math.min(fromY, toY) + ProbeBottom, math.min(from.y, to.y));
				float3 pathHigh = new(math.max(from.x, to.x), math.max(fromY, toY) + ProbeTop, math.max(from.y, to.y));
				if (math.any(pathHigh < low) || math.any(high < pathLow)) return false;

				// Relative to the path's first corner, so world coordinates far from the origin keep their precision.
				var    origin   = new float3(from.x, fromY + ProbeBottom, from.y);
				float3 fromTop  = new float3(from.x, fromY + ProbeTop, from.y) - origin;
				float3 toBottom = new float3(to.x, toY + ProbeBottom, to.y) - origin;
				float3 toTop    = new float3(to.x, toY + ProbeTop, to.y) - origin;
				a -= origin;
				b -= origin;
				c -= origin;

				return Touch(float3.zero, toBottom, toTop, a, b, c) || Touch(float3.zero, toTop, fromTop, a, b, c);
			}

			private bool Has(int2 cell, int direction) => Layout.Contains(cell) && (Links[Layout.IndexOf(cell)] & (1 << direction)) != 0;

			// Removes a move and its reverse.
			private void Remove(int2 cell, int direction)
			{
				int index = Layout.IndexOf(cell);
				Links[index] = (byte)(Links[index] & ~(1 << direction));

				int2 across = cell + NavDirections.Offset(direction);
				if (!Layout.Contains(across)) return;

				int other = Layout.IndexOf(across);
				Links[other] = (byte)(Links[other] & ~(1 << ((direction + 4) & 7)));
			}

			// The separating axis test for two triangles: both normals, the nine cross products of an edge of each, and
			// each normal crossed with its own edges, which part triangles that share a plane. Touching counts as meeting.
			private static bool Touch(float3 p0, float3 p1, float3 p2, float3 q0, float3 q1, float3 q2)
			{
				var p = new float3x3(p0, p1, p2);
				var q = new float3x3(q0, q1, q2);

				float3 e0 = p1 - p0, e1 = p2 - p1, e2 = p0 - p2;
				float3 f0 = q1 - q0, f1 = q2 - q1, f2 = q0 - q2;
				float3 n  = math.cross(e0, e1);
				float3 m  = math.cross(f0, f1);

				return !(Separates(e0, e1, p, q) || Separates(f0, f1, p, q)
				         || Separates(e0, f0, p, q) || Separates(e0, f1, p, q) || Separates(e0, f2, p, q)
				         || Separates(e1, f0, p, q) || Separates(e1, f1, p, q) || Separates(e1, f2, p, q)
				         || Separates(e2, f0, p, q) || Separates(e2, f1, p, q) || Separates(e2, f2, p, q)
				         || Separates(n, e0, p, q) || Separates(n, e1, p, q) || Separates(n, e2, p, q)
				         || Separates(m, f0, p, q) || Separates(m, f1, p, q) || Separates(m, f2, p, q));
			}

			// Whether the axis u × v parts the triangles' projections. Nearly parallel u and v give no axis.
			private static bool Separates(float3 u, float3 v, float3x3 p, float3x3 q)
			{
				float3 axis = math.cross(u, v);
				if (math.lengthsq(axis) <= MinAxisShare * math.lengthsq(u) * math.lengthsq(v)) return false;

				float a0 = math.dot(axis, p.c0), a1 = math.dot(axis, p.c1), a2 = math.dot(axis, p.c2);
				float b0 = math.dot(axis, q.c0), b1 = math.dot(axis, q.c1), b2 = math.dot(axis, q.c2);
				return math.max(a0, math.max(a1, a2)) < math.min(b0, math.min(b1, b2))
				       || math.max(b0, math.max(b1, b2)) < math.min(a0, math.min(a1, a2));
			}
		}
	}
}
