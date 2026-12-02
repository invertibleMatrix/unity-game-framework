using AK.Kernel.Results;
using UnityEditor;
using UnityEngine;

namespace AK.Entities.Animation.Editor
{
	/// <summary>
	/// Tools/UGFW/Entities/VAT Baker: edits a <see cref="VatBakeSettings"/> and runs <see cref="VatBaker.Bake"/> on it.
	/// Everything the window does is available headless through <see cref="VatBaker"/>.
	/// </summary>
	public sealed class VatBakerWindow : EditorWindow
	{
		private const string MenuPath = "Tools/UGFW/Entities/VAT Baker";

		[SerializeField] private VatBakeSettings _settings = new();

		private SerializedObject _serialized;
		private Vector2          _scroll;
		private string           _outcome;
		private MessageType      _outcomeType;

		/// <summary>Opens the window.</summary>
		[MenuItem(MenuPath)]
		public static void Open()
		{
			GetWindow<VatBakerWindow>("VAT Baker");
		}

		private void OnEnable()
		{
			_serialized = new SerializedObject(this);
		}

		private void OnGUI()
		{
			_serialized.Update();
			_scroll = EditorGUILayout.BeginScrollView(_scroll);

			SerializedProperty settings = _serialized.FindProperty(nameof(_settings));
			SerializedProperty end      = settings.GetEndProperty();
			bool enterChildren = true;
			while (settings.NextVisible(enterChildren) && !SerializedProperty.EqualContents(settings, end))
			{
				EditorGUILayout.PropertyField(settings, true);
				enterChildren = false;
			}

			_serialized.ApplyModifiedProperties();

			EditorGUILayout.Space();
			using (new EditorGUI.DisabledScope(_settings.SourcePrefab == null))
			{
				if (GUILayout.Button("Clips From The Prefab's Animator"))
				{
					Undo.RecordObject(this, "VAT clips");
					_settings.Clips = VatBaker.ClipsOf(_settings.SourcePrefab);
				}
			}

			using (new EditorGUI.DisabledScope(_settings.Problem() != null))
			{
				if (GUILayout.Button("Bake", GUILayout.Height(28f)))
				{
					Bake();
				}
			}

			string problem = _settings.Problem();
			if (problem != null)
			{
				EditorGUILayout.HelpBox(problem, MessageType.Warning);
			}

			if (!string.IsNullOrEmpty(_outcome))
			{
				EditorGUILayout.HelpBox(_outcome, _outcomeType);
			}

			EditorGUILayout.EndScrollView();
		}

		private void Bake()
		{
			Result<VatBakeReport> result = VatBaker.Bake(_settings);
			if (result.TryGet(out VatBakeReport report))
			{
				_outcome     = report.ToString();
				_outcomeType = MessageType.Info;
				Debug.Log(_outcome, report.AnimationSet);
				EditorGUIUtility.PingObject(report.AnimationSet);
			}
			else
			{
				_outcome     = $"[VAT] Bake failed: {result}";
				_outcomeType = MessageType.Error;
				Debug.LogError(_outcome);
			}
		}
	}
}
