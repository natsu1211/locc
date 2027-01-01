using UnityEditor;
using UnityEngine;

namespace Locc.Uni
{
    internal sealed class LocPreview : EditorWindow
    {
        private Vector2 _scroll;

        internal LocMessageView View { get; } = new LocMessageView();

        [MenuItem("Tools/Locc/Preview")]
        private static void Open()
        {
            GetWindow<LocPreview>("Locc Preview");
        }

        private void OnEnable()
        {
            minSize = new Vector2(270, 240);
            LocProject.LanguageChanged += Repaint;
            LocBuildStep.Generated += View.Refresh;
            LocProject.SettingsChanged += View.Refresh;
            View.Repaint = Repaint;
            View.Reload();
        }

        private void OnDisable()
        {
            LocProject.LanguageChanged -= Repaint;
            LocBuildStep.Generated -= View.Refresh;
            LocProject.SettingsChanged -= View.Refresh;
            View.ClosePicker();
        }

        private void OnGUI()
        {
            using var scroll = new EditorGUILayout.ScrollViewScope(_scroll);
            _scroll = scroll.scrollPosition;
            View.Draw();
        }
    }
}
