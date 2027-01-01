using System;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Locc.Uni
{
    internal sealed class LocMessageView
    {
        private bool _showSource;
        private string _error = "";
        private LocSettings _settings;
        private bool _empty;
        private bool _missing;

        internal LocPreviewModel Model { get; } = new LocPreviewModel();

        internal LocKeyPicker Picker { get; private set; }

        internal Rect KeyRect { get; private set; }

        internal Action Repaint { get; set; }

        internal static string Diagnostic(string text)
        {
            return Regex.Replace(text, @"[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}", "…", RegexOptions.IgnoreCase);
        }

        internal static string HintWarning(string hint)
        {
            var oldKey = string.IsNullOrEmpty(hint) || Guid.TryParse(hint, out _) ? "" : " · " + Diagnostic(hint);
            return LocUi.KeyHint + oldKey;
        }

        internal void ClosePicker()
        {
            if (Picker != null)
            {
                Picker.Close();
            }
        }

        internal void Reload()
        {
            ClosePicker();
            _error = "";
            _settings = null;
            _empty = false;
            _missing = false;
            try
            {
                _settings = LocSettings.LoadIfConfigured();
                Model.Reload(_settings);
                _empty = Model.Index == null && _settings != null && !_settings.HasMessages;
                _missing = _empty && (!_settings.HasSourceDirectory || File.Exists(_settings.IndexPath));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                Model.Reload(null);
                _error = error.Message;
            }
        }

        internal void Refresh()
        {
            Reload();
            Repaint?.Invoke();
        }

        internal void Draw(SerializedObject binding = null)
        {
            using var panel = new EditorGUILayout.VerticalScope(LocEditorStyles.Panel);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(binding == null ? LocUi.Message : LocUi.TextKey, EditorStyles.boldLabel);
                if (_settings != null)
                {
                    DrawSourceActions();
                }
                if (GUILayout.Button(EditorGUIUtility.TrIconContent("Refresh", LocUi.Reload), GUIStyle.none,
                    GUILayout.Width(20), GUILayout.Height(18)))
                {
                    Reload();
                }
            }

            if (Model.Index == null)
            {
                GUILayout.Label(_missing ? LocUi.MissingSources : _empty ? LocUi.EmptySource : LocUi.Text("Generate accessors and catalogs to start.", "请先生成访问器和语言包。", "先にアクセサーとカタログを生成してください。"),
                    EditorStyles.wordWrappedLabel);
                if (GUILayout.Button(LocUi.OpenProject))
                {
                    LocProject.Open();
                }
            }
            else
            {
                DrawBinding(binding);
            }
            if (_error.Length > 0)
            {
                EditorGUILayout.HelpBox(Diagnostic(_error), MessageType.Error);
            }
        }

        private void DrawSourceActions()
        {
            using var busy = new EditorGUI.DisabledScope(EditorApplication.isCompiling || BuildPipeline.isBuildingPlayer || LocSourceWindow.IsWriting);
            if (GUILayout.Button(new GUIContent("+ " + LocUi.New, LocUi.NewSource), EditorStyles.miniButtonLeft, GUILayout.Width(52)))
            {
                LocSourceWindow.Open(_settings, "", LocSettings.LoadIfConfigured);
            }
            using var unbound = new EditorGUI.DisabledScope(_empty || !Guid.TryParseExact(Model.SelectedId, "D", out _));
            if (GUILayout.Button(new GUIContent(LocUi.Edit, LocUi.EditSource), EditorStyles.miniButtonRight, GUILayout.Width(46)))
            {
                LocSourceWindow.Open(_settings, Model.SelectedId, LocSettings.LoadIfConfigured);
            }
        }

        private void DrawBinding(SerializedObject binding)
        {
            var message = Model.Current;
            var keyRect = EditorGUILayout.GetControlRect(false, 34);
            if (Event.current.type == EventType.Repaint)
            {
                KeyRect = keyRect;
            }
            if (LocEditorStyles.DrawKeyButton(keyRect, message?.key))
            {
                OpenPicker(binding);
            }

            if (message == null)
            {
                if (Model.SelectedId.Length != 0)
                {
                    EditorGUILayout.HelpBox(LocUi.Unknown, MessageType.Warning);
                    if (binding != null && GUILayout.Button(LocUi.ClearBinding, EditorStyles.miniButton))
                    {
                        Clear(binding);
                    }
                }
                return;
            }

            var hint = binding?.FindProperty("_keyHint").stringValue;
            if (hint != null && hint != message.key)
            {
                EditorGUILayout.HelpBox(HintWarning(hint), MessageType.Warning);
                if (GUILayout.Button(LocUi.RefreshHint))
                {
                    LocKeyDrawer.RefreshHint(binding, Model.Index);
                }
            }
            GUILayout.Space(6);
            DrawPreview(binding == null);
            GUILayout.Space(6);
            DrawSource(message);
            GUILayout.Space(5);
            using var actions = new EditorGUILayout.HorizontalScope();
            if (GUILayout.Button(new GUIContent(LocUi.CopyKey, message.key), EditorStyles.miniButton))
            {
                EditorGUIUtility.systemCopyBuffer = message.key;
                EditorWindow.focusedWindow?.ShowNotification(new GUIContent(LocUi.Copied), 0.7);
            }
            StudioButton();
            if (binding != null && GUILayout.Button(new GUIContent("×", LocUi.ClearBinding),
                EditorStyles.miniButton, GUILayout.Width(24)))
            {
                Clear(binding);
            }
        }

        private void DrawSource(LocIndex.Message message)
        {
            var label = LocUi.Source + " · " + message.sourceLocale;
            var text = new GUIContent(message.text);
            var height = EditorStyles.wordWrappedLabel.CalcHeight(text, EditorGUIUtility.currentViewWidth - 54);
            var compact = height > EditorGUIUtility.singleLineHeight * 2;
            if (compact)
            {
                _showSource = EditorGUILayout.Foldout(_showSource, label, true);
                if (!_showSource)
                {
                    GUILayout.Label(message.Summary, LocEditorStyles.Secondary, GUILayout.Height(EditorGUIUtility.singleLineHeight));
                }
            }
            else
            {
                GUILayout.Label(label, LocEditorStyles.Note);
            }
            if (_showSource || !compact)
            {
                GUILayout.Label(text, EditorStyles.wordWrappedLabel);
            }
            if (message.desc.Length > 0)
            {
                GUILayout.Label(message.desc, LocEditorStyles.Note);
            }
        }

        private void OpenPicker(SerializedObject binding)
        {
            if (Picker != null)
            {
                Picker.Focus();
                return;
            }
            var target = binding?.targetObject as LocalizedText;
            var original = Model.SelectedId;
            var previousHint = target?.KeyHint;
            Picker = LocKeyPicker.Open(Model.Index, original, message =>
            {
                // The Inspector may have been rebound by undo, another window or a Prefab override.
                if (Model.SelectedId != original || previousHint != null &&
                    (target == null || target.MessageUuid != original || target.KeyHint != previousHint))
                {
                    return false;
                }
                return Confirm(target, message.id);
            });
        }

        private bool Confirm(LocalizedText target, string id)
        {
            // Resolve the highlighted identity in the latest published index, never by its old key.
            Picker = null;
            Reload();
            var current = Model.Index?.Find(id);
            if (current == null)
            {
                if (Model.Index != null)
                {
                    _error = LocUi.Unknown;
                }
                Repaint?.Invoke();
                return false;
            }
            if (target != null && !current.id.Equals(target.MessageUuid, StringComparison.OrdinalIgnoreCase))
            {
                using var serialized = new SerializedObject(target);
                LocKeyDrawer.Select(serialized, current);
            }
            Model.SelectMessage(current.id);
            _showSource = false;
            Repaint?.Invoke();
            return true;
        }

        private void Clear(SerializedObject binding)
        {
            ClosePicker();
            LocKeyDrawer.Select(binding, null);
            Model.SelectMessage("");
            _error = "";
        }

        private void StudioButton()
        {
            using var disabled = new EditorGUI.DisabledScope(EditorApplication.isCompiling || BuildPipeline.isBuildingPlayer);
            if (!GUILayout.Button(LocUi.OpenInStudio, EditorStyles.miniButton))
            {
                return;
            }
            _error = "";
            try
            {
                Application.OpenURL(LocStudio.MessageAddress(LocSettings.Read(), Model.Current.id));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                ArgumentException or BuildFailedException)
            {
                _error = error.Message;
            }
        }

        private void DrawPreview(bool standalone)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent(LocUi.Preview, LocUi.PreviewLanguage), EditorStyles.boldLabel);
                if (Model.Locales.Length > 0)
                {
                    var selected = EditorGUILayout.Popup(Model.SelectedLocale, Model.Locales, GUILayout.Width(92));
                    Model.SelectLocale(selected);
                }
            }
            if (Model.Locales.Length == 0 && Model.Error.Length == 0)
            {
                GUILayout.Label(LocUi.Text("No catalogs found. Generate catalogs and reload.", "未找到语言包，请生成后重新加载。", "カタログを生成してから再読み込みしてください。"),
                    EditorStyles.wordWrappedLabel);
                return;
            }
            if (Model.Error.Length > 0)
            {
                EditorGUILayout.HelpBox(Diagnostic(Model.Error), MessageType.Warning);
                if (GUILayout.Button(LocUi.Retry))
                {
                    Model.Retry();
                }
            }
            else
            {
                LocEditorStyles.DrawResult(Model.Result);
            }
            for (var i = 0; i < Model.Current.args.Length; i++)
            {
                DrawArgument(i);
            }
            if (standalone && EditorApplication.isPlaying)
            {
                using var disabled = new EditorGUI.DisabledScope(!Model.CanApply);
                if (GUILayout.Button(LocUi.Text("Apply language in Play Mode", "将语言应用到运行中的游戏", "再生中のゲームに言語を適用")))
                {
                    Model.Apply(LocManager.Current);
                }
            }
        }

        private void DrawArgument(int index)
        {
            var arg = Model.Current.args[index];
            var value = Model.Values[index];
            using var row = new EditorGUILayout.HorizontalScope();
            var labelWidth = Mathf.Clamp(EditorGUIUtility.currentViewWidth * 0.38f, 80, 185);
            GUILayout.Label(new GUIContent(arg.name, arg.type), EditorStyles.wordWrappedLabel, GUILayout.Width(labelWidth));
            if (arg.type == "enum")
            {
                var selected = EditorGUILayout.Popup(Array.IndexOf(arg.values, value), arg.values);
                Model.SetArgument(index, arg.values[selected]);
            }
            else
            {
                Model.SetArgument(index, EditorGUILayout.TextField(value));
            }
        }
    }
}
