using Unity.Collections;
using Unity.Entities;

namespace AK.Entities.Animation
{
	/// <summary>
	/// The clip table of one <see cref="VatAnimationSet"/> as Burst code reads it: clip i is <c>Clips[i]</c>, named
	/// <c>Names[i]</c>, in the set's order. Built by <see cref="VatAnimationSet.CreateClipSetBlob"/>; reached through
	/// <see cref="VatClipSet"/>. Resolve names to indices once (at startup or in OnCreate) and keep the indices: a name
	/// lookup is a linear compare over a handful of clips, cheap but not free.
	/// </summary>
	public struct VatClipSetBlob
	{
		/// <summary>The frame rate the set was baked at.</summary>
		public float BakeFrameRate;

		/// <summary>The clips, in the set's order.</summary>
		public BlobArray<VatClip> Clips;

		/// <summary>The clips' names, parallel to <see cref="Clips"/>, truncated to 61 UTF-8 bytes.</summary>
		public BlobArray<FixedString64Bytes> Names;

		/// <summary>How many clips the set holds.</summary>
		public int ClipCount => Clips.Length;

		/// <summary>The index of the clip named <paramref name="name"/>, or -1.</summary>
		public int IndexOf(in FixedString64Bytes name)
		{
			for (int i = 0; i < Names.Length; i++)
			{
				if (Names[i] == name)
				{
					return i;
				}
			}

			return -1;
		}

		/// <summary>The index of the clip <paramref name="playback"/> plays, or -1 when it plays none of this set's.</summary>
		public int IndexOf(in VatPlayback playback)
		{
			for (int i = 0; i < Clips.Length; i++)
			{
				if (playback.IsPlaying(Clips[i]))
				{
					return i;
				}
			}

			return -1;
		}

		/// <summary>
		/// Starts clip <paramref name="clipIndex"/> at clock time <paramref name="now"/>; see <see cref="VatPlayback.Play"/>.
		/// The Burst way to switch an entity's clip: <c>playback = clips.Value.Play(attack, clock.Now)</c>.
		/// </summary>
		public VatPlayback Play(int clipIndex, float now, float speed = 1f, float phase = 0f)
		{
			return VatPlayback.Play(Clips[clipIndex], now, speed, phase);
		}
	}

	/// <summary>
	/// The entity's clip table, shared by every entity baked from the same <see cref="VatAnimationSet"/> (the baker
	/// deduplicates the blob). Read-only at runtime: the clips are fixed when the set is baked.
	/// </summary>
	public struct VatClipSet : IComponentData
	{
		/// <summary>The clip table.</summary>
		public BlobAssetReference<VatClipSetBlob> Value;
	}
}
