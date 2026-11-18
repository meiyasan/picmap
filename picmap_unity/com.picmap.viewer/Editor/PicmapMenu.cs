using UnityEditor;
using UnityEngine;

namespace Picmap
{
    /// <summary>GameObject > Picmap Viewer: adds the viewer to the open scene.</summary>
    public static class PicmapMenu
    {
        [MenuItem("GameObject/Picmap Viewer", false, 10)]
        public static void Create()
        {
            var go = new GameObject("Picmap Viewer");
            go.AddComponent<PicmapViewer>();
            Undo.RegisterCreatedObjectUndo(go, "Create Picmap Viewer");
            Selection.activeGameObject = go;
        }
    }
}
