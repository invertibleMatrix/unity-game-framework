using System;
using AK.Entities.Animation;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AK.Tests.Entities.Animation
{
	/// <summary>How clips become frames (VatClip.Plan), where frames go in the texture (VatLayout), and the clip table's lookups.</summary>
	public class VatClipTableTests
	{
		// ------------------------------------------------------------------ planning a clip

		[TestCase(1f, true, 30f, 30, 30f, Description = "a loop leaves out its end, which is its start")]
		[TestCase(1.5f, false, 30f, 46, 30f, Description = "a clip played once keeps both ends")]
		[TestCase(0.01f, false, 30f, 2, 100f, Description = "a clip shorter than a frame still keeps both ends")]
		[TestCase(0.01f, true, 30f, 1, 100f)]
		[TestCase(1f, true, 20f, 20, 20f)]
		public void Plan_TakesRoundedFramesAndTheRateThatFitsThemExactly(float length, bool loop, float frameRate, int frames, float framesPerSecond)
		{
			VatClip clip = VatClip.Plan(7, length, loop, frameRate);

			Assert.AreEqual(7, clip.FirstFrame);
			Assert.AreEqual(frames, clip.FrameCount);
			Assert.AreEqual(frames + 6, clip.LastFrame);
			Assert.AreEqual(loop, clip.Loop);
			Assert.That(clip.FramesPerSecond, Is.EqualTo(framesPerSecond).Within(1e-3f));
		}

		[Test]
		public void Plan_OfTheZombieIdle_KeepsItsLength()
		{
			// TZ_broken_idle: 6.666667 s, looping
			VatClip clip = VatClip.Plan(0, 6.666667f, true, 30f);

			Assert.AreEqual(200, clip.FrameCount);
			Assert.That(clip.FrameCount / clip.FramesPerSecond, Is.EqualTo(6.666667f).Within(1e-4f), "one loop lasts the clip");
		}

		[Test]
		public void Plan_OfAPose_IsOneFrame()
		{
			VatClip clip = VatClip.Plan(3, 0f, false, 30f);

			Assert.AreEqual(1, clip.FrameCount);
			Assert.AreEqual(0f, clip.SampleTime(0));
		}

		[Test]
		public void Plan_RejectsANonPositiveRate()
		{
			Assert.Throws<ArgumentOutOfRangeException>(() => VatClip.Plan(0, 1f, true, 0f));
			Assert.Throws<ArgumentOutOfRangeException>(() => VatClip.Plan(-1, 1f, true, 30f));
		}

		[Test]
		public void SampleTime_EndsOnTheLastFrameOnce_OneFrameShortOfTheEndLooping()
		{
			VatClip once = VatClip.Plan(0, 1.5f, false, 30f);
			VatClip loop = VatClip.Plan(0, 1f, true, 30f);

			Assert.AreEqual(0f, once.SampleTime(0));
			Assert.That(once.SampleTime(once.FrameCount - 1), Is.EqualTo(1.5f).Within(1e-6f));
			Assert.That(loop.SampleTime(loop.FrameCount - 1), Is.EqualTo(29f / 30f).Within(1e-6f));
			Assert.That(loop.SampleTime(loop.FrameCount), Is.EqualTo(1f).Within(1e-6f), "frame N would be the start again");
		}

		// ------------------------------------------------------------------ layout

		[TestCase(1213, 2048, 1213, 1, Description = "a zombie's body and shell fit in one row")]
		[TestCase(2048, 2048, 2048, 1)]
		[TestCase(2049, 2048, 1025, 2, Description = "two even rows, not one full and one nearly empty")]
		[TestCase(5000, 2048, 1667, 3)]
		[TestCase(9, 4, 3, 3)]
		public void Layout_RowsPerFrameAndWidth(int vertexCount, int maxWidth, int width, int rowsPerFrame)
		{
			VatLayout layout = VatLayout.Plan(vertexCount, 10, maxWidth);

			Assert.AreEqual(width, layout.Width);
			Assert.AreEqual(rowsPerFrame, layout.RowsPerFrame);
			Assert.AreEqual(10 * rowsPerFrame, layout.Height);
			Assert.LessOrEqual(layout.Width, maxWidth);
			Assert.GreaterOrEqual(layout.Width * layout.RowsPerFrame, vertexCount);
		}

		[Test]
		public void Layout_GivesEveryVertexOfEveryFrameItsOwnTexel()
		{
			VatLayout layout = VatLayout.Plan(7, 4, 3);
			var taken = new bool[layout.Width * layout.Height];

			for (int frame = 0; frame < layout.FrameCount; frame++)
			{
				for (int vertex = 0; vertex < layout.VertexCount; vertex++)
				{
					int2 texel = layout.Texel(vertex, frame);
					Assert.That(texel.x, Is.InRange(0, layout.Width - 1));
					Assert.That(texel.y, Is.InRange(frame * layout.RowsPerFrame, (frame + 1) * layout.RowsPerFrame - 1), "inside its frame's rows");

					int index = texel.y * layout.Width + texel.x;
					Assert.IsFalse(taken[index], $"vertex {vertex} of frame {frame} lands on a used texel");
					taken[index] = true;
				}
			}
		}

		[Test]
		public void Layout_VertexUv_FindsTheTexelAsTheShaderDoes()
		{
			VatLayout layout = VatLayout.Plan(5000, 6, 2048);
			for (int vertex = 0; vertex < layout.VertexCount; vertex += 499)
			{
				float3 uv = layout.VertexUv(vertex);
				for (int frame = 0; frame < layout.FrameCount; frame++)
				{
					// AKVatTexel: int2(uv.x + 0.5, frame * uv.z + uv.y + 0.5)
					var shader = new int2((int)(uv.x + 0.5f), (int)(frame * uv.z + uv.y + 0.5f));
					Assert.AreEqual(layout.Texel(vertex, frame), shader);
				}
			}
		}

		// ------------------------------------------------------------------ the clip table

		[Test]
		public void AnimationSet_FindsClipsByName_Ordinal()
		{
			VatAnimationSet set = NewSet();
			try
			{
				Assert.AreEqual(1, set.IndexOf("walk"));
				Assert.AreEqual(-1, set.IndexOf("Walk"));
				Assert.AreEqual(-1, set.IndexOf(null));
				Assert.AreEqual("attack", set.GetClipName(2));
				Assert.IsTrue(set.TryGetClip("attack", out VatClip attack));
				Assert.AreEqual(45, attack.FirstFrame);
				Assert.IsFalse(set.TryGetClip("death", out _));
				Assert.AreEqual(3, set.ClipCount);
			}
			finally
			{
				Object.DestroyImmediate(set);
			}
		}

		[Test]
		public void ClipSetBlob_MirrorsTheSet()
		{
			VatAnimationSet set = NewSet();
			BlobAssetReference<VatClipSetBlob> blob = set.CreateClipSetBlob(Allocator.Persistent);
			try
			{
				ref VatClipSetBlob clips = ref blob.Value;

				Assert.AreEqual(3, clips.ClipCount);
				Assert.AreEqual(30f, clips.BakeFrameRate);
				Assert.AreEqual(2, clips.IndexOf(new FixedString64Bytes("attack")));
				Assert.AreEqual(-1, clips.IndexOf(new FixedString64Bytes("death")));
				for (int i = 0; i < set.ClipCount; i++)
				{
					Assert.AreEqual(set.GetClip(i).FirstFrame, clips.Clips[i].FirstFrame);
					Assert.AreEqual(set.GetClip(i).FrameCount, clips.Clips[i].FrameCount);
					Assert.AreEqual(VatPlayback.Play(set.GetClip(i), 5f).Value, clips.Play(i, 5f).Value);
					Assert.AreEqual(i, clips.IndexOf(clips.Play(i, 5f, 2f, 0.1f)), "which clip a playback plays");
				}

				Assert.AreEqual(-1, clips.IndexOf(VatPlayback.Off));
			}
			finally
			{
				blob.Dispose();
				Object.DestroyImmediate(set);
			}
		}

		[Test]
		public void ClipSetBlob_TruncatesNamesTooLongForIt()
		{
			VatAnimationSet set = NewSet(new string('x', 100));
			BlobAssetReference<VatClipSetBlob> blob = set.CreateClipSetBlob(Allocator.Persistent);
			try
			{
				Assert.AreEqual(FixedString64Bytes.UTF8MaxLengthInBytes, blob.Value.Names[0].Length);
			}
			finally
			{
				blob.Dispose();
				Object.DestroyImmediate(set);
			}
		}

		private static VatAnimationSet NewSet(string firstName = "idle")
		{
			var set = ScriptableObject.CreateInstance<VatAnimationSet>();
			var clips = new[]
			{
				VatClip.Plan(0, 1f, true, 30f),
				VatClip.Plan(30, 0.5f, true, 30f),
				VatClip.Plan(45, 1f, false, 30f),
			};
			set.SetBakedData(null, null, null, 30f, VatLayout.Plan(10, 76), new Bounds(), new[] { firstName, "walk", "attack" }, clips);
			return set;
		}
	}
}
