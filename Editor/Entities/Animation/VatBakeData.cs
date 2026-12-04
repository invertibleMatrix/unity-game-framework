using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace AK.Entities.Animation.Editor
{
	/// <summary>
	/// One bake in memory, before anything is written: the layout, the clip table, both textures' texels and the
	/// combined mesh's data. <see cref="VatSampler"/> fills it, the asset writer copies it into assets, and the tests read
	/// it back.
	///
	/// Texels are RGBA halves, four ushorts per texel, row after row from the top as <see cref="VatLayout.Texel"/> places
	/// them; w is 0.
	/// </summary>
	internal sealed class VatBakeData
	{
		public readonly VatLayout   Layout;
		public readonly float       FrameRate;
		public readonly VatClip[]   Clips;
		public readonly string[]    ClipNames;
		public readonly ushort[]    Positions;
		public readonly ushort[]    Normals;

		// the combined mesh: every renderer's vertices one after the other, posed at frame 0
		public readonly Vector3[]   RestPositions;
		public readonly Vector3[]   RestNormals;
		public readonly Vector2[]   Uv0;
		public readonly Vector2[]   Uv1;
		public readonly Color32[]   Colors;
		public readonly Vector3[]   VatUvs;
		public readonly int[][]     SubmeshIndices;
		public readonly MeshTopology[] SubmeshTopologies;
		public readonly Material[]  Materials;
		public readonly string[]    RendererPaths;
		public readonly ShadowCastingMode CastShadows;
		public readonly bool        ReceiveShadows;

		private readonly int[]         _vertexOffsets;
		private readonly List<Vector3> _vertices = new();
		private readonly List<Vector3> _normals  = new();

		private Bounds _bounds;
		private bool   _hasBounds;

		/// <summary>Bounds of every vertex of every frame captured so far, in the root's local space.</summary>
		public Bounds Bounds => _bounds;

		/// <summary>
		/// Plans a bake of <paramref name="renderers"/> over <paramref name="clips"/>, each cut to its entry of
		/// <paramref name="lengths"/> (<see cref="BakedLength"/>), and fills in everything but the poses.
		/// </summary>
		public VatBakeData(SkinnedMeshRenderer[] renderers, IReadOnlyList<AnimationClip> clips, float frameRate, int maxWidth, IReadOnlyList<float> lengths = null)
		{
			FrameRate = frameRate;
			Clips     = new VatClip[clips.Count];
			ClipNames = new string[clips.Count];

			int frames = 0;
			for (int i = 0; i < clips.Count; i++)
			{
				Clips[i]     = VatClip.Plan(frames, BakedLength(clips[i], lengths, i), clips[i].isLooping, frameRate);
				ClipNames[i] = clips[i].name;
				frames      += Clips[i].FrameCount;
			}

			_vertexOffsets = new int[renderers.Length];
			RendererPaths  = new string[renderers.Length];
			int vertexCount  = 0;
			int submeshCount = 0;
			for (int r = 0; r < renderers.Length; r++)
			{
				_vertexOffsets[r] = vertexCount;
				RendererPaths[r]  = renderers[r].name;
				vertexCount      += renderers[r].sharedMesh.vertexCount;
				submeshCount     += renderers[r].sharedMesh.subMeshCount;
			}

			Layout         = VatLayout.Plan(vertexCount, frames, maxWidth);
			Positions      = new ushort[Layout.Width * Layout.Height * 4];
			Normals        = new ushort[Layout.Width * Layout.Height * 4];
			RestPositions  = new Vector3[vertexCount];
			RestNormals    = new Vector3[vertexCount];
			VatUvs         = new Vector3[vertexCount];
			SubmeshIndices    = new int[submeshCount][];
			SubmeshTopologies = new MeshTopology[submeshCount];
			Materials         = new Material[submeshCount];
			CastShadows       = renderers[0].shadowCastingMode;
			ReceiveShadows    = renderers[0].receiveShadows;

			for (int v = 0; v < vertexCount; v++)
			{
				float3 uv = Layout.VertexUv(v);
				VatUvs[v] = new Vector3(uv.x, uv.y, uv.z);
			}

			Uv0    = CopyUvs(renderers, 0, vertexCount);
			Uv1    = CopyUvs(renderers, 1, vertexCount);
			Colors = CopyColors(renderers, vertexCount);
			CopySubmeshes(renderers);
		}

		/// <summary>
		/// The seconds of <paramref name="clip"/> a bake takes: its entry <paramref name="index"/> of
		/// <paramref name="lengths"/> when there is one above 0 and short of the clip's end, else the whole clip.
		/// </summary>
		public static float BakedLength(AnimationClip clip, IReadOnlyList<float> lengths, int index)
		{
			float length = lengths != null && index < lengths.Count ? lengths[index] : 0f;
			return length > 0f && length < clip.length ? length : clip.length;
		}

		/// <summary>
		/// What is wrong with cutting <paramref name="clips"/> to <paramref name="lengths"/>, or null when nothing is: a
		/// length that is negative or not a number, more lengths than clips, or a looping clip cut short of its end.
		/// </summary>
		public static string LengthProblem(IReadOnlyList<AnimationClip> clips, IReadOnlyList<float> lengths)
		{
			if (lengths == null) return null;
			if (lengths.Count > clips.Count) return $"{lengths.Count} clip lengths for {clips.Count} clips.";

			for (int i = 0; i < lengths.Count; i++)
			{
				float length = lengths[i];
				if (float.IsNaN(length) || length < 0f) return $"Clip {i}'s length {length} is not 0 or more.";
				if (clips[i] != null && clips[i].isLooping && length > 0f && length < clips[i].length)
				{
					return $"Clip {i} ({clips[i].name}) loops, so it cannot be cut to {length} s of its {clips[i].length} s.";
				}
			}

			return null;
		}

		// ---------------------------------------------------------------- capture

		/// <summary>
		/// Skins every renderer in its current pose and stores the result as frame <paramref name="frame"/>, in the
		/// space of <paramref name="root"/>. <paramref name="baked"/> is scratch, reused across calls.
		/// </summary>
		public void Capture(Transform root, SkinnedMeshRenderer[] renderers, Mesh baked, int frame)
		{
			Matrix4x4 rootFromWorld = root.worldToLocalMatrix;
			for (int r = 0; r < renderers.Length; r++)
			{
				// useScale: the vertices come out in the renderer's own local space, scale included, so its
				// localToWorldMatrix takes them to the world exactly
				renderers[r].BakeMesh(baked, true);
				baked.GetVertices(_vertices);
				baked.GetNormals(_normals);
				if (_normals.Count != _vertices.Count)
				{
					baked.RecalculateNormals();
					baked.GetNormals(_normals);
				}

				Matrix4x4 toRoot       = rootFromWorld * renderers[r].transform.localToWorldMatrix;
				Matrix4x4 normalToRoot = toRoot.inverse.transpose;
				int       offset       = _vertexOffsets[r];
				for (int i = 0; i < _vertices.Count; i++)
				{
					Vector3 position = toRoot.MultiplyPoint3x4(_vertices[i]);
					Vector3 normal   = normalToRoot.MultiplyVector(_normals[i]).normalized;
					Write(Positions, offset + i, frame, position);
					Write(Normals, offset + i, frame, normal);
					Encapsulate(position);

					if (frame == 0)
					{
						RestPositions[offset + i] = position;
						RestNormals[offset + i]   = normal;
					}
				}
			}
		}

		/// <summary>The baked position of <paramref name="vertex"/> in <paramref name="frame"/>, as the GPU reads it.</summary>
		public Vector3 PositionAt(int vertex, int frame) => Read(Positions, vertex, frame);

		/// <summary>The baked normal of <paramref name="vertex"/> in <paramref name="frame"/>, as the GPU reads it.</summary>
		public Vector3 NormalAt(int vertex, int frame) => Read(Normals, vertex, frame);

		// ---------------------------------------------------------------- mesh

		/// <summary>Replaces <paramref name="mesh"/>'s contents with the combined mesh, its bounds covering every frame.</summary>
		public void FillMesh(Mesh mesh, string name)
		{
			mesh.Clear();
			mesh.name        = name;
			mesh.indexFormat = RestPositions.Length > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16;
			mesh.SetVertices(RestPositions);
			mesh.SetNormals(RestNormals);
			if (Uv0 != null)    mesh.SetUVs(0, Uv0);
			if (Uv1 != null)    mesh.SetUVs(1, Uv1);
			if (Colors != null) mesh.SetColors(Colors);
			mesh.SetUVs(VatLayout.UvChannel, VatUvs);

			mesh.subMeshCount = SubmeshIndices.Length;
			for (int s = 0; s < SubmeshIndices.Length; s++)
			{
				mesh.SetIndices(SubmeshIndices[s], SubmeshTopologies[s], s);
			}

			// last: setting indices recalculates the bounds from the rest pose alone
			mesh.bounds = _bounds;
		}

		// ---------------------------------------------------------------- internals

		private void Write(ushort[] texels, int vertex, int frame, Vector3 value)
		{
			int2 texel = Layout.Texel(vertex, frame);
			int  i     = (texel.y * Layout.Width + texel.x) * 4;
			texels[i]     = Mathf.FloatToHalf(value.x);
			texels[i + 1] = Mathf.FloatToHalf(value.y);
			texels[i + 2] = Mathf.FloatToHalf(value.z);
			texels[i + 3] = 0;
		}

		private Vector3 Read(ushort[] texels, int vertex, int frame)
		{
			int2 texel = Layout.Texel(vertex, frame);
			int  i     = (texel.y * Layout.Width + texel.x) * 4;
			return new Vector3(Mathf.HalfToFloat(texels[i]), Mathf.HalfToFloat(texels[i + 1]), Mathf.HalfToFloat(texels[i + 2]));
		}

		private void Encapsulate(Vector3 position)
		{
			if (_hasBounds)
			{
				_bounds.Encapsulate(position);
			}
			else
			{
				_bounds    = new Bounds(position, Vector3.zero);
				_hasBounds = true;
			}
		}

		// Null when no renderer has the channel; zeros for the renderers that lack it when another has it.
		private Vector2[] CopyUvs(SkinnedMeshRenderer[] renderers, int channel, int vertexCount)
		{
			var attribute = (VertexAttribute)((int)VertexAttribute.TexCoord0 + channel);
			Vector2[] result = null;
			var uvs = new List<Vector2>();
			for (int r = 0; r < renderers.Length; r++)
			{
				Mesh mesh = renderers[r].sharedMesh;
				if (!mesh.HasVertexAttribute(attribute))
				{
					continue;
				}

				result ??= new Vector2[vertexCount];
				mesh.GetUVs(channel, uvs);
				uvs.CopyTo(0, result, _vertexOffsets[r], Mathf.Min(uvs.Count, mesh.vertexCount));
			}

			return result;
		}

		// Null when no renderer has colours; white for the renderers that lack them when another has them.
		private Color32[] CopyColors(SkinnedMeshRenderer[] renderers, int vertexCount)
		{
			Color32[] result = null;
			var colors = new List<Color32>();
			for (int r = 0; r < renderers.Length; r++)
			{
				if (!renderers[r].sharedMesh.HasVertexAttribute(VertexAttribute.Color))
				{
					continue;
				}

				if (result == null)
				{
					result = new Color32[vertexCount];
					for (int v = 0; v < vertexCount; v++) result[v] = new Color32(255, 255, 255, 255);
				}

				renderers[r].sharedMesh.GetColors(colors);
				colors.CopyTo(0, result, _vertexOffsets[r], Mathf.Min(colors.Count, renderers[r].sharedMesh.vertexCount));
			}

			return result;
		}

		// One submesh per source submesh, renderer after renderer, each with the material its renderer draws it with.
		private void CopySubmeshes(SkinnedMeshRenderer[] renderers)
		{
			int s = 0;
			for (int r = 0; r < renderers.Length; r++)
			{
				Mesh       mesh      = renderers[r].sharedMesh;
				Material[] materials = renderers[r].sharedMaterials;
				for (int sub = 0; sub < mesh.subMeshCount; sub++, s++)
				{
					int[] indices = mesh.GetIndices(sub);
					for (int i = 0; i < indices.Length; i++)
					{
						indices[i] += _vertexOffsets[r];
					}

					SubmeshIndices[s]    = indices;
					SubmeshTopologies[s] = mesh.GetTopology(sub);
					Materials[s]         = sub < materials.Length ? materials[sub] : null;
				}
			}
		}
	}
}
