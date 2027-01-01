using UnityEditor;
using UnityEngine;

namespace Locc.Uni
{
    // Create styles during OnGUI, when the editor skin is available.
    internal static class LocEditorStyles
    {
        private static GUIStyle s_panel;
        private static GUIStyle s_heading;
        private static GUIStyle s_result;
        private static GUIStyle s_note;
        private static GUIStyle s_key;
        private static GUIStyle s_secondary;

        internal static Color Accent => EditorGUIUtility.isProSkin
            ? new Color(0.38f, 0.69f, 1f)
            : new Color(0.08f, 0.39f, 0.73f);

        internal static Color Subtle => EditorGUIUtility.isProSkin
            ? new Color(1, 1, 1, 0.06f)
            : new Color(0, 0, 0, 0.055f);

        internal static GUIStyle Key => s_key ??= new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 13,
            alignment = TextAnchor.MiddleLeft,
            clipping = TextClipping.Clip,
            richText = false
        };

        internal static GUIStyle Secondary => s_secondary ??= new GUIStyle(EditorStyles.label)
        {
            normal = { textColor = EditorGUIUtility.isProSkin
                ? new Color(0.70f, 0.70f, 0.70f)
                : new Color(0.31f, 0.31f, 0.31f) },
            clipping = TextClipping.Clip,
            richText = false
        };

        internal static GUIStyle Panel => s_panel ??= new GUIStyle(EditorStyles.helpBox)
        {
            padding = new RectOffset(9, 9, 7, 8),
            margin = new RectOffset(3, 3, 4, 4)
        };

        internal static GUIStyle Heading => s_heading ??= new GUIStyle(EditorStyles.wordWrappedLabel)
        {
            fontStyle = FontStyle.Bold,
            fontSize = 13
        };

        internal static GUIStyle Result => s_result ??= new GUIStyle(EditorStyles.wordWrappedLabel)
        {
            fontSize = 16,
            richText = false,
            padding = new RectOffset(11, 9, 8, 8)
        };

        internal static GUIStyle Note => s_note ??= new GUIStyle(EditorStyles.miniLabel)
        {
            wordWrap = true,
            fixedHeight = 0
        };

        internal static void DrawResult(string text)
        {
            var rect = GUILayoutUtility.GetRect(new GUIContent(text), Result, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(rect, Subtle);
            GUI.Label(rect, text, Result);
        }

        internal static void DrawHighlight(Rect rect, bool selected)
        {
            if (selected)
            {
                var fill = Accent;
                fill.a = 0.18f;
                EditorGUI.DrawRect(rect, fill);
                EditorGUI.DrawRect(new Rect(rect.x, rect.y, 3, rect.height), Accent);
            }
            if (rect.Contains(Event.current.mousePosition))
            {
                EditorGUI.DrawRect(rect, Subtle);
            }
        }

        internal static void DrawSearchIcon(Vector2 center)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }
            using var color = new Handles.DrawingScope(EditorStyles.label.normal.textColor);
            Handles.DrawWireDisc(center, Vector3.forward, 4.5f, 1.7f);
            Handles.DrawLine(center + new Vector2(3, 3), center + new Vector2(8, 8), 1.7f);
        }

        internal static bool DrawKeyButton(Rect rect, string key)
        {
            DrawHighlight(rect, true);
            DrawSearchIcon(new Vector2(rect.x + 15, rect.center.y - 1));
            var label = new Rect(rect.x + 30, rect.y, rect.width - 55, rect.height);
            GUI.Label(label, key ?? LocUi.ChooseKey, Key);
            var arrow = new Rect(rect.xMax - 20, rect.center.y - 7, 14, 14);
            GUI.Label(arrow, GUIContent.none, EditorStyles.foldout);
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.Link);
            var tooltip = key == null ? LocUi.ChooseKey : LocUi.ChooseKey + "\n" + key;
            return GUI.Button(rect, new GUIContent("", tooltip), GUIStyle.none);
        }
    }
}
