using System;
using UnityEditor;
using UnityEngine;

namespace Locc.Uni
{
    // A picker owns a snapshot. Only confirmation can pass a candidate back to the Inspector.
    internal sealed class LocKeyPicker : EditorWindow
    {
        private const string SearchControl = "LoccKeyQuery";
        private const float GroupHeight = 27;
        internal const float RowHeight = 47;
        private const float Inset = 12;

        private readonly GUIContent _label = new GUIContent();
        private LocKeySearch _search;
        private Func<LocIndex.Message, bool> _choose;
        private GUIStyle _field;
        private GUIStyle _count;
        private string _scope = "";
        private string _query = "";
        private int _selected;
        private bool _focus;
        private Vector2 _results;
        private Vector2 _groups;
        private Vector2 _detail;

        internal LocIndex.Message Candidate => _selected < 0 ? null : _search.Results[_selected];

        private float Rail => Mathf.Clamp(position.width * 0.245f, 158, 246);

        internal Rect ListRect => new Rect(Rail + Inset, 55, position.width - Rail - Inset * 2,
            position.height - 115 - Mathf.Clamp(position.height * 0.23f, 90, 170));

        internal static LocKeyPicker Open(LocIndex index, string id, Func<LocIndex.Message, bool> choose)
        {
            var picker = CreateInstance<LocKeyPicker>();
            picker._search = new LocKeySearch(index.messages);
            picker._choose = choose;
            picker._focus = true;
            picker.minSize = new Vector2(525, 375);
            picker.wantsMouseMove = true;
            picker.Translate();
            var main = EditorGUIUtility.GetMainWindowPosition();
            var size = new Vector2(Mathf.Clamp(main.width - 40, 525, 800), Mathf.Clamp(main.height - 90, 375, 565));
            picker.Show();
            picker.position = new Rect(main.center - size * 0.5f, size);
            picker.Highlight(id.Length > 0 ? picker._search.IndexOf(id) : 0);
            return picker;
        }

        private void OnEnable() => LocProject.LanguageChanged += Translate;

        private void OnDisable()
        {
            LocProject.LanguageChanged -= Translate;
            _search = null;
            _choose = null;
        }

        private void Translate()
        {
            titleContent = new GUIContent(LocUi.ChooseKey);
            Repaint();
        }

        private void OnGUI()
        {
            if (_search == null)
            {
                // A script reload discards the owning Inspector and its confirmation callback.
                Close();
                return;
            }
            if (Navigate(Event.current))
            {
                return;
            }
            if (Event.current.type == EventType.MouseMove)
            {
                Repaint();
            }
            DrawQuery();
            DrawScopes();
            if (DrawResults())
            {
                Confirm();
                return;
            }
            DrawDetail();
            DrawActions();
        }

        internal static bool ShowSearchHint(string query, string composition)
        {
            return query.Length == 0 && composition.Length == 0;
        }

        private void DrawQuery()
        {
            _field ??= new GUIStyle(EditorStyles.textField)
            {
                padding = new RectOffset(32, 6, 1, 1),
                fontSize = 13,
                alignment = TextAnchor.MiddleLeft,
                fixedHeight = 32
            };
            // TextField consumes clicks anywhere inside its bounds, including its padding.
            var field = new Rect(Inset, Inset, position.width - 190, 32);
            var clear = new Rect(field.xMax + 4, field.y + 4, 24, 24);
            GUI.SetNextControlName(SearchControl);
            var query = GUI.TextField(field, _query, _field);
            if (_focus)
            {
                EditorGUI.FocusTextInControl(SearchControl);
                _focus = false;
            }
            LocEditorStyles.DrawSearchIcon(new Vector2(field.x + 15, field.center.y - 1));
            if (ShowSearchHint(query, Input.compositionString))
            {
                GUI.Label(new Rect(field.x + 31, field.y, field.width - 36, field.height),
                    LocUi.SearchHint, LocEditorStyles.Secondary);
            }
            if (query.Length > 0 && GUI.Button(clear, new GUIContent("×", LocUi.Clear), EditorStyles.miniButton))
            {
                query = "";
                EditorGUI.FocusTextInControl(SearchControl);
            }
            if (query != _query)
            {
                _query = query;
                Filter();
            }
            var count = new Rect(clear.xMax + 8, field.y, position.width - clear.xMax - 20, field.height);
            GUI.Label(count, LocUi.Matches + "   " + _search.Results.Count.ToString("N0"), CountStyle);
        }

        private GUIStyle CountStyle => _count ??= new GUIStyle(EditorStyles.label)
        {
            alignment = TextAnchor.MiddleRight
        };

        private void DrawScopes()
        {
            var width = Rail - Inset;
            var rect = new Rect(Inset, ListRect.y, width, GroupHeight);
            DrawScope(rect, "", LocUi.AllKeys);
            rect.y += GroupHeight + 2;
            DrawScope(rect, LocKeySearch.Recent, LocUi.Recent);
            rect.y += GroupHeight + 8;
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, width, 1), LocEditorStyles.Subtle);
            GUI.Label(new Rect(rect.x + 7, rect.y + 7, width - 7, 20), LocUi.Namespaces, EditorStyles.boldLabel);
            rect.y += 32;
            rect.height = position.height - rect.y - 54;
            _groups = ScrollRows(rect, _groups, _search.Groups.Count, GroupHeight, DrawGroup);
        }

        private void DrawGroup(Rect rect, int row)
        {
            var name = _search.Groups[row];
            DrawScope(rect, name, name);
        }

        private void DrawScope(Rect rect, string scope, string title)
        {
            LocEditorStyles.DrawHighlight(rect, _scope == scope);
            var count = _search.GroupCount(scope).ToString("N0");
            _label.text = count;
            var size = CountStyle.CalcSize(_label).x;
            GUI.Label(new Rect(rect.xMax - size - 8, rect.y, size, rect.height), _label, CountStyle);
            _label.text = title;
            _label.tooltip = title;
            GUI.Label(new Rect(rect.x + 7, rect.y, rect.width - size - 22, rect.height), _label);
            _label.tooltip = "";
            if (GUI.Button(rect, GUIContent.none, GUIStyle.none))
            {
                _scope = scope;
                _focus = true;
                Filter();
            }
        }

        private bool DrawResults()
        {
            var rect = ListRect;
            EditorGUI.DrawRect(rect, LocEditorStyles.Subtle);
            if (_search.Results.Count == 0)
            {
                GUI.Label(rect, LocUi.NoMatches, EditorStyles.centeredGreyMiniLabel);
                return false;
            }
            var input = Event.current;
            var confirm = false;
            var width = ContentWidth(rect, _search.Results.Count * RowHeight);
            if (input.type == EventType.MouseDown && input.button == 0 && rect.Contains(input.mousePosition)
                && input.mousePosition.x < rect.x + width)
            {
                var row = Mathf.FloorToInt((_results.y + input.mousePosition.y - rect.y) / RowHeight);
                if (row < _search.Results.Count)
                {
                    Highlight(row);
                    confirm = input.clickCount == 2;
                    input.Use();
                }
            }
            _results = ScrollRows(rect, _results, _search.Results.Count, RowHeight, DrawResult);
            return confirm;
        }

        private static float ContentWidth(Rect rect, float height)
        {
            return height > rect.height ? rect.width - 16 : rect.width;
        }

        private static Vector2 ScrollRows(Rect rect, Vector2 scroll, int count, float height, Action<Rect, int> draw)
        {
            var content = new Rect(0, 0, ContentWidth(rect, count * height), count * height);
            scroll = GUI.BeginScrollView(rect, scroll, content);
            var first = Mathf.FloorToInt(scroll.y / height);
            var end = Math.Min(count, Mathf.CeilToInt((scroll.y + rect.height) / height));
            for (var i = first; i < end; i++)
            {
                draw(new Rect(0, i * height, content.width, height), i);
            }
            GUI.EndScrollView();
            return scroll;
        }

        private void DrawResult(Rect rect, int row)
        {
            var message = _search.Results[row];
            LocEditorStyles.DrawHighlight(rect, row == _selected);
            var line = new Rect(rect.x + 10, rect.y + 4, rect.width - 20, 19);
            GUI.Label(line, message.key, EditorStyles.boldLabel);
            line.y += 19;
            GUI.Label(line, message.Summary, LocEditorStyles.Secondary);
            EditorGUI.DrawRect(new Rect(rect.x + 10, rect.yMax - 1, rect.width - 20, 1), LocEditorStyles.Subtle);
        }

        private void DrawDetail()
        {
            var rect = ListRect;
            rect.y = rect.yMax + 8;
            rect.height = position.height - rect.y - 54;
            EditorGUI.DrawRect(rect, LocEditorStyles.Subtle);
            if (Candidate == null)
            {
                return;
            }
            using var area = new GUILayout.AreaScope(rect);
            using var scroll = new GUILayout.ScrollViewScope(_detail);
            _detail = scroll.scrollPosition;
            GUILayout.Space(5);
            using var row = new GUILayout.HorizontalScope();
            GUILayout.Space(8);
            using var column = new GUILayout.VerticalScope();
            GUILayout.Label(Candidate.key, LocEditorStyles.Heading);
            GUILayout.Label(Candidate.text, EditorStyles.wordWrappedLabel);
            if (Candidate.desc.Length > 0)
            {
                GUILayout.Label(Candidate.desc, LocEditorStyles.Note);
            }
            GUILayout.Space(5);
        }

        private void DrawActions()
        {
            var button = new Rect(position.width - 228, position.height - 42, 104, 28);
            if (GUI.Button(button, LocUi.Cancel))
            {
                Close();
                return;
            }
            button.x += 112;
            using var disabled = new EditorGUI.DisabledScope(Candidate == null);
            var previous = GUI.backgroundColor;
            GUI.backgroundColor = EditorGUIUtility.isProSkin ? new Color(0.48f, 0.76f, 1f) : new Color(0.61f, 0.82f, 1f);
            var select = GUI.Button(button, LocUi.Select);
            GUI.backgroundColor = previous;
            if (select)
            {
                Confirm();
            }
        }

        private void Filter()
        {
            _search.Filter(_query, _scope);
            Highlight(0);
        }

        private void Highlight(int row)
        {
            _selected = _search.Results.Count == 0 ? -1 : Mathf.Clamp(row, 0, _search.Results.Count - 1);
            _detail = Vector2.zero;
            var top = Mathf.Max(0, _selected) * RowHeight;
            _results.y = Mathf.Clamp(_results.y, Mathf.Max(0, top + RowHeight - ListRect.height), top);
            Repaint();
        }

        private bool Navigate(Event input)
        {
            if (input.type != EventType.KeyDown || Input.compositionString.Length != 0)
            {
                return false;
            }
            if (input.keyCode == KeyCode.Escape)
            {
                input.Use();
                Close();
                return true;
            }
            if (input.keyCode == KeyCode.Return || input.keyCode == KeyCode.KeypadEnter)
            {
                input.Use();
                Confirm();
                return true;
            }
            var page = Mathf.FloorToInt(ListRect.height / RowHeight);
            var target = input.keyCode switch
            {
                KeyCode.UpArrow => _selected - 1,
                KeyCode.DownArrow => _selected + 1,
                KeyCode.PageUp => _selected - page,
                KeyCode.PageDown => _selected + page,
                KeyCode.Home when _query.Length == 0 || input.control || input.command => 0,
                KeyCode.End when _query.Length == 0 || input.control || input.command => _search.Results.Count - 1,
                _ => (int?)null
            };
            if (target.HasValue)
            {
                input.Use();
                Highlight(target.Value);
                return true;
            }
            return false;
        }

        private void Confirm()
        {
            var message = Candidate;
            if (message == null)
            {
                return;
            }
            if (_choose(message))
            {
                _search.Remember(message.id);
            }
            Close();
        }
    }
}
