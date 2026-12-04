using System;
using System.Collections.Generic;
using AK.Kernel.Results;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace AK.Entities.Animation.Editor
{
	/// <summary>
	/// Poses a character through its clips and captures every frame into a <see cref="VatBakeData"/>. Nothing is
	/// written to the project.
	///
	/// Mecanim clips, generic and humanoid alike, play through a PlayableGraph on the character's Animator (one is
	/// added for the bake when a generic character has none): an AnimationClipPlayable set to each sample time and
	/// evaluated, which runs the humanoid retargeting and foot IK an Animator state would. Root motion is not applied,
	/// as the game's Animators do not apply it: what moves the character is the entity's transform. Legacy clips are
	/// sampled with AnimationClip.SampleAnimation.
	/// </summary>
	internal static class VatSampler
	{
		/// <summary>
		/// Bakes every active, enabled SkinnedMeshRenderer under <paramref name="root"/> over <paramref name="clips"/>,
		/// each cut to its entry of <paramref name="lengths"/> (<see cref="VatBakeSettings.ClipLengths"/>), less the
		/// renderers <paramref name="excludedRenderers"/> names by path from <paramref name="root"/>. Poses
		/// <paramref name="root"/>, and gives an Animator with an optimised hierarchy its transforms back: pass an
		/// instance made for the bake, not an asset.
		/// </summary>
		public static Result<VatBakeData> Sample(GameObject root, IReadOnlyList<AnimationClip> clips, float frameRate, int maxWidth, bool applyFootIK,
			IReadOnlyCollection<string> excludedRenderers = null, IReadOnlyList<float> lengths = null)
		{
			if (root == null)                    return Result<VatBakeData>.Fail(ErrorCode.NullArgument, "No character to bake.");
			if (clips == null || clips.Count == 0) return Result<VatBakeData>.Fail(ErrorCode.NullArgument, "No clips.");
			if (!(frameRate > 0f))               return Result<VatBakeData>.Fail(ErrorCode.InvalidState, $"Frame rate {frameRate} is not above zero.");
			if (maxWidth < 1)                    return Result<VatBakeData>.Fail(ErrorCode.InvalidState, $"Max width {maxWidth} is below 1.");

			bool humanoid = false;
			for (int i = 0; i < clips.Count; i++)
			{
				if (clips[i] == null) return Result<VatBakeData>.Fail(ErrorCode.NullArgument, $"Clip {i} is empty.");
				humanoid |= clips[i].humanMotion;
			}

			string cut = VatBakeData.LengthProblem(clips, lengths);
			if (cut != null) return Result<VatBakeData>.Fail(ErrorCode.InvalidState, cut);

			Animator animator = root.GetComponentInChildren<Animator>(true);
			if (humanoid && (animator == null || animator.avatar == null || !animator.avatar.isHuman))
			{
				return Result<VatBakeData>.Fail(ErrorCode.InvalidState, $"{root.name} has humanoid clips but no Animator with a humanoid Avatar to play them on.");
			}

			// "Optimize Game Objects" keeps the skeleton inside the Animator and leaves the renderers without bones;
			// skinning a pose needs them back as transforms
			if (animator != null && !animator.hasTransformHierarchy)
			{
				AnimatorUtility.DeoptimizeTransformHierarchy(animator.gameObject);
			}

			string unmatched = UnmatchedExclusion(root, excludedRenderers);
			if (unmatched != null)
			{
				return Result<VatBakeData>.Fail(ErrorCode.NotFound, $"{root.name} has no SkinnedMeshRenderer at \"{unmatched}\" to leave out.");
			}

			SkinnedMeshRenderer[] renderers = Renderers(root, excludedRenderers);
			if (renderers.Length == 0)
			{
				return Result<VatBakeData>.Fail(ErrorCode.NotFound, $"{root.name} has no active, enabled SkinnedMeshRenderer with a mesh left to bake.");
			}

			VatBakeData data;
			try
			{
				data = new VatBakeData(renderers, clips, frameRate, maxWidth, lengths);
			}
			catch (ArgumentException exception)
			{
				return Result<VatBakeData>.Fail(ErrorCode.InvalidState, exception.Message);
			}

			var baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
			try
			{
				using var poser = new Poser(root, animator, applyFootIK);
				for (int c = 0; c < clips.Count; c++)
				{
					VatClip clip = data.Clips[c];
					for (int frame = 0; frame < clip.FrameCount; frame++)
					{
						poser.Pose(clips[c], clip.SampleTime(frame));
						data.Capture(root.transform, renderers, baked, clip.FirstFrame + frame);
					}
				}
			}
			finally
			{
				Object.DestroyImmediate(baked);
			}

			return data;
		}

		/// <summary>
		/// The renderers a bake takes from <paramref name="root"/>: active, enabled, with a mesh, not named by path in
		/// <paramref name="excluded"/>, in hierarchy order.
		/// </summary>
		public static SkinnedMeshRenderer[] Renderers(GameObject root, IReadOnlyCollection<string> excluded = null)
		{
			var result = new List<SkinnedMeshRenderer>();
			foreach (SkinnedMeshRenderer renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(false))
			{
				if (renderer.enabled && renderer.sharedMesh != null && !IsExcluded(root, renderer, excluded))
				{
					result.Add(renderer);
				}
			}

			return result.ToArray();
		}

		/// <summary>The first path in <paramref name="excluded"/> that names no SkinnedMeshRenderer under <paramref name="root"/>, or null.</summary>
		public static string UnmatchedExclusion(GameObject root, IReadOnlyCollection<string> excluded)
		{
			if (excluded == null || excluded.Count == 0)
			{
				return null;
			}

			var paths = new HashSet<string>(StringComparer.Ordinal);
			foreach (SkinnedMeshRenderer renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
			{
				paths.Add(PathFrom(root, renderer));
			}

			foreach (string path in excluded)
			{
				if (!paths.Contains(path))
				{
					return path;
				}
			}

			return null;
		}

		private static bool IsExcluded(GameObject root, SkinnedMeshRenderer renderer, IReadOnlyCollection<string> excluded)
		{
			if (excluded == null || excluded.Count == 0)
			{
				return false;
			}

			string path = PathFrom(root, renderer);
			foreach (string candidate in excluded)
			{
				if (string.Equals(candidate, path, StringComparison.Ordinal))
				{
					return true;
				}
			}

			return false;
		}

		// "Body", "Armature/Shell": names from below the root down to the renderer, as animation curves address them
		private static string PathFrom(GameObject root, Component renderer)
		{
			return AnimationUtility.CalculateTransformPath(renderer.transform, root.transform);
		}

		// ---------------------------------------------------------------- posing

		/// <summary>
		/// Puts the character in a clip's pose at a time. Owns the graph and whatever it changed on the Animator, and
		/// puts the Animator back as it found it.
		/// </summary>
		private sealed class Poser : IDisposable
		{
			private readonly GameObject                _target;
			private readonly Animator                  _animator;
			private readonly bool                      _addedAnimator;
			private readonly bool                      _applyFootIK;
			private readonly AnimatorCullingMode       _cullingMode;
			private readonly bool                      _applyRootMotion;
			private readonly RuntimeAnimatorController _controller;

			private PlayableGraph         _graph;
			private AnimationPlayableOutput _output;
			private AnimationClipPlayable _playable;
			private AnimationClip         _playing;

			public Poser(GameObject root, Animator animator, bool applyFootIK)
			{
				_applyFootIK = applyFootIK;
				if (animator == null)
				{
					animator       = root.AddComponent<Animator>();
					_addedAnimator = true;
				}

				_animator        = animator;
				_target          = animator.gameObject;
				_cullingMode     = animator.cullingMode;
				_applyRootMotion = animator.applyRootMotion;
				_controller      = animator.runtimeAnimatorController;

				// nothing but the graph may move the character, and it must move even with no camera looking
				animator.runtimeAnimatorController = null;
				animator.cullingMode               = AnimatorCullingMode.AlwaysAnimate;
				animator.applyRootMotion           = false;
				animator.Rebind();
			}

			public void Pose(AnimationClip clip, float time)
			{
				if (clip.legacy)
				{
					clip.SampleAnimation(_target, time);
					return;
				}

				if (clip != _playing)
				{
					Play(clip);
				}

				_playable.SetTime(time);
				_graph.Evaluate();
			}

			public void Dispose()
			{
				if (_graph.IsValid())
				{
					_graph.Destroy();
				}

				if (_addedAnimator)
				{
					Object.DestroyImmediate(_animator);
					return;
				}

				_animator.runtimeAnimatorController = _controller;
				_animator.cullingMode               = _cullingMode;
				_animator.applyRootMotion           = _applyRootMotion;
			}

			private void Play(AnimationClip clip)
			{
				if (!_graph.IsValid())
				{
					_graph = PlayableGraph.Create("AK VAT Baker");
					_graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
					_output = AnimationPlayableOutput.Create(_graph, "Pose", _animator);
				}
				else if (_playable.IsValid())
				{
					_playable.Destroy();
				}

				_playable = AnimationClipPlayable.Create(_graph, clip);
				_playable.SetApplyFootIK(_applyFootIK);
				_playable.SetApplyPlayableIK(false);
				_output.SetSourcePlayable(_playable);
				_graph.Play();

				// a freshly bound Animator can skip the pose of its first evaluation; spend it here, not on a frame
				_graph.Evaluate();
				_playing = clip;
			}
		}
	}
}
