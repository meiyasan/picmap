using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Picmap
{
    [InitializeOnLoad]
    static class PicmapSelection
    {
        static PicmapSelection()
        {
            // A click on the map in a Scene view selects the viewer. The Picmap window is opened from the menu (the
            // Picmap menu, Window > Picmap) or from its Inspector, not by that click; one already open follows it.
            PicmapViewer.SelectedInScene += v => PicmapMainWindow.RepaintAll();
        }
    }

    /// <summary>
    /// Picmap > Map: the Picmap window (the map is always in it, beside its tabs). The window called so before is
    /// one of its former windows: in a saved layout it gives way to the Picmap window.
    /// </summary>
    public class PicmapWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return null; } }

        [MenuItem("Picmap/Map", false, 20)]
        public static void Open() { PicmapMainWindow.Open(null); }

        /// <summary>The viewer the window shows: the scene's - the one showing its map (the selected one, else the
        /// first open) -, else the Picmap window's own (PicmapOwnViewer) once the window has made it; null when there
        /// is neither.</summary>
        public static PicmapViewer Current(PicmapViewer was)
        {
            PicmapViewer shown = PicmapViewer.Showing;
            if (shown != null) return shown;
            if (was != null && !was.Offstage) return was;
            PicmapViewer inScene = PicmapOwnViewer.InScenes();
            return inScene != null ? inScene : PicmapOwnViewer.Get(false);
        }

        /// <summary>Shows the Picmap window without taking the keyboard from the view being worked in.</summary>
        public static void ShowBeside()
        {
            PicmapMainWindow w = GetWindow<PicmapMainWindow>("Picmap", false);
            w.Repaint();
        }
    }

    // the viewer's panels had windows of their own: now tabs of the Picmap window

    public class PicmapSettingsWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Display"; } }
        [MenuItem("Picmap/Settings", false, 40)]
        public static void Open() { PicmapMainWindow.Open("Display"); }
    }

    public class PicmapLegendWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Legend"; } }
        [MenuItem("Picmap/Legend", false, 41)]
        public static void Open() { PicmapMainWindow.Open("Legend"); }
    }

    public class PicmapSelectionWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Selection"; } }
        [MenuItem("Picmap/Selection and Collections", false, 42)]
        public static void Open() { PicmapMainWindow.Open("Selection"); }
    }

    public class PicmapItemWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Item"; } }
        [MenuItem("Picmap/Item", false, 43)]
        public static void Open() { PicmapMainWindow.Open("Item"); }
    }

    public class PicmapStripWindow : PicmapFormerWindow
    {
        protected override string Tab { get { return "Strip"; } }
        [MenuItem("Picmap/Strip (Selection in a Row)", false, 44)]
        public static void Open() { PicmapMainWindow.Open("Strip"); }
    }

    /// <summary>
    /// The Picmap window's own viewer: Picmap with no viewer in the scene. While the open scenes have none, the
    /// window shows a viewer of its own, on a hidden object that is in no scene (never saved with one, kept when
    /// another is opened) and drawn only in the window (PicmapViewer.Offstage). What it is set to - the dataset, the
    /// mapping, the display, and the components added on it (Picmap Live) - is kept in the project's Library
    /// (PicmapWindowViewer.json), so it comes back the next time. Waking after the window showed a scene's viewer, it
    /// takes what that one was set to; the very first time, with none, it shows the first dataset the project shares
    /// in share/. A scene with a viewer of its own puts it to rest: the window shows the scene's.
    /// </summary>
    [InitializeOnLoad]
    public static class PicmapOwnViewer
    {
        const string Name = "Picmap (the Picmap window's own viewer)";
        static PicmapViewer own;

        static string StateFile { get { return Path.Combine(Path.GetDirectoryName(Application.dataPath), "Library", "PicmapWindowViewer.json"); } }

        // The last scene viewer the window showed, as it was set (its dataset, mapping, display): the window's own
        // viewer takes it when it next wakes, so that leaving a scene for one with no viewer goes on showing the same
        // map (Main's supervised UMAP, say), not the dataset's first one. Kept in the Library till it is taken.
        static string SceneFile { get { return Path.Combine(Path.GetDirectoryName(Application.dataPath), "Library", "PicmapWindowViewer.scene.json"); } }
        static string sceneJson;
        static double nextSaw;

        /// <summary>The window shows the scene's viewer `v`: what it is set to is noted (twice a second at most) for
        /// the window's own viewer, which takes it when it next wakes.</summary>
        public static void SawScene(PicmapViewer v)
        {
            if (v == null || v.Offstage || EditorApplication.timeSinceStartup < nextSaw) return;
            nextSaw = EditorApplication.timeSinceStartup + 0.5;
            string json = EditorJsonUtility.ToJson(v);
            if (json == sceneJson) return;
            sceneJson = json;
            try { File.WriteAllText(SceneFile, json); } catch (Exception) { }
        }

        // the scene viewer's settings, when there are some not yet taken, onto `v` (not enabled at that moment)
        static bool TakeScene(PicmapViewer v)
        {
            string json = sceneJson;
            try { if (json == null && File.Exists(SceneFile)) json = File.ReadAllText(SceneFile); } catch (Exception) { }
            if (string.IsNullOrEmpty(json)) return false;
            try { EditorJsonUtility.FromJsonOverwrite(json, v); }
            catch (Exception e) { Debug.LogWarning("Picmap: the scene viewer's settings could not be taken: " + e.Message); return false; }
            finally
            {
                sceneJson = null;
                try { File.Delete(SceneFile); } catch (Exception) { }
            }
            v.Offstage = true;
            return true;
        }

        [Serializable] class Saved { public List<Part> parts = new List<Part>(); }
        [Serializable] class Part { public string type; public string json; }

        static PicmapOwnViewer()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            AssemblyReloadEvents.beforeAssemblyReload += Save;
            EditorApplication.quitting += Save;
        }

        /// <summary>A viewer of the open scenes (enabled or not), else null.</summary>
        public static PicmapViewer InScenes()
        {
            foreach (PicmapViewer v in UnityEngine.Object.FindObjectsByType<PicmapViewer>(FindObjectsSortMode.None))
                if (v != null && !v.Offstage && v.gameObject.scene.IsValid()) return v;
            return null;
        }

        /// <summary>The window's own viewer, woken if it rested; made (`make`) when there is none yet.</summary>
        public static PicmapViewer Get(bool make)
        {
            if (own == null) own = Find();
            if (own == null && make) own = Make();
            if (own != null && !own.gameObject.activeSelf)
            {
                TakeScene(own);                                  // asleep: it wakes showing what the scene showed
                own.gameObject.SetActive(true);
            }
            return own;
        }

        /// <summary>Whether `v` is the window's own viewer.</summary>
        public static bool Is(PicmapViewer v) { return v != null && v.Offstage; }

        /// <summary>The window's own viewer put to rest (kept, not drawn): the scene has a viewer.</summary>
        public static void Rest()
        {
            if (own == null) own = Find();
            if (own == null || !own.gameObject.activeSelf) return;
            Save();
            own.gameObject.SetActive(false);
        }

        // one left from before a script reload (the object outlives it; this class's reference does not)
        static PicmapViewer Find()
        {
            foreach (PicmapViewer v in Resources.FindObjectsOfTypeAll<PicmapViewer>())
                if (v != null && v.Offstage && !EditorUtility.IsPersistent(v)) return v;
            return null;
        }

        static PicmapViewer Make()
        {
            var go = new GameObject(Name) { hideFlags = HideFlags.HideAndDontSave };
            go.SetActive(false);                                 // set up before it wakes: never drawn in a view
            go.transform.position = new Vector3(0f, -100000f, 0f);   // far from anything a Scene view looks at
            PicmapViewer v = go.AddComponent<PicmapViewer>();
            bool restored = false;
            try
            {
                if (File.Exists(StateFile))
                {
                    Saved saved = JsonUtility.FromJson<Saved>(File.ReadAllText(StateFile));
                    foreach (Part part in saved != null ? saved.parts : new List<Part>())
                    {
                        Type t = Type.GetType(part.type);
                        if (t == null || !typeof(MonoBehaviour).IsAssignableFrom(t)) continue;      // a package taken out since
                        Component c = t == typeof(PicmapViewer) ? v : go.GetComponent(t) ?? go.AddComponent(t);
                        EditorJsonUtility.FromJsonOverwrite(part.json, c);
                        restored |= c == v;
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("Picmap: the Picmap window's viewer could not be set as it was: " + e.Message); }
            restored |= TakeScene(v);
            if (!restored && PicmapPack.SharedDataset(out string folder)) { v.dataRoot = PicmapPack.OpenedFolder; v.dataset = folder; }
            v.Offstage = true;
            go.SetActive(true);
            return v;
        }

        /// <summary>What the window's own viewer is set to, kept in the Library for the next time.</summary>
        public static void Save()
        {
            if (own == null) own = Find();
            if (own == null) return;
            try
            {
                var saved = new Saved();
                foreach (MonoBehaviour c in own.GetComponents<MonoBehaviour>())
                    if (c != null) saved.parts.Add(new Part { type = c.GetType().AssemblyQualifiedName, json = EditorJsonUtility.ToJson(c) });
                File.WriteAllText(StateFile, JsonUtility.ToJson(saved));
            }
            catch (Exception e) { Debug.LogWarning("Picmap: the Picmap window's viewer could not be kept: " + e.Message); }
        }
    }
}
