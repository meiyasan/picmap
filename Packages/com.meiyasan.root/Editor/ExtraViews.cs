using System.Collections.Generic;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// More cameras on the detector, each a Scene view of its own docked beside the main one and
    /// switched to like any tab: End (along the beam), Side, Top, Far forward and Far backward (framed on what lies beyond a distance along the beam: the user's, or from the detector's own size). Each looks along one of the detector's axes without perspective, opens the detector
    /// its own way — the half on its side of a plane across that axis is cut away (through the
    /// origin; far forward and backward, through the middle of what they frame), so the whole
    /// beamline shows in section and nothing far from the interaction point is lost — and shows the grid facing it. The main Scene view keeps the overlay's
    /// settings: section, camera cut, exploded view.
    /// </summary>
    [InitializeOnLoad]
    public static class ExtraViews
    {
        private const string CutKey = "RootView.ExtraViews.Cut";

        public struct Look
        {
            public string Name;
            public Quaternion Rotation;
            public int Axis; // the detector axis the view looks along, and its cut lies across
            public int Far;  // +1 framed on what stands far forward, -1 far backward, 0 on the detector
        }

        public static readonly Look[] Looks =
        {
            new Look { Name = "End", Rotation = Quaternion.LookRotation(Vector3.forward), Axis = 2 },
            // The beam across the picture, +z to the right, in every view that sees it lengthwise.
            new Look { Name = "Side", Rotation = Quaternion.LookRotation(Vector3.left, Vector3.up), Axis = 0 },
            new Look { Name = "Top", Rotation = Quaternion.LookRotation(Vector3.down, Vector3.left), Axis = 1 },
            new Look { Name = "Far forward", Rotation = Quaternion.LookRotation(Vector3.left, Vector3.up), Axis = 0, Far = +1 },
            new Look { Name = "Far backward", Rotation = Quaternion.LookRotation(Vector3.left, Vector3.up), Axis = 0, Far = -1 },
        };

        static ExtraViews()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            DetectorView.OwnCutFor = CutFor;
            DetectorRenderer.AnyRebuilt -= OnRebuilt;
            DetectorRenderer.AnyRebuilt += OnRebuilt;
            // Once the editor runs (not during the reload itself, where no object may be made).
            EditorApplication.update -= FirstUpdate;
            EditorApplication.update += FirstUpdate;
        }

        private static void FirstUpdate()
        {
            EditorApplication.update -= FirstUpdate;
            EnsureCameras();
        }

        // At the next update, not by delayCall: that waits for the editor to be focused, and a detector
        // put back while it is in the background (after a test run) came back without its cameras.
        private static void OnRebuilt(DetectorRenderer renderer)
        {
            EditorApplication.update -= FirstUpdate;
            EditorApplication.update += FirstUpdate;
        }

        /// <summary>Whether the extra views cut their own half away (on), or show the main view's cuts.</summary>
        public static bool Cut
        {
            get => EditorPrefs.GetBool(CutKey, true);
            set
            {
                EditorPrefs.SetBool(CutKey, value);
                foreach (DetectorCamera camera in DetectorCamera.All) if (camera != null) camera.Cut = value;
                SceneView.RepaintAll();
            }
        }

        private const string CamerasName = "Detector cameras", OldCamerasName = "Cameras";

        /// <summary>
        /// The detector's cameras as objects of the scene, beside the Detector ("Detector cameras"),
        /// each with a Camera switched off: what Unity's Cameras overlay lists and previews. Made if
        /// missing and put where they look (the detector may have changed); saved with the scene.
        /// Not under the Detector: Unity draws the frustum of every camera inside what is selected,
        /// and selecting the Detector drew these five — boxes 4 km deep — over the grid as a second one.
        /// </summary>
        public static void EnsureCameras()
        {
            DetectorRenderer renderer = null;
            foreach (DetectorRenderer one in DetectorRenderer.All)
                if (one != null && one.LastReport != null && one.LastReport.Loaded && one.gameObject.name == DetectorImport.DetectorObjectName) renderer = one;
            if (renderer == null) return;
            Transform holder = CamerasBeside(renderer);
            if (holder == null)
            {
                // once held under the Detector: moved out beside it
                holder = renderer.transform.Find(OldCamerasName);
                if (holder != null && holder.GetComponentInChildren<DetectorCamera>(true) == null) holder = null;
                if (holder == null) holder = new GameObject(CamerasName).transform;
                holder.name = CamerasName;
                holder.SetParent(renderer.transform.parent, true);
                if (holder.gameObject.scene != renderer.gameObject.scene) UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(holder.gameObject, renderer.gameObject.scene);
                holder.SetSiblingIndex(renderer.transform.GetSiblingIndex() + 1);
            }
            foreach (Look look in Looks)
            {
                DetectorCamera found = null;
                foreach (DetectorCamera one in holder.GetComponentsInChildren<DetectorCamera>(true))
                    if (one.Look == look.Name) found = one;
                if (found == null)
                {
                    var made = new GameObject(look.Name);
                    made.transform.SetParent(holder, false);
                    Camera camera = made.AddComponent<Camera>();
                    camera.enabled = false; // listed and previewed, never drawn into the game by itself
                    found = made.AddComponent<DetectorCamera>();
                    found.Look = look.Name;
                }
                Place(found, look, renderer);
            }
        }

        // The cameras' holder beside the Detector, if there is one.
        private static Transform CamerasBeside(DetectorRenderer renderer)
        {
            Transform parent = renderer.transform.parent;
            if (parent != null) return parent.Find(CamerasName);
            foreach (GameObject root in renderer.gameObject.scene.GetRootGameObjects())
                if (root.name == CamerasName) return root.transform;
            return null;
        }

        // A camera where its look puts it: facing the framed part, far enough back to see the whole length.
        private static void Place(DetectorCamera one, Look look, DetectorRenderer renderer)
        {
            FrameOf(look, renderer, out Vector3 centre, out float size);
            Camera camera = one.Camera;
            camera.orthographic = true;
            camera.orthographicSize = size;
            // Just outside the whole detector, along the look, and seeing just past its far side: what is
            // drawn is the same (no perspective), and the frustum Unity draws for a selected camera is a
            // box about the detector. Set 1.5 km back with a 4 km far plane, the five cameras' frustums ran
            // kilometres across the view whenever they were selected, and read as a second grid.
            Vector3 forward = look.Rotation * Vector3.forward;
            Bounds whole = renderer != null && renderer.LastReport != null ? renderer.LastReport.WorldBounds : new Bounds(centre, Vector3.one * 20f);
            Vector3 extent = whole.extents;
            float depth = Mathf.Abs(forward.x) * extent.x + Mathf.Abs(forward.y) * extent.y + Mathf.Abs(forward.z) * extent.z; // half the detector's depth along the look
            float ahead = Vector3.Dot(centre - whole.center, forward); // how far the framed centre lies along the look past the detector's middle
            float back = depth + ahead + 2f; // from the framed centre back to just outside the detector's near face
            camera.nearClipPlane = 0.3f;
            camera.farClipPlane = back + (depth - ahead) + 2f; // to just past its far face
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.015f, 0.018f, 0.03f, 1f);
            one.transform.SetPositionAndRotation(centre - forward * back, look.Rotation);
            // Chosen from the Hierarchy or Unity's Cameras overlay, not picked by a click or a selection
            // rectangle in the Scene view (a rectangle dragged over the view took all five).
            // (Never on an object that is not saved: the call took the editor down on one, once.)
            if ((one.gameObject.hideFlags & HideFlags.DontSave) == 0 && !SceneVisibilityManager.instance.IsPickingDisabled(one.gameObject))
                SceneVisibilityManager.instance.DisablePicking(one.gameObject, true);
            one.Axis = look.Axis;
            one.CutAt = look.Far != 0 ? FarCut(look.Far) : 0f;
            one.Cut = Cut;
        }

        /// <summary>
        /// The detector's cameras as a menu for a Scene view: Main (the view as it was), each camera —
        /// putting the view where it is, with its cut — opening them all as tabs, and whether each cuts
        /// its own half. The Camera panel's and the ROOT window's.
        /// </summary>
        public static GenericMenu CamerasMenu(SceneView here)
        {
            var menu = new GenericMenu();
            string current = Showing(here);
            menu.AddItem(new GUIContent("Main (as it was)"), current == "Main", () => Show("Main", here));
            menu.AddSeparator(string.Empty);
            foreach (Look look in Looks)
            {
                string name = look.Name;
                menu.AddItem(new GUIContent(name), current == name, () => Show(name, here));
            }
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("Open them all as tabs"), false, OpenAll);
            menu.AddItem(new GUIContent("Each cuts its own half"), Cut, () => Cut = !Cut);
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("Save picture…"), false, () => PictureExport.SaveAs(here));
            return menu;
        }

        /// <summary>The detector camera of that name, if there is one.</summary>
        public static DetectorCamera CameraNamed(string name)
        {
            foreach (DetectorCamera one in DetectorCamera.All)
                if (one != null && one.Look == name) return one;
            return null;
        }

        // The main view as it was before it was put to look through a camera, so that Main brings it back.
        private static Vector3 mainPivot;
        private static Quaternion mainRotation;
        private static float mainSize;
        private static bool mainOrtho, mainSaved;

        /// <summary>The extra view of that name, if it is open.</summary>
        public static SceneView Find(string name)
        {
            foreach (SceneView view in SceneView.sceneViews)
                if (view is DetectorCameraView mine && mine.Look == name) return view;
            return null;
        }

        /// <summary>The look of an extra view; null for any other Scene view.</summary>
        public static string LookOf(SceneView view) => view is DetectorCameraView mine ? mine.Look : null;

        /// <summary>The Scene view that is not one of these: the one the overlay's settings are for.</summary>
        public static SceneView Main
        {
            get
            {
                foreach (SceneView view in SceneView.sceneViews)
                {
                    if (view == null) continue;
                    if (!(view is DetectorCameraView)) return view;
                }
                return null;
            }
        }

        /// <summary>How far a camera tab may be turned from its own look and still cut its own half, degrees.</summary>
        public const float OwnLookDegrees = 1f;

        private static (int Axis, float Offset)? CutFor(Camera camera)
        {
            if (!Cut || camera == null || camera.cameraType != CameraType.SceneView) return null;
            foreach (SceneView view in SceneView.sceneViews)
            {
                if (view == null || view.camera != camera) continue;
                string name = LookOf(view);
                foreach (Look look in Looks)
                {
                    if (name != look.Name) continue;
                    // Only while the tab still looks its own way: orbited off it, the tab is a view
                    // like any other and the Detector view's cuts (a section that follows the camera)
                    // take over — a cut fixed across an axis makes no sense from a slant. Zooming
                    // and panning keep the direction, so keep the cut.
                    // (The view's own rotation: a tab that has not drawn for a while keeps a stale camera transform.)
                    if (Quaternion.Angle(view.rotation, look.Rotation) > OwnLookDegrees) return null;
                    return (look.Axis, look.Far != 0 ? FarCut(look.Far) : 0f);
                }
                return null;
            }
            return null;
        }

        /// <summary>Opens the views as tabs beside the main Scene view (or brings them back to where they look), and shows the main one.</summary>
        public static void OpenAll()
        {
            SceneView main = Main;
            foreach (Look look in Looks) Tidy(Open(look.Name, false), main);
            if (main != null) main.Focus();
            DetectorGrid grid = Grid;
            if (grid != null) grid.FacingView = true;
        }

        /// <summary>
        /// Looks through the camera of that name in a Scene view (the main one unless given): the view
        /// is put where the camera is, and while it stays there it gets the camera's cut. "Main" puts
        /// the main view back as it was before.
        /// </summary>
        public static void Show(string name, SceneView into = null) => Show(name, into, false);

        /// <summary>The same; <paramref name="smoothly"/>, the view travels there instead of being there at once.</summary>
        public static void Show(string name, SceneView into, bool smoothly)
        {
            SceneView view = into ?? Main;
            if (view == null) return;
            if (name == "Main")
            {
                if (mainSaved && !(view is DetectorCameraView))
                {
                    view.orthographic = mainOrtho;
                    view.LookAtDirect(mainPivot, mainRotation, mainSize);
                    mainSaved = false;
                }
                view.Focus();
                view.Repaint();
                return;
            }
            EnsureCameras();
            Look look = System.Array.Find(Looks, l => l.Name == name);
            if (!(view is DetectorCameraView) && !mainSaved && DetectorCamera.ThroughWhich(view.camera) == null)
            {
                mainPivot = view.pivot;
                mainRotation = view.rotation;
                mainSize = view.size;
                mainOrtho = view.orthographic;
                mainSaved = true;
            }
            if (!smoothly) view.orthographic = true;
            Frame(view, look, smoothly);
            view.Focus();
            view.Repaint();
        }

        /// <summary>
        /// Puts a Scene view (the main one unless given) where a camera of the scene is, to see what it
        /// sees, travelling there: one of the detector's cameras as <see cref="Show(string, SceneView)"/> does, with its cut; any other from
        /// its place, the way it looks, with its lens. "Main" in the Cameras menu brings the view back.
        /// </summary>
        public static void LookThrough(Camera camera, SceneView into = null)
        {
            SceneView view = into ?? Main;
            if (camera == null || view == null) return;
            DetectorCamera own = camera.GetComponent<DetectorCamera>();
            if (own != null && System.Array.Exists(Looks, l => l.Name == own.Look)) { Show(own.Look, view, true); return; }
            if (!(view is DetectorCameraView) && !mainSaved && DetectorCamera.ThroughWhich(view.camera) == null)
            {
                mainPivot = view.pivot;
                mainRotation = view.rotation;
                mainSize = view.size;
                mainOrtho = view.orthographic;
                mainSaved = true;
            }
            // The view travels there (not there at once), so that where the camera stands is seen on the way.
            if (camera.orthographic)
            {
                // As high as the camera sees; the view's pivot ahead of it, inside what it shows.
                float ahead = Mathf.Clamp(0.5f * (camera.nearClipPlane + camera.farClipPlane), 1f, 100f);
                view.LookAt(camera.transform.position + camera.transform.forward * ahead, camera.transform.rotation, camera.orthographicSize, true, false);
            }
            else
            {
                SceneView.CameraSettings lens = view.cameraSettings;
                lens.fieldOfView = camera.fieldOfView;
                view.cameraSettings = lens;
                view.orthographic = false;
                view.AlignViewToObject(camera.transform);
            }
            view.Focus();
            view.Repaint();
        }

        /// <summary>The camera a Scene view is looking through now; "Main" if none.</summary>
        public static string Showing(SceneView view)
        {
            if (view == null) return "Main";
            DetectorCamera through = DetectorCamera.ThroughWhich(view.camera);
            return through != null ? through.Look : LookOf(view) ?? "Main";
        }

        private static SceneView Open(string name, bool reframe)
        {
            Look look = System.Array.Find(Looks, l => l.Name == name);
            SceneView view = Find(name);
            bool fresh = view == null;
            if (fresh)
            {
                var mine = EditorWindow.CreateWindow<DetectorCameraView>(name, typeof(SceneView));
                mine.Look = name;
                view = mine;
            }
            if (fresh || reframe)
            {
                view.orthographic = true;
                view.showGrid = false;
                Frame(view, look);
            }
            view.Repaint();
            return view;
        }

        // A camera view shows the picture: the overlays whose settings are the main view's are put
        // away in it (they act on the same detector, from any view), and it joins the main view's
        // tabs. Docking has no public call; Unity's own, looked up, or the view stays where it is.
        private static readonly string[] MainOnlyOverlays = { RootBand.Id };

        private static void Tidy(SceneView view, SceneView main)
        {
            if (view == null) return;
            foreach (string id in MainOnlyOverlays)
                if (view.TryGetOverlay(id, out UnityEditor.Overlays.Overlay overlay)) overlay.displayed = false;
            if (main == null || main == view) return;
            try
            {
                var parent = typeof(EditorWindow).GetField("m_Parent", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                object mainDock = parent?.GetValue(main), viewDock = parent?.GetValue(view);
                if (mainDock == null || viewDock == null || ReferenceEquals(mainDock, viewDock)) return;
                var remove = viewDock.GetType().GetMethod("RemoveTab", new[] { typeof(EditorWindow), typeof(bool), typeof(bool) });
                var add = mainDock.GetType().GetMethod("AddTab", new[] { typeof(EditorWindow), typeof(bool) });
                if (remove == null || add == null) return;
                remove.Invoke(viewDock, new object[] { view, true, false });
                add.Invoke(mainDock, new object[] { view, false });
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("RootView: the camera view " + view.titleContent.text + " could not join the Scene view's tabs and stays where it is: " + e.Message);
            }
        }

        private static DetectorGrid Grid
        {
            get
            {
                foreach (DetectorRenderer renderer in DetectorRenderer.All)
                    if (renderer != null) return DetectorImport.GridOf(renderer);
                return null;
            }
        }

        // A Scene view put to look as a camera does: the same direction, centre and width.
        private static void Frame(SceneView view, Look look) => Frame(view, look, false);

        private static void Frame(SceneView view, Look look, bool smoothly)
        {
            DetectorRenderer renderer = null;
            foreach (DetectorRenderer one in DetectorRenderer.All)
                if (one != null && one.LastReport != null && one.LastReport.Loaded) renderer = one;
            FrameOf(look, renderer, out Vector3 centre, out float size);
            if (smoothly) view.LookAt(centre, look.Rotation, size, true, false); // travelling there, losing its perspective on the way
            else view.LookAtDirect(centre, look.Rotation, size);
            view.Repaint();
            // The Scene view's camera takes its size from the view's at the next repaint; the detector
            // camera takes the same, so that the two are seen to be one (DetectorCamera.ThroughWhich).
            DetectorCamera camera = CameraNamed(look.Name);
            EditorApplication.CallbackFunction same = () => { if (camera != null && view != null && view.camera != null) camera.Camera.orthographicSize = view.camera.orthographicSize; };
            if (camera == null) return;
            if (!smoothly) { EditorApplication.delayCall += same; return; }
            // Travelling, the view has its size only once it has arrived.
            double arrived = EditorApplication.timeSinceStartup + TravelSeconds;
            EditorApplication.CallbackFunction wait = null;
            wait = () =>
            {
                if (EditorApplication.timeSinceStartup < arrived) return;
                EditorApplication.update -= wait;
                same();
                if (view != null) view.Repaint();
            };
            EditorApplication.update += wait;
        }

        // A Scene view's travel to where it is sent takes this long at most (Unity's own, with room to spare).
        private const double TravelSeconds = 1.0;

        // Where a look is centred and how big it is (a Scene view's size): the detector across; far ones on what they frame.
        private static void FrameOf(Look look, DetectorRenderer renderer, out Vector3 centre, out float size)
        {
            if (renderer == null)
            {
                centre = Vector3.zero;
                size = 10f;
                return;
            }
            Bounds bounds;
            if (look.Far != 0 && FarBounds(renderer, look.Far, out Bounds far)) bounds = far;
            else
            {
                Vector3 whole = renderer.LastReport.WorldBounds.size;
                float longest = Mathf.Max(whole.x, Mathf.Max(whole.y, whole.z));
                float across = Mathf.Sqrt(Mathf.Max(0f, whole.sqrMagnitude - longest * longest));
                bounds = new Bounds(renderer.transform.position, Vector3.one * Mathf.Max(1f, across * 1.2f));
            }
            // Half of the extent across the view, whichever way that is.
            Vector3 extent = bounds.extents;
            Vector3 right = look.Rotation * Vector3.right, up = look.Rotation * Vector3.up;
            float halfWidth = Mathf.Abs(Vector3.Dot(extent, new Vector3(Mathf.Abs(right.x), Mathf.Abs(right.y), Mathf.Abs(right.z))));
            float halfHeight = Mathf.Abs(Vector3.Dot(extent, new Vector3(Mathf.Abs(up.x), Mathf.Abs(up.y), Mathf.Abs(up.z))));
            centre = bounds.center;
            size = Mathf.Max(1f, Mathf.Max(halfWidth, halfHeight) * 1.15f);
        }

        // What a far view frames (detector frame, cm): the parts lying wholly beyond a distance along the
        // beam (forward) or before one (backward) — not a beam pipe or magnet running out there from near
        // the centre. The distances are the user's (ToolchainSettings.FarForwardFromCm, FarBackwardFromCm),
        // or worked out from the detector: twice the half-length of the widest part about the collision
        // point (the central detector, whatever its shape). No part is known by its name.
        public static double FarFrom(DetectorRenderer renderer, int side)
        {
            ToolchainSettings settings = ToolchainSettings.Load();
            double chosen = side > 0 ? settings.FarForwardFromCm : settings.FarBackwardFromCm;
            if (chosen != 0) return chosen;
            double widest = -1, halfLength = 0;
            foreach (DetectorRenderer.Subsystem part in renderer.Subsystems)
            {
                if (part.Min.Z > 0 || part.Max.Z < 0) continue; // not about the collision point
                double width = System.Math.Max(part.Max.X - part.Min.X, part.Max.Y - part.Min.Y);
                if (width <= widest) continue;
                widest = width;
                halfLength = side > 0 ? part.Max.Z : -part.Min.Z;
            }
            return side * 2 * System.Math.Max(halfLength, 100);
        }

        private static bool IsFar(DetectorRenderer.Subsystem part, int side, double from) =>
            side > 0 ? part.Min.Z > from : part.Max.Z < from;

        private static bool FarBounds(DetectorRenderer renderer, int side, out Bounds bounds)
        {
            bounds = default;
            bool any = false;
            double from = FarFrom(renderer, side);
            for (int i = 0; i < renderer.Subsystems.Count; i++)
            {
                if (!IsFar(renderer.Subsystems[i], side, from)) continue;
                Bounds b = renderer.WorldBoundsOf(i);
                if (!any) bounds = b; else bounds.Encapsulate(b);
                any = true;
            }
            return any;
        }

        // A far view is cut across x through the middle of what it frames, so that their insides show;
        // detector frame, metres.
        private static float FarCut(int side)
        {
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
            {
                if (renderer == null) continue;
                double sum = 0, weight = 0, from = FarFrom(renderer, side);
                foreach (DetectorRenderer.Subsystem part in renderer.Subsystems)
                {
                    if (!IsFar(part, side, from)) continue;
                    double w = System.Math.Max(1e-6, (part.Max.X - part.Min.X) * (part.Max.Z - part.Min.Z));
                    sum += 0.5 * (part.Min.X + part.Max.X + 2 * part.Offset.X) * w;
                    weight += w;
                }
                if (weight > 0) return (float)(sum / weight * DetectorFrame.MetresPerCentimetre);
            }
            return 0f;
        }
    }

    /// <summary>
    /// A camera's line in the Hierarchy: a camera before its name, in place of the cube (and on the
    /// detector's line the tracks), and a double
    /// click puts the Scene view where that camera is, to see what it sees (Unity's own double click
    /// would only bring the camera itself into the view).
    /// </summary>
    [InitializeOnLoad]
    internal static class CameraInHierarchy
    {
        private static Texture icon, tracks;

        // A camera's line has a camera before its name where the others have the cube, and the detector's
        // (the object with the Detector Renderer on it) the tracks: drawn over the cube,
        // on the line's own ground (plain, under the pointer, selected). The object's icon itself is left
        // alone: one set on it would be saved with the scene and drawn in the Scene view too.
        private static void Icon(int id, Rect row)
        {
            var line = EditorUtility.InstanceIDToObject(id) as GameObject;
            if (line == null) return;
            Texture drawn;
            if (line.TryGetComponent(out DetectorRenderer _))
            {
                // The detector's line: the tracks of the band's first button.
                if (tracks == null) tracks = RootBand.Icon("EventPlayer");
                drawn = tracks;
            }
            else if (line.TryGetComponent(out Camera _))
            {
                if (icon == null) icon = EditorGUIUtility.IconContent(EditorGUIUtility.isProSkin ? "d_SceneViewCamera" : "SceneViewCamera").image;
                drawn = icon;
            }
            else return;
            if (drawn == null) return;
            bool dark = EditorGUIUtility.isProSkin, selected = Selection.Contains(id);
            bool focused = EditorWindow.focusedWindow != null && EditorWindow.focusedWindow.GetType().Name == "SceneHierarchyWindow";
            Vector2 pointer = Event.current.mousePosition;
            bool under = pointer.y >= row.y && pointer.y < row.yMax && pointer.x >= 0f && pointer.x <= row.xMax;
            Color32 ground = selected
                ? (focused ? (dark ? new Color32(44, 93, 135, 255) : new Color32(58, 114, 176, 255)) : (dark ? new Color32(77, 77, 77, 255) : new Color32(174, 174, 174, 255)))
                : under ? (dark ? new Color32(68, 68, 68, 255) : new Color32(178, 178, 178, 255))
                : (dark ? new Color32(56, 56, 56, 255) : new Color32(200, 200, 200, 255));
            var at = new Rect(row.x, row.y, 16f, row.height);
            EditorGUI.DrawRect(at, ground);
            Color before = GUI.color;
            if (!line.activeInHierarchy) GUI.color = new Color(1f, 1f, 1f, 0.5f);
            GUI.DrawTexture(new Rect(at.x, at.y + 0.5f * (at.height - 16f), 16f, 16f), drawn, ScaleMode.ScaleToFit);
            GUI.color = before;
        }

        static CameraInHierarchy()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.hierarchyWindowItemOnGUI -= OnItem;
            EditorApplication.hierarchyWindowItemOnGUI += OnItem;
        }

        private static void OnItem(int id, Rect row)
        {
            Event e = Event.current;
            if (e.type == EventType.Repaint) { Icon(id, row); return; }
            if (e.type != EventType.MouseDown || e.button != 0 || e.clickCount != 2 || !row.Contains(e.mousePosition)) return;
            var line = EditorUtility.InstanceIDToObject(id) as GameObject;
            if (line == null || !line.TryGetComponent(out Camera camera)) return;
            SceneView view = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView : ExtraViews.Main;
            if (view == null) return;
            Selection.activeGameObject = line;
            e.Use();
            EditorApplication.delayCall += () => ExtraViews.LookThrough(camera, view);
        }
    }
}
