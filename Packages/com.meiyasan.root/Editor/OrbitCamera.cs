using System.Collections.Generic;
using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// The Scene view's camera held to orbiting the detector while the detector is selected.
    ///
    /// The orbit belongs to the selection: with a part of the detector selected (or one of its
    /// solids picked out) the view goes round that part — a double click on a part also flies the
    /// view to it; with the Detector itself selected it goes round the interaction point. With nothing of the detector selected the camera is
    /// Unity's own. The lock (<see cref="Locked"/>, on unless switched off) says whether selecting
    /// orbits at all.
    ///
    /// While it orbits, the camera is the reverse of Unity's: a drag turns the view round the
    /// detector — the left button with any tool, unless the drag begins on a handle (a selected
    /// part's move, turn or scale gizmo, the section's ring), and the right button — and Alt
    /// (Option) with the left button slides it. With a tool other than the hand, a left drag turns
    /// the view once it has gone a few points, so that a click still selects. (Unity's own camera slides on a plain drag and turns
    /// on an Alt drag.) <see cref="CentreOnInteractionPoint"/> brings the view back round the point
    /// it orbits. What it goes round is
    /// the interaction point of the event shown — where its primaries leave from — or, with no
    /// event, the detector's origin (<see cref="Centre"/>). With one of X, Y, Z chosen it turns
    /// about that axis of the detector and no other — about the beam, say — the axis being the
    /// line through that point; with none chosen it orbits freely about the point itself. Panning
    /// (middle button) and zooming are as ever: the view may look anywhere, and still goes round
    /// the same point.
    ///
    /// The choice is the user's and is kept with the editor's preferences.
    /// </summary>
    [InitializeOnLoad]
    public static class OrbitCamera
    {
        // A key of its own: the old "RootView.Orbit.Locked" meant orbiting with nothing selected, and was left off.
        private const string LockedKey = "RootView.Orbit.OnSelection", AxisKey = "RootView.Orbit.Axis";
        private const float DegreesPerPixel = 0.25f;
        private static readonly int ControlHash = "RootView.OrbitCamera".GetHashCode();

        static OrbitCamera()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            // Before the Scene view's own handling of the mouse: this is what that event is for.
            SceneView.beforeSceneGui -= OnGui;
            SceneView.beforeSceneGui += OnGui;
            SceneView.duringSceneGui -= Notice;
            SceneView.duringSceneGui += Notice;
        }

        // Handles of RootView's own drawn this frame (the section's ring): where, and how big, in the world.
        internal static readonly List<KeyValuePair<Vector3, float>> OwnHandles = new List<KeyValuePair<Vector3, float>>();

        // Whether the pointer was on a handle when the view was last laid out — just before a press.
        // Judged in the Scene view's own pass, where handles' places on screen are known; the press
        // itself is taken before that pass.
        private static bool onHandle;

        /// <summary>True if the pointer was on a handle at the last layout: a drag begun there is the handle's.</summary>
        public static bool OnHandle => onHandle;

        private static void Notice(SceneView sceneView)
        {
            if (UnityEngine.Event.current.type != EventType.Layout) return;
            SectionFollowsPicked(); // whether or not the orbit is on: what is picked is what is looked at
            NoHandleOnTheWhole();
            onHandle = NearAHandle(sceneView, UnityEngine.Event.current.mousePosition);
        }

        // Unity's tool hidden while the whole detector is selected and orbited. Its move gizmo sits on
        // the Detector's origin, which is the interaction point: in the middle of the view once it is
        // centred, so a drag there took the handle and moved the detector (0.68 m, measured) instead
        // of turning the view. A part keeps its gizmo: it is moved on purpose.
        private const string HidToolsKey = "RootView.Orbit.HidTools";

        private static void NoHandleOnTheWhole()
        {
            bool hide = Orbiting && IsWholeDetector(Selection.activeGameObject);
            bool hid = SessionState.GetBool(HidToolsKey, false); // kept over a script reload, so the tool is given back
            if (hide && !Tools.hidden)
            {
                Tools.hidden = true;
                SessionState.SetBool(HidToolsKey, true);
            }
            else if (!hide && hid)
            {
                Tools.hidden = false;
                SessionState.SetBool(HidToolsKey, false);
            }
        }

        /// <summary>True for the Detector's own object and the "Detector (generated)" that holds its parts: the whole, not a part.</summary>
        public static bool IsWholeDetector(GameObject candidate)
        {
            if (candidate == null) return false;
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
                if (renderer != null && (candidate == renderer.gameObject || (renderer.IsGenerated(candidate) && PartOf(renderer, candidate) < 0))) return true;
            return false;
        }

        private static bool NearAHandle(SceneView sceneView, Vector2 mouse)
        {
            Vector3 right = sceneView.camera.transform.right;
            float Reach(Vector3 at, float size) => (HandleUtility.WorldToGUIPoint(at + right * size) - HandleUtility.WorldToGUIPoint(at)).magnitude;
            foreach (KeyValuePair<Vector3, float> handle in OwnHandles)
                if ((mouse - HandleUtility.WorldToGUIPoint(handle.Key)).magnitude <= Mathf.Max(10f, 1.5f * Reach(handle.Key, handle.Value))) return true;
            // Unity's gizmo on what is selected, for the tools that draw one: within its reach of its centre.
            UnityEditor.Tool tool = Tools.current;
            if (Selection.activeTransform == null || Tools.hidden || tool == UnityEditor.Tool.View || tool == UnityEditor.Tool.None) return false;
            Vector3 centre = Tools.handlePosition;
            return (mouse - HandleUtility.WorldToGUIPoint(centre)).magnitude <= 1.25f * Reach(centre, HandleUtility.GetHandleSize(centre));
        }

        // A left press with a tool other than the hand, not on a handle: a drag from it turns the view.
        private static bool pending;
        private static Vector2 pressedAt;
        private const float DragSlop = 8f; // a hand wobbles a few points during a click: measured, a 6 pt wobble was taken for an orbit and picked nothing

        /// <summary>Whether selecting the detector, or a part of it, holds the Scene view's camera to orbiting it.</summary>
        public static bool Locked
        {
            get => EditorPrefs.GetBool(LockedKey, true);
            set => EditorPrefs.SetBool(LockedKey, value);
        }

        /// <summary>True while the camera orbits: the lock is on and something of the detector is selected.</summary>
        public static bool Orbiting => Locked && DetectorSelected;

        /// <summary>True if what is selected is of the detector: the Detector itself, one of its parts or a solid picked out.</summary>
        public static bool DetectorSelected
        {
            get
            {
                if (Selection.activeObject is DetectorPartPanel) return true;
                if (OfDetector(Selection.activeGameObject)) return true;
                return PickedCentre(out _, out _);
            }
        }

        /// <summary>
        /// The part an object of the Hierarchy belongs to: the part's own object, or anything under it
        /// (its meshes); -1 for anything else. So that a part chosen at any depth is the part.
        /// </summary>
        public static int PartOf(DetectorRenderer renderer, GameObject candidate)
        {
            if (renderer == null || candidate == null || !renderer.IsGenerated(candidate)) return -1;
            for (Transform up = candidate.transform; up != null; up = up.parent)
            {
                int part = renderer.SubsystemOf(up.gameObject);
                if (part >= 0) return part;
            }
            return -1;
        }

        /// <summary>True for the Detector's own object and what it draws with (its parts); false for anything else, the figure beside it included.</summary>
        public static bool OfDetector(GameObject candidate)
        {
            if (candidate == null) return false;
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
                if (renderer != null && (candidate == renderer.gameObject || renderer.IsGenerated(candidate))) return true;
            return false;
        }

        /// <summary>The axis of the detector's frame the orbit is about: 0 x, 1 y, 2 z; -1 for none (a free orbit).</summary>
        public static int Axis
        {
            get => EditorPrefs.GetInt(AxisKey, -1);
            set => EditorPrefs.SetInt(AxisKey, Mathf.Clamp(value, -1, 2));
        }

        /// <summary>How many drags have been turned into orbits: for checking over MCP.</summary>
        public static int DragsTaken { get; private set; }

        private static DetectorView Detector
        {
            get
            {
                foreach (DetectorRenderer renderer in DetectorRenderer.All)
                    if (renderer != null && renderer.LastReport != null && renderer.LastReport.Loaded) return renderer.GetComponent<DetectorView>();
                return null;
            }
        }

        private static bool panning;
        private static int heldControl; // the control a drag was taken with, so that its release is seen to the end

        private static void OnGui(SceneView sceneView)
        {
            // a drag already taken is finished, even if the selection went meanwhile: its release frees the mouse
            bool holding = GUIUtility.hotControl != 0 && GUIUtility.hotControl == heldControl;
            if (!holding && (!Orbiting || sceneView.in2DMode))
            {
                pending = false;
                return;
            }
            UnityEngine.Event e = UnityEngine.Event.current;
            int id = GUIUtility.GetControlID(ControlHash, FocusType.Passive);
            // A drag from a press left to another tool: taken from whatever had the press (the
            // selection rectangle, a pick waiting for its release) once it has gone a few points.
            // Looked at before the switch, which hides mouse events from all but the control holding them.
            if (pending && e.type == EventType.MouseDrag && (e.mousePosition - pressedAt).magnitude > DragSlop)
            {
                pending = false;
                panning = false;
                GUIUtility.hotControl = heldControl = id;
                EditorGUIUtility.SetWantsMouseJumping(1);
                Turn(sceneView, e.mousePosition - pressedAt);
                DragsTaken++;
                e.Use();
                return;
            }
            if (e.type == EventType.MouseUp) pending = false;
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    // Orbit: the right button, or the left with the hand tool. Slide: Alt + left, Unity's own orbit.
                    pending = false;
                    bool slide = e.button == 0 && e.alt;
                    bool orbit = e.button == 1 || (e.button == 0 && !e.alt && Tools.current == UnityEditor.Tool.View);
                    if ((slide || orbit) && !(e.button == 0 && onHandle))
                    {
                        // a press this takes that never becomes a drag is a click: handed on at its release
                        tookAt = e.mousePosition;
                        tookClicks = e.clickCount;
                        tookButton = e.button;
                        tookMoved = 0f;
                        panning = slide;
                        GUIUtility.hotControl = heldControl = id;
                        EditorGUIUtility.SetWantsMouseJumping(1);
                        e.Use();
                    }
                    else if (e.button == 0 && !e.alt && !onHandle)
                    {
                        // Another tool: the press is left to it (a click selects); a drag from here turns the view.
                        pending = true;
                        pressedAt = e.mousePosition;
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl != id) break;
                    tookMoved = Mathf.Max(tookMoved, (e.mousePosition - tookAt).magnitude);
                    if (panning) Pan(sceneView, e.delta);
                    else Turn(sceneView, e.delta);
                    DragsTaken++;
                    e.Use();
                    break;
                case EventType.MouseUp:
                    pending = false;
                    if (GUIUtility.hotControl != id) break;
                    GUIUtility.hotControl = 0;
                    EditorGUIUtility.SetWantsMouseJumping(0);
                    // The left button pressed and released in one place: a click, which this took for an
                    // orbit that never came. It is the detector's to answer — on a part it picks that
                    // part, on nothing it lets go of what is picked (with the hand tool nothing else
                    // would: the click never reached anyone).
                    if (tookButton == 0 && !panning && tookMoved <= DragSlop && (e.mousePosition - tookAt).magnitude <= DragSlop)
                        DetectorLabels.ClickAt(sceneView, e.mousePosition, tookClicks >= 2);
                    e.Use();
                    break;
            }
        }

        private static Vector2 tookAt;
        private static int tookClicks, tookButton;
        private static float tookMoved;

        /// <summary>True if what the orbit goes round is an event's interaction point, not the detector's origin.</summary>
        public static bool AboutAnEvent => Detector != null && InteractionPoint.TryFind(EventQueue.Current, out _);

        /// <summary>
        /// What the orbit goes round, in the scene: the part of the detector that is picked out, if one
        /// is — a detector forty metres down the beamline is not looked at by turning about the
        /// interaction point, which swings it out of sight — else the interaction point of the event
        /// shown, or the detector's origin if no event is; the scene's origin if there is no detector.
        /// </summary>
        public static Vector3 Centre
        {
            get
            {
                DetectorView detector = Detector;
                if (detector == null) return Vector3.zero;
                if (PickedCentre(out Vector3 picked, out _)) return picked;
                return InteractionPoint.TryFind(EventQueue.Current, out Vec3 point) ? detector.DetectorToWorld(point) : detector.transform.position;
            }
        }

        /// <summary>The middle of what is picked out — one solid, or a whole part — and its name; false if nothing is.</summary>
        public static bool PickedCentre(out Vector3 centre, out string name)
        {
            centre = Vector3.zero;
            name = null;
            DetectorView detector = Detector;
            DetectorRenderer renderer = detector != null ? detector.GetComponent<DetectorRenderer>() : null;
            if (renderer == null) return false;
            // The selection says which part: the part selected in the Hierarchy (its own object or
            // anything under it), else the part picked out in the Scene view. A solid picked out
            // within that part narrows it to the solid; a highlight left from before does not count.
            int selected = PartOf(renderer, Selection.activeGameObject);
            int highlightedPart = renderer.HighlightedSolid >= 0 && renderer.HighlightedSolid < renderer.SolidCount ? renderer.SolidAt(renderer.HighlightedSolid).Subsystem : renderer.Highlighted;
            int whole = selected >= 0 ? selected : highlightedPart;
            if (whole < 0 || whole >= renderer.Subsystems.Count || renderer.Subsystems[whole].Hidden) return false;
            name = renderer.Subsystems[whole].Name;
            if (renderer.HighlightedSolid >= 0 && renderer.HighlightedSolid < renderer.SolidCount && renderer.SolidAt(renderer.HighlightedSolid).Subsystem == whole)
            {
                centre = renderer.WorldBoundsOfSolid(renderer.HighlightedSolid).center;
                return true;
            }
            Bounds bounds = renderer.WorldBoundsOf(whole);
            if (bounds.size.sqrMagnitude <= 0f) return false; // nothing of it is drawn
            centre = bounds.center;
            return true;
        }

        /// <summary>
        /// The section's wedge is cut about the part picked out too: its axis passes through that
        /// part's middle (the whole part's, also when one of its solids is picked — the wedge does
        /// not jump from solid to solid), and through the detector's origin when nothing is picked.
        /// </summary>
        public static void SectionFollowsPicked()
        {
            DetectorView detector = Detector;
            if (detector == null) return;
            DetectorRenderer renderer = detector.GetComponent<DetectorRenderer>();
            int part = renderer == null ? -1
                : renderer.HighlightedSolid >= 0 && renderer.HighlightedSolid < renderer.SolidCount ? renderer.SolidAt(renderer.HighlightedSolid).Subsystem
                : renderer.Highlighted;
            Vec3 origin = default;
            if (part >= 0 && part < renderer.Subsystems.Count && !renderer.Subsystems[part].Hidden)
            {
                Bounds bounds = renderer.WorldBoundsOf(part);
                if (bounds.size.sqrMagnitude > 0f)
                {
                    Vector3 p = detector.WorldToDetector.MultiplyPoint3x4(bounds.center);
                    origin = new Vec3(p.x, p.y, p.z);
                }
            }
            Vec3 was = detector.SectionOrigin;
            if (was.X == origin.X && was.Y == origin.Y && was.Z == origin.Z) return;
            detector.SectionOrigin = origin;
            SceneView.RepaintAll();
        }

        /// <summary>What the orbit goes round, in words.</summary>
        public static string CentreName =>
            PickedCentre(out _, out string picked) ? picked : AboutAnEvent ? "the interaction point" : "the origin";

        /// <summary>The direction in the scene of the axis the orbit is held to; null for a free orbit.</summary>
        public static Vector3? AxisInScene
        {
            get
            {
                int axis = Axis;
                DetectorView detector = Detector;
                if (axis < 0 || detector == null) return null;
                return detector.transform.TransformDirection(DetectorFrame.Direction(axis == 0 ? 1 : 0, axis == 1 ? 1 : 0, axis == 2 ? 1 : 0)).normalized;
            }
        }

        /// <summary>Slides a Scene view as a drag of so many points does: what is under the pointer stays under it.</summary>
        public static void Pan(SceneView sceneView, Vector2 delta)
        {
            Camera camera = sceneView.camera;
            float pixels = Mathf.Max(1, camera.pixelHeight);
            float perPixel = camera.orthographic
                ? 2f * camera.orthographicSize / pixels
                : 2f * sceneView.cameraDistance * Mathf.Tan(0.5f * camera.fieldOfView * Mathf.Deg2Rad) / pixels;
            Vector2 moved = delta * EditorGUIUtility.pixelsPerPoint * perPixel;
            Quaternion rotation = sceneView.rotation;
            sceneView.LookAtDirect(sceneView.pivot - rotation * Vector3.right * moved.x + rotation * Vector3.up * moved.y, rotation);
        }

        /// <summary>Brings the view back to look at the point it orbits — the interaction point, or the origin — as it is turned now.</summary>
        public static void CentreOnInteractionPoint(SceneView sceneView)
        {
            if (sceneView == null) return;
            sceneView.LookAt(Centre, sceneView.rotation, sceneView.size);
        }

        /// <summary>Turns a Scene view as a drag of so many pixels does under the lock.</summary>
        public static void Turn(SceneView sceneView, Vector2 delta)
        {
            Orbit(sceneView.pivot, sceneView.rotation, delta, Centre, AxisInScene, out Vector3 pivot, out Quaternion rotation);
            sceneView.LookAtDirect(pivot, rotation);
        }

        /// <summary>
        /// A view — the point it looks at and how it is turned — after a drag of so many pixels.
        /// The whole view goes round the centre as one piece, so the centre stays where it is on
        /// screen and as far from the eye, wherever the view happens to look.
        /// </summary>
        public static void Orbit(Vector3 pivot, Quaternion rotation, Vector2 delta, Vector3 centre, Vector3? about, out Vector3 newPivot, out Quaternion newRotation)
        {
            Quaternion turn;
            if (about == null)
            {
                // Free: up and down about the view's own level, round about the vertical.
                turn = Quaternion.AngleAxis(delta.x * DegreesPerPixel, Vector3.up) * Quaternion.AngleAxis(delta.y * DegreesPerPixel, rotation * Vector3.right);
            }
            else
            {
                Vector3 axis = about.Value;
                // The drag counts by how far it goes ACROSS the axis as the axis lies on screen: along it, nothing turns.
                var onScreen = new Vector2(Vector3.Dot(axis, rotation * Vector3.right), Vector3.Dot(axis, rotation * Vector3.up));
                Vector2 across = onScreen.sqrMagnitude > 1e-4f ? new Vector2(-onScreen.y, onScreen.x).normalized : Vector2.right; // seen end-on: left and right turn it
                turn = Quaternion.AngleAxis(-Vector2.Dot(new Vector2(delta.x, -delta.y), across) * DegreesPerPixel, axis);
            }
            newPivot = centre + turn * (pivot - centre);
            newRotation = turn * rotation;
        }
    }
}
