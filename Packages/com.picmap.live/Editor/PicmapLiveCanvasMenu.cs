using System;
using System.IO;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Picmap.Live
{
    /// <summary>The outreach Canvas, to start from: the traces over the top (strain and R, G, B overlaid, the RGB
    /// wavelet picture under them), the player under them, what is running bottom left (the summary, its list of
    /// glitches), the map bottom right with the refit's progress on it. While it is loaded the viewer stays out of
    /// the Game view (PicmapLiveOutreach): the map is in its panel. Every part is an ordinary UI object: move,
    /// resize, remove or regroup them (the wavelet panel is in Add Component > Picmap too).</summary>
    public static class PicmapLiveCanvasMenu
    {
        /// <summary>How the panels are laid out: the traces across the top (Wide), or in columns (Columns: on the
        /// left the time panels stacked on one time axis - traces, reference, player - and on the right the map
        /// over the score).</summary>
        public enum Layout { Wide, Columns }

        /// <summary>Picmap > Live > Outreach Scene: the Canvas in a scene of its own, saved beside the map's and
        /// opened with it; the map's scene keeps the map only.</summary>
        [MenuItem("Picmap/Live/Outreach Scene", false, 91)]
        public static void OutreachScene() { OutreachScene(Layout.Wide); }

        /// <summary>Picmap > Live > Outreach Scene, Columns: the same in columns - on the left the traces, the
        /// reference under them on the same time axis, the player; on the right the map being made over the score.</summary>
        [MenuItem("Picmap/Live/Outreach Scene, Columns", false, 91)]
        public static void OutreachColumns() { OutreachScene(Layout.Columns); }

        public static void OutreachScene(Layout layout)
        {
            Scene map = SceneManager.GetActiveScene();
            if (string.IsNullOrEmpty(map.path))
            {
                EditorUtility.DisplayDialog("Picmap Live", "Save the map's scene first: the outreach scene is saved beside it.", "OK");
                return;
            }
            Scene outreach = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            SceneManager.SetActiveScene(outreach);
            GameObject root = Make(layout);
            root.GetComponent<PicmapLiveOutreach>().mapScene = map.name;
            string path = AssetDatabase.GenerateUniqueAssetPath(Path.Combine(Path.GetDirectoryName(map.path), map.name + " Outreach.unity").Replace('\\', '/'));
            EditorSceneManager.SaveScene(outreach, path);
            SceneManager.SetActiveScene(map);
            Selection.activeGameObject = root;
            Debug.Log("Picmap Live: " + path + " made and opened beside " + map.name + ". Unload it (or close it) to have the map in the Game view again; for a build, list both scenes in the Build Profiles, the outreach one first.");
        }

        /// <summary>Picmap > Live > Canvas Panels: the same Canvas, in the scene open now.</summary>
        [MenuItem("Picmap/Live/Canvas Panels", false, 92)]
        public static void CanvasHere() { Selection.activeGameObject = Make(); }

        /// <summary>Picmap > Live > Workspace: the editor set for working on the map - the Picmap window on its
        /// Streams tab, the Live windows docked together, and in the Scene view the player and the legend as
        /// overlays (settings and controls only: the plots are in windows).</summary>
        [MenuItem("Picmap/Live/Workspace", false, 89)]
        public static void Workspace()
        {
            PicmapLiveMenu.All();
            PicmapMainWindow.Open("Streams");
            SceneView sv = SceneView.lastActiveSceneView;
            if (sv == null) return;
            foreach (string id in new[] { "picmap-live-player", "picmap-legend" })
                if (sv.TryGetOverlay(id, out Overlay o)) { o.displayed = true; o.collapsed = false; }
            sv.Focus();
        }

        /// <summary>The Canvas, its panels laid out, in the active scene; its root.</summary>
        public static GameObject Make(Layout layout = Layout.Wide)
        {
            GameObject root = new GameObject("Picmap Live Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster), typeof(PicmapLiveOutreach));
            Undo.RegisterCreatedObjectUndo(root, "Picmap Live Canvas");
            Canvas c = root.GetComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay;
            c.sortingOrder = 10;
            CanvasScaler scaler = root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            RectTransform map = Child(root.transform, "Map");
            if (layout == Layout.Columns)
            {
                // left, on one time axis: the traces (series, then the wavelet picture), the reference under them,
                // the player at the foot; right: the map being made, the score under it
                Place(Panel<PicmapLiveTracesPanel>(root.transform, "Traces"), new Vector2(0f, 0.42f), new Vector2(0.6f, 1f));
                Place(Panel<PicmapLiveReferencePanel>(root.transform, "Reference"), new Vector2(0f, 0.07f), new Vector2(0.6f, 0.42f));
                Place(Panel<PicmapLivePlayerPanel>(root.transform, "Player"), new Vector2(0f, 0f), new Vector2(0.6f, 0.07f));
                Place(map, new Vector2(0.6f, 0.34f), new Vector2(1f, 1f));
                Place(Panel<PicmapLiveScorePanel>(root.transform, "Score"), new Vector2(0.6f, 0f), new Vector2(1f, 0.34f));
            }
            else
            {
                // top: the traces; under them the player; at the bottom what is running (left) and the map (right)
                Place(Panel<PicmapLiveTracesPanel>(root.transform, "Traces"), new Vector2(0f, 0.47f), new Vector2(1f, 1f));
                Place(Panel<PicmapLivePlayerPanel>(root.transform, "Player"), new Vector2(0f, 0.41f), new Vector2(1f, 0.47f));
                Place(Panel<PicmapLiveSummaryPanel>(root.transform, "Summary"), new Vector2(0f, 0f), new Vector2(0.5f, 0.41f));
                Place(map, new Vector2(0.5f, 0f), new Vector2(1f, 0.41f));
            }
            map.gameObject.AddComponent<RawImage>();
            map.gameObject.AddComponent<PicmapMapPanel>();
            // the screen behind the panels: the map's background, drawn by a camera that sees nothing else
            PicmapViewer viewer = PicmapViewer.Showing;
            Camera ground = new GameObject("Background", typeof(Camera)).GetComponent<Camera>();
            ground.transform.SetParent(root.transform, false);
            ground.clearFlags = CameraClearFlags.SolidColor;
            ground.backgroundColor = viewer != null ? viewer.background : Color.black;
            ground.cullingMask = 0;
            ground.depth = -100;

            // presses reach the panels in Play mode and in a build through an EventSystem (one in this scene)
            bool has = false;
            foreach (GameObject g in root.scene.GetRootGameObjects()) if (g.GetComponentInChildren<EventSystem>(true) != null) has = true;
            if (!has)
            {
                GameObject es = new GameObject("EventSystem", typeof(EventSystem));
                Type module = Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem") ?? typeof(StandaloneInputModule);
                es.AddComponent(module);
                Undo.RegisterCreatedObjectUndo(es, "Picmap Live Canvas");
            }
            return root;
        }

        static RectTransform Child(Transform parent, string name)
        {
            GameObject o = new GameObject(name, typeof(RectTransform));
            o.layer = LayerMask.NameToLayer("UI");
            o.transform.SetParent(parent, false);
            return (RectTransform)o.transform;
        }

        static RectTransform Panel<T>(Transform parent, string name) where T : PicmapLiveCanvasPanel
        {
            RectTransform r = Child(parent, name);
            r.gameObject.AddComponent<RawImage>();
            r.gameObject.AddComponent<T>();
            return r;
        }

        // a part of the screen, from anchor to anchor, with a margin of 6 units all round
        static void Place(RectTransform r, Vector2 from, Vector2 to)
        {
            r.anchorMin = from;
            r.anchorMax = to;
            r.offsetMin = new Vector2(6f, 6f);
            r.offsetMax = new Vector2(-6f, -6f);
        }
    }
}
