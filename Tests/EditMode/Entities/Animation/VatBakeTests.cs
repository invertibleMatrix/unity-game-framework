using System.Collections.Generic;
using AK.Entities.Animation;
using AK.Entities.Animation.Editor;
using AK.Kernel.Results;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AK.Tests.Entities.Animation
{
	/// <summary>
	/// The bake, end to end on a rig built in code: two bones, a body of two submeshes and a separate shell, each renderer
	/// on its own offset transform under a root that is itself moved and turned. Every baked texel must equal what
	/// SkinnedMeshRenderer.BakeMesh gives after AnimationClip.SampleAnimation poses the rig at that frame's time (a
	/// sampling path the baker does not use), expressed in the root's local space, to half precision.
	/// </summary>
	public class VatBakeTests
	{
		private const float FrameRate = 10f;
		private const int   MaxWidth  = 4; // 6 + 3 vertices: three rows of three, so a frame wraps

		private const string Folder = "Assets/__AKVatBakerTests";

		private readonly List<Object> _created = new();

		[TearDown]
		public void TearDown()
		{
			// the assets first: what a test saved into the folder goes with it, and is never destroyed as an object
			AssetDatabase.DeleteAsset(Folder);
			foreach (Object created in _created)
			{
				if (created != null && !EditorUtility.IsPersistent(created))
				{
					Object.DestroyImmediate(created);
				}
			}

			_created.Clear();
		}

		// ------------------------------------------------------------------ in memory

		[Test]
		public void Bake_EveryTexel_EqualsBakeMeshAtItsSampleTime()
		{
			GameObject rig   = NewRig(out _, out _);
			var        clips = new[] { NewClip("Bend", loop: false), NewClip("Sway", loop: true) };

			VatBakeData data = Sample(rig, clips);
			SkinnedMeshRenderer[] renderers = VatSampler.Renderers(rig);
			var reference = new Mesh();
			_created.Add(reference);

			for (int c = 0; c < clips.Length; c++)
			{
				VatClip clip = data.Clips[c];
				for (int frame = 0; frame < clip.FrameCount; frame++)
				{
					clips[c].SampleAnimation(rig, clip.SampleTime(frame));

					int vertex = 0;
					foreach (SkinnedMeshRenderer renderer in renderers)
					{
						renderer.BakeMesh(reference, true);
						Matrix4x4 toRoot = rig.transform.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
						Vector3[] positions = reference.vertices;
						Vector3[] normals   = reference.normals;
						for (int i = 0; i < positions.Length; i++, vertex++)
						{
							string where = $"{clips[c].name} frame {frame} vertex {vertex}";
							AssertNear(toRoot.MultiplyPoint3x4(positions[i]), data.PositionAt(vertex, clip.FirstFrame + frame), where + " position");
							AssertNear(toRoot.inverse.transpose.MultiplyVector(normals[i]).normalized, data.NormalAt(vertex, clip.FirstFrame + frame), where + " normal");
						}
					}
				}
			}
		}

		[Test]
		public void Bake_PacksTheClipsOneAfterTheOther()
		{
			VatBakeData data = Sample(NewRig(out _, out _), new[] { NewClip("Bend", loop: false), NewClip("Sway", loop: true) });

			Assert.AreEqual(new[] { "Bend", "Sway" }, data.ClipNames);
			Assert.AreEqual(0, data.Clips[0].FirstFrame);
			Assert.AreEqual(11, data.Clips[0].FrameCount, "1 s once at 10 fps: both ends");
			Assert.IsFalse(data.Clips[0].Loop);
			Assert.AreEqual(11, data.Clips[1].FirstFrame);
			Assert.AreEqual(10, data.Clips[1].FrameCount, "1 s looping at 10 fps");
			Assert.IsTrue(data.Clips[1].Loop);
			Assert.AreEqual(new VatLayout(9, 3, 3, 21), data.Layout);
		}

		[Test]
		public void Bake_CutsAClipToItsLength_SamplingOnlyWhatIsKept()
		{
			GameObject rig   = NewRig(out _, out _);
			var        clips = new[] { NewClip("Bend", loop: false), NewClip("Sway", loop: true) };

			Result<VatBakeData> result = VatSampler.Sample(rig, clips, FrameRate, MaxWidth, false, null, new[] { 0.5f });
			Assert.IsTrue(result.IsOk, result.ToString());
			VatBakeData data = result.Value;

			Assert.AreEqual(6, data.Clips[0].FrameCount, "half a second once at 10 fps: both ends");
			Assert.AreEqual(0.5f, data.Clips[0].Length, "the cut is the clip's length");
			Assert.AreEqual(6, data.Clips[1].FirstFrame, "the next clip follows the cut");
			Assert.AreEqual(10, data.Clips[1].FrameCount, "a clip without a length bakes whole");
			Assert.AreEqual(16, data.Layout.FrameCount);

			SkinnedMeshRenderer[] renderers = VatSampler.Renderers(rig);
			var reference = new Mesh();
			_created.Add(reference);
			VatClip cut = data.Clips[0];
			for (int frame = 0; frame < cut.FrameCount; frame++)
			{
				clips[0].SampleAnimation(rig, cut.SampleTime(frame));
				int vertex = 0;
				foreach (SkinnedMeshRenderer renderer in renderers)
				{
					renderer.BakeMesh(reference, true);
					Matrix4x4 toRoot    = rig.transform.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
					Vector3[] positions = reference.vertices;
					for (int i = 0; i < positions.Length; i++, vertex++)
					{
						AssertNear(toRoot.MultiplyPoint3x4(positions[i]), data.PositionAt(vertex, cut.FirstFrame + frame), $"Bend frame {frame} vertex {vertex}");
					}
				}
			}

			Assert.AreEqual(0.5f, cut.SampleTime(cut.FrameCount - 1), "the last frame is the pose at the cut");
		}

		[Test]
		public void Bake_LengthsOfZeroOrPastTheEnd_BakeTheWholeClip()
		{
			var clips = new[] { NewClip("Bend", loop: false), NewClip("Sway", loop: true) };

			Result<VatBakeData> result = VatSampler.Sample(NewRig(out _, out _), clips, FrameRate, MaxWidth, false, null, new[] { 0f, 3f });
			Assert.IsTrue(result.IsOk, result.ToString());

			Assert.AreEqual(11, result.Value.Clips[0].FrameCount, "0 is the whole clip");
			Assert.AreEqual(10, result.Value.Clips[1].FrameCount, "a length past the end is the whole clip, a loop included");
			Assert.AreEqual(1f, result.Value.Clips[1].Length);
		}

		[Test]
		public void Bake_RefusesLengthsItCannotCut()
		{
			GameObject rig   = NewRig(out _, out _);
			var        clips = new[] { NewClip("Bend", loop: false), NewClip("Sway", loop: true) };

			Result<VatBakeData> loop = VatSampler.Sample(rig, clips, FrameRate, MaxWidth, false, null, new[] { 0f, 0.5f });
			Assert.AreEqual(ErrorCode.InvalidState, loop.Code, "a loop cut short would not close");
			StringAssert.Contains("Sway", loop.Detail);

			Assert.AreEqual(ErrorCode.InvalidState, VatSampler.Sample(rig, clips, FrameRate, MaxWidth, false, null, new[] { -0.5f }).Code, "a negative length");
			Assert.AreEqual(ErrorCode.InvalidState, VatSampler.Sample(rig, clips, FrameRate, MaxWidth, false, null, new[] { float.NaN }).Code, "not a number");
			Assert.AreEqual(ErrorCode.InvalidState, VatSampler.Sample(rig, clips, FrameRate, MaxWidth, false, null, new[] { 0f, 0f, 0f }).Code, "more lengths than clips");

			var settings = new VatBakeSettings { SourcePrefab = rig, Clips = { clips[0], clips[1] }, ClipLengths = { 0f, 0.5f } };
			Assert.AreEqual(ErrorCode.InvalidState, VatBaker.Bake(settings).Code, "the settings refuse it before anything is sampled");
		}

		[Test]
		public void Bake_CombinesTheRenderersIntoOneMesh()
		{
			GameObject rig  = NewRig(out Material bodyA, out Material shell);
			VatBakeData data = Sample(rig, new[] { NewClip("Bend", loop: false), NewClip("Sway", loop: true) });
			var mesh = new Mesh();
			_created.Add(mesh);
			data.FillMesh(mesh, "Rig_VAT");

			Assert.AreEqual(9, mesh.vertexCount);
			Assert.AreEqual(3, mesh.subMeshCount, "the body's two submeshes, then the shell's");
			Assert.AreEqual(new[] { bodyA, null, shell }, data.Materials, "each submesh keeps its renderer's material; the body has one for two submeshes");
			Assert.AreEqual(new[] { 6, 6, 3 }, new[] { mesh.GetIndices(0).Length, mesh.GetIndices(1).Length, mesh.GetIndices(2).Length });
			CollectionAssert.AreEqual(new[] { 6, 8, 7 }, mesh.GetIndices(2), "the shell's triangle (0, 2, 1) follows the body's six vertices");

			var vatUvs = new List<Vector3>();
			mesh.GetUVs(VatLayout.UvChannel, vatUvs);
			for (int v = 0; v < mesh.vertexCount; v++)
			{
				float3 uv = data.Layout.VertexUv(v);
				Assert.AreEqual(new Vector3(uv.x, uv.y, uv.z), vatUvs[v], $"vertex {v}'s lookup");
				AssertNear(data.PositionAt(v, 0), mesh.vertices[v], $"vertex {v} rests in frame 0");
			}

			for (int frame = 0; frame < data.Layout.FrameCount; frame++)
			{
				for (int v = 0; v < mesh.vertexCount; v++)
				{
					Bounds bounds = mesh.bounds;
					bounds.Expand(0.01f); // half precision
					Assert.IsTrue(bounds.Contains(data.PositionAt(v, frame)), $"bounds hold vertex {v} in frame {frame}");
				}
			}
		}

		[Test]
		public void Bake_LeavesOutTheExcludedRenderers()
		{
			GameObject rig = NewRig(out Material bodyA, out _);
			Result<VatBakeData> result = VatSampler.Sample(rig, new[] { NewClip("Bend", loop: false) }, FrameRate, MaxWidth, false, new[] { "Shell" });
			Assert.IsTrue(result.IsOk, result.ToString());
			var mesh = new Mesh();
			_created.Add(mesh);
			result.Value.FillMesh(mesh, "Rig_VAT");

			Assert.AreEqual(new[] { "Body" }, result.Value.RendererPaths);
			Assert.AreEqual(6, mesh.vertexCount, "the body's six vertices, no shell");
			Assert.AreEqual(2, mesh.subMeshCount);
			Assert.AreEqual(new[] { bodyA, null }, result.Value.Materials);
			Assert.AreEqual(new[] { "Body" }, System.Array.ConvertAll(VatSampler.Renderers(rig, new[] { "Shell" }), r => r.name));
		}

		[Test]
		public void Bake_ExcludingARendererThatIsNotThere_Fails()
		{
			GameObject rig = NewRig(out _, out _);
			Result<VatBakeData> result = VatSampler.Sample(rig, new[] { NewClip("Bend", loop: false) }, FrameRate, MaxWidth, false, new[] { "Shell", "Cape" });

			Assert.AreEqual(ErrorCode.NotFound, result.Code, result.ToString());
			StringAssert.Contains("\"Cape\"", result.Detail);
		}

		[Test]
		public void Bake_ExcludingEveryRenderer_Fails()
		{
			GameObject rig = NewRig(out _, out _);
			Result<VatBakeData> result = VatSampler.Sample(rig, new[] { NewClip("Bend", loop: false) }, FrameRate, MaxWidth, false, new[] { "Body", "Shell" });

			Assert.AreEqual(ErrorCode.NotFound, result.Code, result.ToString());
		}

		[Test]
		public void Bake_WithoutSkinnedRenderers_Fails()
		{
			var empty = new GameObject("Empty") { hideFlags = HideFlags.DontSave };
			_created.Add(empty);

			Result<VatBakeData> result = VatSampler.Sample(empty, new[] { NewClip("Bend", loop: false) }, FrameRate, MaxWidth, false);
			Assert.AreEqual(ErrorCode.NotFound, result.Code, result.ToString());
		}

		// ------------------------------------------------------------------ assets

		[Test]
		public void Bake_WritesTheAssets_AndARebakeKeepsTheirGuids()
		{
			AssetDatabase.CreateFolder("Assets", "__AKVatBakerTests");
			GameObject rig = NewRig(out _, out _);
			rig.hideFlags = HideFlags.None; // saved as a prefab; TearDown still destroys the scene object
			foreach (SkinnedMeshRenderer renderer in rig.GetComponentsInChildren<SkinnedMeshRenderer>())
			{
				AssetDatabase.CreateAsset(renderer.sharedMesh, $"{Folder}/{renderer.name}.asset");
			}

			GameObject prefab = PrefabUtility.SaveAsPrefabAsset(rig, $"{Folder}/Rig.prefab");
			var settings = new VatBakeSettings
			{
				SourcePrefab    = prefab,
				Clips           = { NewClip("Bend", loop: false), NewClip("Sway", loop: true) },
				FrameRate       = FrameRate,
				OutputFolder    = Folder + "/Out",
				MaxTextureWidth = MaxWidth,
			};

			Result<VatBakeReport> first = VatBaker.Bake(settings);
			Assert.IsTrue(first.IsOk, first.ToString());
			VatBakeReport report = first.Value;
			string[] guids = Guids(report);

			Assert.AreEqual(3, report.PositionTexture.width);
			Assert.AreEqual(21 * 3, report.PositionTexture.height);
			Assert.AreEqual(TextureFormat.RGBAHalf, report.PositionTexture.format);
			Assert.AreEqual(FilterMode.Point, report.NormalTexture.filterMode);
			Assert.AreEqual(1, report.PositionTexture.mipmapCount);
			AssertSameObject(report.Mesh, report.AnimationSet.Mesh, "the set's mesh");
			AssertSameObject(report.PositionTexture, report.AnimationSet.PositionTexture, "the set's positions");
			Assert.AreEqual(1, report.AnimationSet.IndexOf("Sway"));
			AssertSameObject(report.AnimationSet, report.Prefab.GetComponent<VatAnimationAuthoring>().AnimationSet, "the prefab's set");
			AssertSameObject(report.Mesh, report.Prefab.GetComponent<MeshFilter>().sharedMesh, "the prefab's mesh");
			Assert.AreEqual(3, report.Prefab.GetComponent<MeshRenderer>().sharedMaterials.Length);
			Assert.AreEqual(System.IO.Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(report.Mesh)), report.Mesh.name, "the mesh is named as its file");

			Result<VatBakeReport> second = VatBaker.Bake(settings);
			Assert.IsTrue(second.IsOk, second.ToString());
			CollectionAssert.AreEqual(guids, Guids(second.Value), "a re-bake overwrites in place");
			AssertSameObject(report.AnimationSet, second.Value.AnimationSet, "the re-baked set");
			AssertSameObject(second.Value.Mesh, second.Value.AnimationSet.Mesh, "the re-baked set's mesh");
		}

		[Test]
		public void Bake_RejectsSettingsItCannotBake()
		{
			Assert.AreEqual(ErrorCode.NullArgument, VatBaker.Bake(null).Code);
			Assert.AreEqual(ErrorCode.InvalidState, VatBaker.Bake(new VatBakeSettings()).Code, "no prefab");

			var outside = new VatBakeSettings { SourcePrefab = NewRig(out _, out _), Clips = { NewClip("Bend", false) }, OutputFolder = "Packages/x" };
			Result<VatBakeReport> result = VatBaker.Bake(outside);
			Assert.AreEqual(ErrorCode.InvalidState, result.Code);
			StringAssert.Contains("Assets/", result.Detail);

			var blankExclusion = new VatBakeSettings { SourcePrefab = outside.SourcePrefab, Clips = { NewClip("Bend", false) }, ExcludedRenderers = { " " } };
			Assert.AreEqual(ErrorCode.InvalidState, VatBaker.Bake(blankExclusion).Code, "an empty exclusion");
		}

		// ------------------------------------------------------------------ the rig

		private VatBakeData Sample(GameObject rig, IReadOnlyList<AnimationClip> clips)
		{
			Result<VatBakeData> result = VatSampler.Sample(rig, clips, FrameRate, MaxWidth, false);
			Assert.IsTrue(result.IsOk, result.ToString());
			return result.Value;
		}

		// Root (moved, turned) > Bone0 > Bone1 one unit up; Body (offset, turned) skinned to both, Shell (offset) to Bone1.
		private GameObject NewRig(out Material bodyMaterial, out Material shellMaterial)
		{
			var root = new GameObject("Rig") { hideFlags = HideFlags.DontSave };
			_created.Add(root);
			root.transform.SetPositionAndRotation(new Vector3(5f, 0f, 3f), Quaternion.Euler(0f, 40f, 0f));

			Transform bone0 = new GameObject("Bone0").transform;
			bone0.SetParent(root.transform, false);
			Transform bone1 = new GameObject("Bone1").transform;
			bone1.SetParent(bone0, false);
			bone1.localPosition = Vector3.up;

			bodyMaterial  = new Material(Shader.Find("Hidden/InternalErrorShader")) { name = "Body" };
			shellMaterial = new Material(bodyMaterial) { name = "Shell" };
			_created.Add(bodyMaterial);
			_created.Add(shellMaterial);

			// a column two units tall: the bottom on Bone0, the middle shared, the top on Bone1
			Mesh body = NewSkinnedMesh("Body",
				new[] { new Vector3(-0.2f, 0f, 0f), new Vector3(0.2f, 0f, 0f), new Vector3(-0.2f, 1f, 0f), new Vector3(0.2f, 1f, 0f), new Vector3(-0.2f, 2f, 0f), new Vector3(0.2f, 2f, 0f) },
				new[] { Weight(0, 1f), Weight(0, 1f), Weight(0, 0.5f), Weight(0, 0.5f), Weight(1, 1f), Weight(1, 1f) },
				new[] { 0, 2, 1, 1, 2, 3 }, new[] { 2, 4, 3, 3, 4, 5 });
			AddRenderer(root.transform, "Body", new Vector3(0.25f, 0f, 0.1f), Quaternion.Euler(0f, 30f, 0f), body, new[] { bodyMaterial }, bone0, bone1);

			Mesh shell = NewSkinnedMesh("Shell",
				new[] { new Vector3(-0.3f, 1.8f, 0.05f), new Vector3(0.3f, 1.8f, 0.05f), new Vector3(0f, 2.3f, 0.05f) },
				new[] { Weight(1, 1f), Weight(1, 1f), Weight(1, 1f) },
				new[] { 0, 2, 1 });
			AddRenderer(root.transform, "Shell", new Vector3(0f, 0.1f, 0f), Quaternion.identity, shell, new[] { shellMaterial }, bone0, bone1);

			return root;
		}

		private void AddRenderer(Transform root, string name, Vector3 position, Quaternion rotation, Mesh mesh, Material[] materials, Transform bone0, Transform bone1)
		{
			var gameObject = new GameObject(name);
			gameObject.transform.SetParent(root, false);
			gameObject.transform.SetLocalPositionAndRotation(position, rotation);

			// bind poses: each bone's world-to-local at rest, times the renderer's own local-to-world
			mesh.bindposes = new[]
			{
				bone0.worldToLocalMatrix * gameObject.transform.localToWorldMatrix,
				bone1.worldToLocalMatrix * gameObject.transform.localToWorldMatrix,
			};

			var renderer = gameObject.AddComponent<SkinnedMeshRenderer>();
			renderer.sharedMesh      = mesh;
			renderer.bones           = new[] { bone0, bone1 };
			renderer.rootBone        = bone0;
			renderer.sharedMaterials = materials;
		}

		private Mesh NewSkinnedMesh(string name, Vector3[] vertices, BoneWeight[] weights, params int[][] submeshes)
		{
			var mesh = new Mesh { name = name, vertices = vertices, boneWeights = weights, subMeshCount = submeshes.Length };
			for (int s = 0; s < submeshes.Length; s++)
			{
				mesh.SetTriangles(submeshes[s], s);
			}

			mesh.RecalculateNormals();
			_created.Add(mesh);
			return mesh;
		}

		private static BoneWeight Weight(int bone, float weight)
		{
			return weight >= 1f
				? new BoneWeight { boneIndex0 = bone, weight0 = 1f }
				: new BoneWeight { boneIndex0 = 0, weight0 = weight, boneIndex1 = 1, weight1 = 1f - weight };
		}

		// One second: Bone1 turns 90° about z while Bone0 slides half a unit along x, keyed every tenth of a second, so
		// both the bake and the reference sample exactly on keys.
		private AnimationClip NewClip(string name, bool loop)
		{
			var clip = new AnimationClip { name = name, frameRate = FrameRate };
			_created.Add(clip);

			var rotation = new[] { new AnimationCurve(), new AnimationCurve(), new AnimationCurve(), new AnimationCurve() };
			var position = new[] { new AnimationCurve(), new AnimationCurve(), new AnimationCurve() };
			for (int i = 0; i <= 10; i++)
			{
				float      t = i / 10f;
				Quaternion q = Quaternion.Euler(0f, 0f, (loop ? 45f : 90f) * t);
				rotation[0].AddKey(t, q.x);
				rotation[1].AddKey(t, q.y);
				rotation[2].AddKey(t, q.z);
				rotation[3].AddKey(t, q.w);
				position[0].AddKey(t, 0.5f * t);
				position[1].AddKey(t, 0f);
				position[2].AddKey(t, loop ? 0.25f * t : 0f);
			}

			clip.SetCurve("Bone0/Bone1", typeof(Transform), "localRotation.x", rotation[0]);
			clip.SetCurve("Bone0/Bone1", typeof(Transform), "localRotation.y", rotation[1]);
			clip.SetCurve("Bone0/Bone1", typeof(Transform), "localRotation.z", rotation[2]);
			clip.SetCurve("Bone0/Bone1", typeof(Transform), "localRotation.w", rotation[3]);
			clip.SetCurve("Bone0", typeof(Transform), "localPosition.x", position[0]);
			clip.SetCurve("Bone0", typeof(Transform), "localPosition.y", position[1]);
			clip.SetCurve("Bone0", typeof(Transform), "localPosition.z", position[2]);
			clip.EnsureQuaternionContinuity();

			AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
			settings.loopTime = loop;
			AnimationUtility.SetAnimationClipSettings(clip, settings);
			return clip;
		}

		// ------------------------------------------------------------------ helpers

		// Half precision: 11 significant bits, so an error of up to 2^-11 of the value, and an absolute floor for values near 0.
		private static void AssertNear(Vector3 expected, Vector3 actual, string what)
		{
			float tolerance = 1e-3f + expected.magnitude * 1e-3f;
			Assert.That(Vector3.Distance(expected, actual), Is.LessThanOrEqualTo(tolerance), $"{what}: expected {expected:F4}, baked {actual:F4}");
		}

		// One native object, not one managed wrapper: after a domain reload Unity can hand out a second wrapper for an asset
		// it already holds (the same instance ID), so reference equality would fail on the same object.
		private static void AssertSameObject(Object expected, Object actual, string what)
		{
			Assert.IsTrue(expected != null && actual != null, $"{what}: expected {expected}, got {actual}");
			Assert.AreEqual(expected.GetInstanceID(), actual.GetInstanceID(), what);
		}

		private static string[] Guids(VatBakeReport report)
		{
			return new[]
			{
				AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(report.AnimationSet)),
				AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(report.Mesh)),
				AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(report.PositionTexture)),
				AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(report.NormalTexture)),
				AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(report.Prefab)),
			};
		}
	}
}
