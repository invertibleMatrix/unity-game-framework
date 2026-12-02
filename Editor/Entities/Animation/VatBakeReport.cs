using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace AK.Entities.Animation.Editor
{
	/// <summary>What a successful <see cref="VatBaker.Bake"/> wrote, and the shape of it.</summary>
	public sealed class VatBakeReport
	{
		/// <summary>The set: the asset games and authoring components reference.</summary>
		public VatAnimationSet AnimationSet { get; }

		/// <summary>The combined mesh asset.</summary>
		public Mesh Mesh { get; }

		/// <summary>The imported position texture (.exr, RGBAHalf).</summary>
		public Texture2D PositionTexture { get; }

		/// <summary>The imported normal texture (.exr, RGBAHalf).</summary>
		public Texture2D NormalTexture { get; }

		/// <summary>The output prefab, or null when none was asked for.</summary>
		public GameObject Prefab { get; }

		/// <summary>The textures' layout.</summary>
		public VatLayout Layout { get; }

		/// <summary>The names of the baked renderers, in submesh order.</summary>
		public IReadOnlyList<string> Renderers { get; }

		/// <summary>A report of what was written.</summary>
		public VatBakeReport(VatAnimationSet animationSet, Mesh mesh, Texture2D positionTexture, Texture2D normalTexture, GameObject prefab, VatLayout layout, IReadOnlyList<string> renderers)
		{
			AnimationSet    = animationSet;
			Mesh            = mesh;
			PositionTexture = positionTexture;
			NormalTexture   = normalTexture;
			Prefab          = prefab;
			Layout          = layout;
			Renderers       = renderers;
		}

		/// <summary>One line per fact: the set, its clips, the layout and texture memory.</summary>
		public override string ToString()
		{
			var text = new StringBuilder();
			text.Append("[VAT] Baked ").Append(AnimationSet.name).Append(": ").Append(Layout).AppendLine();
			text.Append("  renderers: ").Append(string.Join(", ", Renderers)).AppendLine();
			for (int i = 0; i < AnimationSet.ClipCount; i++)
			{
				VatClip clip = AnimationSet.GetClip(i);
				text.Append("  clip ").Append(i).Append(' ').Append(AnimationSet.GetClipName(i))
				    .Append(": frames ").Append(clip.FirstFrame).Append("..").Append(clip.LastFrame)
				    .Append(", ").Append(clip.Length.ToString("0.###")).Append(" s, ")
				    .Append(clip.FramesPerSecond.ToString("0.###")).Append(" fps, ").Append(clip.Loop ? "loop" : "once").AppendLine();
			}

			long bytes = 2L * Layout.Width * Layout.Height * 8;
			text.Append("  textures: 2 x ").Append(Layout.Width).Append('x').Append(Layout.Height)
			    .Append(" RGBAHalf = ").Append((bytes / (1024f * 1024f)).ToString("0.0")).Append(" MB");
			return text.ToString();
		}
	}
}
