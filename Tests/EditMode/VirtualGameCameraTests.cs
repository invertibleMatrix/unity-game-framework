#if UGFW_CINEMACHINE
using System.Reflection;
using AK.Systems;
using NUnit.Framework;
using Unity.Cinemachine;
using UnityEngine;

namespace AK.Tests
{
	/// <summary>
	/// A virtual camera's shake: an impulse from its source, lasting as long as asked or, asked for no length, as long as
	/// the source says. Unity calls no Awake in edit mode, so the test calls it.
	/// </summary>
	public class VirtualGameCameraTests
	{
		private GameObject _object;

		[TearDown]
		public void TearDown()
		{
			if (_object != null) Object.DestroyImmediate(_object);
		}

		[Test]
		public void Shake_LastsTheDurationAsked_OrTheSourcesOwnWithoutOne()
		{
			_object = new GameObject("Virtual camera");
			_object.AddComponent<CinemachineCamera>();
			var source = _object.AddComponent<CinemachineImpulseSource>();
			source.ImpulseDefinition.ImpulseDuration = 0.3f;

			var camera = _object.AddComponent<VirtualGameCamera>();
			typeof(VirtualGameCamera).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(camera, null);

			camera.Shake(0.35f, 0.8f);
			Assert.AreEqual(0.8f, source.ImpulseDefinition.ImpulseDuration, "the length asked for");

			camera.Shake(0.35f, 0f);
			Assert.AreEqual(0.3f, source.ImpulseDefinition.ImpulseDuration, "no length asked: the source's own, not the last shake's");
		}

		[Test]
		public void Shake_WithoutAnImpulseSource_DoesNothing()
		{
			_object = new GameObject("Virtual camera");
			_object.AddComponent<CinemachineCamera>();

			var camera = _object.AddComponent<VirtualGameCamera>();
			typeof(VirtualGameCamera).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(camera, null);

			Assert.DoesNotThrow(() => camera.Shake(0.35f, 0.5f));
		}
	}
}
#endif
