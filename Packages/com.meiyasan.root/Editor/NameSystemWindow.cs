using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// Asks for the name of a new system — or, with a slash, a sub-system: "Trackers/Supports" — to
    /// put a part in. A small window of its own, since a menu cannot take text.
    /// </summary>
    public sealed class NameSystemWindow : EditorWindow
    {
        private string part, system = string.Empty;
        private System.Action<string> chosen;
        private bool focused;

        public static void Ask(string partName, string current, System.Action<string> place)
        {
            var window = CreateInstance<NameSystemWindow>();
            window.titleContent = new GUIContent("A new system");
            window.part = partName;
            // A sub-system of where it is now is the likeliest thing wanted.
            window.system = string.IsNullOrEmpty(current) || current == DetectorKinds.Other ? string.Empty : DetectorKinds.Top(current) + "/";
            window.chosen = place;
            window.minSize = window.maxSize = new Vector2(380, 104);
            window.ShowUtility();
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("Put " + part + " in", EditorStyles.wordWrappedLabel);
            GUI.SetNextControlName("system");
            system = EditorGUILayout.TextField(system);
            if (!focused)
            {
                EditorGUI.FocusTextInControl("system");
                focused = true;
            }
            EditorGUILayout.LabelField("A name; with a slash, a sub-system: Trackers/Supports.", EditorStyles.miniLabel);
            bool enter = UnityEngine.Event.current.type == EventType.KeyDown && (UnityEngine.Event.current.keyCode == KeyCode.Return || UnityEngine.Event.current.keyCode == KeyCode.KeypadEnter);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Cancel", GUILayout.Width(70))) Close();
                string name = (system ?? string.Empty).Trim().Trim('/');
                using (new EditorGUI.DisabledScope(name.Length == 0))
                    if (GUILayout.Button("Put it there", GUILayout.Width(96)) || (enter && name.Length > 0))
                    {
                        chosen?.Invoke(name);
                        Close();
                    }
            }
        }
    }
}
