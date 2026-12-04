using UnityEngine;

namespace RootView.Rendering
{
    /// <summary>
    /// A scene of one experiment: the geometry it shows, the field its tracks follow and the event file
    /// it reads, saved with the scene. Opening the scene shows that experiment — its geometry converted
    /// once and kept, its field, its own list of events — and leaving it for a scene without one gives
    /// back what the user had there. Nothing of any experiment is in the code: a scene says it.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ExperimentScene : MonoBehaviour
    {
        public enum FieldKind { None, Uniform, Map }

        [Tooltip("The experiment's name: its scene's own list of events is kept under it.")]
        public string Experiment = "Experiment";
        [Tooltip("The outreach caption's title in this scene; empty: the user's own.")]
        public string CaptionTitle = "";

        [Header("Geometry")]
        [Tooltip("A GDML file or a ROOT file holding a TGeoManager (relative to the project, or absolute).")]
        public string GeometryFile;
        [Tooltip("How deep into the detector's parts the drawing goes: 1 draws the large assemblies as single shapes, each level more opens them into the parts they are made of. Higher is finer and heavier. (ROOT's visibility level, SetVisLevel.)")]
        [UnityEngine.Serialization.FormerlySerializedAs("VisLevel")]
        public int DetailDepth = 4;
        [Tooltip("The file's real length unit, when it has it wrong (mm, cm or m); empty: as ROOT reads it.")]
        public string GeometryUnit = "";

        [Header("Field")]
        public FieldKind Field = FieldKind.None;
        [Tooltip("Tesla along +z (negative: along -z).")]
        public double Tesla = 1;
        [Tooltip("Only inside a cylinder about the beam (a solenoid's bore), not everywhere.")]
        public bool Limited = true;
        public double RadiusCm = 300, HalfLengthCm = 600;
        [Tooltip("A field map file, for Field = Map.")]
        public string MapPath;
        [Tooltip("The magnets of the detector's description (fields written from DD4hep), drawn and, if switched on, in the field.")]
        public string MagnetsFile;
        [Tooltip("The description's magnets bend tracks (else they are only drawn).")]
        public bool MagnetsInField;

        [Header("Events")]
        [Tooltip("An event file (podio, or any ntuple a map reads): read when the scene is first opened.")]
        public string EventFile;
        public int EventsToRead = 10;
        [Tooltip("Only what happens within a window of time about each event's impact is shown and played: in a time frame, the collision without the microseconds of background around it. The same switch as Physics > Filter > Time window.")]
        public bool TimeWindow;
        [Tooltip("The window's half-width, ns: this long before and after the impact.")]
        public double TimeWindowNs = 50;

        /// <summary>The scene's time window put on the filter in use (about the impact, this wide).</summary>
        public void ApplyTimeWindow()
        {
            RootView.Physics.EventFilter filter = RootView.Physics.EventFilter.Current;
            double half = System.Math.Max(0.1, TimeWindowNs);
            if (filter.TimeWindow == TimeWindow && filter.TimeHalfWidth == half) return;
            filter.TimeWindow = TimeWindow;
            filter.TimeHalfWidth = half;
            RootView.Physics.EventFilter.NotifyChanged();
        }

        private void OnEnable() => ApplyTimeWindow();

#if UNITY_EDITOR
        // A value changed in the Inspector: applied at the editor's next update (not from within validation).
        private void OnValidate()
        {
            UnityEditor.EditorApplication.update -= ApplyOnce;
            UnityEditor.EditorApplication.update += ApplyOnce;
        }

        private void ApplyOnce()
        {
            UnityEditor.EditorApplication.update -= ApplyOnce;
            if (this != null && isActiveAndEnabled) ApplyTimeWindow();
        }
#endif

        /// <summary>The experiment of the active scene, or null.</summary>
        public static ExperimentScene OfActiveScene()
        {
            UnityEngine.SceneManagement.Scene scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded) return null;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                ExperimentScene found = root.GetComponentInChildren<ExperimentScene>(true);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>A path of the scene's, absolute (a relative one is the project's).</summary>
        public static string Absolute(string path)
        {
            if (string.IsNullOrEmpty(path) || System.IO.Path.IsPathRooted(path)) return path;
            return System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", path));
        }
    }
}
