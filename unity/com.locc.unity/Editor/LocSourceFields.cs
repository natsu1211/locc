using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Locc.Uni
{
    internal sealed class LocSourceFields
    {
        private GUIStyle _multiline;
        private Vector2 _textScroll;
        private int _caret = -1;

        internal void Locate(string text, int line, int column)
        {
            var start = 0;
            for (var i = 1; i < line; i++)
            {
                var previous = text.IndexOfAny(new[] { '\r', '\n' }, start);
                if (previous < 0)
                {
                    return;
                }
                start = previous + 1;
                if (text[previous] == '\r' && start < text.Length && text[start] == '\n')
                {
                    start++;
                }
            }
            _caret = Math.Min(text.Length, start + column - 1);
        }

        internal void Draw(LocSourceDraft draft, string locale)
        {
            _multiline ??= new GUIStyle(EditorStyles.textArea)
            {
                wordWrap = true,
                richText = false,
                fontSize = 13,
                padding = new RectOffset(7, 7, 6, 6)
            };
            using (new EditorGUILayout.VerticalScope(LocEditorStyles.Panel))
            {
                GUILayout.Label(LocUi.TextKey, EditorStyles.boldLabel);
                GUI.SetNextControlName("LocSourceKey");
                draft.Key = GUILayout.TextField(draft.Key, EditorStyles.textField, GUILayout.Height(23));
                GUILayout.Space(6);
                var title = locale.Length == 0 ? LocUi.SourceText : LocUi.SourceText + " · " + locale;
                GUILayout.Label(title, EditorStyles.boldLabel);
                using (var text = new EditorGUILayout.ScrollViewScope(_textScroll, GUILayout.Height(112)))
                {
                    _textScroll = text.scrollPosition;
                    GUI.SetNextControlName("LocSourceText");
                    draft.Text = GUILayout.TextArea(draft.Text, _multiline, GUILayout.MinHeight(108));
                    if (_caret >= 0 && Event.current.type == EventType.Repaint)
                    {
                        GUI.FocusControl("LocSourceText");
                        var editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
                        // Apply IMGUI's select-all-on-focus before moving to the compiler location.
                        editor.OnFocus();
                        editor.cursorIndex = _caret;
                        editor.selectIndex = _caret;
                        var point = _multiline.GetCursorPixelPosition(GUILayoutUtility.GetLastRect(), new GUIContent(draft.Text), _caret);
                        GUI.ScrollTo(new Rect(point, new Vector2(1, EditorGUIUtility.singleLineHeight)));
                        _caret = -1;
                    }
                }
                GUILayout.Space(5);
                GUILayout.Label(LocUi.Description, EditorStyles.boldLabel);
                GUI.SetNextControlName("LocSourceDescription");
                draft.Description = GUILayout.TextArea(draft.Description, _multiline, GUILayout.MinHeight(48));
            }
            using (new EditorGUILayout.HorizontalScope(LocEditorStyles.Panel))
            {
                GUILayout.Label(LocUi.Parameters + "   " + draft.Arguments.Count, LocEditorStyles.Heading);
                if (GUILayout.Button("+ " + LocUi.AddParameter, EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
                {
                    GUI.FocusControl(null);
                    draft.Arguments.Add(new LocSourceArgument());
                }
            }
            for (var i = 0; i < draft.Arguments.Count; i++)
            {
                if (DrawArgument(draft.Arguments[i], i))
                {
                    GUI.FocusControl(null);
                    draft.Arguments.RemoveAt(i);
                    break;
                }
            }
        }

        private bool DrawArgument(LocSourceArgument argument, int index)
        {
            using var panel = new EditorGUILayout.VerticalScope(LocEditorStyles.Panel);
            var choiceWidth = Mathf.Clamp(EditorGUIUtility.currentViewWidth * 0.21f, 88, 142);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(LocUi.ParameterName, LocEditorStyles.Note);
                GUILayout.Label(LocUi.ParameterType, LocEditorStyles.Note, GUILayout.Width(choiceWidth));
                GUILayout.Label(LocUi.ParameterUsage, LocEditorStyles.Note, GUILayout.Width(choiceWidth));
                GUILayout.Space(28);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                GUI.SetNextControlName("LocParameterName" + index);
                argument.Name = GUILayout.TextField(argument.Name, EditorStyles.textField);
                argument.Type = Choice(argument.Type, LocSourceArgument.Types, choiceWidth);
                argument.Usage = Choice(argument.Usage, LocSourceArgument.Usages, choiceWidth);
                if (RemoveButton())
                {
                    return true;
                }
            }
            GUILayout.Label(LocUi.Description, LocEditorStyles.Note);
            argument.Description = GUILayout.TextArea(argument.Description, _multiline, GUILayout.MinHeight(30));
            if (argument.Type == "enum")
            {
                DrawList(LocUi.EnumValues, argument.Values);
            }
            DrawList(LocUi.Examples, argument.Examples);
            return false;
        }

        private static string Choice(string value, string[] choices, float width)
        {
            var selected = EditorGUILayout.Popup(Array.IndexOf(choices, value), choices, GUILayout.Width(width));
            return choices[selected];
        }

        private void DrawList(string title, List<string> values)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(title, LocEditorStyles.Note);
                if (GUILayout.Button(new GUIContent("+", LocUi.AddValue), EditorStyles.miniButton, GUILayout.Width(24)))
                {
                    GUI.FocusControl(null);
                    values.Add("");
                }
            }
            for (var i = 0; i < values.Count; i++)
            {
                using var row = new EditorGUILayout.HorizontalScope();
                values[i] = GUILayout.TextArea(values[i], _multiline, GUILayout.MinHeight(28));
                if (RemoveButton())
                {
                    GUI.FocusControl(null);
                    values.RemoveAt(i);
                    break;
                }
            }
        }

        private static bool RemoveButton()
        {
            return GUILayout.Button(new GUIContent("×", LocUi.Remove), EditorStyles.miniButton, GUILayout.Width(24));
        }
    }
}
