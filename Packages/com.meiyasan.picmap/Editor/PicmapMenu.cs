using System.IO;
using UnityEditor;
using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// The Picmap menu in the editor's menu bar: everything of Picmap in one place - a viewer for the scene, a new
    /// dataset, the map and its tool windows, the viewer and its Writer, the data. (GameObject > Picmap Viewer
    /// also adds the viewer, where Unity's own objects are added.)
    /// </summary>
    public static class PicmapMenu
    {
        /// <summary>Adds the viewer, with its Writer, to the open scene; one already there is selected instead (two
        /// would draw over each other).</summary>
        [MenuItem("Picmap/Add Viewer to the Scene", false, 0)]
        [MenuItem("GameObject/Picmap Viewer", false, 10)]
        public static void Create()
        {
            PicmapViewer there = Object.FindFirstObjectByType<PicmapViewer>(FindObjectsInactive.Include);
            if (there != null)
            {
                Selection.activeGameObject = there.gameObject;
                EditorGUIUtility.PingObject(there.gameObject);
                return;
            }
            var go = new GameObject("Picmap Viewer");
            go.AddComponent<PicmapViewer>();
            go.AddComponent<PicmapWriter>();
            Undo.RegisterCreatedObjectUndo(go, "Create Picmap Viewer");
            Selection.activeGameObject = go;
        }

        static PicmapViewer Viewer { get { return PicmapWindow.Current(null); } }

        /// <summary>The scene's viewer, selected: its Inspector shows it with its Writer (the mappings).</summary>
        [MenuItem("Picmap/Select the Viewer (Inspector, Writer)", false, 60)]
        static void SelectViewer()
        {
            Selection.activeGameObject = Viewer.gameObject;
            EditorGUIUtility.PingObject(Viewer.gameObject);
        }

        [MenuItem("Picmap/Reload Data", false, 61)]
        static void ReloadData() { Viewer.Reload(); }

        [MenuItem("Picmap/Select the Viewer (Inspector, Writer)", true)]
        [MenuItem("Picmap/Reload Data", true)]
        static bool HasViewer() { return Viewer != null; }

        /// <summary>The folder holding index.json and the datasets, in the Finder.</summary>
        [MenuItem("Picmap/Show the Data Folder", false, 62)]
        static void ShowDataFolder()
        {
            PicmapViewer v = Viewer;
            string root = v != null && !string.IsNullOrEmpty(v.dataRoot) && !v.dataRoot.Contains("://") ? v.dataRoot : Path.Combine(Application.streamingAssetsPath, "Picmap");
            string index = Path.Combine(root, "index.json");
            EditorUtility.RevealInFinder(File.Exists(index) ? index : root);
        }

        [MenuItem("Picmap/Read Me", false, 63)]
        static void ReadMe()
        {
            string readme = Path.GetFullPath("Packages/com.meiyasan.picmap/README.md");
            if (File.Exists(readme)) EditorUtility.OpenWithDefaultApp(readme);
        }
    }
}
