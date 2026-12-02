using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace AK.Entities.Animation
{
	/// <summary>
	/// Makes the GameObject a VAT-animated entity. Put it next to the MeshFilter and MeshRenderer that draw the set's
	/// mesh with VAT materials (the baker's output prefab is set up this way). Entities Graphics bakes the renderer;
	/// this adds <see cref="VatPlayback"/>, playing <see cref="DefaultClip"/> from clock time 0, and the set's
	/// <see cref="VatClipSet"/>.
	///
	/// A crowd instantiated from one baked prefab all starts in the same phase; the spawner spreads it by calling
	/// <see cref="VatPlayback.Play"/> with a phase per instance.
	///
	/// One entity per character needs the project's scripting define ENABLE_MESH_RENDERER_SUBMESH_DATA_SHARING: without
	/// it Entities Graphics bakes a renderer with several materials (body and outline shell) into one child entity per
	/// submesh, none of which carries the playback. The baker warns when that happens.
	/// </summary>
	[DisallowMultipleComponent]
	public sealed class VatAnimationAuthoring : MonoBehaviour
	{
		[SerializeField] private VatAnimationSet _animationSet;

		[Tooltip("The clip entities start with; empty plays the set's first clip.")]
		[SerializeField] private string _defaultClip;

		[Tooltip("Times the clip's rate.")]
		[SerializeField] private float _speed = 1f;

		[Tooltip("Seconds into the default clip at clock time 0.")]
		[SerializeField] private float _phase;

		/// <summary>The baked set this entity plays.</summary>
		public VatAnimationSet AnimationSet => _animationSet;

		/// <summary>The clip entities start with; empty plays the set's first clip.</summary>
		public string DefaultClip => _defaultClip;

		/// <summary>Times the default clip's rate.</summary>
		public float Speed => _speed;

		/// <summary>Seconds into the default clip at clock time 0.</summary>
		public float Phase => _phase;

		/// <summary>The index of <see cref="DefaultClip"/> in the set: 0 when it is empty or the set has no such clip.</summary>
		public int DefaultClipIndex
		{
			get
			{
				if (_animationSet == null || string.IsNullOrEmpty(_defaultClip))
				{
					return 0;
				}

				return Mathf.Max(0, _animationSet.IndexOf(_defaultClip));
			}
		}

		/// <summary>Points the component at <paramref name="animationSet"/>; how the baker wires its output prefab.</summary>
		internal void Configure(VatAnimationSet animationSet)
		{
			_animationSet = animationSet;
		}
	}

	/// <summary>Bakes a <see cref="VatAnimationAuthoring"/> into <see cref="VatPlayback"/> and <see cref="VatClipSet"/> on the GameObject's entity.</summary>
	internal sealed class VatAnimationBaker : Baker<VatAnimationAuthoring>
	{
		public override void Bake(VatAnimationAuthoring authoring)
		{
			VatAnimationSet set = authoring.AnimationSet;
			if (set == null)
			{
				return;
			}

			DependsOn(set);
			if (set.ClipCount == 0)
			{
				Debug.LogWarning($"[VAT] {authoring.name}: {set.name} has no clips; nothing baked.", authoring);
				return;
			}

			Entity entity = GetEntity(TransformUsageFlags.Renderable);

			BlobAssetReference<VatClipSetBlob> clips = set.CreateClipSetBlob(Allocator.Persistent);
			AddBlobAsset(ref clips, out _);
			AddComponent(entity, new VatClipSet { Value = clips });
			AddComponent(entity, VatPlayback.Play(set.GetClip(authoring.DefaultClipIndex), 0f, authoring.Speed, authoring.Phase));

#if !ENABLE_MESH_RENDERER_SUBMESH_DATA_SHARING
			MeshRenderer meshRenderer = GetComponent<MeshRenderer>();
			if (meshRenderer != null && meshRenderer.sharedMaterials.Length > 1)
			{
				Debug.LogWarning($"[VAT] {authoring.name} draws {meshRenderer.sharedMaterials.Length} materials, which Entities Graphics bakes into one child entity per submesh without the playback: those show the rest pose. Add the scripting define ENABLE_MESH_RENDERER_SUBMESH_DATA_SHARING to bake them onto this entity.", authoring);
			}
#endif
		}
	}
}
