using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// Scenes of experiments (<see cref="ExperimentScene"/>): opening one shows its geometry (converted
    /// once and kept in the geometry cache), sets its field and gives it its own list of events (read
    /// from its event file the first time); going back to a scene without one gives back the user's
    /// own — the geometry last opened there, the field as it was, the events as they were. Each
    /// workspace's events are kept in Library/RootView while another is open.
    /// </summary>
    [InitializeOnLoad]
    public static class ExperimentScenes
    {
        public const string Home = "home";

        // Which workspace the editor is in, kept across restarts (the editor reopens the last scene).
        private static string WorkspaceKey => "RootView.Workspace:" + Application.dataPath;
        private static string HomeFieldKey => "RootView.HomeField:" + Application.dataPath;
        private static string HomeEventFileKey => "RootView.HomeEventFile:" + Application.dataPath;
        private static string StagesKey(string workspace) => "RootView.WorkspaceStages:" + Application.dataPath + ":" + workspace;

        public static string Current
        {
            get => EditorPrefs.GetString(WorkspaceKey, Home);
            private set => EditorPrefs.SetString(WorkspaceKey, value);
        }

        static ExperimentScenes()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorSceneManager.sceneOpened += (_, mode) => { if (mode == OpenSceneMode.Single && !EditorApplication.isPlayingOrWillChangePlaymode) Switch(); };
            EditorSceneManager.activeSceneChangedInEditMode += (_, now) =>
            {
                // the test runner's scene has no file: left alone
                if (string.IsNullOrEmpty(now.path) || !now.isLoaded || EditorApplication.isPlayingOrWillChangePlaymode) return;
                Switch();
            };
        }

        /// <summary>The workspace of the active scene: its experiment's name, or <see cref="Home"/>.</summary>
        public static string WorkspaceOfActiveScene()
        {
            ExperimentScene experiment = ExperimentScene.OfActiveScene();
            return experiment == null ? Home : "experiment-" + experiment.Experiment;
        }

        private static string EventsPath(string workspace)
        {
            string safe = string.Join("_", workspace.Split(Path.GetInvalidFileNameChars()));
            return Path.Combine(Toolchain.ProjectDirectory, "Library", "RootView", "workspace-" + safe + ".rve");
        }

        private static string IndexKey(string workspace) => "RootView.WorkspaceIndex:" + Application.dataPath + ":" + workspace;

        /// <summary>Puts the active scene's workspace in place, if it is not already: events and field.</summary>
        public static void Switch()
        {
            string now = WorkspaceOfActiveScene(), was = Current;
            if (now == was) return;
            ExperimentScene experiment = ExperimentScene.OfActiveScene();

            // what the workspace left had: its events, and (the user's own) its field and event file
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(EventsPath(was)));
                EventIO.Save(EventsPath(was), EventPlayer.Events);
                EditorPrefs.SetInt(IndexKey(was), EventPlayer.Index);
                // the stages shown are the workspace's too: an experiment's file of reconstructed objects
                // shows the reconstruction, and the user's own choice comes back with the user's events
                EventFilter stages = EventFilter.Current;
                EditorPrefs.SetString(StagesKey(was), $"{(stages.Generator ? 1 : 0)}{(stages.Simulation ? 1 : 0)}{(stages.Reconstruction ? 1 : 0)}");
            }
            catch (System.Exception failure)
            {
                Debug.LogWarning("RootView: the events of " + was + " could not be kept: " + failure.Message);
            }
            if (was == Home)
            {
                EditorPrefs.SetString(HomeFieldKey, JsonConvert.SerializeObject(FieldTools.Settings));
                EditorPrefs.SetString(HomeEventFileKey, PodioTools.File ?? string.Empty);
            }
            Current = now;

            // the field
            ToolchainSettings.SavedField field = FieldTools.Settings;
            if (experiment == null)
            {
                string home = EditorPrefs.GetString(HomeFieldKey, string.Empty);
                if (home.Length > 0) JsonConvert.PopulateObject(home, field);
            }
            else SetField(experiment, field);
            FieldTools.Apply();

            // the events: the workspace's own, else (an experiment's first time) its event file's
            EventPlayer.Pause();
            EventPlayer.Clear();
            List<Physics.Event> kept = File.Exists(EventsPath(now)) ? EventIO.Load(EventsPath(now)) : new List<Physics.Event>();
            if (kept.Count > 0)
            {
                EventPlayer.Restore(kept, Mathf.Clamp(EditorPrefs.GetInt(IndexKey(now), 0), 0, kept.Count - 1));
                EventPlayer.End();
            }
            string stagesShown = EditorPrefs.GetString(StagesKey(now), string.Empty);
            if (stagesShown.Length == 3)
            {
                EventFilter.Current.Generator = stagesShown[0] == '1';
                EventFilter.Current.Simulation = stagesShown[1] == '1';
                EventFilter.Current.Reconstruction = stagesShown[2] == '1';
                EventFilter.NotifyChanged();
            }
            else if (kept.Count > 0) PodioTools.ShowStagesHeld(kept);
            if (experiment == null)
            {
                string file = EditorPrefs.GetString(HomeEventFileKey, string.Empty);
                if (file != (PodioTools.File ?? string.Empty)) PodioTools.Choose(file);
            }
            else
            {
                string file = ExperimentScene.Absolute(experiment.EventFile);
                if (!string.IsNullOrEmpty(file) && File.Exists(file))
                {
                    PodioTools.Choose(file);
                    if (kept.Count == 0 && PodioTools.Holds != null) PodioTools.Read(0, Mathf.Max(1, experiment.EventsToRead));
                }
            }
            // each experiment its own plots (a plot that adds up adds up that experiment's events)
            PlotTools.SwitchWorkspace(was, now);
            SceneView.RepaintAll();
        }

        // The field as an experiment's scene says it.
        private static void SetField(ExperimentScene experiment, ToolchainSettings.SavedField field)
        {
            field.Source = experiment.Field == ExperimentScene.FieldKind.Map ? FieldSource.Map : experiment.Field == ExperimentScene.FieldKind.Uniform ? FieldSource.Uniform : FieldSource.None;
            field.Tesla = experiment.Tesla;
            field.Limited = experiment.Limited;
            field.RadiusCm = experiment.RadiusCm;
            field.HalfLengthCm = experiment.HalfLengthCm;
            field.MapPath = ExperimentScene.Absolute(experiment.MapPath);
            field.Scale = 1;
            // the scene's own magnets, if its description has any; another experiment's are not this one's
            field.MagnetsPath = string.IsNullOrEmpty(experiment.MagnetsFile) ? null : ExperimentScene.Absolute(experiment.MagnetsFile);
            field.Magnets = field.MagnetsPath != null && experiment.MagnetsInField;
            field.ShowMagnets = false;
            if (field.FurtherMaps != null) field.FurtherMaps.Clear();
        }

        /// <summary>The active experiment scene's field read again: after one of its files has arrived, or been pointed elsewhere.</summary>
        public static void ApplyField()
        {
            ExperimentScene experiment = ExperimentScene.OfActiveScene();
            if (experiment == null) return;
            SetField(experiment, FieldTools.Settings);
            FieldTools.Apply();
            SceneView.RepaintAll();
        }

        /// <summary>
        /// Shows the active experiment scene's geometry (converting it the first time); true if the
        /// active scene is an experiment's, whether or not it could.
        /// </summary>
        public static bool EnsureGeometry(System.Func<bool> anyDetector)
        {
            ExperimentScene experiment = ExperimentScene.OfActiveScene();
            if (experiment == null) return false;
            if (anyDetector()) return true;
            string source = ExperimentScene.Absolute(experiment.GeometryFile);
            if (string.IsNullOrEmpty(source) || !File.Exists(source))
            {
                Debug.LogWarning($"RootView: the {experiment.Experiment} scene's geometry file is not there: {source}");
                return true;
            }
            GeometryUnits.Set(source, experiment.GeometryUnit);
            string bundle = DetectorImport.BundleFor(source);
            if (!File.Exists(bundle) || File.GetLastWriteTimeUtc(bundle) < File.GetLastWriteTimeUtc(source))
            {
                EditorUtility.DisplayProgressBar("RootView", $"Reading the {experiment.Experiment} geometry with ROOT…", 0.5f);
                try { bundle = DetectorImport.Convert(source, out _); }
                finally { EditorUtility.ClearProgressBar(); }
                if (bundle == null) return true;
            }
            DetectorImport.Show(bundle, experiment.DetailDepth);
            return true;
        }

        [MenuItem("ROOT/Experiments/New experiment scene…", priority = 30)]
        private static void NewScene()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            string path = EditorUtility.SaveFilePanelInProject("A scene of an experiment", "Experiment", "unity", "Where to keep the scene");
            if (string.IsNullOrEmpty(path)) return;
            EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            var host = new GameObject("Experiment");
            ExperimentScene experiment = host.AddComponent<ExperimentScene>();
            experiment.Experiment = Path.GetFileNameWithoutExtension(path);
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), path);
            Selection.activeObject = host;
        }
    }
}
