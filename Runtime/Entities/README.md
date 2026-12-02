# AK.Entities

Assembly `AK.Entities`, namespaces `AK.Entities`, `AK.Entities.Spatial`, `AK.Entities.Navigation`. Crowd-scale building blocks for Entities games: a per-run ECS world, a spatial hash for thousands of moving agents, and flow-field navigation over a height grid. Written for a horde shooter (1,500 agents at 60 fps on a mid-tier phone, up to 5,000, on a 200 × 200 m level), but nothing in it knows about zombies.

The assembly compiles only when `com.unity.entities` 1.5.0 or later is installed (it defines and requires `UGFW_ENTITIES`), and it is not auto-referenced: add `AK.Entities` to the asmdef that uses it. Everything except the world host is Burst-compatible and allocation-free per frame.

---

## 1. What is in it

| Type | What it is |
|---|---|
| `EntityWorldHost` | One ECS `World` with its own lifetime (a gameplay run): default systems, player loop, optional injection world; `Dispose` removes and destroys it. |
| `EmptyDefaultWorldBootstrap` | Base class for a game's `ICustomBootstrap` that suppresses Entities' automatic default world. |
| `UidKey` | Blittable mirror of `AK.Core.Uid` (two `ulong`s), for components and native hash maps; same hash as `Uid`. |
| `CellGrid` | A rectangle of square cells on XZ: origin, cell size, size in cells, the conversions. Shared by everything below. |
| `Spatial.SpatialHash` / `SpatialHashView` | Uniform-grid hash rebuilt every frame by counting sort; radius, nearest, swept-capsule queries. |
| `Navigation.NavGrid` / `NavGridView` | Walkable cells with a byte cost and a height, rasterized from a mesh, cut by obstacle boxes, linked by slope and step rules. |
| `Navigation.FlowField` / `FlowFieldView` | Distance and direction to the nearest goal for every cell, recomputed on a worker, double-buffered, sampled bilinearly. |

---

## 2. Rules every owner follows

`SpatialHash`, `NavGrid` and `FlowField` are **structs that own native containers**, like `PhysicsWorld`. That keeps them unmanaged, so a Burst `ISystem` can hold them as fields.

- **One instance.** Keep the owner in one place (a system's field) and call its methods there. A copy shares the containers but not the bookkeeping (job handles, counts), so never build, recompute or dispose through a copy. Don't declare one in a `using` statement: that calls methods on a read-only copy.
- **Whoever constructs it disposes it.** `Dispose` completes the jobs it knows about, then frees. It is safe to call twice. Dispose a `FlowField` before the `NavGrid` it reads.
- **Methods are main-thread only.** A Burst-compiled `ISystem.OnUpdate` counts as main thread.
- **Jobs get views.** A view (`SpatialHashView`, `NavGridView`, `FlowFieldView`) is a read-only window on the owner's containers. Put it in a job as `[ReadOnly] public SpatialHashView Hash;`. Any number of jobs may read it at once. Take a fresh view every frame.
- **Readers are registered.** A job reading a view must finish before the owner writes those containers again. Inside ECS that usually comes for free (section 6). For readers ECS doesn't track, pass their handle to `AddReader`.

---

## 3. A world per run

```csharp
// Run start
_run = new EntityWorldHost("Run", setAsDefaultInjectionWorld: true);
// ... the player loop updates _run.World every frame ...
// Run end
_run.Dispose();      // out of the player loop, every entity, chunk and system destroyed
```

The host adds `DefaultWorldInitialization.GetAllSystems(WorldSystemFilterFlags.Default)`, the set Entities puts in its own default world, so transforms and Entities Graphics run as usual. `systemFilter` can leave some out. `extraSystems` adds types the default set skips, typically `[DisableAutoCreation]` ones. Rejecting a group while keeping its systems orphans them, and Entities warns once for each.

`setAsDefaultInjectionWorld` makes the run's world `World.DefaultGameObjectInjectionWorld` while it lives. On dispose the host restores the previous world, if that world is still alive and nobody replaced the run's world in the meantime. Code without a world of its own reads that property: hybrid MonoBehaviours, the Entities Graphics stats overlay, the Entities debugger proxies, and in the Editor the entity inspector, systems search, Entities windows and SubScene inspector.

SubScenes load into the worlds that have a `SceneSystem` when the `SubScene` component is enabled. So create the host before the scene holding the SubScene loads, or load the SubScene into the run's world explicitly with `SceneSystem.LoadSceneAsync(host.World.Unmanaged, ...)`.

### Suppressing the automatic default world

```csharp
public sealed class GameBootstrap : EmptyDefaultWorldBootstrap { }
```

What Entities 1.5 does at `BeforeSceneLoad`, unless `UNITY_DISABLE_AUTOMATIC_SYSTEM_BOOTSTRAP_RUNTIME_WORLD` is defined:

1. It registers its shutdown hook, which removes every world from the player loop and destroys it when Play Mode exits or the domain unloads.
2. It starts the Entities profiler and journaling.
3. It asks the most-derived non-abstract `ICustomBootstrap` that isn't marked `[DisableBootstrapOverrides]`:
   - **`false`**: Entities builds "Default World" with every default system and appends it to the player loop.
   - **`true`**: Entities builds nothing. In the Editor and development builds it then asserts that `World.DefaultGameObjectInjectionWorld` is set, and logs an assertion failure on every start if it isn't.

`EmptyDefaultWorldBootstrap` returns true after setting that property to an empty world. The empty world has no systems and isn't in the player loop, and costs a few kilobytes.

The Editor doesn't need the runtime default world. Outside Play Mode, Entities builds its own "Editor World" for baking and the Entities windows without asking any bootstrap, and destroys it on entering Play Mode.

The scripting define is the alternative, but with it the shutdown hook is never registered. A run world the game failed to dispose would then outlive Play Mode when domain reload is off.

Test assemblies that derive a bootstrap must carry `[assembly: DisableBootstrapOverrides]`. Otherwise Entities may pick theirs over the game's, or log that it found several.

---

## 4. Spatial hash

Build, every frame, from a `NativeArray<float3>` (agent *i* at `positions[i]`; y ignored):

1. A parallel job assigns each agent a cell.
2. One job counts the agents per cell, prefix-sums the counts and scatters the agent indices.
3. A parallel job gathers the positions into sorted order.

Each cell's agents then sit in one contiguous slot range, and a row of cells is one range too, so queries stream through memory. Within a cell, agents stay in index order, so results are deterministic.

| Query | Use |
|---|---|
| `ForEachInRadius(center, radius, ref visitor)` | Visit every agent within `radius`; the visitor returns false to stop. Rows are pruned to the circle's chord. |
| `CollectInRadius(center, radius, NativeList<int>)` | The same, appending indices to a list the caller owns. |
| `TryFindNearest(center, maxRadius, [ref filter,] out hit)` | Nearest agent, optionally passing an `ISpatialFilter`; ring search with an exact stopping bound. |
| `ForEachAlongSegment` / `CollectAlongSegment` / `TryFindFirstAlongSegment` | Swept capsule (segment + radius): every agent it touches with the fraction along the segment where the capsule first reaches it, or the first such agent. For projectiles and charges. |

Agents outside the grid are stored in the nearest edge cell with their true positions, so queries still find and measure them correctly. They only cost more when many pile up there, so size the grid to the level.

The per-cell array is fixed by the grid. The per-agent arrays grow to `max(count, 2 × capacity)` when a build has more agents, freeing the old arrays after their readers. Once the count has peaked, nothing allocates. The arrays never shrink.

---

## 5. Navigation

**`NavGrid`**: per cell, a cost byte (`0` not walkable, `1` plain, `2..254` slower, `255` blocked), a height, and a links byte with one bit per direction (`NavDirections`: 0 E, 1 NE, 2 N, … 7 SE).

- `ScheduleRasterize(vertices, indices)` makes every cell whose centre lies under a triangle walkable, at the triangle's height there. It skips triangles steeper than `MaxSlopeDegrees`; where triangles overlap, the highest wins.
- `ScheduleBlockObstacles(NativeArray<NavObstacle>)` blocks cells whose agent column (from a step above the ground to `AgentHeight`) intersects an oriented box. Boxes overhead or lower than a step are ignored.
- `ScheduleBuildLinks()` links two neighbours when the rise between them is at most `max(MaxStepHeight, run × tan(MaxSlopeDegrees))`. A diagonal also needs both side cells linked to both ends, so no corner is cut.
- `ScheduleCutLinks(vertices, indices)` removes, both ways, every link whose path (the upright quad between the two centres, from a step above the ground to `AgentHeight`) a wall triangle touches, and every diagonal beside a removed link. Cells keep their costs. Use it for walls given by their surfaces: a mesh obstacle, whose bounds would block the open ground around and inside it, or a fence thinner than a cell, which misses every cell centre.

Run them in that order once per level, or again after the level changes.

**`FlowField`** recompute is one Burst job:

1. Dijkstra over the links, seeded at each goal's cell. A step costs its length times the mean of the two cells' costs, so on plain ground distances are metres. Unreachable cells stay at +∞.
2. An exact shadowcast from each goal marks the cells whose centre sees it across open cells (cost 1, no ledge). Those cells take the straight distance and point straight at the goal, so agents in the open don't walk in eight directions.
3. Every other reachable cell points at its lowest linked neighbour, so following the field always descends and ends at a goal.

A goal in a blocked cell snaps to the nearest walkable cell within `GoalSnapRadius` (4) cells.

`FlowFieldView.TrySample` blends the four surrounding cells bilinearly, using reachable ones only.

**Double buffering.** Agents read the last finished field while the next computes into the other buffer, for as many frames as that takes:

```csharp
flow.TryCompleteRecompute();                         // swap in a finished field, if any; never waits
flow.TryScheduleRecompute(goal, default);            // start the next, if none is running
var view = flow.View;                                 // the current front buffer
```

Keep the recompute out of `state.Dependency`. It touches no component, and making the frame wait for it would undo the point. A view stays valid until the field computes into its buffer again, which is two recomputes later.

---

## 6. Wiring in ISystems

`Tests/EditMode/Entities/CrowdWiringTests.cs` runs this pattern in a hosted world and checks the result; read it as the full example. The shape:

```csharp
// Published by the owner; readers chain on its jobs because they read this type,
// and the owner chains on theirs next frame because it writes it (the PhysicsWorldSingleton trick).
public struct CrowdNav : IComponentData
{
    public SpatialHashView Agents;
    public FlowFieldView   Flow;
}

[BurstCompile]
public partial struct CrowdNavSystem : ISystem
{
    NavGrid _grid; FlowField _flow; SpatialHash _agents; EntityQuery _query;

    public void OnCreate(ref SystemState state)    // build _grid (rasterize, obstacles, links), then:
    {
        _flow   = new FlowField(in _grid, Allocator.Persistent);
        _agents = new SpatialHash(CellGrid.FromBounds(min, max, 2f), 2048, Allocator.Persistent);
        _query  = new EntityQueryBuilder(Allocator.Temp).WithAll<LocalTransform, Zombie>().Build(ref state);
        state.EntityManager.CreateSingleton<CrowdNav>();
    }

    public void OnDestroy(ref SystemState state)
    {
        state.EntityManager.CompleteAllTrackedJobs();
        _agents.Dispose(); _flow.Dispose(); _grid.Dispose();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        _flow.AddReader(state.Dependency);                    // last frame's steering read the front buffer
        RefRW<CrowdNav> nav = SystemAPI.GetSingletonRW<CrowdNav>();

        _flow.TryCompleteRecompute();
        _flow.TryScheduleRecompute(SystemAPI.GetSingleton<Hero>().Position, default);

        var positions = CollectionHelper.CreateNativeArray<float3>(_query.CalculateEntityCount(), state.WorldUpdateAllocator);
        JobHandle gathered = new GatherJob { Positions = positions }.ScheduleParallel(_query, state.Dependency);
        state.Dependency   = _agents.ScheduleBuild(positions, gathered);

        nav.ValueRW = new CrowdNav { Agents = _agents.View, Flow = _flow.View };
    }
}

// GatherJob: [EntityIndexInQuery] int index, in LocalTransform t → Positions[index] = t.Position
//            ([NativeDisableParallelForRestriction] on Positions).
// Steering, in a later system: CrowdNav nav = SystemAPI.GetSingleton<CrowdNav>();
//            new SteerJob { Agents = nav.Agents, Flow = nav.Flow }.ScheduleParallel(state.Dependency);
//            SteerJob uses the same query, so its [EntityIndexInQuery] is the agent's index in the hash.
```

The singleton calls don't complete jobs. In checks-enabled builds they only verify that no job writes the `CrowdNav` component itself. No job does: jobs write the containers behind it.

---

## 7. Cost

Estimates from the algorithms' operation counts, **not measured**. Run the tests' sizes on the target phone before trusting them.

| Work | Complexity | 5,000 agents, 256 × 256 cells |
|---|---|---|
| Hash build | O(N + C) for C hash cells; single-threaded counting pass | 200 × 200 m at 2 m cells = 10,000 cells: tens of µs on desktop, ~0.1–0.2 ms on a phone |
| Radius query, r = 1.5 m | cells under the circle + agents in them | a few hundred ns each; 5,000 per frame ≈ 1–2 ms of worker time, split across workers |
| Field sample | 4 cells | ~20 ns each |
| Flow recompute | O(C log C) Dijkstra + O(C) shadowcast per goal | 65,536 cells: ~2–4 ms on one desktop worker, ~5–10 ms on a phone, spread over frames by double buffering |
| Memory | | hash ≈ 0.12 MB (4 B per cell + 16 B per agent); field 2 buffers × 13 B/cell ≈ 1.7 MB plus the Dijkstra heap (8 B per entry, a few entries per cell at peak); grid 6 B/cell ≈ 0.4 MB |

---

## 8. Open issues

1. **The UGFW namespace convention test will flag this assembly.** `Unity.Collections`' job reflection post-processor injects a global-namespace type, `__JobReflectionRegistrationOutput__<hash>` marked `[DOTSCompilerGenerated]`, into every assembly that declares job structs. `NamespaceConventionTests.EveryType_IsInTheAkNamespace` skips `CompilerGeneratedAttribute` types but not that attribute. The proposed fix, in the existing test, is to skip types carrying an attribute named `DOTSCompilerGeneratedAttribute`. It is not made here because UGFW is changed additively only.
2. **Unmeasured.** Burst compilation and on-device timings have not been run; section 7 is arithmetic.
3. **One goal set per field.** Several hero targets in one field are supported; separate goal sets (e.g. per faction) need one `FlowField` each, sharing the `NavGrid`.
