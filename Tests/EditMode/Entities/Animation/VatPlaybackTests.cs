using AK.Entities.Animation;
using NUnit.Framework;
using Unity.Mathematics;

namespace AK.Tests.Entities.Animation
{
	/// <summary>
	/// The frame math, through VatPlayback.FrameAt: the C# mirror of AKVatFrames in AKVat.hlsl, which runs the same
	/// operations on the same four numbers. The clip is 4 frames at 2 frames per second starting at frame 10, so one
	/// frame lasts half a second and a loop lasts two.
	/// </summary>
	public class VatPlaybackTests
	{
		private const float Now = 100f;

		private static VatClip Clip(bool loop, int firstFrame = 10, int frameCount = 4, float framesPerSecond = 2f)
		{
			return new VatClip
			{
				FirstFrame      = firstFrame,
				FrameCount      = frameCount,
				FramesPerSecond = framesPerSecond,
				Length          = (loop ? frameCount : frameCount - 1) / framesPerSecond,
				Loop            = loop,
			};
		}

		private static void AssertFrame(VatFrame frame, int frame0, int frame1, float blend)
		{
			Assert.AreEqual(frame0, frame.Frame0, "frame 0 of " + frame);
			Assert.AreEqual(frame1, frame.Frame1, "frame 1 of " + frame);
			Assert.That(frame.Blend, Is.EqualTo(blend).Within(1e-5f), "blend of " + frame);
		}

		// ------------------------------------------------------------------ encoding

		[Test]
		public void Play_PacksFirstFrameSignedCountStartAndRate()
		{
			Assert.AreEqual(new float4(10f, 4f, Now, 2f), VatPlayback.Play(Clip(loop: true), Now).Value);
			Assert.AreEqual(new float4(10f, -4f, Now, 2f), VatPlayback.Play(Clip(loop: false), Now).Value, "a clip played once has a negative count");
			Assert.AreEqual(new float4(10f, 4f, Now, 6f), VatPlayback.Play(Clip(loop: true), Now, speed: 3f).Value, "the speed scales the rate");
		}

		[Test]
		public void Off_ShowsTheRestPose()
		{
			Assert.IsTrue(VatPlayback.Off.IsOff);
			Assert.IsFalse(VatPlayback.Play(Clip(loop: true), Now).IsOff);
			AssertFrame(VatPlayback.Off.FrameAt(Now), 0, 0, 0f);
		}

		[Test]
		public void IsPlaying_MatchesTheClipNotTheSpeed()
		{
			VatClip walk = Clip(loop: true);
			VatClip run  = Clip(loop: true, firstFrame: 14);
			VatPlayback playback = VatPlayback.Play(walk, Now, speed: 2f, phase: 0.3f);

			Assert.IsTrue(playback.IsPlaying(walk));
			Assert.IsFalse(playback.IsPlaying(run));
			Assert.IsFalse(VatPlayback.Off.IsPlaying(walk));
		}

		// ------------------------------------------------------------------ loops

		[TestCase(0f, 0, 1, 0f)]
		[TestCase(0.25f, 0, 1, 0.5f)]
		[TestCase(0.5f, 1, 2, 0f)]
		[TestCase(1.75f, 3, 0, 0.5f, Description = "the last frame blends into the first")]
		[TestCase(2f, 0, 1, 0f, Description = "one loop later it starts over")]
		[TestCase(4.5f, 1, 2, 0f)]
		[TestCase(-1f, 0, 1, 0f, Description = "before its start a clip shows its first frame")]
		public void Loop_WrapsFromTheLastFrameToTheFirst(float seconds, int frame0, int frame1, float blend)
		{
			AssertFrame(VatPlayback.Play(Clip(loop: true), Now).FrameAt(Now + seconds), frame0, frame1, blend);
		}

		[Test]
		public void Loop_StaysExactAfterAnHour()
		{
			const float hour = 3600f;
			AssertFrame(VatPlayback.Play(Clip(loop: true), hour).FrameAt(hour + 3600.25f), 0, 1, 0.5f);
		}

		// ------------------------------------------------------------------ once

		[TestCase(0f, 0, 1, 0f)]
		[TestCase(0.75f, 1, 2, 0.5f)]
		[TestCase(1.25f, 2, 3, 0.5f)]
		[TestCase(1.5f, 3, 3, 0f, Description = "the last frame")]
		[TestCase(60f, 3, 3, 0f, Description = "held there")]
		public void Once_HoldsTheLastFrame(float seconds, int frame0, int frame1, float blend)
		{
			AssertFrame(VatPlayback.Play(Clip(loop: false), Now).FrameAt(Now + seconds), frame0, frame1, blend);
		}

		[Test]
		public void Once_IsFinishedOnItsLastFrame_LoopNever()
		{
			VatPlayback once = VatPlayback.Play(Clip(loop: false), Now);
			Assert.IsFalse(once.IsFinishedAt(Now + 1.4f));
			Assert.IsTrue(once.IsFinishedAt(Now + 1.5f));
			Assert.IsFalse(VatPlayback.Play(Clip(loop: true), Now).IsFinishedAt(Now + 100f));
		}

		[Test]
		public void SingleFrameClip_AlwaysShowsItsFrame()
		{
			AssertFrame(VatPlayback.Play(Clip(loop: true, frameCount: 1), Now).FrameAt(Now + 7.25f), 0, 0, 0.5f);
			AssertFrame(VatPlayback.Play(Clip(loop: false, frameCount: 1), Now).FrameAt(Now + 7.25f), 0, 0, 0f);
		}

		// ------------------------------------------------------------------ speed and phase

		[Test]
		public void Speed_ScalesTheRate()
		{
			AssertFrame(VatPlayback.Play(Clip(loop: true), Now, speed: 2f).FrameAt(Now + 0.25f), 1, 2, 0f);
			AssertFrame(VatPlayback.Play(Clip(loop: true), Now, speed: 0.5f).FrameAt(Now + 1.5f), 1, 2, 0.5f);
		}

		[Test]
		public void SpeedZero_HoldsTheFirstFrame()
		{
			AssertFrame(VatPlayback.Play(Clip(loop: true), Now, speed: 0f, phase: 1f).FrameAt(Now + 10f), 0, 1, 0f);
		}

		[Test]
		public void Phase_IsClipTime_WhateverTheSpeed()
		{
			AssertFrame(VatPlayback.Play(Clip(loop: true), Now, speed: 1f, phase: 0.5f).FrameAt(Now), 1, 2, 0f);
			AssertFrame(VatPlayback.Play(Clip(loop: true), Now, speed: 2f, phase: 0.5f).FrameAt(Now), 1, 2, 0f);
			AssertFrame(VatPlayback.Play(Clip(loop: true), Now, speed: 1f, phase: 2.25f).FrameAt(Now), 0, 1, 0.5f); // past the end: wraps
		}

		[Test]
		public void WithSpeed_ContinuesFromTheCurrentFrame()
		{
			VatClip     clip     = Clip(loop: true);
			VatPlayback playback = VatPlayback.Play(clip, Now);
			VatPlayback faster   = playback.WithSpeed(clip, 2f, Now + 0.75f);

			Assert.That(faster.FramePositionAt(Now + 0.75f), Is.EqualTo(1.5f).Within(1e-5f), "no jump at the change");
			Assert.That(faster.FramePositionAt(Now + 1f), Is.EqualTo(2.5f).Within(1e-5f), "twice the rate after it");
			Assert.IsTrue(faster.IsPlaying(clip));
		}

		[Test]
		public void ClipTimeAt_IsSecondsIntoTheClip()
		{
			VatClip clip = Clip(loop: true);
			Assert.That(VatPlayback.Play(clip, Now).ClipTimeAt(clip, Now + 0.75f), Is.EqualTo(0.75f).Within(1e-5f));
			Assert.That(VatPlayback.Play(clip, Now).ClipTimeAt(clip, Now + 2.75f), Is.EqualTo(0.75f).Within(1e-5f), "wrapped");
			Assert.That(VatPlayback.Play(clip, Now, speed: 2f).ClipTimeAt(clip, Now + 0.25f), Is.EqualTo(0.5f).Within(1e-5f), "clip time runs at the speed");
		}
	}
}
