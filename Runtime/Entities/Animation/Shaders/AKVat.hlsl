// AK VAT: vertex animation textures, for crowds drawn by Entities Graphics (UGFW, AK.Entities.Animation).
//
// A baked character's vertex shader reads its pose from the two textures the UGFW VAT baker writes (Tools/UGFW/
// Entities/VAT Baker): positions and normals in the prefab root's object space, RGBAHalf, one texel per vertex per
// frame. What to play comes from the per-entity material property _VatPlayback (AK.Entities.Animation.VatPlayback):
//
//   x  the clip's first frame        y  ±frame count: + loops, − plays once and holds the last frame, 0 = rest pose
//   z  start time on the VAT clock   w  frames per second (the clip's rate × the speed)
//
// The frame is worked out here from the clock, every frame, so the CPU writes _VatPlayback only when a clip changes
// and Entities Graphics uploads only those chunks. VatPlayback.FrameAt in C# is the mirror of AKVatFrames below:
// change one, change the other.
//
// Texture layout: frame f of vertex v is the texel (v mod W, f·R + v div W), R rows per frame, all clips' frames
// stacked from the top. The mesh carries each vertex's (v mod W, v div W, R) in TEXCOORD2 (Mesh.uv3), written by the
// baker. Why a UV channel and not SV_VertexID: a mesh's vertex order is not stable (mesh optimisation on import,
// vertex-cache reordering, combining or re-indexing the mesh later) and SV_VertexID silently follows the new order,
// scrambling the character; a UV travels with its vertex through all of it. It also carries R, so a mesh cannot
// disagree with the texture it was baked with.
//
// Clock: under DOTS instancing (Entities Graphics) it is the global _AKVatTime, which VatClockSystem sets every frame
// to the world's elapsed time, the same number gameplay reads from the VatClock singleton. On a plain MeshRenderer
// (the Editor's preview, a GameObject character) it is _Time.y, Unity's time since the scene loaded. Define
// AK_VAT_TIME before including this file to use another clock.
//
// To use it, in the shader's HLSLINCLUDE, so that every pass sees the same declarations (the SRP Batcher needs the
// same UnityPerMaterial CBUFFER in every pass):
//   1. include URP's Core.hlsl (any URP include does it), then declare float4 _VatPlayback in CBUFFER UnityPerMaterial;
//   2. #include "Packages/com.invertiblematrix.ugfw/Runtime/Entities/Animation/Shaders/AKVat.hlsl";
//   3. in every pass that writes position or depth, after UNITY_SETUP_INSTANCE_ID, before anything reads the vertex:
//      AKVatSample(input.vatUv, positionOS, normalOS), with float3 vatUv : TEXCOORD2 in the vertex input;
//   4. #pragma target 3.5 in every pass: the vertex shader fetches texels;
//   5. Properties: [NoScaleOffset] _VatPositionTex, [NoScaleOffset] _VatNormalTex, and _VatPlayback (Vector, default 0).
//
// DOTS instancing metadata: a shader has one MaterialPropertyMetadata block. This file declares it, holding
// _VatPlayback alone. A shader with per-entity properties of its own declares the block itself, with
// UNITY_DOTS_INSTANCED_PROP(float4, _VatPlayback) among them, and defines AK_VAT_CUSTOM_DOTS_METADATA before including
// this file.
//
// Define AK_VAT_NO_FRAME_BLEND to read the nearest earlier frame instead of blending two: half the texture fetches,
// with visible stepping in bakes below ~20 fps.
#ifndef AK_VAT_INCLUDED
#define AK_VAT_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

TEXTURE2D(_VatPositionTex);
TEXTURE2D(_VatNormalTex);

// Set by AK.Entities.Animation.VatClockSystem.
float _AKVatTime;

#ifndef AK_VAT_TIME
	#ifdef UNITY_DOTS_INSTANCING_ENABLED
		#define AK_VAT_TIME _AKVatTime
	#else
		#define AK_VAT_TIME _Time.y
	#endif
#endif

#if defined(UNITY_DOTS_INSTANCING_ENABLED) && !defined(AK_VAT_CUSTOM_DOTS_METADATA)
UNITY_DOTS_INSTANCING_START(MaterialPropertyMetadata)
	UNITY_DOTS_INSTANCED_PROP(float4, _VatPlayback)
UNITY_DOTS_INSTANCING_END(MaterialPropertyMetadata)
#endif

// ---------------------------------------------------------------- playback

// This entity's _VatPlayback under Entities Graphics (the material's value when the entity has none), the material's
// otherwise. Call it after UNITY_SETUP_INSTANCE_ID, which is what selects the entity.
float4 AKVatPlayback()
{
#ifdef UNITY_DOTS_INSTANCING_ENABLED
	return UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float4, _VatPlayback);
#else
	return _VatPlayback;
#endif
}

// The two frames to blend at `time`, counted from the clip's first frame, and the blend between them. Loops wrap from
// the last frame to the first; a clip played once holds its last frame; nothing plays before the start time. Only for
// a playback that is on (|y| >= 0.5). Mirrored by AK.Entities.Animation.VatPlayback.FrameAt.
void AKVatFrames(float4 playback, float time, out float frame0, out float frame1, out float blend)
{
	float count = abs(playback.y);
	bool  loop  = playback.y > 0.0;
	float f     = max(time - playback.z, 0.0) * playback.w;
	f      = loop ? f - count * floor(f / count) : min(f, count - 1.0);
	f      = max(f, 0.0);
	frame0 = min(floor(f), count - 1.0);
	blend  = saturate(f - frame0);
	frame1 = frame0 + 1.0;
	frame1 = loop ? (frame1 >= count ? 0.0 : frame1) : min(frame1, count - 1.0);
}

// The texel of a vertex in an absolute frame. vatUv is (column, row in frame, rows per frame), whole numbers; the
// half added before truncating keeps them whole if the UV channel was ever stored at reduced precision.
int2 AKVatTexel(float3 vatUv, float frame)
{
	return int2(vatUv.x + 0.5, frame * vatUv.z + vatUv.y + 0.5);
}

// ---------------------------------------------------------------- sampling

// Replaces the vertex's object-space position and normal with its baked pose at this moment, blending the two nearest
// frames. Leaves them as they are (the mesh's rest pose) when the playback is off. Every pass of a VAT shader must
// call this the same way, or depth, shadows and colour disagree.
void AKVatSample(float3 vatUv, inout float3 positionOS, inout float3 normalOS)
{
	float4 playback = AKVatPlayback();
	if (abs(playback.y) < 0.5)
	{
		return;
	}

	float frame0, frame1, blend;
	AKVatFrames(playback, AK_VAT_TIME, frame0, frame1, blend);

	int2   texel0   = AKVatTexel(vatUv, playback.x + frame0);
	float3 position = LOAD_TEXTURE2D_LOD(_VatPositionTex, texel0, 0).xyz;
	float3 normal   = LOAD_TEXTURE2D_LOD(_VatNormalTex, texel0, 0).xyz;
#ifndef AK_VAT_NO_FRAME_BLEND
	int2 texel1 = AKVatTexel(vatUv, playback.x + frame1);
	position = lerp(position, LOAD_TEXTURE2D_LOD(_VatPositionTex, texel1, 0).xyz, blend);
	normal   = lerp(normal, LOAD_TEXTURE2D_LOD(_VatNormalTex, texel1, 0).xyz, blend);
#endif

	positionOS = position;
	normalOS   = normal * rsqrt(max(dot(normal, normal), 1e-12));
}

// The position alone, for passes that need no normal: the same code as AKVatSample, so it lands on the same point;
// the compiler drops the normal's fetches.
float3 AKVatSamplePosition(float3 vatUv, float3 positionOS)
{
	float3 normalOS = float3(0.0, 1.0, 0.0);
	AKVatSample(vatUv, positionOS, normalOS);
	return positionOS;
}

#endif
