using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Locc.Uni
{
    internal sealed class LocProject : EditorWindow
    {
        private const string LanguageKey = "com.locc.unity.Editor.Language";

        private LocSettings _settings;
        private bool _ready;
        private bool _empty;
        private Func<string> _confirmation;
        private string _error = "";
        private Vector2 _scroll;

        internal static event Action LanguageChanged;

        internal static event Action SettingsChanged;

        internal static void RefreshBindings() => SettingsChanged?.Invoke();

        internal string Status => _confirmation?.Invoke() ?? _error;

        [InitializeOnLoadMethod]
        private static void InitializeLanguage() => LoadLanguage(LanguageKey);

        internal static void LoadLanguage(string key)
        {
            var language = EditorPrefs.GetInt(key);
            LocUi.Language = language >= 0 && language < LocUi.Languages.Length ? language : 0;
        }

        internal static void SetLanguage(string key, int language)
        {
            EditorPrefs.SetInt(key, language);
            LocUi.Language = language;
            LanguageChanged?.Invoke();
        }

        [MenuItem("Tools/Locc/Project")]
        internal static void Open()
        {
            GetWindow<LocProject>("Locc Project");
        }

        private void OnEnable()
        {
            minSize = new Vector2(330, 310);
            Run(Reload);
            LocBuildStep.Generated += OnGenerated;
        }

        private void OnDisable()
        {
            LocBuildStep.Generated -= OnGenerated;
        }

        private void OnGenerated()
        {
            if (_ready)
            {
                _empty = !_settings.HasMessages;
                _confirmation = null;
                Repaint();
            }
        }

        private void Reload()
        {
            _ready = false;
            _settings = null;
            var settings = LocSettings.Read();
            _settings = settings;
            if (!settings.HasSourceDirectory)
            {
                throw new InvalidDataException($"Missing localization data in {settings.Project}. Restore it from version control.");
            }
            LocCliBridge.Locate(settings);
            _empty = !settings.HasMessages;
            _ready = true;
            if (_empty)
            {
                _confirmation = () => LocUi.EmptySource;
            }
        }

        private void Retry()
        {
            Reload();
            LocAssetWatcher.Watch();
            RefreshBindings();
        }

        private void OnGUI()
        {
            using var scroll = new EditorGUILayout.ScrollViewScope(_scroll);
            _scroll = scroll.scrollPosition;
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label(LocUi.InterfaceLanguage, EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                var language = EditorGUILayout.Popup(LocUi.Language, LocUi.Languages, EditorStyles.toolbarPopup, GUILayout.Width(114));
                if (language != LocUi.Language)
                {
                    SetLanguage(LanguageKey, language);
                }
            }

            DrawProject();
            DrawStatus();
            if (!_ready)
            {
                DrawFix();
                return;
            }

            var busy = EditorApplication.isCompiling || BuildPipeline.isBuildingPlayer || LocSourceWindow.IsWriting;
            using (new EditorGUILayout.VerticalScope(LocEditorStyles.Panel))
            {
                GUILayout.Label(LocUi.Text("Development", "开发", "開発"), LocEditorStyles.Heading);
                using var disabled = new EditorGUI.DisabledScope(busy);
                if (GUILayout.Button(LocUi.NewSource, GUILayout.Height(23)))
                {
                    Run(() => LocSourceWindow.Open(LocSettings.Read(), "", LocSettings.LoadIfConfigured));
                }
                using var empty = new EditorGUI.DisabledScope(_empty);
                if (GUILayout.Button(LocUi.Generate, GUILayout.Height(23)))
                {
                    Run(Generate);
                }
            }

            using (new EditorGUILayout.VerticalScope(LocEditorStyles.Panel))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("Studio", LocEditorStyles.Heading);
                    GUILayout.FlexibleSpace();
                    GUILayout.Label(LocStudio.Running ? LocUi.Running : LocUi.Stopped, EditorStyles.miniLabel);
                }
                using var actions = new EditorGUILayout.HorizontalScope();
                using (new EditorGUI.DisabledScope(busy))
                {
                    if (GUILayout.Button(LocUi.OpenStudio))
                    {
                        Run(OpenStudio);
                    }
                }
                using (new EditorGUI.DisabledScope(!LocStudio.Running))
                {
                    if (GUILayout.Button(LocUi.StopStudio))
                    {
                        Run(LocStudio.Stop);
                    }
                }
            }
        }

        private void DrawStatus()
        {
            var status = Status;
            if (status.Length > 0)
            {
                EditorGUILayout.HelpBox(status, _error.Length == 0 ? MessageType.Info : MessageType.Error);
            }
        }

        private void DrawProject()
        {
            using var panel = new EditorGUILayout.VerticalScope(LocEditorStyles.Panel);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(LocUi.Setup, LocEditorStyles.Heading);
                GUILayout.FlexibleSpace();
                GUILayout.Label("locc " + LocToolchain.Version, EditorStyles.miniLabel);
            }
            if (_settings == null)
            {
                return;
            }
            if (_ready)
            {
                GUILayout.Label(_settings.Cli.Length == 0 ? LocUi.ToolAvailable : _settings.Cli, LocEditorStyles.Secondary);
            }
            EditorGUILayout.LabelField(LocUi.Data, _settings.Project);
        }

        private void DrawFix()
        {
            using var buttons = new EditorGUILayout.HorizontalScope();
            var command = LocToolchain.Fix(_error);
            if (command != null && GUILayout.Button(LocUi.CopyCommand))
            {
                EditorGUIUtility.systemCopyBuffer = command;
            }
            if (GUILayout.Button(LocUi.Retry))
            {
                Run(Retry);
            }
        }

        private void Generate()
        {
            LocBuildStep.Generate(LocSettings.Read());
            _confirmation = () => LocUi.Text("Generated development catalogs and accessors.", "已生成开发版语言包和访问器。", "開発用のカタログとアクセサーを生成しました。");
        }

        private void OpenStudio()
        {
            Application.OpenURL(LocStudio.Start(LocSettings.Read()));
            _confirmation = () => LocUi.Text("Studio is running. Script reload or editor shutdown will stop it.",
                "Studio 正在运行。重新加载脚本或退出编辑器时会自动停止。",
                "Studio を起動しました。スクリプトの再読み込みやエディターの終了時に停止します。");
        }

        private void Run(Action action)
        {
            _confirmation = null;
            _error = "";
            try
            {
                action();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                ArgumentException or BuildFailedException)
            {
                _error = error.Message;
            }
        }
    }
}
