using UnityEditor;
using UnityEngine;

namespace Locc.Uni
{
    [CustomEditor(typeof(LocalizedText))]
    internal sealed class LocKeyDrawer : UnityEditor.Editor
    {
        private bool _showFonts;

        internal LocMessageView View { get; } = new LocMessageView();

        private void OnEnable()
        {
            LocProject.LanguageChanged += Repaint;
            LocBuildStep.Generated += View.Refresh;
            LocProject.SettingsChanged += View.Refresh;
            View.Repaint = Repaint;
            View.Reload();
            View.Model.SelectMessage(((LocalizedText)target).MessageUuid);
        }

        private void OnDisable()
        {
            LocProject.LanguageChanged -= Repaint;
            LocBuildStep.Generated -= View.Refresh;
            LocProject.SettingsChanged -= View.Refresh;
            View.ClosePicker();
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var binding = (LocalizedText)target;
            if (View.Model.SelectedId != binding.MessageUuid)
            {
                // Undo and Prefab overrides can change the serialized UUID outside this Inspector.
                View.ClosePicker();
                View.Model.SelectMessage(binding.MessageUuid);
            }

            View.Draw(serializedObject);
            _showFonts = EditorGUILayout.Foldout(_showFonts, LocUi.Fonts, true);
            if (_showFonts)
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("_fonts"), GUIContent.none);
            }
            serializedObject.ApplyModifiedProperties();
        }

        internal static void RefreshHint(SerializedObject binding, LocIndex index)
        {
            var id = binding.FindProperty("_messageUuid").stringValue;
            binding.FindProperty("_keyHint").stringValue = index.Find(id).key;
            binding.ApplyModifiedProperties();
        }

        internal static void Select(SerializedObject binding, LocIndex.Message message)
        {
            binding.FindProperty("_messageUuid").stringValue = message?.id ?? "";
            binding.FindProperty("_keyHint").stringValue = message?.key ?? "";
            binding.ApplyModifiedProperties();
        }
    }
}
