using System;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Locc.Uni
{
    internal sealed class LocSourceWindow : EditorWindow
    {
        [Serializable]
        private sealed class Recovery
        {
            public string Opening;
            public LocSourceDraft Draft;
            public bool NeedsGeneration;
        }

        private static LocSourceWindow s_active;
        private readonly LocSourceFields _fields = new LocSourceFields();
        [SerializeField] private LocSettings _settings;
        [SerializeField] private string _recoveryKey;
        [SerializeField] private bool _creating;
        private Func<LocSettings> _current;
        private Vector2 _scroll;
        private Vector2 _errorScroll;
        private bool _restored;
        private bool _discard;

        internal LocSourceSession Session { get; private set; }

        internal Task Pending { get; private set; } = Task.CompletedTask;

        internal static bool IsWriting { get; private set; }

        internal static LocSourceWindow Open(LocSettings settings, string id, Func<LocSettings> current)
        {
            if (s_active != null)
            {
                s_active.Focus();
                if (s_active.Session.Busy || s_active.Session.NeedsGeneration || s_active.Session.Dirty)
                {
                    return s_active;
                }
                s_active.Close();
            }
            var window = CreateInstance<LocSourceWindow>();
            window._settings = settings;
            window._creating = id.Length == 0;
            window._recoveryKey = "Locc.Source." + Hash128.Compute(Path.GetFullPath(settings.Project)) + "." + id.ToLowerInvariant();
            window.Initialize(current);
            window.minSize = new Vector2(390, 360);
            window.Show();
            var main = EditorGUIUtility.GetMainWindowPosition();
            var size = new Vector2(Mathf.Clamp(main.width - 40, 390, 620), Mathf.Clamp(main.height - 90, 360, 650));
            window.position = new Rect(main.center - size * 0.5f, size);
            window.UpdateView();
            if (!window._creating && !window._restored)
            {
                window.Pending = window.Session.OpenAsync(id);
            }
            return window;
        }

        private void OnEnable()
        {
            // Unity re-creates open EditorWindows after a script reload.
            if (!string.IsNullOrEmpty(_recoveryKey) && SessionState.GetString(_recoveryKey, "").Length != 0)
            {
                Initialize(LocSettings.LoadIfConfigured);
                UpdateView();
            }
        }

        private void Initialize(Func<LocSettings> current)
        {
            s_active = this;
            _current = current;
            Session = new LocSourceSession(args => LocCliBridge.Command(_settings, args), GenerateAsync, VerifyProject);
            Session.Changed += UpdateView;
            LocProject.LanguageChanged += UpdateView;
            var json = SessionState.GetString(_recoveryKey, "");
            if (json.Length > 0)
            {
                var recovery = JsonUtility.FromJson<Recovery>(json);
                Session.Restore(recovery.Opening, recovery.Draft, recovery.NeedsGeneration);
                _restored = true;
            }
        }

        private void KeepDraft()
        {
            // Native tab close bypasses our Cancel button. SessionState lasts until Unity exits.
            if (_discard || !Session.Dirty && !Session.NeedsGeneration)
            {
                SessionState.EraseString(_recoveryKey);
                return;
            }
            var recovery = new Recovery
            {
                Opening = Session.OpeningJson(),
                Draft = Session.Draft,
                NeedsGeneration = Session.NeedsGeneration
            };
            SessionState.SetString(_recoveryKey, JsonUtility.ToJson(recovery));
        }

        private void OnDisable()
        {
            LocProject.LanguageChanged -= UpdateView;
            if (Session != null)
            {
                Session.Changed -= UpdateView;
                KeepDraft();
            }
            if (s_active == this)
            {
                s_active = null;
            }
        }

        private void UpdateView()
        {
            titleContent = new GUIContent(_creating && Session.Id.Length == 0 ? LocUi.NewSource : LocUi.EditSource);
            if (Session.Latest != null || Session.Error.Length > 0)
            {
                _scroll = Vector2.zero;
            }
            _errorScroll = Vector2.zero;
            Repaint();
        }

        private void VerifyProject()
        {
            var current = _current();
            if (current == null || current.Project != _settings.Project || current.Cli != _settings.Cli ||
                current.Accessors != _settings.Accessors || current.Dotnet != _settings.Dotnet)
            {
                throw new InvalidOperationException(LocUi.ProjectChanged);
            }
        }

        private async Task GenerateAsync()
        {
            try
            {
                await LocBuildStep.GenerateAsync(_settings, VerifyProject);
            }
            catch (BuildFailedException error)
            {
                throw new InvalidOperationException(error.Message, error);
            }
        }

        internal async Task SaveAsync()
        {
            if (IsWriting || Session.Busy)
            {
                return;
            }
            IsWriting = true;
            _restored = false;
            EditorApplication.LockReloadAssemblies();
            try
            {
                if (Session.NeedsGeneration)
                {
                    await Session.RetryGenerationAsync();
                }
                else
                {
                    await Session.SaveAsync();
                    if (Session.HasPatternLocation)
                    {
                        _fields.Locate(Session.Draft.Text, Session.ErrorLine, Session.ErrorColumn);
                    }
                }
            }
            finally
            {
                IsWriting = false;
                if (this == null)
                {
                    KeepDraft();
                }
                EditorApplication.UnlockReloadAssemblies();
            }
        }

        private void OnGUI()
        {
            if (Session == null)
            {
                // The assembly was reloaded after importing changed accessors.
                Close();
                return;
            }
            using var body = new EditorGUILayout.VerticalScope();
            GUILayout.Space(6);
            if (!Session.Loaded)
            {
                GUILayout.Label(Session.Busy ? LocUi.Loading : LocUi.EditSource, LocEditorStyles.Heading);
                GUILayout.FlexibleSpace();
            }
            else
            {
                using var scroll = new EditorGUILayout.ScrollViewScope(_scroll);
                _scroll = scroll.scrollPosition;
                if (Session.Latest != null)
                {
                    DrawConflict();
                }
                if (Session.Generated)
                {
                    EditorGUILayout.HelpBox(LocUi.GeneratedSource + "\n" + Session.SourceFile, MessageType.Info);
                }
                using var disabled = new EditorGUI.DisabledScope(Session.Busy || Session.Generated || Session.NeedsGeneration);
                _fields.Draw(Session.Draft, Session.SourceLocale);
            }
            DrawStatus();
            DrawFooter();
        }

        private void DrawConflict()
        {
            using var panel = new EditorGUILayout.VerticalScope(LocEditorStyles.Panel);
            GUILayout.Label(LocUi.LatestSource, LocEditorStyles.Heading);
            GUILayout.Label(Session.Latest.Summary(), EditorStyles.wordWrappedLabel);
            GUILayout.Label(LocUi.ConflictHelp, LocEditorStyles.Note);
            using var row = new EditorGUILayout.HorizontalScope();
            if (GUILayout.Button(LocUi.UseLatest))
            {
                GUI.FocusControl(null);
                Session.Resolve(false);
            }
            using var disabled = new EditorGUI.DisabledScope(!Session.CanKeepEdits);
            if (GUILayout.Button(LocUi.KeepEdits))
            {
                GUI.FocusControl(null);
                Session.Resolve(true);
            }
        }

        private void DrawStatus()
        {
            if (Session.Error.Length > 0)
            {
                var error = LocMessageView.Diagnostic(Session.Error);
                if (Session.NeedsGeneration)
                {
                    error = LocUi.GenerationFailed + "\n" + error;
                }
                using var area = new EditorGUILayout.ScrollViewScope(_errorScroll, GUILayout.MaxHeight(82));
                _errorScroll = area.scrollPosition;
                EditorGUILayout.HelpBox(error, MessageType.Error);
            }
            else if (Session.Saved && !Session.Dirty)
            {
                var status = _creating ? LocUi.SourceSaved + " " + LocUi.ChooseAfterCreate : LocUi.SourceSaved;
                EditorGUILayout.HelpBox(status, MessageType.Info);
            }
            else if (_restored)
            {
                var note = Session.NeedsGeneration ? LocUi.GenerationFailed :
                    LocUi.Text("Restored your unsaved draft from this Unity session.", "已恢复本次 Unity 会话中未保存的草稿。", "今回の Unity セッションの未保存の下書きを復元しました。");
                EditorGUILayout.HelpBox(note, MessageType.Info);
            }
        }

        private void DrawFooter()
        {
            using var footer = new EditorGUILayout.VerticalScope(LocEditorStyles.Panel);
            if (!Session.Generated)
            {
                GUILayout.Label(LocUi.SourceUndo, EditorStyles.wordWrappedLabel);
            }
            GUILayout.Space(3);
            using var actions = new EditorGUILayout.HorizontalScope();
            using var busy = new EditorGUI.DisabledScope(Session.Busy || EditorApplication.isCompiling || BuildPipeline.isBuildingPlayer);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(Session.Dirty ? LocUi.Cancel : LocUi.Close, GUILayout.Width(94), GUILayout.Height(27)) &&
                (!Session.Dirty || EditorUtility.DisplayDialog(LocUi.EditSource, LocUi.DiscardQuestion, LocUi.Discard, LocUi.Cancel)))
            {
                _discard = true;
                Close();
                return;
            }
            if (Session.Generated)
            {
                return;
            }
            using var disabled = new EditorGUI.DisabledScope(Session.Loaded && !Session.CanSave && !Session.NeedsGeneration);
            var previous = GUI.backgroundColor;
            GUI.backgroundColor = EditorGUIUtility.isProSkin ? new Color(0.48f, 0.76f, 1f) : new Color(0.61f, 0.82f, 1f);
            var save = GUILayout.Button(SaveLabel(), GUILayout.MinWidth(118), GUILayout.Height(27));
            GUI.backgroundColor = previous;
            if (save)
            {
                GUI.FocusControl(null);
                Pending = Session.Loaded ? SaveAsync() : Session.OpenAsync(Session.Id);
            }
        }

        private string SaveLabel()
        {
            if (!Session.Loaded)
            {
                return Session.Busy ? LocUi.Loading : LocUi.Retry;
            }
            if (Session.NeedsGeneration)
            {
                return Session.Busy ? LocUi.Generating : LocUi.RetryGeneration;
            }
            if (Session.Busy)
            {
                return LocUi.Saving;
            }
            return Session.Id.Length == 0 ? LocUi.Create : LocUi.SaveSource;
        }
    }
}
