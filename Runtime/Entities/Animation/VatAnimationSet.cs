using System;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace AK.Entities.Animation
{
	/// <summary>
	/// One baked character: its combined mesh, the position and normal textures its vertex shader reads, and the clip
	/// table that says where each clip's frames are. Written by the VAT baker (Tools/UGFW/Entities/VAT Baker), which
	/// overwrites it in place on a re-bake so references to it survive; read-only everywhere else.
	///
	/// The textures are RGBAHalf, point-sampled, without mips, linear: x, y, z (and 0) per texel, in the prefab root's
	/// local space. <see cref="Layout"/> says where each vertex of each frame is. The mesh's bounds cover every frame of
	/// every clip, which is what culling needs.
	///
	/// Name and index lookups are linear and allocation-free; resolve names once and keep the index.
	/// </summary>
	[CreateAssetMenu(menuName = "AK/Entities/VAT Animation Set", fileName = "VatAnimationSet")]
	public sealed class VatAnimationSet : ScriptableObject
	{
		/// <summary>The material property of the position texture, as AKVat.hlsl declares it.</summary>
		public const string PositionTextureProperty = "_VatPositionTex";

		/// <summary>The material property of the normal texture, as AKVat.hlsl declares it.</summary>
		public const string NormalTextureProperty   = "_VatNormalTex";

		[SerializeField] private Mesh      _mesh;
		[SerializeField] private Texture2D _positionTexture;
		[SerializeField] private Texture2D _normalTexture;
		[SerializeField] private float     _frameRate;
		[SerializeField] private int       _vertexCount;
		[SerializeField] private int       _textureWidth;
		[SerializeField] private int       _rowsPerFrame;
		[SerializeField] private int       _frameCount;
		[SerializeField] private Bounds    _bounds;
		[SerializeField] private string[]  _clipNames = Array.Empty<string>();
		[SerializeField] private VatClip[] _clips     = Array.Empty<VatClip>();

		/// <summary>Every baked renderer in one mesh, one submesh per source submesh, posed at the first frame of the first clip.</summary>
		public Mesh Mesh => _mesh;

		/// <summary>Object-space positions per vertex per frame.</summary>
		public Texture2D PositionTexture => _positionTexture;

		/// <summary>Object-space normals per vertex per frame.</summary>
		public Texture2D NormalTexture => _normalTexture;

		/// <summary>The frame rate the clips were sampled at; each clip's own rate is within half a frame of it.</summary>
		public float FrameRate => _frameRate;

		/// <summary>Bounds of every vertex of every frame, in the prefab root's local space.</summary>
		public Bounds Bounds => _bounds;

		/// <summary>Where each vertex of each frame sits in the textures.</summary>
		public VatLayout Layout => new(_vertexCount, _textureWidth, _rowsPerFrame, _frameCount);

		/// <summary>How many clips the set holds.</summary>
		public int ClipCount => _clips.Length;

		// ---------------------------------------------------------------- clips

		/// <summary>Clip <paramref name="index"/>, in bake order.</summary>
		/// <exception cref="IndexOutOfRangeException"><paramref name="index"/> is not a clip.</exception>
		public VatClip GetClip(int index) => _clips[index];

		/// <summary>The name of clip <paramref name="index"/>: the source AnimationClip's name.</summary>
		/// <exception cref="IndexOutOfRangeException"><paramref name="index"/> is not a clip.</exception>
		public string GetClipName(int index) => _clipNames[index];

		/// <summary>The index of the clip named <paramref name="clipName"/> (ordinal), or -1.</summary>
		public int IndexOf(string clipName)
		{
			for (int i = 0; i < _clipNames.Length; i++)
			{
				if (string.Equals(_clipNames[i], clipName, StringComparison.Ordinal))
				{
					return i;
				}
			}

			return -1;
		}

		/// <summary>The clip named <paramref name="clipName"/>; false when the set has none.</summary>
		public bool TryGetClip(string clipName, out VatClip clip)
		{
			int index = IndexOf(clipName);
			clip = index >= 0 ? _clips[index] : default;
			return index >= 0;
		}

		/// <summary>
		/// The clip table as a blob for <see cref="VatClipSet"/>. The caller owns it: a baker hands it to
		/// AddBlobAsset, anything else disposes it.
		/// </summary>
		public BlobAssetReference<VatClipSetBlob> CreateClipSetBlob(Allocator allocator)
		{
			using var builder = new BlobBuilder(Allocator.Temp);
			ref VatClipSetBlob root = ref builder.ConstructRoot<VatClipSetBlob>();
			root.BakeFrameRate = _frameRate;

			BlobBuilderArray<VatClip>            clips = builder.Allocate(ref root.Clips, _clips.Length);
			BlobBuilderArray<FixedString64Bytes> names = builder.Allocate(ref root.Names, _clips.Length);
			for (int i = 0; i < _clips.Length; i++)
			{
				var name = new FixedString64Bytes();
				name.CopyFromTruncated(i < _clipNames.Length ? _clipNames[i] : string.Empty);
				clips[i] = _clips[i];
				names[i] = name;
			}

			return builder.CreateBlobAssetReference<VatClipSetBlob>(allocator);
		}

		// ---------------------------------------------------------------- materials

		/// <summary>
		/// Puts this set's textures on <paramref name="material"/>, if its shader declares them. Every material of a
		/// VAT mesh needs them; the baker does this for the materials it is given.
		/// </summary>
		public void ApplyTo(Material material)
		{
			if (material == null)
			{
				return;
			}

			if (material.HasProperty(PositionTextureProperty)) material.SetTexture(PositionTextureProperty, _positionTexture);
			if (material.HasProperty(NormalTextureProperty))   material.SetTexture(NormalTextureProperty, _normalTexture);
		}

		// ---------------------------------------------------------------- baking

		/// <summary>Replaces everything the set holds. The baker's writer; the arrays are taken, not copied.</summary>
		internal void SetBakedData(Mesh mesh, Texture2D positions, Texture2D normals, float frameRate, VatLayout layout, Bounds bounds, string[] clipNames, VatClip[] clips)
		{
			if (clipNames == null) throw new ArgumentNullException(nameof(clipNames));
			if (clips == null)     throw new ArgumentNullException(nameof(clips));
			if (clipNames.Length != clips.Length) throw new ArgumentException("A name for every clip.", nameof(clipNames));

			_mesh            = mesh;
			_positionTexture = positions;
			_normalTexture   = normals;
			_frameRate       = frameRate;
			_vertexCount     = layout.VertexCount;
			_textureWidth    = layout.Width;
			_rowsPerFrame    = layout.RowsPerFrame;
			_frameCount      = layout.FrameCount;
			_bounds          = bounds;
			_clipNames       = clipNames;
			_clips           = clips;
		}
	}
}
