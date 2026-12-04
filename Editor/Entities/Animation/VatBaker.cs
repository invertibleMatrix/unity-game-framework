using System.Collections.Generic;
using System.IO;
using AK.Kernel.Results;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AK.Entities.Animation.Editor
{
	/// <summary>
	/// Bakes a skinned character and its clips into vertex animation textures, a combined mesh, a
	/// <see cref="VatAnimationSet"/> and, if asked, a prefab ready for a subscene. Headless:
	///
	///   var settings = new VatBakeSettings { SourcePrefab = prefab, Clips = { idle, walk }, FrameRate = 20f, OutputFolder = "Assets/VAT" };
	///   Result&lt;VatBakeReport&gt; result = VatBaker.Bake(settings);
	///
	/// Files written under <see cref="VatBakeSettings.OutputFolder"/>, named after <see cref="VatBakeSettings.ResolvedName"/> N:
	///   N_VatPositions.exr, N_VatNormals.exr   the textures, imported RGBAHalf, point, clamp, no mips, linear, not readable
	///   N_VatMesh.asset                         the combined mesh, one submesh per source submesh, VAT lookup in uv3
	///   N_VatAnimation.asset                    the set
	///   N_VAT.prefab                            MeshFilter, MeshRenderer and VatAnimationAuthoring
	///
	/// Idempotent: a re-bake overwrites each file in place, so GUIDs and every reference to them survive, and the prefab
	/// is edited rather than replaced. Expected failures (bad settings, a character with nothing to bake, textures too
	/// tall) come back as a failed result; nothing is written before the bake has succeeded in memory.
	/// </summary>
	public static class VatBaker
	{
		private static readonly string[] TexturePlatforms = { "Standalone", "Android", "iPhone", "WebGL" };

		/// <summary>Bakes what <paramref name="settings"/> describe. See the type's summary for what is written.</summary>
		public static Result<VatBakeReport> Bake(VatBakeSettings settings)
		{
			if (settings == null)
			{
				return Result<VatBakeReport>.Fail(ErrorCode.NullArgument, "No settings.");
			}

			string problem = settings.Problem();
			if (problem != null)
			{
				return Result<VatBakeReport>.Fail(ErrorCode.InvalidState, problem);
			}

			// the bake poses and may de-optimise what it samples: an instance nobody sees, never the asset
			var instance = (GameObject)Object.Instantiate(settings.SourcePrefab);
			instance.hideFlags = HideFlags.HideAndDontSave;
			VatBakeData data;
			try
			{
				Result<VatBakeData> sampled = VatSampler.Sample(instance, settings.Clips, settings.FrameRate, settings.MaxTextureWidth, settings.ApplyFootIK, settings.ExcludedRenderers,
				                                                settings.ClipLengths);
				if (sampled.IsFailed)
				{
					return Result<VatBakeReport>.Fail(sampled.Code, sampled.Detail);
				}

				data = sampled.Value;
			}
			finally
			{
				Object.DestroyImmediate(instance);
			}

			if (data.Layout.Height > settings.MaxTextureHeight)
			{
				return Result<VatBakeReport>.Fail(ErrorCode.InvalidState,
					$"The textures would be {data.Layout.Width}x{data.Layout.Height}, taller than {settings.MaxTextureHeight}: lower the frame rate or bake fewer clips.");
			}

			return Write(settings, data);
		}

		// ---------------------------------------------------------------- writing

		private static Result<VatBakeReport> Write(VatBakeSettings settings, VatBakeData data)
		{
			string folder = settings.OutputFolder.Trim().TrimEnd('/');
			string name   = settings.ResolvedName;
			EnsureFolder(folder);

			Texture2D positions = WriteTexture($"{folder}/{name}_VatPositions.exr", data.Layout, data.Positions);
			Texture2D normals   = WriteTexture($"{folder}/{name}_VatNormals.exr", data.Layout, data.Normals);
			if (positions == null || normals == null)
			{
				return Result<VatBakeReport>.Fail(ErrorCode.Internal, $"The textures in {folder} did not import.");
			}

			Mesh mesh = LoadOrCreate($"{folder}/{name}_VatMesh.asset", () => new Mesh(), out bool newMesh);
			data.FillMesh(mesh, name + "_VatMesh");
			Save(mesh, $"{folder}/{name}_VatMesh.asset", newMesh);

			VatAnimationSet set = LoadOrCreate($"{folder}/{name}_VatAnimation.asset", ScriptableObject.CreateInstance<VatAnimationSet>, out bool newSet);
			set.SetBakedData(mesh, positions, normals, data.FrameRate, data.Layout, data.Bounds, data.ClipNames, data.Clips);
			Save(set, $"{folder}/{name}_VatAnimation.asset", newSet);

			Material[] materials = ResolveMaterials(settings, data);
			for (int i = 0; i < settings.Materials.Count; i++)
			{
				if (settings.Materials[i] != null)
				{
					set.ApplyTo(settings.Materials[i]);
					EditorUtility.SetDirty(settings.Materials[i]);
				}
			}

			GameObject prefab = null;
			if (settings.CreatePrefab)
			{
				prefab = WritePrefab($"{folder}/{name}_VAT.prefab", name, data, mesh, materials, set);
				if (prefab == null)
				{
					return Result<VatBakeReport>.Fail(ErrorCode.Internal, $"The prefab {folder}/{name}_VAT.prefab could not be saved.");
				}
			}

			AssetDatabase.SaveAssets();
			return new VatBakeReport(set, mesh, positions, normals, prefab, data.Layout, data.RendererPaths);
		}

		// An .exr rather than a Texture2D .asset: the importer makes it GPU-only, so a player holds no CPU copy.
		private static Texture2D WriteTexture(string path, VatLayout layout, ushort[] texels)
		{
			var texture = new Texture2D(layout.Width, layout.Height, TextureFormat.RGBAHalf, false, true);
			try
			{
				texture.SetPixelData(texels, 0);
				texture.Apply(false, false);
				File.WriteAllBytes(FullPath(path), texture.EncodeToEXR(Texture2D.EXRFlags.CompressZIP));
			}
			finally
			{
				Object.DestroyImmediate(texture);
			}

			AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
			if (AssetImporter.GetAtPath(path) is not TextureImporter importer)
			{
				return null;
			}

			Configure(importer);
			importer.SaveAndReimport();
			return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
		}

		// Exact texels for the vertex shader: half floats as written, one per texel, never filtered, resized or compressed.
		private static void Configure(TextureImporter importer)
		{
			importer.textureType         = TextureImporterType.Default;
			importer.textureShape        = TextureImporterShape.Texture2D;
			importer.sRGBTexture         = false;
			importer.alphaSource         = TextureImporterAlphaSource.FromInput;
			importer.alphaIsTransparency = false;
			importer.mipmapEnabled       = false;
			importer.isReadable          = false;
			importer.npotScale           = TextureImporterNPOTScale.None;
			importer.filterMode          = FilterMode.Point;
			importer.wrapMode            = TextureWrapMode.Clamp;
			importer.anisoLevel          = 0;
			importer.maxTextureSize      = VatBakeSettings.MaxTextureSide;
			importer.textureCompression  = TextureImporterCompression.Uncompressed;

			foreach (string platform in TexturePlatforms)
			{
				TextureImporterPlatformSettings platformSettings = importer.GetPlatformTextureSettings(platform);
				platformSettings.overridden         = true;
				platformSettings.format             = TextureImporterFormat.RGBAHalf;
				platformSettings.maxTextureSize     = VatBakeSettings.MaxTextureSide;
				platformSettings.textureCompression = TextureImporterCompression.Uncompressed;
				importer.SetPlatformTextureSettings(platformSettings);
			}
		}

		private static GameObject WritePrefab(string path, string name, VatBakeData data, Mesh mesh, Material[] materials, VatAnimationSet set)
		{
			// editing the existing prefab's contents keeps its components' file IDs, so overrides on its instances survive
			bool       exists = AssetDatabase.LoadAssetAtPath<GameObject>(path) != null;
			GameObject root   = exists ? PrefabUtility.LoadPrefabContents(path) : new GameObject(name);
			try
			{
				MeshFilter filter = GetOrAdd<MeshFilter>(root);
				filter.sharedMesh = mesh;

				MeshRenderer renderer = GetOrAdd<MeshRenderer>(root);
				renderer.sharedMaterials   = materials;
				renderer.shadowCastingMode = data.CastShadows;
				renderer.receiveShadows    = data.ReceiveShadows;

				GetOrAdd<VatAnimationAuthoring>(root).Configure(set);

				GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, path, out bool success);
				return success ? saved : null;
			}
			finally
			{
				if (exists) PrefabUtility.UnloadPrefabContents(root);
				else        Object.DestroyImmediate(root);
			}
		}

		// ---------------------------------------------------------------- helpers

		private static Material[] ResolveMaterials(VatBakeSettings settings, VatBakeData data)
		{
			var materials = new Material[data.Materials.Length];
			for (int i = 0; i < materials.Length; i++)
			{
				materials[i] = i < settings.Materials.Count && settings.Materials[i] != null ? settings.Materials[i] : data.Materials[i];
			}

			return materials;
		}

		private static T LoadOrCreate<T>(string path, System.Func<T> create, out bool created) where T : Object
		{
			T existing = AssetDatabase.LoadAssetAtPath<T>(path);
			created = existing == null;
			return created ? create() : existing;
		}

		private static void Save(Object asset, string path, bool created)
		{
			if (created) AssetDatabase.CreateAsset(asset, path);
			else         EditorUtility.SetDirty(asset);
		}

		private static T GetOrAdd<T>(GameObject gameObject) where T : Component
		{
			return gameObject.TryGetComponent(out T component) ? component : gameObject.AddComponent<T>();
		}

		private static void EnsureFolder(string folder)
		{
			if (AssetDatabase.IsValidFolder(folder))
			{
				return;
			}

			string[] parts  = folder.Split('/');
			string   parent = parts[0];
			for (int i = 1; i < parts.Length; i++)
			{
				string child = parent + "/" + parts[i];
				if (!AssetDatabase.IsValidFolder(child))
				{
					AssetDatabase.CreateFolder(parent, parts[i]);
				}

				parent = child;
			}
		}

		private static string FullPath(string assetPath)
		{
			return Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? string.Empty, assetPath);
		}

		/// <summary>The clips an Animator's controller plays, each once, in the controller's order: a starting list for a bake.</summary>
		public static List<AnimationClip> ClipsOf(GameObject prefab)
		{
			var clips = new List<AnimationClip>();
			Animator animator = prefab != null ? prefab.GetComponentInChildren<Animator>(true) : null;
			if (animator == null || animator.runtimeAnimatorController == null)
			{
				return clips;
			}

			foreach (AnimationClip clip in animator.runtimeAnimatorController.animationClips)
			{
				if (clip != null && !clips.Contains(clip))
				{
					clips.Add(clip);
				}
			}

			return clips;
		}
	}
}
