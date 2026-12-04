using System.Collections.Generic;
using System.IO;
using RootView.Rendering;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// Files dropped on a Scene view from the Finder: a detector's geometry, a field map, the magnets
    /// of its description, a file of events (simulated or reconstructed). Each is taken for what it is
    /// and shown at once — no window to find, no path to type.
    ///
    /// In a scene of an experiment (<see cref="ExperimentScene"/>) the files are the scene's own. One
    /// that has the name the scene expects is put where the scene expects it (under var/, which is
    /// this machine's and comes with no checkout: a scene opened on a new machine shows nothing until
    /// its files are there); one of another name is used where it lies, and the scene is told. Which
    /// files the scene has and which it lacks is said, with a button to choose each, in the ROOT
    /// band's Settings panel and in the experiment's Inspector: nothing is drawn over the detector.
    ///
    /// In any other scene a dropped file is opened as the menus would open it.
    /// </summary>
    [InitializeOnLoad]
    public static class FileDrop
    {
        /// <summary>What a file is for. <see cref="RootFile"/>: a .root file whose name does not say whether it is geometry or events.</summary>
        public enum Role { None, Geometry, FieldMap, Magnets, Events, RootFile }

        static FileDrop()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            SceneView.duringSceneGui -= OnSceneGui;
            SceneView.duringSceneGui += OnSceneGui;
        }

        // ---- what a file is ------------------------------------------------------------------------

        /// <summary>
        /// What a file is for, by its name: the role of the file of that name the scene expects (the
        /// four may be null: no experiment), else by its extension, and for a .root file by the words
        /// event files and geometry files are named with.
        /// </summary>
        public static Role RoleOf(string path, string geometryFile, string mapPath, string magnetsFile, string eventFile)
        {
            if (string.IsNullOrEmpty(path)) return Role.None;
            string name = Path.GetFileName(path);
            if (SameName(name, geometryFile)) return Role.Geometry;
            if (SameName(name, mapPath)) return Role.FieldMap;
            if (SameName(name, magnetsFile)) return Role.Magnets;
            if (SameName(name, eventFile)) return Role.Events;
            string lower = name.ToLowerInvariant();
            if (lower.EndsWith(".gdml")) return Role.Geometry;
            if (lower.EndsWith(".json")) return Role.Magnets;
            if (lower.EndsWith(".txt") || lower.EndsWith(".dat") || lower.EndsWith(".csv") || lower.EndsWith(".table") || lower.EndsWith(".bmap")) return Role.FieldMap;
            if (!lower.EndsWith(".root")) return Role.None;
            foreach (string word in new[] { "edm4", "recon", "podio", "events", "dst", ".sim.", "_sim", "hepmc" })
                if (lower.Contains(word)) return Role.Events;
            foreach (string word in new[] { "geo", "detector", "tgeo", "gdml" })
                if (lower.Contains(word)) return Role.Geometry;
            return Role.RootFile;
        }

        private static Role RoleOf(string path, ExperimentScene experiment)
            => experiment == null ? RoleOf(path, null, null, null, null) : RoleOf(path, experiment.GeometryFile, experiment.MapPath, experiment.MagnetsFile, experiment.EventFile);

        private static bool SameName(string name, string expected)
            => !string.IsNullOrEmpty(expected) && string.Equals(name, Path.GetFileName(expected), System.StringComparison.OrdinalIgnoreCase);

        private static string Said(Role role) => role == Role.Geometry ? "Geometry" : role == Role.FieldMap ? "Field map" : role == Role.Magnets ? "Magnets" : "Events";

        private static string Expected(ExperimentScene experiment, Role role)
            => role == Role.Geometry ? experiment.GeometryFile : role == Role.FieldMap ? experiment.MapPath : role == Role.Magnets ? experiment.MagnetsFile : experiment.EventFile;

        /// <summary>The files the active experiment scene names that are not on this machine: what each is for, and where it is looked for.</summary>
        public static List<(Role Role, string Path)> Missing()
        {
            var missing = new List<(Role, string)>();
            ExperimentScene experiment = ExperimentScene.OfActiveScene();
            if (experiment == null) return missing;
            foreach (Role role in new[] { Role.Geometry, Role.FieldMap, Role.Magnets, Role.Events })
            {
                string expected = Expected(experiment, role);
                if (string.IsNullOrEmpty(expected)) continue;
                if (role == Role.FieldMap && experiment.Field != ExperimentScene.FieldKind.Map) continue;
                string full = ExperimentScene.Absolute(expected);
                if (!File.Exists(full)) missing.Add((role, full));
            }
            return missing;
        }

        // ---- the Scene view ------------------------------------------------------------------------

        // Files of the Finder's (not assets of the project being dragged about) that are something to us.
        private static bool Ours(string[] paths)
        {
            if (paths == null || paths.Length == 0) return false;
            ExperimentScene experiment = ExperimentScene.OfActiveScene();
            string project = Toolchain.ProjectDirectory + Path.DirectorySeparatorChar;
            foreach (string path in paths)
            {
                if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path) || !File.Exists(path)) continue;
                if (path.StartsWith(project + "Assets", System.StringComparison.Ordinal) || path.StartsWith(project + "Packages", System.StringComparison.Ordinal)) continue;
                if (RoleOf(path, experiment) != Role.None) return true;
            }
            return false;
        }

        private static void OnSceneGui(SceneView view)
        {
            Event current = Event.current;
            if ((current.type != EventType.DragUpdated && current.type != EventType.DragPerform) || !Ours(DragAndDrop.paths)) return;
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                string[] dropped = (string[])DragAndDrop.paths.Clone();
                // Not in the middle of the view's drawing: dialogs and progress bars come up.
                EditorApplication.delayCall += () => Take(dropped);
            }
            current.Use();
        }

        // ---- the scene's files, as rows: the Settings panel's and the experiment's Inspector's ------

        /// <summary>
        /// The files of the active scene's experiment, a row each: what it is for, its name, whether it
        /// is there, and a button to choose it. Nothing of this is drawn over the detector.
        /// </summary>
        public static void FilesGUI()
        {
            ExperimentScene experiment = ExperimentScene.OfActiveScene();
            if (experiment == null)
            {
                GUILayout.Label("This scene is not an experiment's. A geometry, a field map or a file of events dropped on the view from the Finder is opened as the menus open it.", EditorStyles.wordWrappedMiniLabel);
            }
            else
            {
                GUILayout.Label("The scene's files", EditorStyles.boldLabel);
                Role chosen = Role.None;
                bool anyMissing = false;
                foreach (Role role in new[] { Role.Geometry, Role.FieldMap, Role.Magnets, Role.Events })
                {
                    string expected = Expected(experiment, role);
                    if (string.IsNullOrEmpty(expected)) continue;
                    string full = ExperimentScene.Absolute(expected);
                    bool there = File.Exists(full);
                    anyMissing |= !there;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label(Said(role), GUILayout.Width(66));
                        Color was = GUI.contentColor;
                        if (!there) GUI.contentColor = new Color(1f, 0.72f, 0.3f);
                        GUILayout.Label(new GUIContent(Path.GetFileName(full), (there ? "At " : "Not on this computer. Looked for at ") + full), EditorStyles.miniLabel, GUILayout.MinWidth(60), GUILayout.Height(18));
                        GUI.contentColor = was;
                        GUILayout.FlexibleSpace();
                        if (!there) GUILayout.Label("missing", EditorStyles.miniLabel, GUILayout.Width(44));
                        if (GUILayout.Button("Choose…", EditorStyles.miniButton, GUILayout.Width(66))) chosen = role;
                    }
                }
                GUILayout.Label(anyMissing
                    ? "Drop the missing ones anywhere on the Scene view, from the Finder, all at once or one by one."
                    : "Another file dropped on the Scene view, from the Finder, takes the place of the one it is.", EditorStyles.wordWrappedMiniLabel);
                if (chosen != Role.None)
                {
                    Role role = chosen;
                    string title = Said(role);
                    EditorApplication.delayCall += () =>
                    {
                        string picked = EditorUtility.OpenFilePanel(title, string.Empty, string.Empty);
                        if (!string.IsNullOrEmpty(picked)) Take(picked, role);
                        SceneView.RepaintAll();
                    };
                }
            }
            if (Toolchain.BridgeIsBuilt) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("Geometry and events are read by ROOT, through a bridge that is not built yet.", EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("Build it", EditorStyles.miniButton, GUILayout.Width(66)))
                    EditorApplication.delayCall += () => EditorApplication.ExecuteMenuItem("ROOT/Toolchain/Build Bridge");
            }
        }

        // ---- taking files --------------------------------------------------------------------------

        /// <summary>Takes files for what their names say they are, asking about a .root file that does not say.</summary>
        public static void Take(string[] paths)
        {
            ExperimentScene experiment = ExperimentScene.OfActiveScene();
            // Geometry first: the field and the events are drawn on it.
            var ordered = new List<(Role Role, string Path)>();
            foreach (string path in paths)
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
                Role role = RoleOf(path, experiment);
                if (role == Role.RootFile)
                {
                    int answer = EditorUtility.DisplayDialogComplex(Path.GetFileName(path), "What is this ROOT file?", "The detector's geometry", "Neither", "Events (simulated or reconstructed)");
                    role = answer == 0 ? Role.Geometry : answer == 2 ? Role.Events : Role.None;
                }
                if (role != Role.None) ordered.Add((role, path));
            }
            ordered.Sort((a, b) => a.Role.CompareTo(b.Role));
            foreach ((Role role, string path) in ordered) Take(path, role);
            SceneView.RepaintAll();
        }

        /// <summary>Takes one file as the geometry, the field map, the magnets or the events, and shows it.</summary>
        public static void Take(string path, Role role)
        {
            if (role == Role.None || role == Role.RootFile || string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            ExperimentScene experiment = ExperimentScene.OfActiveScene();
            string file = Path.GetFullPath(path);
            if (experiment != null)
            {
                file = Keep(experiment, role, file);
                if (file == null) return;
            }
            bool needsBridge = role == Role.Geometry || role == Role.Events;
            if (needsBridge && !Toolchain.BridgeIsBuilt)
            {
                Debug.LogWarning($"RootView: {Path.GetFileName(file)} is in place, and will be read once the bridge to ROOT is built (ROOT > Toolchain > Build Bridge).");
                return;
            }
            switch (role)
            {
                case Role.Geometry:
                    if (experiment != null) ExperimentScenes.EnsureGeometry(() => false); // read again, whatever is shown
                    else DetectorImport.OpenWithProgress(file);
                    break;
                case Role.FieldMap:
                    if (experiment != null) ExperimentScenes.ApplyField();
                    else FieldTools.UseMap(file);
                    if (!string.IsNullOrEmpty(FieldTools.Problem)) Debug.LogWarning("RootView: " + FieldTools.Problem);
                    break;
                case Role.Magnets:
                    if (experiment != null) ExperimentScenes.ApplyField();
                    else FieldTools.UseMagnets(file);
                    break;
                case Role.Events:
                    EditorUtility.DisplayProgressBar("RootView", "Reading events with ROOT…", 0.5f);
                    try
                    {
                        PodioTools.Choose(file);
                        if (PodioTools.Holds != null) PodioTools.Read(0, Mathf.Max(1, experiment != null ? experiment.EventsToRead : 10));
                        else Debug.LogWarning("RootView: " + PodioTools.Status);
                    }
                    finally
                    {
                        EditorUtility.ClearProgressBar();
                    }
                    break;
            }
        }

        // A file as an experiment scene's own: put where the scene expects one of that name, else used
        // where it is with the scene told. The path the scene now reads; null if it was not taken.
        private static string Keep(ExperimentScene experiment, Role role, string file)
        {
            string expected = Expected(experiment, role);
            if (SameName(Path.GetFileName(file), expected))
            {
                string destination = Path.GetFullPath(ExperimentScene.Absolute(expected));
                if (destination == file) return file;
                if (File.Exists(destination) && !EditorUtility.DisplayDialog("Replace " + Path.GetFileName(destination) + "?", "There is one already at\n" + destination, "Replace", "Keep it")) return null;
                EditorUtility.DisplayProgressBar("RootView", "Copying " + Path.GetFileName(file) + "…", 0.5f);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    if (File.Exists(destination)) File.Delete(destination);
                    Copy(file, destination);
                    // Dated now: a copy keeps the date of what it is a copy of, and what was read from the
                    // file before (the geometry's bundle) is read again only if the file is the newer.
                    File.SetLastWriteTimeUtc(destination, System.DateTime.UtcNow);
                }
                catch (System.Exception failure)
                {
                    Debug.LogError($"RootView: {Path.GetFileName(file)} could not be put at {destination}: {failure.Message}");
                    return null;
                }
                finally
                {
                    EditorUtility.ClearProgressBar();
                }
                return destination;
            }
            // Another name: the scene reads it where it lies. Undone like any change to the scene, kept when the scene is saved.
            Undo.RecordObject(experiment, "Use " + Path.GetFileName(file));
            if (role == Role.Geometry) experiment.GeometryFile = file;
            else if (role == Role.FieldMap) { experiment.MapPath = file; experiment.Field = ExperimentScene.FieldKind.Map; }
            else if (role == Role.Magnets) experiment.MagnetsFile = file;
            else experiment.EventFile = file;
            EditorUtility.SetDirty(experiment);
            EditorSceneManager.MarkSceneDirty(experiment.gameObject.scene);
            return file;
        }

        // On a Mac's own disk a copy is a clone: made at once, and taking no room until one of the two changes.
        private static void Copy(string from, string to)
        {
            if (Application.platform == RuntimePlatform.OSXEditor)
            {
                var start = new System.Diagnostics.ProcessStartInfo("/bin/cp") { UseShellExecute = false, CreateNoWindow = true };
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add(from);
                start.ArgumentList.Add(to);
                using (System.Diagnostics.Process copying = System.Diagnostics.Process.Start(start))
                {
                    copying.WaitForExit();
                    if (copying.ExitCode == 0 && File.Exists(to)) return;
                }
            }
            File.Copy(from, to, true);
        }
    }

    /// <summary>An experiment's Inspector: its settings as ever, and under them its files, there or not, each to choose.</summary>
    [CustomEditor(typeof(ExperimentScene))]
    internal sealed class ExperimentSceneEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            if (target != ExperimentScene.OfActiveScene()) return;
            EditorGUILayout.Space();
            FileDrop.FilesGUI();
        }
    }
}
