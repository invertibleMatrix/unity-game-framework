# VAT crowd animation

Assembly `AK.Entities.Animation` (runtime) and `AK.Entities.Animation.Editor` (baker), namespace `AK.Entities.Animation`. Skinned characters baked into vertex animation textures, played back per entity by Entities Graphics: thousands of animated characters with no skinning, no bones and no per-frame CPU work per character.

Both assemblies compile only when `com.unity.entities.graphics` is installed (`UGFW_ENTITIES_GRAPHICS`), and are auto-referenced, so a project without asmdefs sees them from `Assembly-CSharp`.

---

## 1. How it works

The baker plays every clip on a copy of the character, captures every SkinnedMeshRenderer with `BakeMesh` at a fixed rate, and writes:

| Asset | What it holds |
|---|---|
| `{Name}_VatPositions.exr`, `{Name}_VatNormals.exr` | RGBAHalf, point-filtered, no mips: one texel per vertex per frame, in the prefab root's object space |
| `{Name}_VatMesh.asset` | every SkinnedMeshRenderer combined, their submeshes kept in hierarchy order with their materials, rest pose, with each vertex's texel in `uv3` (TEXCOORD2) |
| `{Name}_VatAnimation.asset` | `VatAnimationSet`: the mesh, the textures, the clip table |
| `{Name}_VAT.prefab` | MeshFilter + MeshRenderer + `VatAnimationAuthoring`, ready for a SubScene |

At runtime each entity carries one `float4`, `VatPlayback`, which says which clip plays, since when and how fast. The vertex shader works out the frame from the clock every frame, so gameplay writes `VatPlayback` only when the clip changes, and Entities Graphics uploads only the chunks that changed.

### 1.1 Texture layout

Frame `f` of vertex `v` is texel `(v mod W, f·R + v div W)`: `R` rows per frame, every clip's frames stacked from the top. `W` is at most `MaxTextureWidth` (2048 by default); a mesh with more vertices wraps onto more rows, split evenly (2049 vertices → 2 rows of 1025, not 2048 + 1). The height is `frames × R` and must stay within `MaxTextureHeight` (4096 by default, 16384 at most): lower the frame rate or bake fewer clips when it does not.

The texel comes from a UV channel, not `SV_VertexID`, because a mesh's vertex order is not stable (import optimisation, vertex-cache reordering, re-indexing) and `SV_VertexID` silently follows it. `uv3 = (v mod W, v div W, R)` travels with its vertex and carries `R`, so a mesh cannot disagree with its texture.

### 1.2 Playback encoding

| | `VatPlayback.Value` |
|---|---|
| `x` | the clip's first frame in the texture |
| `y` | `+frameCount` loops, `−frameCount` plays once and holds the last frame, `0` shows the rest pose |
| `z` | start time on the VAT clock, with the phase already taken off |
| `w` | frames per second: the clip's rate × the speed |

A loop of `N` frames does not store its end, which is its start: frame `N−1` blends into frame 0. A clip played once stores both ends. `VatClip.Plan` rounds a clip to whole frames and stretches its rate to fit them exactly, so a loop lasts exactly its clip (`TZ_broken_idle`, 6.666667 s at 30 fps → 200 frames at 30.0 fps).

`VatPlayback.FrameAt` is the C# mirror of `AKVatFrames` in `AKVat.hlsl`; change one, change the other. `VatPlaybackTests` pins it down.

### 1.3 The clock

Under Entities Graphics the shader reads the global `_AKVatTime`, which `VatClockSystem` (InitializationSystemGroup, after `UpdateWorldTimeSystem`) sets every frame to `World.Time.ElapsedTime` and also publishes as the `VatClock` singleton. Gameplay therefore passes `SystemAPI.GetSingleton<VatClock>().Now` to `Play` and reads exactly the time the GPU uses. `_Time.y` is not used there because it is time since the scene loaded, which ECS cannot read. On a plain MeshRenderer (the Editor preview) the shader falls back to `_Time.y`. Define `AK_VAT_TIME` before including `AKVat.hlsl` to use another clock.

---

## 2. Setup

1. **Scripting define `ENABLE_MESH_RENDERER_SUBMESH_DATA_SHARING`** (Player Settings, every target you build). A baked character with more than one material (a body and an outline shell, say) is a multi-material MeshRenderer. Without the define, Entities Graphics bakes each extra material onto a child entity that has no `VatPlayback`, and those submeshes stand still in the rest pose. The baker warns when that would happen.
2. **A shader** that includes `AKVat.hlsl` (section 4).
3. **Bake**: `Tools/UGFW/Entities/VAT Baker`, or `VatBaker.Bake(settings)`.
4. Put the `{Name}_VAT.prefab` in a SubScene, or spawn it from one.

---

## 3. The API

```csharp
// Runtime: AK.Entities.Animation
[MaterialProperty("_VatPlayback")]
public struct VatPlayback : IComponentData
{
    public float4 Value;
    public static VatPlayback Off { get; }
    public static VatPlayback Play(in VatClip clip, float now, float speed = 1f, float phase = 0f);   // phase in clip seconds
    public VatPlayback WithSpeed(in VatClip clip, float speed, float now);                            // keeps the current frame
    public bool  IsOff, IsLooping; public int FirstFrame, FrameCount; public float StartTime, FramesPerSecond;
    public bool  IsPlaying(in VatClip clip);
    public bool  IsFinishedAt(float now);                     // a clip played once has reached its last frame
    public float ClipTimeAt(in VatClip clip, float now);      // seconds into the clip
    public float FramePositionAt(float now);
    public VatFrame FrameAt(float now);                       // what the shader shows: Frame0, Frame1, Blend
}

public struct VatClipSet : IComponentData { public BlobAssetReference<VatClipSetBlob> Value; }
public struct VatClipSetBlob
{
    public float BakeFrameRate; public BlobArray<VatClip> Clips; public BlobArray<FixedString64Bytes> Names;
    public int ClipCount { get; }
    public int IndexOf(in FixedString64Bytes name);           // -1 if absent
    public int IndexOf(in VatPlayback playback);              // which clip is playing, -1 if none
    public VatPlayback Play(int clipIndex, float now, float speed = 1f, float phase = 0f);
}

public struct VatClip   { public int FirstFrame, FrameCount; public float Length, FramesPerSecond; public bool Loop; ... }
public readonly struct VatLayout { public const int UvChannel = 2; int VertexCount, Width, RowsPerFrame, FrameCount, Height; ... }
public struct VatClock : IComponentData { public float Now; }
public partial struct VatClockSystem : ISystem { public const string TimeProperty = "_AKVatTime"; }

public sealed class VatAnimationSet : ScriptableObject     // AK/Entities/VAT Animation Set
{
    Mesh Mesh; Texture2D PositionTexture, NormalTexture; float FrameRate; Bounds Bounds; VatLayout Layout; int ClipCount;
    VatClip GetClip(int); string GetClipName(int); int IndexOf(string); bool TryGetClip(string, out VatClip);
    BlobAssetReference<VatClipSetBlob> CreateClipSetBlob(Allocator); void ApplyTo(Material);
}
public sealed class VatAnimationAuthoring : MonoBehaviour  // set, default clip, speed, phase → VatClipSet + VatPlayback

// Editor: AK.Entities.Animation.Editor
public static class VatBaker
{
    public static Result<VatBakeReport> Bake(VatBakeSettings settings);
    public static List<AnimationClip> ClipsOf(GameObject prefab);   // the clips of the prefab's Animator controller
}
```

### 3.1 Switching clips from a job

Write `VatPlayback` only when the clip changes: a job that takes it by `ref` marks every chunk it visits as changed, and Entities Graphics re-uploads them all. Take it read-only and write through a lookup, or filter first:

```csharp
[BurstCompile]
partial struct ChaseAnimationJob : IJobEntity
{
    public float Now; public int Run;                       // Run = clips.IndexOf("TZ_aggresive_run"), looked up once
    [NativeDisableParallelForRestriction] public ComponentLookup<VatPlayback> Playback;

    void Execute(Entity entity, in VatClipSet clips, in Chasing chasing)
    {
        VatPlayback current = Playback[entity];
        if (clips.Value.Value.IndexOf(current) != Run)
            Playback[entity] = clips.Value.Value.Play(Run, Now, speed: chasing.Speed);
    }
}
```

A one-shot clip reports `IsFinishedAt(now)` on its last frame; that is the moment to switch back to a loop.

---

## 4. Shaders

`Shaders/AKVat.hlsl` holds the declarations and `AKVatSample`; its header is the reference. In short, in the shader's `HLSLINCLUDE` so every pass sees the same `UnityPerMaterial` (the SRP Batcher needs it):

```hlsl
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
CBUFFER_START(UnityPerMaterial)
    float4 _VatPlayback;   // with the shader's own properties
CBUFFER_END
#include "Packages/com.invertiblematrix.ugfw/Runtime/Entities/Animation/Shaders/AKVat.hlsl"

// in every pass that writes colour, depth or shadows, after UNITY_SETUP_INSTANCE_ID:
AKVatSample(input.vatUv, positionOS, normalOS);   // float3 vatUv : TEXCOORD2
```

Every pass needs `#pragma target 3.5` (the vertex shader fetches texels), and the depth and shadow passes must deform exactly as the colour pass does, or depth and shadows show the rest pose. A shader with per-entity properties of its own declares the `MaterialPropertyMetadata` block itself, with `_VatPlayback` in it, and defines `AK_VAT_CUSTOM_DOTS_METADATA` before the include. `AK_VAT_NO_FRAME_BLEND` halves the fetches at the cost of visible stepping below ~20 fps.

---

## 5. Baking

The window is `Tools/UGFW/Entities/VAT Baker`. From code:

```csharp
var settings = new VatBakeSettings
{
    SourcePrefab = prefab,
    Clips        = { idle, walk, attack },        // or VatBaker.ClipsOf(prefab)
    FrameRate    = 20f,
    OutputFolder = "Assets/VAT/Zombie",           // under Assets/
    Materials    = { bodyVat, outlineVat },       // one per submesh of the combined mesh; a missing one keeps the source's
};
Result<VatBakeReport> result = VatBaker.Bake(settings);
```

Baking again overwrites in place and keeps every asset's GUID, so materials, prefabs and SubScenes that reference the outputs keep working.

What the sampler handles:
- **Humanoid and generic clips** are played through a PlayableGraph on the character's Animator, with foot IK as the clip asks (`ApplyFootIK`). Legacy clips are played with `SampleAnimation`.
- **Root motion is not baked.** Root motion is turned off while sampling, so the character animates in place and gameplay moves the entity.
- **An Animator with Optimize Game Objects on** is de-optimised on the temporary copy, so `BakeMesh` sees posed bones. The source prefab is never touched.
- **Only active, enabled SkinnedMeshRenderers with a mesh** are baked. MeshRenderers (a blob shadow, a prop) are left out.
- **`ExcludedRenderers`** leaves out more SkinnedMeshRenderers by their path from the prefab root (`"Shell"`, `"Armature/Cape"`), such as an alternate outline the game swaps in. A path that names no SkinnedMeshRenderer fails the bake rather than being ignored.
- **`ClipLengths`** cuts clips that play once, by index: `ClipLengths = { 0f, 1.2f }` bakes the first clip whole and the second's first 1.2 s, its last frame the pose at the cut, where playback holds. Cut a death where the body comes to rest and the frames after it cost nothing. A missing entry, 0 or a length past the end bakes the whole clip; a negative length, more lengths than clips, or a looping clip cut short (it would no longer close) fails the bake.
- **Cast and receive shadows** are taken from the first renderer.

### 5.1 Memory

Two textures of `W × frames·R` RGBAHalf texels (8 bytes each). A 1213-vertex character with 5 clips (512 frames at 30 fps) is 1213 × 512 × 8 B ≈ 4.97 MB per texture, ≈ 9.9 MB for both. At 20 fps the same clips are ≈ 342 frames, ≈ 6.6 MB in all. Frame blending makes 15–20 fps look smooth for most locomotion.

---

## 6. Tests

`UGFW/Tests/EditMode/Entities/Animation`:
- **`VatPlaybackTests`** covers the frame math: loops, clips played once, speed, phase, continuity of `WithSpeed`, and precision an hour in.
- **`VatClipTableTests`** covers clip planning, the layout and its shader formula, and the clip-table lookups and blob.
- **`VatBakeTests`** bakes a procedural two-renderer rig. It checks every texel against `SampleAnimation` + `BakeMesh` in root space, and checks the combined mesh, the texture importer settings, that GUIDs are kept on a re-bake, and that excluded renderers are left out (and a path naming none fails).
