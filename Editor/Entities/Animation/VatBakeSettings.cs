using System;
using System.Collections.Generic;
using UnityEngine;

namespace AK.Entities.Animation.Editor
{
	/// <summary>
	/// What <see cref="VatBaker.Bake"/> bakes and where it writes. Plain data: fill it in code for a headless bake, or
	/// in the VAT Baker window (Tools/UGFW/Entities/VAT Baker), which edits one of these.
	/// </summary>
	[Serializable]
	public sealed class VatBakeSettings
	{
		/// <summary>The largest texture side the baker writes; most phones since 2016 sample 8192 and more.</summary>
		public const int MaxTextureSide = 16384;

		/// <summary>
		/// The prefab to bake. Every active, enabled SkinnedMeshRenderer under it goes into one mesh, in hierarchy
		/// order, posed in the prefab root's local space. Humanoid clips need an Animator with a humanoid Avatar under
		/// it; generic clips are played on its Animator, or on one the baker adds for the bake.
		/// </summary>
		public GameObject SourcePrefab;

		/// <summary>The clips, in the order the set stores them. Each keeps its name, length and loop setting.</summary>
		public List<AnimationClip> Clips = new();

		/// <summary>
		/// How many seconds of each clip to bake from its start, by its index in <see cref="Clips"/>: a clip that plays
		/// once cut where its motion ends (a death, where the body comes to rest), the rest never sampled or stored. A
		/// missing entry, 0, or a length past the clip's end bakes the whole clip. A looping clip cannot be cut, as it
		/// would no longer close.
		/// </summary>
		public List<float> ClipLengths = new();

		/// <summary>
		/// SkinnedMeshRenderers the bake leaves out, by their path from the prefab root ("Shell", "Armature/Cape"): an
		/// alternate look the game swaps in, say. A path that names no SkinnedMeshRenderer under the prefab fails the bake.
		/// </summary>
		public List<string> ExcludedRenderers = new();

		/// <summary>Frames sampled per second of clip. The shader blends adjacent frames, so 15–20 is usually enough for a crowd.</summary>
		public float FrameRate = 30f;

		/// <summary>The project folder the assets go to, under Assets/; created when missing.</summary>
		public string OutputFolder = "Assets/VAT";

		/// <summary>The assets' base name; empty takes the prefab's name.</summary>
		public string OutputName = string.Empty;

		/// <summary>The widest a texture row may be. Above 2048 the UV lookup needs full-precision UVs; see <see cref="VatLayout.DefaultMaxWidth"/>.</summary>
		public int MaxTextureWidth = VatLayout.DefaultMaxWidth;

		/// <summary>The tallest the textures may be; a bake that needs more fails and says so. Lower the frame rate or bake fewer clips.</summary>
		public int MaxTextureHeight = 4096;

		/// <summary>Whether humanoid clips are sampled with foot IK, as an Animator state with Foot IK plays them.</summary>
		public bool ApplyFootIK = true;

		/// <summary>
		/// Materials for the output prefab, one per submesh of the combined mesh (the source renderers' submeshes, in
		/// order); a missing or empty entry keeps the source renderer's material. The baker puts the set's textures on
		/// every one that declares them.
		/// </summary>
		public List<Material> Materials = new();

		/// <summary>Whether to write a prefab (MeshFilter, MeshRenderer, <see cref="VatAnimationAuthoring"/>) ready for a subscene.</summary>
		public bool CreatePrefab = true;

		/// <summary>The base name the assets are written under.</summary>
		public string ResolvedName => string.IsNullOrWhiteSpace(OutputName) ? (SourcePrefab != null ? SourcePrefab.name : "Vat") : OutputName.Trim();

		/// <summary>What is wrong with these settings, or null when they can be baked.</summary>
		internal string Problem()
		{
			if (SourcePrefab == null) return "No source prefab.";
			if (Clips == null || Clips.Count == 0) return "No clips.";
			for (int i = 0; i < Clips.Count; i++)
			{
				if (Clips[i] == null) return $"Clip {i} is empty.";
			}

			string cut = VatBakeData.LengthProblem(Clips, ClipLengths);
			if (cut != null) return cut;

			if (ExcludedRenderers != null)
			{
				for (int i = 0; i < ExcludedRenderers.Count; i++)
				{
					if (string.IsNullOrWhiteSpace(ExcludedRenderers[i])) return $"Excluded renderer {i} is empty.";
				}
			}

			if (!(FrameRate > 0f)) return $"Frame rate {FrameRate} is not above zero.";
			if (MaxTextureWidth < 1 || MaxTextureWidth > MaxTextureSide) return $"Max texture width {MaxTextureWidth} is outside 1..{MaxTextureSide}.";
			if (MaxTextureHeight < 1 || MaxTextureHeight > MaxTextureSide) return $"Max texture height {MaxTextureHeight} is outside 1..{MaxTextureSide}.";

			string folder = OutputFolder?.Trim().TrimEnd('/');
			if (string.IsNullOrEmpty(folder) || (folder != "Assets" && !folder.StartsWith("Assets/", StringComparison.Ordinal)))
			{
				return $"Output folder \"{OutputFolder}\" is not under Assets/.";
			}

			if (ResolvedName.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) return $"Output name \"{ResolvedName}\" is not a valid file name.";
			return null;
		}
	}
}
