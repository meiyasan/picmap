using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Picmap
{
    /// <summary>
    /// A .picmap dragged from the Finder or the Explorer onto the Game view is opened in the scene's Picmap Viewer,
    /// as on the Picmap window or the Inspector, in Play or not (in the editor only: a player has no drop). The Game
    /// view draws with IMGUI and hands no drag to the scene's OnGUI, so its drag events are taken on its UI Toolkit
    /// root, before the view's own drawing sees them.
    /// </summary>
    [InitializeOnLoad]
    static class PicmapGameViewDrop
    {
        const string Hooked = "picmap-drop";
        static readonly Type gameView = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView");
        static double next;

        static PicmapGameViewDrop()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess() || gameView == null) return;
            EditorApplication.update += Hook;
        }

        // every Game view open, once (they come and go: looked for again twice a second)
        static void Hook()
        {
            if (EditorApplication.timeSinceStartup < next) return;
            next = EditorApplication.timeSinceStartup + 0.5;
            foreach (EditorWindow w in Resources.FindObjectsOfTypeAll(gameView).OfType<EditorWindow>())
            {
                VisualElement root = w.rootVisualElement;
                if (root == null || root.ClassListContains(Hooked)) continue;
                root.AddToClassList(Hooked);
                root.RegisterCallback<DragUpdatedEvent>(e => { if (Pack() != null) { DragAndDrop.visualMode = DragAndDropVisualMode.Copy; e.StopPropagation(); } }, TrickleDown.TrickleDown);
                root.RegisterCallback<DragPerformEvent>(e =>
                {
                    string pack = Pack();
                    if (pack == null) return;
                    DragAndDrop.AcceptDrag();
                    e.StopPropagation();
                    string full = Path.GetFullPath(pack);
                    EditorApplication.delayCall += () => PicmapPack.Open(full, PicmapWindow.Current(null));
                }, TrickleDown.TrickleDown);
            }
        }

        static string Pack() { return DragAndDrop.paths != null ? DragAndDrop.paths.FirstOrDefault(PicmapPack.IsPack) : null; }
    }
}
