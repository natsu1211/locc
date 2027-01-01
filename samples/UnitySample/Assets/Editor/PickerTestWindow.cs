using UnityEditor;
using UnityEngine;

namespace Locc.Uni.Samples
{
    // Host the same IMGUI controls as the Inspector at a known width without docking a real Inspector.
    internal sealed class PickerTestWindow : EditorWindow
    {
        internal LocMessageView View { get; } = new LocMessageView();

        internal SerializedObject Binding { get; set; }

        internal Rect Picker { get; private set; }

        private void OnDisable() => View.ClosePicker();

        private void OnGUI()
        {
            Binding.Update();
            View.Draw(Binding);
            if (Event.current.type == EventType.Repaint)
            {
                Picker = View.KeyRect;
            }
        }

        internal void Click(Vector2 point)
        {
            SendEvent(new Event { type = EventType.MouseDown, mousePosition = point, button = 0 });
            SendEvent(new Event { type = EventType.MouseUp, mousePosition = point, button = 0 });
        }
    }
}
