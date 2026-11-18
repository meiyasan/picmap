using System;
using System.IO;
using RootView.Bridge;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// From a geometry file to a detector in the scene: convert through the bridge into the project's
    /// cache, then point a <see cref="DetectorRenderer"/> at the result.
    ///
    /// Bundles are cached under var/, outside Assets, named after the source file and the ROOT that
    /// read it. They are derived data: deleting the cache loses nothing.
    /// </summary>
    public static class DetectorImport
    {
        public const string DetectorObjectName = "Detector";

        public static string CacheDirectory => Path.Combine(Toolchain.VarDirectory, "cache", "geometry");

        /// <summary>
        /// Starts converting a GDML or ROOT geometry file to a bundle and returns at once; ROOT works
        /// off the main thread. <paramref name="bundlePath"/> is where the bundle will be.
        /// </summary>
        /// <summary>Where a geometry file's bundle is kept once converted (by the ROOT in use).</summary>
        public static string BundleFor(string geometryFile)
        {
            Tool root = Toolchain.Get("root");
            string version = root != null && root.Found ? root.Version : "unknown";
            // a file read in a stated unit is another detector from the same file read as ROOT reads it
            string unit = GeometryUnits.Of(geometryFile);
            string stated = unit != null ? "." + unit : string.Empty;
            return Path.Combine(CacheDirectory, $"{Path.GetFileNameWithoutExtension(geometryFile)}{stated}.root-{version}.rvb");
        }

        public static System.Threading.Tasks.Task<BridgeResult> BeginConvert(string geometryFile, out string bundlePath, int segments = 0)
        {
            Directory.CreateDirectory(CacheDirectory);
            bundlePath = BundleFor(geometryFile);
            return segments > 0
                ? Toolchain.RunBridgeAsync("convert", geometryFile, "--out", bundlePath, "--nseg", segments.ToString())
                : Toolchain.RunBridgeAsync("convert", geometryFile, "--out", bundlePath);
        }

        /// <summary>
        /// Converts a GDML or ROOT geometry file to a bundle, waiting for ROOT. Returns the bundle's
        /// path, or null with <paramref name="result"/> saying why.
        /// </summary>
        public static string Convert(string geometryFile, out BridgeResult result, int segments = 0)
        {
            result = BeginConvert(geometryFile, out string bundle, segments).Result;
            return CheckConversion(geometryFile, result) ? bundle : null;
        }

        /// <summary>Logs what went wrong, or what ROOT complained about on the way. True if there is a bundle to show.</summary>
        public static bool CheckConversion(string geometryFile, BridgeResult result)
        {
            if (!result.Ok)
            {
                Debug.LogError($"RootView: could not read {geometryFile}: {result.Error}\n" + string.Join("\n", result.RootMessages));
                return false;
            }
            if (result.RootErrors > 0)
                Debug.LogWarning($"RootView: ROOT reported {result.RootErrors} error(s) while reading {geometryFile}. " +
                                 "The geometry was converted, but may not be what the file describes:\n" +
                                 string.Join("\n", result.RootMessages));
            return true;
        }

        /// <summary>
        /// Shows a bundle, reusing the detector object if there is one.
        ///
        /// The object is an ordinary one of the open scene — it has to be, to be listed in the
        /// Hierarchy and selected — but making it does not mark the scene as changed: opening a
        /// geometry must never leave the user's scene with unsaved changes. (It once did, and the
        /// next test run stopped on Unity's modal "save modified scene?" dialog with the whole editor
        /// waiting behind it.) So the scene's file does not hold it, and it is lost whenever Unity
        /// reads the scene again; what was open is remembered per user and put back then, and when
        /// the editor starts; see <see cref="RestoreLastDetector"/>.
        /// </summary>
        public static DetectorRenderer Show(string bundlePath, int visLevel = -1, bool frame = true)
        {
            DetectorRenderer renderer = null;
            foreach (DetectorRenderer candidate in DetectorRenderer.All)
                if (candidate != null && candidate.gameObject.name == DetectorObjectName) renderer = candidate;
            if (renderer == null)
            {
                // An object of the scene like any other: listed in the Hierarchy, with its parts under
                // it, selected and inspected as anything is. (It used to be kept out of the scene, and
                // so out of the Hierarchy: there was nothing to select, and nothing an end user could
                // find to edit.) Making it does not mark the scene as changed; it is saved with the
                // scene if the scene is saved, and its parts are built again from its geometry file.
                var host = new GameObject(DetectorObjectName);
                renderer = host.AddComponent<DetectorRenderer>();
            }
            renderer.BundlePath = ProjectRelative(bundlePath);
            if (visLevel >= 0) renderer.VisLevel = visLevel;
            DetectorRenderer.Report report = renderer.Rebuild();

            // the geometry last opened is the user's own: an experiment's scene shows its own and does not change it
            if (ExperimentScene.OfActiveScene() == null)
            {
                ToolchainSettings settings = ToolchainSettings.Load();
                settings.LastBundle = renderer.BundlePath;
                settings.LastVisLevel = renderer.VisLevel;
                settings.Save();
            }

            // A plain backdrop instead of a sky, and a person beside the detector for scale.
            HideSceneIcons();
            ViewOf(renderer);
            if (renderer.GetComponent<DetectorStage>() == null)
                renderer.gameObject.AddComponent<DetectorStage>().hideFlags = renderer.gameObject.hideFlags & HideFlags.DontSave;
            GridOf(renderer);
            if (report.Loaded && report.SolidsDrawn > 0) PlaceScaleFigure(renderer, report);
            OutreachTools.On(renderer);
            if (frame && report.Loaded && report.SolidsDrawn > 0 && SceneView.lastActiveSceneView != null)
                SceneView.lastActiveSceneView.Frame(report.WorldBounds, true);
            SceneView.RepaintAll();
            return renderer;
        }

        /// <summary>Converts and shows in one step, waiting for ROOT. Returns null if the conversion failed (and logs why).</summary>
        public static DetectorRenderer Open(string geometryFile, int visLevel = -1, int segments = 0)
        {
            string bundle = Convert(geometryFile, out BridgeResult _, segments);
            return bundle == null ? null : Show(bundle, visLevel);
        }

        /// <summary>The view settings of a detector, added if it has none yet.</summary>
        public static DetectorView ViewOf(DetectorRenderer renderer)
        {
            DetectorView view = renderer.GetComponent<DetectorView>();
            if (view == null)
            {
                view = renderer.gameObject.AddComponent<DetectorView>();
                view.hideFlags = renderer.gameObject.hideFlags & HideFlags.DontSave;
                // The view is the user's: taken up where it was left.
                if (renderer.gameObject.name == DetectorObjectName) RestoreView(view);
            }
            return view;
        }

        /// <summary>
        /// The detector's grids, added if it has none — with the floor on, in place of Unity's own
        /// grid (which follows the view and shows one plane at a time), switched off then.
        /// </summary>
        public static DetectorGrid GridOf(DetectorRenderer renderer)
        {
            if (renderer == null) return null;
            DetectorGrid grid = renderer.GetComponent<DetectorGrid>();
            if (grid != null) return grid;
            grid = renderer.gameObject.AddComponent<DetectorGrid>();
            grid.hideFlags = renderer.gameObject.hideFlags & HideFlags.DontSave;
            ToolchainSettings.SavedView saved = ToolchainSettings.Load().View;
            if (saved != null && saved.HasGrid)
            {
                grid.Floor = saved.GridFloor;
                grid.Across = saved.GridAcross;
                grid.Along = saved.GridAlong;
                grid.FloorHeight = saved.FloorHeight;
                grid.FacingView = saved.GridFacing;
            }
            if (grid.Any)
                foreach (SceneView sceneView in SceneView.sceneViews) sceneView.showGrid = false;
            return grid;
        }

        /// <summary>Writes a transient detector's view settings to the user's settings, if they changed.</summary>
        public static void RememberView(DetectorView view)
        {
            if (view == null || view.gameObject.name != DetectorObjectName) return;
            ToolchainSettings settings = ToolchainSettings.Load();
            var now = new ToolchainSettings.SavedView
            {
                Axis = view.Axis.ToString(), Sectional = view.Sectional, OpeningDegrees = view.OpeningDegrees,
                RotationDegrees = view.ReferenceDegrees, FollowOffsetDegrees = view.FollowOffsetDegrees, OpeningSide = view.OpeningSide, FollowCamera = view.FollowCamera, CameraCut = view.CameraCut,
                CameraCutDistance = view.CameraCutDistance, Exploded = view.Exploded, Separation = view.Separation, ExplodeAxis = view.ExplodeAxis.ToString(), ExplosionSeconds = view.ExplosionSeconds,
                SectionAxes = view.SectionAxes.ToString(), PlaneOffset = view.PlaneOffset, PlaneFlip = view.PlaneFlip, OutlineRemoved = view.OutlineRemoved, OutlineInner = view.OutlineInner,
                OutlineColour = ColorUtility.ToHtmlStringRGB(view.OutlineColour), OutlineDash = view.OutlineDash, OutlineOpacity = view.OutlineOpacity,
            };
            DetectorGrid grid = view.GetComponent<DetectorGrid>();
            if (grid != null)
            {
                now.HasGrid = true;
                now.GridFloor = grid.Floor;
                now.GridAcross = grid.Across;
                now.GridAlong = grid.Along;
                now.FloorHeight = grid.FloorHeight;
                now.GridFacing = grid.FacingView;
            }
            ScaleFigure figure = view.GetComponentInChildren<ScaleFigure>(true);
            DetectorRenderer shown = view.GetComponent<DetectorRenderer>();
            if (figure != null && shown != null)
            {
                Vector3 at = figure.transform.localPosition;
                DetectorCut carried = figure.GetComponent<DetectorCut>();
                now.FigureFor = shown.BundlePath;
                now.FigurePosition = new[] { at.x, at.y, at.z };
                now.FigureCut = carried != null && carried.enabled;
                if (carried != null)
                {
                    now.FigureCutRadius = carried.Radius;
                    now.FigureCutShape = (int)carried.Shape;
                    Vector3 proportions = carried.Proportions;
                    now.FigureCutProportions = new[] { proportions.x, proportions.y, proportions.z };
                }
            }
            if (settings.View != null && Newtonsoft.Json.JsonConvert.SerializeObject(settings.View) == Newtonsoft.Json.JsonConvert.SerializeObject(now)) return;
            settings.View = now;
            settings.Save();
        }

        private static void RestoreView(DetectorView view)
        {
            ToolchainSettings.SavedView saved = ToolchainSettings.Load().View;
            if (saved == null) return;
            if (System.Enum.TryParse(saved.Axis, out ViewAxis axis)) view.Axis = axis;
            view.FollowCamera = saved.FollowCamera;
            view.OpeningDegrees = saved.OpeningDegrees;
            view.ReferenceDegrees = saved.RotationDegrees;
            view.FollowOffsetDegrees = saved.FollowOffsetDegrees;
            view.OpeningSide = saved.OpeningSide;
            if (System.Enum.TryParse(saved.SectionAxes, out SectionAxes sectionAxes)) view.SectionAxes = sectionAxes;
            view.PlaneOffset = saved.PlaneOffset;
            view.PlaneFlip = saved.PlaneFlip;
            view.OutlineRemoved = saved.OutlineRemoved;
            view.OutlineInner = saved.OutlineInner;
            if (ColorUtility.TryParseHtmlString("#" + saved.OutlineColour, out Color outlineColour)) view.OutlineColour = outlineColour;
            if (saved.OutlineDash > 0f) view.OutlineDash = saved.OutlineDash;
            view.OutlineOpacity = saved.OutlineOpacity;
            view.CameraCutDistance = saved.CameraCutDistance;
            view.Separation = saved.Separation;
            view.ExplosionSeconds = saved.ExplosionSeconds;
            if (System.Enum.TryParse(saved.ExplodeAxis, out ViewAxis apart)) view.ExplodeAxis = apart;
            view.Sectional = saved.Sectional;
            view.CameraCut = saved.CameraCut;
            view.Exploded = saved.Exploded;
        }

        public const string ScaleFigureName = "Human figure";

        /// <summary>
        /// Stands a person next to the detector at the interaction point: just outside its widest
        /// part, feet level with its lowest point, where a hall floor would roughly be.
        /// </summary>
        private static void PlaceScaleFigure(DetectorRenderer renderer, DetectorRenderer.Report report)
        {
            ScaleFigure figure = renderer.GetComponentInChildren<ScaleFigure>(true);
            bool made = figure == null;
            if (made)
            {
                // A child does not inherit DontSave; it has to carry the flag itself.
                var host = new GameObject(ScaleFigureName) { hideFlags = renderer.gameObject.hideFlags & HideFlags.DontSave };
                host.transform.SetParent(renderer.transform, false);
                figure = host.AddComponent<ScaleFigure>();
            }
            figure.gameObject.name = ScaleFigureName;

            // The figure is also what carries a cut by default: stand it somewhere and switch its
            // cut on, and the detector opens around it. Off until asked for.
            DetectorCut cut = figure.GetComponent<DetectorCut>();
            if (cut == null)
            {
                cut = figure.gameObject.AddComponent<DetectorCut>();
                cut.enabled = false;
                cut.Radius = 1.5f;
                cut.Centre = new Vector3(0f, 0.5f * figure.Height, 0f); // its middle, not its feet
            }

            // Stood beside the detector when it is new, or when the detector is another one; left
            // where the user put it otherwise.
            ToolchainSettings.SavedView saved = ToolchainSettings.Load().View;
            bool sameDetector = figurePlacedFor == renderer.BundlePath;
            if (!made && sameDetector) return;
            figurePlacedFor = renderer.BundlePath;
            if (saved != null && saved.FigureFor == renderer.BundlePath && saved.FigurePosition != null && saved.FigurePosition.Length == 3)
            {
                figure.transform.localPosition = new Vector3(saved.FigurePosition[0], saved.FigurePosition[1], saved.FigurePosition[2]);
                cut.Radius = saved.FigureCutRadius;
                cut.Shape = (CutShape)Mathf.Clamp(saved.FigureCutShape, 0, 2);
                if (saved.FigureCutProportions != null && saved.FigureCutProportions.Length == 3)
                    cut.Proportions = new Vector3(saved.FigureCutProportions[0], saved.FigureCutProportions[1], saved.FigureCutProportions[2]);
                cut.enabled = saved.FigureCut;
            }
            else
            {
                // The widest extent in x is usually the central detector; the beamline is long, not wide.
                float halfWidth = (float)(System.Math.Max(System.Math.Abs(report.DetectorMin.X), System.Math.Abs(report.DetectorMax.X)) * DetectorFrame.MetresPerCentimetre);
                float floor = (float)(report.DetectorMin.Y * DetectorFrame.MetresPerCentimetre);
                figure.transform.localPosition = new Vector3(halfWidth + 0.8f, floor, 0f);
            }
            figure.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);
        }

        // Which bundle the figure was last stood beside, this session.
        private static string figurePlacedFor;


        /// <summary>
        /// Puts back the detector that was open when the editor was last closed. A transient object
        /// survives script reloads and scene changes but not a restart; the cached bundle does.
        /// </summary>
        [InitializeOnLoadMethod]
        private static void RestoreLastDetector()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            // The view and the figure can be changed by hand, in the Inspector or with the move tool,
            // with nothing to say so: they are written down when the selection moves on, and before
            // the editor reloads its scripts or quits.
            System.Action remember = () =>
            {
                foreach (DetectorRenderer renderer in DetectorRenderer.All)
                    if (renderer != null) RememberView(renderer.GetComponent<DetectorView>());
            };
            Selection.selectionChanged += remember;
            AssemblyReloadEvents.beforeAssemblyReload += () => remember();
            EditorApplication.quitting += remember;
            // A scene opened while a detector is shown brings its own camera and light icons.
            UnityEditor.SceneManagement.EditorSceneManager.sceneOpened += (_, __) =>
            {
                if (DetectorRenderer.All.Count > 0) HideSceneIcons();
            };
            // The detector is an object of the open scene that the scene's file does not hold (unless
            // the user saved it there). Whenever Unity reads the scene from its file again — going
            // into play mode, coming out of it, opening another scene — it is gone, and is put back:
            // coming out of play mode without a detector is what this was found by.
            EditorApplication.playModeStateChanged += change =>
            {
                // What was set while playing is the user's too: written down while the detector is still there.
                if (change == PlayModeStateChange.ExitingPlayMode || change == PlayModeStateChange.ExitingEditMode) remember();
                // At once, not at the editor's next idle moment: an editor in the background has none,
                // and the detector stayed away until it was brought to the front.
                if (change == PlayModeStateChange.EnteredEditMode || change == PlayModeStateChange.EnteredPlayMode) EnsureShown();
            };
            UnityEditor.SceneManagement.EditorSceneManager.sceneOpened += (_, mode) =>
            {
                if (mode == UnityEditor.SceneManagement.OpenSceneMode.Single && !EditorApplication.isPlayingOrWillChangePlaymode) EnsureShown();
            };
            // The test runner puts the user's scene away, runs in an empty one of its own and brings
            // the user's back — read from its file, and with no "opened" to say so: only the active
            // scene changing. A scene with no file is the runner's (or a new one not yet saved), and
            // is left alone: a detector appearing in it would be in the tests' way.
            UnityEditor.SceneManagement.EditorSceneManager.activeSceneChangedInEditMode += (_, now) =>
            {
                if (string.IsNullOrEmpty(now.path) || !now.isLoaded || EditorApplication.isPlayingOrWillChangePlaymode) return;
                EnsureShown();
                // And once the editor has settled, in case something still standing then has gone since.
                EditorApplication.delayCall += EnsureShown;
            };
            // A detector outlives a script reload; when the editor starts there is none yet, and the
            // last one is put back at the first idle moment.
            EditorApplication.delayCall += EnsureShown;
        }

        // Looked for in the scenes themselves, not in DetectorRenderer.All: straight after a script
        // reload that list is empty until each detector is enabled again, and a check against it
        // put a second detector in the scene at every reload.
        // Only the user's detector counts: the object named so, in a scene of the user's. A test's
        // own detector (not saved, in no scene file) still alive when the test runner brings the
        // user's scene back once made this answer yes, and nothing was put back.
        private static bool AnyDetector()
        {
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
                if (renderer != null && renderer.gameObject.name == DetectorObjectName && (renderer.gameObject.hideFlags & HideFlags.DontSave) == 0) return true;
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                UnityEngine.SceneManagement.Scene scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (GameObject root in scene.GetRootGameObjects())
                    if (root.name == DetectorObjectName && root.GetComponent<DetectorRenderer>() != null) return true;
            }
            return false;
        }

        /// <summary>How often the detector had to be put back because the scene was read again without it: for checking.</summary>
        public static int PutBack { get; private set; }

        /// <summary>How many times a detector read back with a scene has been given the user's saved view (for checking).</summary>
        public static int SavedViewTaken { get; private set; }

        // A detector that came back with its scene (the scene opened again, or read again after a
        // test run or play mode) is as the scene's file has it — as it was when the scene was last
        // saved. The user's view, floor and figure are written down at every change and are the
        // later word: they are given back to it. (Without this a test run put the floor back at beam
        // height and the figure with it, and that was then written down as the user's.)
        private static void TakeSavedView()
        {
            ToolchainSettings.SavedView saved = ToolchainSettings.Load().View;
            if (saved == null) return;
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
            {
                if (renderer == null || renderer.gameObject.name != DetectorObjectName) continue;
                DetectorView view = renderer.GetComponent<DetectorView>();
                if (view != null) RestoreView(view);
                DetectorGrid grid = renderer.GetComponent<DetectorGrid>();
                if (grid != null && saved.HasGrid)
                {
                    grid.Floor = saved.GridFloor;
                    grid.Across = saved.GridAcross;
                    grid.Along = saved.GridAlong;
                    grid.FloorHeight = saved.FloorHeight;
                    grid.FacingView = saved.GridFacing;
                }
                ScaleFigure figure = renderer.GetComponentInChildren<ScaleFigure>(true);
                if (figure != null && saved.FigureFor == renderer.BundlePath && saved.FigurePosition != null && saved.FigurePosition.Length == 3)
                    figure.transform.localPosition = new Vector3(saved.FigurePosition[0], saved.FigurePosition[1], saved.FigurePosition[2]);
                // the outreach look too: the copy a saved scene holds is as old as the save (towers and
                // cones came back off after every test run, which reopens the scene from its file)
                OutreachDisplay display = renderer.GetComponent<OutreachDisplay>();
                if (display != null && !AttractMode.On) display.Set(OutreachTools.Saved.Copy());
                SavedViewTaken++;
            }
        }

        // Shows the detector that was last open, if none is shown.
        private static void EnsureShown()
        {
            // a scene of an experiment shows its own geometry
            if (ExperimentScenes.EnsureGeometry(AnyDetector)) return;
            if (AnyDetector())
            {
                TakeSavedView();
                return;
            }
            ToolchainSettings settings = ToolchainSettings.Load();
            if (string.IsNullOrEmpty(settings.LastBundle)) return;
            string path = Path.IsPathRooted(settings.LastBundle)
                ? settings.LastBundle
                : Path.Combine(Toolchain.ProjectDirectory, settings.LastBundle);
            if (!File.Exists(path)) return;
            Show(path, settings.LastVisLevel, frame: false);
            PutBack++;
        }

        [MenuItem("ROOT/Geometry/Close")]
        private static void CloseMenu()
        {
            foreach (DetectorRenderer renderer in new System.Collections.Generic.List<DetectorRenderer>(DetectorRenderer.All))
                if (renderer != null && renderer.gameObject.name == DetectorObjectName)
                    UnityEngine.Object.DestroyImmediate(renderer.gameObject);
            ToolchainSettings settings = ToolchainSettings.Load();
            settings.LastBundle = null;
            settings.Save();
            ShowSceneIcons();
            SceneView.RepaintAll();
        }

        /// <summary>
        /// Makes an object of the scene a cut: the detector opens around it and follows it. The
        /// sphere starts at the object's own size if it has one to show. An object in a saved scene
        /// gets the component as an ordinary, undoable edit of that scene.
        /// </summary>
        public static DetectorCut PutCutOn(GameObject target, float fallbackRadius = 1f)
        {
            if (target == null) return null;
            DetectorCut cut = target.GetComponent<DetectorCut>();
            if (cut == null)
            {
                bool transient = (target.hideFlags & HideFlags.DontSave) != 0;
                cut = transient ? target.AddComponent<DetectorCut>() : Undo.AddComponent<DetectorCut>(target);
                float radius = fallbackRadius;
                Renderer body = target.GetComponentInChildren<Renderer>();
                if (body != null)
                {
                    // Centred on what the object looks like, and as big as it.
                    radius = Mathf.Max(0.01f, body.bounds.extents.magnitude);
                    cut.Centre = target.transform.InverseTransformPoint(body.bounds.center);
                }
                cut.Radius = radius;
            }
            cut.enabled = true;
            SceneView.RepaintAll();
            return cut;
        }

        /// <summary>
        /// Hides, in the Scene view only, the scene's objects that draw nothing but an icon: its
        /// camera, its light, a post-processing volume. Unity draws their icons at their positions,
        /// and a new scene keeps them at the origin — which is the middle of the detector, where a
        /// camera icon or the volume's wire cube sits among the trackers looking like a part.
        ///
        /// Nothing about the objects changes and the scene is not modified: this is the eye toggle
        /// in the Hierarchy, which Unity keeps per user. Objects the user had already hidden are
        /// left out of the record, so closing the detector shows again only what this hid.
        /// </summary>
        public static int HideSceneIcons()
        {
            ToolchainSettings settings = ToolchainSettings.Load();
            SceneVisibilityManager visibility = SceneVisibilityManager.instance;
            int hidden = 0;
            for (int s = 0; s < UnityEngine.SceneManagement.SceneManager.sceneCount; s++)
            {
                UnityEngine.SceneManagement.Scene scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    // The detector itself, and anything else transient. Not only because it is ours:
                    // Unity's scene-visibility calls crash the editor outright when handed an object
                    // that is not saved with a scene (SceneVisibilityState::SetGameObjectPickingDisabled,
                    // 2026-10-05), so no such object may ever reach them.
                    if ((root.hideFlags & HideFlags.DontSave) != 0) continue;
                    if (root.GetComponentInChildren<Renderer>(true) != null) continue;        // it draws something
                    if (root.GetComponentInChildren<Canvas>(true) != null) continue;          // so does a canvas
                    if (visibility.IsHidden(root)) continue;                                  // the user's own choice
                    visibility.Hide(root, true);
                    string id = GlobalObjectId.GetGlobalObjectIdSlow(root).ToString();
                    if (!settings.HiddenForDetector.Contains(id)) settings.HiddenForDetector.Add(id);
                    hidden++;
                }
            }
            if (hidden > 0) settings.Save();
            return hidden;
        }

        /// <summary>Shows again what <see cref="HideSceneIcons"/> hid.</summary>
        public static void ShowSceneIcons()
        {
            ToolchainSettings settings = ToolchainSettings.Load();
            if (settings.HiddenForDetector.Count == 0) return;
            foreach (string text in settings.HiddenForDetector)
                if (GlobalObjectId.TryParse(text, out GlobalObjectId id) &&
                    GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) is GameObject found)
                    SceneVisibilityManager.instance.Show(found, true);
            // An object in a scene that is not open now stays hidden there; its record goes all the
            // same, or it would be shown again at some later, unrelated close.
            settings.HiddenForDetector.Clear();
            settings.Save();
        }

        private static string ProjectRelative(string path)
        {
            string project = Toolchain.ProjectDirectory + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(path);
            return full.StartsWith(project, StringComparison.Ordinal) ? full.Substring(project.Length) : full;
        }

        [MenuItem("ROOT/Geometry/Open GDML or ROOT file…")]
        private static void OpenMenu()
        {
            string file = EditorUtility.OpenFilePanelWithFilters("Open detector geometry", string.Empty,
                new[] { "Detector geometry", "gdml,root", "All files", "*" });
            if (!string.IsNullOrEmpty(file)) OpenWithProgress(file);
        }

        /// <summary>Opens a geometry file with a progress bar up, and remembers it among the recent ones.</summary>
        public static DetectorRenderer OpenWithProgress(string file, int visLevel = -1)
        {
            EditorUtility.DisplayProgressBar("RootView", "Reading the geometry with ROOT…", 0.5f);
            try
            {
                DetectorRenderer renderer = Open(file, visLevel);
                if (renderer != null)
                {
                    ToolchainSettings settings = ToolchainSettings.Load();
                    settings.RecentGeometry.Remove(file);
                    settings.RecentGeometry.Insert(0, file);
                    if (settings.RecentGeometry.Count > 8) settings.RecentGeometry.RemoveRange(8, settings.RecentGeometry.Count - 8);
                    settings.Save();
                }
                return renderer;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        /// <summary>Closes the transient detector and what was made for looking at it.</summary>
        public static void Close() => CloseMenu();
    }
}
