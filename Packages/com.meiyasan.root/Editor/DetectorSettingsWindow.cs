using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    // In a file of its own, named after it: Unity finds the script of a window kept across reloads
    // by the file's name, and cannot bring back one it does not find.
    /// <summary>
    /// The settings of one view or one cut object, in a window of their own: what the Inspector
    /// would show, for when there is no Inspector to show it in. One window, reused for whatever
    /// was clicked last.
    /// </summary>
    public sealed class DetectorSettingsWindow : EditorWindow
    {
        [SerializeField] private Object target;
        private Editor editor;
        private Vector2 scroll;

        public static DetectorSettingsWindow Show(Object target, bool focus = true)
        {
            bool isNew = !HasOpenInstances<DetectorSettingsWindow>();
            // A utility window: it floats over the editor. Not focused when what it shows was picked
            // in the Scene view, or the Scene view would stop hearing the pointer.
            var window = GetWindow<DetectorSettingsWindow>(true, target.name, focus);
            window.target = target;
            window.titleContent = new GUIContent(target.name);
            window.minSize = new Vector2(320f, 180f);
            if (isNew)
            {
                // Beside the Scene view's top left, clear of the overlay at its bottom right.
                SceneView sceneView = SceneView.lastActiveSceneView;
                Vector2 corner = sceneView != null ? sceneView.position.position + new Vector2(60f, 60f) : new Vector2(120f, 120f);
                window.position = new Rect(corner.x, corner.y, 380f, target is GameObject || target is DetectorPartPanel ? 360f : 260f);
            }
            window.Repaint();
            return window;
        }

        // The overlay and the Scene view change the same settings: keep in step with them.
        private void OnInspectorUpdate() => Repaint();

        private void OnDisable()
        {
            if (editor != null) DestroyImmediate(editor);
        }

        private void OnGUI()
        {
            if (target == null)
            {
                EditorGUILayout.HelpBox("What this showed is gone. Click a name in the Scene view's Detector view overlay.", MessageType.Info);
                return;
            }
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUIUtility.labelWidth = 130f;
            Object shown = target;
            if (target is GameObject carrier)
            {
                // A cut object: where it stands, then its cut.
                EditorGUILayout.LabelField(carrier.name, EditorStyles.boldLabel);
                EditorGUI.BeginChangeCheck();
                Vector3 position = EditorGUILayout.Vector3Field(new GUIContent("Position (m)", "Where the object stands, in its parent's frame. The move tool in the Scene view does the same."), carrier.transform.localPosition);
                if (EditorGUI.EndChangeCheck())
                {
                    carrier.transform.localPosition = position;
                    SceneView.RepaintAll();
                }
                EditorGUILayout.Space(4);
                DetectorCut cut = carrier.GetComponent<DetectorCut>();
                if (cut == null)
                {
                    EditorGUILayout.HelpBox("This object carries no cut any more.", MessageType.Info);
                    EditorGUILayout.EndScrollView();
                    return;
                }
                EditorGUI.BeginChangeCheck();
                bool on = EditorGUILayout.Toggle(new GUIContent("Cut on", "The cut acts while its component is enabled."), cut.enabled);
                if (EditorGUI.EndChangeCheck())
                {
                    cut.enabled = on;
                    SceneView.RepaintAll();
                }
                shown = cut;
            }
            Editor.CreateCachedEditor(shown, null, ref editor);
            if (editor != null) editor.OnInspectorGUI();
            EditorGUILayout.EndScrollView();
        }
    }
}
