using System.Collections.Generic;
using Vec3 = RootView.Physics.Vec3;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// Names on the parts of a detector in the Scene view, and pointing at parts.
    ///
    /// Each subsystem — a daughter of the world, the unit the exploded view moves — gets its name,
    /// with a line to a point that is really on the part and as near as can be to its average
    /// location (the centre of its solids, as seen): found by casting rays at the part itself, from
    /// where that centre is on screen outward, through whatever the cuts have removed. A single
    /// solid that has been picked gets a name of its own, at its own centre. A part the cuts have removed entirely, or one too small
    /// to see, gets no name. (Pointing the line at the corner of the part's box, as the first version
    /// did, left names over empty space wherever a part is curved or cut.)
    ///
    /// Names are faint, so they sit over the detector without hiding it; the part under the pointer
    /// has its name drawn solid, and always shown. Of the rest, a name that would cover another is
    /// left out, and which one stays is settled so that it does not change from one frame to the
    /// next: a name that is on screen keeps its place for as long as it fits, and another only
    /// appears when there is room. (Choosing afresh each frame, nearest first, had the names of
    /// parts at equal depth — a beamline seen from the side — replace one another continuously.)
    /// Zooming in brings the others out.
    ///
    /// Clicking a solid picks that solid out, and clicking a name picks the whole subsystem; what is
    /// picked stays selected and is what the Inspector shows (<see cref="DetectorPartPanel"/>).
    /// Clicking it again — at once or later — flies the view to it. Clicking empty space lets it go.
    /// </summary>
    [InitializeOnLoad]
    public static class DetectorLabels
    {
        private const string EnabledPref = "RootView.Labels";
        private const float SmallestPartPixels = 14f;
        private const float FaintOpacity = 0.38f;
        private const double HoverInterval = 0.04;  // seconds between looks at what is under the pointer
        private const double AnchorBudget = 0.006;  // seconds per repaint spent finding anchors
        private const float ClickSlop = 8f;         // pixels the pointer may move and still have clicked

        /// <summary>Whether names are shown at all. Picking and framing work either way.</summary>
        public static bool Enabled
        {
            get => EditorPrefs.GetBool(EnabledPref, true);
            set => EditorPrefs.SetBool(EnabledPref, value);
        }

        /// <summary>How many of the names drawn at the last repaint are of parts with something in front of them.</summary>
        public static int LastBehind { get; private set; }

        /// <summary>The names drawn at the last repaint, for checking over MCP.</summary>
        public static IReadOnlyList<string> LastDrawn => lastDrawn;

        /// <summary>The part the pointer is on, by name, or null: the one drawn solid.</summary>
        public static string Hovered { get; private set; }

        /// <summary>Where each name was drawn at the last repaint, in the Scene view's GUI points: for checking over MCP.</summary>
        public static IEnumerable<KeyValuePair<string, Rect>> LastPlaced
        {
            get
            {
                foreach (Drawn label in lastRects) yield return new KeyValuePair<string, Rect>(label.Name, label.Rect);
            }
        }

        /// <summary>The name of the part under a point of a Scene view (GUI points), or null: what a click there acts on.</summary>
        public static string PartAt(SceneView sceneView, Vector2 point) =>
            Under(sceneView, point, out DetectorRenderer renderer, out int index) ? renderer.Subsystems[index].Name : null;

        /// <summary>How many pointer events of each kind reached this class: for checking that they do.</summary>
        public static int MovesSeen { get; private set; }
        public static int PressesSeen { get; private set; }
        /// <summary>Where the last pointer event was, as this class understood it (in the picture) and as it arrived.</summary>
        public static Vector2 LastPointer { get; private set; }
        public static Vector2 LastPointerRaw { get; private set; }
        /// <summary>The Scene view's camera area within its window, GUI points. Not used for the pointer; kept for checks made from outside the Scene view's own callback.</summary>
        public static Rect CameraArea(SceneView sceneView)
        {
            // The picture fills the window below its toolbar. Worked out from the camera's own size:
            // SceneView.cameraViewport answers (0, 0) here, which is the picture's corner in its own terms.
            float width = sceneView.camera.pixelWidth / EditorGUIUtility.pixelsPerPoint, height = sceneView.camera.pixelHeight / EditorGUIUtility.pixelsPerPoint;
            return new Rect(sceneView.position.width - width, sceneView.position.height - height, width, height);
        }

        /// <summary>Parts whose anchor is still being looked for, at the last repaint.</summary>
        public static int PendingAnchors { get; private set; }

        private static readonly List<string> lastDrawn = new List<string>();
        private static readonly List<Candidate> candidates = new List<Candidate>();
        private static readonly List<Rect> placed = new List<Rect>();
        private static readonly List<Drawn> lastRects = new List<Drawn>();
        private static readonly Dictionary<(DetectorRenderer, int), Anchor> anchors = new Dictionary<(DetectorRenderer, int), Anchor>();
        // The names that hold a place on screen: what makes the choice between competing names stable.
        private static readonly HashSet<(DetectorRenderer, int)> holding = new HashSet<(DetectorRenderer, int)>();
        private static readonly List<int> placedPriority = new List<int>();
        private static Vector2 pressedAt;
        private static bool pressed;
        private static int roundRobin;
        private static GUIStyle style;

        private struct Candidate
        {
            public string Name;
            public int Index;
            public float Distance;
            public Vector2 Anchor; // the point on the part, on screen, GUI points
            public bool Behind;    // something else is in front of that point
            public int Solid;      // the picked solid this names, or -1 for a subsystem
            public int Priority;   // 0: a picked solid's own name; 1: hovered or picked; 2: on screen already; 3: the rest
        }

        private struct Drawn
        {
            public Rect Rect;
            public DetectorRenderer Renderer;
            public int Index;
            public int Solid; // -1: the subsystem's name
            public string Name;
        }

        // A point on a part, kept in the detector's frame where the file puts the part (cm), so that
        // an exploded view moving the part moves it too.
        private sealed class Anchor
        {
            public bool Found;
            /// <summary>True if something else is in front of the point: the part is not in view there.</summary>
            public bool Behind;
            public Vec3 Point;
            public long Signature = long.MinValue; // the view it was found for
        }

        static DetectorLabels()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            SceneView.duringSceneGui -= OnSceneGui;
            SceneView.duringSceneGui += OnSceneGui;
            SceneView.beforeSceneGui -= BeforeSceneGui;
            SceneView.beforeSceneGui += BeforeSceneGui;
            Selection.selectionChanged -= FollowSelection;
            Selection.selectionChanged += FollowSelection;
        }

        // What is picked out is what is selected: when the selection moves to anything else — a view's
        // panel, an object of the scene, nothing — the part is let go.
        private static void FollowSelection()
        {
            if (Selection.activeObject is DetectorPartPanel) return;
            // A subsystem chosen in the Hierarchy is picked out as one chosen in the Scene view is:
            // the two are the same thing said two ways, and must not show two different states.
            GameObject chosen = Selection.activeGameObject;
            if (chosen != null)
                foreach (DetectorRenderer renderer in DetectorRenderer.All)
                {
                    int subsystem = OrbitCamera.PartOf(renderer, chosen); // the part, or anything under it (its meshes)
                    if (subsystem < 0) continue;
                    // Selected by a click on one of its elements: the element stays picked out.
                    if (picked.Renderer == renderer && picked.Subsystem == subsystem && picked.Solid >= 0 && renderer.HighlightedSolid == picked.Solid) return;
                    foreach (DetectorRenderer other in DetectorRenderer.All)
                        if (other != null && other != renderer) { other.Highlight(-1); other.HighlightSolid(-1); }
                    renderer.Highlight(subsystem);
                    picked = new Target { Renderer = renderer, Subsystem = subsystem, Solid = -1 };
                    SceneView.RepaintAll();
                    return;
                }
            if (picked.Renderer == null && !AnyHighlight()) return;
            picked = default;
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
            {
                if (renderer == null) continue;
                renderer.Highlight(-1);
                renderer.HighlightSolid(-1);
            }
            SceneView.RepaintAll();
        }

        private static bool AnyHighlight()
        {
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
                if (renderer != null && (renderer.Highlighted >= 0 || renderer.HighlightedSolid >= 0)) return true;
            return false;
        }

        // ---- the pointer -------------------------------------------------------------------------

        private struct Target
        {
            public DetectorRenderer Renderer;
            public int Subsystem;
            public int Solid; // -1: the subsystem as a whole
            public float Distance; // from the eye to the point met, world units; 0 for a name
            public bool Same(Target other) => Renderer == other.Renderer && Subsystem == other.Subsystem && Solid == other.Solid;
        }

        private static readonly int ClickControl = "RootView.DetectorLabels.Click".GetHashCode();
        private static Target picked;
        private static bool takesClick;
        private static string unityWouldSelect;
        private static Vector2 lookedAt = new Vector2(float.NaN, float.NaN);
        private static int pressedClicks;
        private static bool pressedOnNothing;
        private static Vector2 nothingAt;

        /// <summary>What is picked out, for checking over MCP: "subsystem" or "subsystem / volume", or null.</summary>
        public static string Picked
        {
            get
            {
                if (picked.Renderer == null || picked.Subsystem < 0 || picked.Subsystem >= picked.Renderer.Subsystems.Count) return null;
                string name = picked.Renderer.Subsystems[picked.Subsystem].Name;
                if (picked.Solid < 0 || picked.Solid >= picked.Renderer.SolidCount) return name;
                Geometry.DetectorBundle bundle = picked.Renderer.Bundle;
                return name + " / " + bundle.Name(bundle.Volumes[picked.Renderer.SolidAt(picked.Solid).Volume].Name);
            }
        }

        // With any other tool a click in the Scene view selects what is under it, and under it here
        // is a generated mesh object: a batch of many solids, of no use selected. So while the
        // pointer is on the detector the click is taken by a control of this class's own — the
        // ordinary way a Scene view tool keeps a click for itself — and Unity selects nothing.
        // A handle nearer the pointer (the move tool's arrows, say) still comes first.
        private static void Pointer(SceneView sceneView, Event current)
        {
            if (!sceneView.wantsMouseMove) sceneView.wantsMouseMove = true;
            int id = GUIUtility.GetControlID(ClickControl, FocusType.Passive);
            // The pointer exactly as the event gives it. This runs in the Scene view's own drawing
            // callback, where an event's position is in the very coordinates the names are drawn in
            // and Unity's picking expects — nothing to convert. (It was once "converted" through
            // screen coordinates, calibrated on simulated events; real ones arrive differently, and
            // for a real mouse that put the pointer 26 points — the toolbar's height — above where
            // it was. Names could not be clicked at all and thin solids were missed.)
            Vector2 mouse = current.mousePosition;
            bool viewing = Tools.viewToolActive || current.alt;

            // A double click, told by this class's own count of presses as well as the event's: two
            // presses of the left button within 0.4 s and a few points of one another.
            if (current.rawType == EventType.MouseDown && current.button == 0 && !current.alt && !current.shift && !EditorGUI.actionKey)
            {
                double now = EditorApplication.timeSinceStartup;
                bool second = current.clickCount == 2 || (now - lastPressAt < 0.4 && (mouse - lastPressWhere).magnitude <= 2f * ClickSlop);
                Note($"raw press at {mouse}: clickCount={current.clickCount} since the last {(now - lastPressAt):0.00} s -> {(second ? "double" : "single")}");
                lastPressAt = second ? -1 : now; // a third press starts afresh
                lastPressWhere = mouse;
                if (second) Twice(sceneView, mouse);
            }

            if (current.rawType == EventType.MouseUp && current.button == 0)
                Note($"raw release at {mouse}: {(mouse - lastPressWhere).magnitude:0.0} pt from the press, held by {(GUIUtility.hotControl == id ? "the detector's click" : GUIUtility.hotControl == 0 ? "nobody" : "another control")}");

            // Over something a click picks — a part of the detector, or a name — the pointer is a
            // pointing hand, as over a link.
            overClickable = !current.alt && GUIUtility.hotControl == 0 && (Hovered != null || OverSelectable || OnLabel(mouse, out _) || OutreachPick.At(sceneView, mouse, out _, out _));
            HandArea(sceneView);
            if (overClickable && current.type == EventType.MouseMove && viewCursor != null)
                viewCursor.Invoke(null, new object[] { null, Vector2.zero, MouseCursor.Link });
            if (current.type == EventType.Repaint) HandCursorShown = overClickable;

            // With the hand tool the left button is Unity's for moving the view, and it selects
            // nothing. A press and release without a drag is still a click on a part: noticed here
            // by the event's raw type, since Unity has used it by now, and left as it is.
            if (Tools.viewToolActive && !current.alt && current.button == 0)
            {
                if (current.rawType == EventType.MouseDown)
                {
                    pressed = true;
                    pressedAt = mouse;
                    pressedClicks = current.clickCount;
                }
                else if (current.rawType == EventType.MouseUp && pressed)
                {
                    pressed = false;
                    if ((mouse - pressedAt).magnitude <= ClickSlop)
                    {
                        Click(sceneView, mouse, pressedClicks >= 2);
                        Note($"hand-tool click at {mouse}: picked={Picked ?? "none"} selection={(Selection.activeObject != null ? Selection.activeObject.name : "none")}");
                    }
                }
            }
            // With every tool, a click on nothing — the void beside the detector — lets go of what is
            // picked out. Such a press is not this class's to take (nothing of the detector is under
            // it), so it is noticed by the event's raw type and left to whoever wants it; if it is
            // released where it was pressed, still on nothing, the part picked out is let go. (It was
            // left to Unity, which unselects on an empty click — but not while the orbit camera holds
            // the press back to see whether it becomes a drag, and the part stayed picked.)
            if (!current.alt && current.button == 0)
            {
                if (current.rawType == EventType.MouseDown)
                {
                    pressedOnNothing = !TargetAt(sceneView, mouse, out _);
                    nothingAt = mouse;
                }
                else if (current.rawType == EventType.MouseUp && pressedOnNothing)
                {
                    pressedOnNothing = false;
                    if ((mouse - nothingAt).magnitude <= ClickSlop && !TargetAt(sceneView, mouse, out _))
                    {
                        LetGo();
                        Note($"click on nothing at {mouse} with {Tools.current}: let go");
                    }
                }
            }
            switch (current.GetTypeForControl(id))
            {
                case EventType.Layout:
                    // Looked at afresh if the pointer has moved, so that what a press is about to
                    // land on is known before the press arrives.
                    // (Without asking Unity what it would select: that draws a picture of its own,
                    // which may not be begun while the view is being laid out — it filled the
                    // console with "tried to begin rendering" assertions. A pointer event asks.)
                    if (mouse != lookedAt) Look(sceneView, mouse, false);
                    if (!viewing && takesClick) HandleUtility.AddDefaultControl(id);
                    break;
                case EventType.MouseMove:
                    MovesSeen++;
                    Look(sceneView, mouse);
                    break;
                case EventType.MouseDown:
                    if (current.button == 0)
                        Note($"press at {mouse}: tool={Tools.current} viewing={viewing} over={Hovered ?? "nothing"} onName={OnLabel(mouse, out _)} detectorNearest={takesClick} unityWould={unityWouldSelect ?? "-"} mine={(HandleUtility.nearestControl == id)}");
                    if (current.button != 0 || viewing || HandleUtility.nearestControl != id) break;
                    PressesSeen++;
                    GUIUtility.hotControl = id;
                    pressedAt = mouse;
                    pressedClicks = current.clickCount;
                    current.Use();
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id) current.Use();
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl != id) break;
                    GUIUtility.hotControl = 0;
                    current.Use();
                    if ((mouse - pressedAt).magnitude <= ClickSlop) Click(sceneView, mouse, pressedClicks >= 2);
                    Note($"release: picked={Picked ?? "none"} selection={(Selection.activeObject != null ? Selection.activeObject.name : "none")}");
                    break;
            }
            LastPointer = mouse;
            LastPointerRaw = current.mousePosition;
        }

        // A click at a point of the picture. On a solid it picks that solid, on a name the whole
        // subsystem; on what is picked already it flies the view there. On nothing, it lets go.
        // The second press of a double click brings that point to the middle of the view.
        /// <summary>A click at a point of a Scene view, from whoever took the press (the orbit camera): as <see cref="Click"/>.</summary>
        public static void ClickAt(SceneView sceneView, Vector2 mouse, bool twice)
        {
            pressed = false; // not also by the hand tool's own noticing of the same press
            pressedOnNothing = false;
            if (twice) Twice(sceneView, mouse); // the hand tool's press never reached this class
            Click(sceneView, mouse, twice);
            Note($"click handed on by the orbit camera at {mouse}: picked={Picked ?? "none"}");
        }

        /// <summary>
        /// Where a view would look if the point of the picture under <paramref name="mouse"/> were
        /// brought to its middle: moved across the view only — the point where the pointer's ray
        /// meets the plane through what the view looks at now, square to the view. Neither nearer
        /// nor further, and the zoom as it is.
        /// </summary>
        public static Vector3 CentreAcross(SceneView sceneView, Ray pointer)
        {
            Vector3 forward = sceneView.rotation * Vector3.forward;
            float toward = Vector3.Dot(pointer.direction, forward);
            if (Mathf.Abs(toward) < 1e-6f) return sceneView.pivot;
            return pointer.origin + pointer.direction * (Vector3.Dot(sceneView.pivot - pointer.origin, forward) / toward);
        }

        /// <summary>How many times a double click has moved a view's middle (for checking).</summary>
        public static int Recentred { get; private set; }

        // Two clicks: what is under the pointer comes to the middle of the view, across it only.
        // Taken by the press's raw type, whoever else takes the press (a tool, the orbit camera,
        // Unity's own selection) and whatever is under it, the void included.
        /// <summary>True while the last drawing of a Scene view asked for the pointing-hand cursor (for checking).</summary>
        public static bool HandCursorShown { get; private set; }

        /// <summary>True while the pointer is on something of the scene that a click selects through Unity (the figure, an object carrying a cut).</summary>
        public static bool OverSelectable { get; private set; }

        private static readonly System.Reflection.MethodInfo sceneCursor = typeof(SceneView).GetMethod("AddCursorRect",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static, null, new[] { typeof(Rect), typeof(MouseCursor) }, null);

        private static readonly System.Reflection.MethodInfo viewCursor = typeof(EditorGUIUtility).GetMethod("SetCurrentViewCursor",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static, null, new[] { typeof(Texture2D), typeof(Vector2), typeof(MouseCursor) }, null);

        /// <summary>How many times the pointing hand has been asked for (for checking).</summary>
        public static int HandCursorAsked { get; private set; }

        // The pointing hand, kept in the Scene view's own list of cursor areas for as long as the
        // pointer is over something a click picks. The Scene view decides its cursor from that list
        // at every pointer move and every repaint, and empties the list at each repaint: an area
        // added only while drawing is gone by the next move, and the cursor flickered between the
        // hand and the arrow. So the area is put back before each event is handled (and again
        // after), and taken out when the pointer moves off.
        private static bool overClickable;
        private static readonly System.Reflection.FieldInfo sceneAreas = typeof(SceneView).GetField("s_MouseRects", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        private static object handArea;
        private static Rect handAreaRect;

        private static void HandArea(SceneView sceneView)
        {
            if (!(sceneAreas?.GetValue(null) is System.Collections.IList areas)) return;
            var whole = new Rect(0f, 0f, sceneView.position.width, sceneView.position.height);
            if (handArea != null && (!overClickable || handAreaRect != whole))
            {
                while (areas.Contains(handArea)) areas.Remove(handArea);
                handArea = null;
            }
            if (!overClickable) return;
            if (handArea == null)
            {
                System.Type area = sceneAreas.FieldType.GetGenericArguments()[0];
                try { handArea = System.Activator.CreateInstance(area, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, new object[] { whole, MouseCursor.Link }, null); }
                catch (System.Exception) { handArea = null; return; }
                handAreaRect = whole;
            }
            if (!areas.Contains(handArea)) areas.Add(handArea);
            HandCursorAsked++;
        }

        // Before the Scene view handles an event: the hand's area back in its list (see HandArea).
        private static void BeforeSceneGui(SceneView sceneView)
        {
            if (DetectorRenderer.All.Count > 0 && EditorWindow.mouseOverWindow == sceneView) HandArea(sceneView);
        }

        private static double recentredAt = -1;
        private static double lastPressAt = -1;
        private static Vector2 lastPressWhere;

        /// <summary>How many times a double click has flown the view to a part (for checking).</summary>
        public static int FlownTo { get; private set; }

        // The second press of a double click: on the detector the view flies to the part under the
        // pointer, picked as a whole, which the orbit then turns round; on nothing, the point under
        // the pointer comes to the middle of the view. (It went up to the whole detector instead,
        // and a double click on a part was read as "not zooming towards it".)
        private static void Twice(SceneView sceneView, Vector2 mouse)
        {
            if (TargetAt(sceneView, mouse, out Target target)) FlyTo(sceneView, target);
            else Recentre(sceneView, mouse);
        }

        /// <summary>The part picked out as a whole, and the view framed on it, as Unity's Frame Selected does.</summary>
        private static void FlyTo(SceneView sceneView, Target target)
        {
            // once for a double click, by whichever way it is noticed first (see Recentre)
            if (EditorApplication.timeSinceStartup - recentredAt < 0.4) return;
            recentredAt = EditorApplication.timeSinceStartup;
            if (target.Renderer == null || target.Subsystem < 0) return;
            if (picked.Renderer != target.Renderer || picked.Subsystem != target.Subsystem || picked.Solid >= 0) Pick(target.Renderer, target.Subsystem, -1);
            Bounds bounds = target.Renderer.WorldBoundsOf(target.Subsystem);
            if (bounds.size.sqrMagnitude <= 0f) return; // nothing of it is drawn
            sceneView.Frame(bounds, false);
            FlownTo++;
            Note($"double click: view flown to {target.Renderer.Subsystems[target.Subsystem].Name}, {bounds.size.magnitude:0.0} m across");
        }

        private static void Recentre(SceneView sceneView, Vector2 mouse)
        {
            // once for a double click, by whichever way it is noticed first (the press itself, or
            // the click the orbit camera hands on at its release)
            if (EditorApplication.timeSinceStartup - recentredAt < 0.4) return;
            recentredAt = EditorApplication.timeSinceStartup;
            Vector3 centre = CentreAcross(sceneView, HandleUtility.GUIPointToWorldRay(mouse));
            sceneView.LookAt(centre, sceneView.rotation, sceneView.size, sceneView.orthographic, false);
            Recentred++;
            Note($"double click at {mouse}: view's middle to {centre}");
        }

        private static void Click(SceneView sceneView, Vector2 mouse, bool twice)
        {
            // The second press of a double click has already been answered (see Twice); its release
            // picks nothing and lets go of nothing.
            if (twice) return;
            // a tower or a cone (drawn over the glass detector) before the detector behind it
            if (OutreachPick.At(sceneView, mouse, out OutreachLayer.TowerRecord tower, out OutreachLayer.ConeRecord cone))
            {
                OutreachPick.Show(tower, cone);
                Note($"click at {mouse}: " + (tower != null ? $"tower of {tower.Energy:G4} GeV" : $"cone of {cone.Jet.Energy:G4} GeV"));
                return;
            }
            OutreachPick.Close();
            if (!TargetAt(sceneView, mouse, out Target target))
            {
                LetGo();
                return;
            }
            // From the whole down: a first click on a part picks the part as a whole (as listed in the
            // Hierarchy); a further click on the part picked out picks the solid under the pointer
            // within it. A double click flies the view to the part (see Twice).
            bool samePart = picked.Renderer == target.Renderer && picked.Subsystem == target.Subsystem;
            if (!samePart) Pick(target.Renderer, target.Subsystem, -1);
            else if (target.Solid >= 0 && target.Solid != picked.Solid) Pick(target.Renderer, target.Subsystem, target.Solid);
            // else: the same solid again (or the part's name again) — nothing deeper to go to
            SceneView.RepaintAll();
        }

        /// <summary>Picks out a solid of a subsystem (solid -1: the whole subsystem), selects it, and shows it in the Inspector.</summary>
        /// <summary>
        /// A click on nothing of the detector: whatever of it is picked out is let go, and unselected
        /// if it is what is selected — with every tool, the hand included (whose clicks Unity does not
        /// use to select). Anything else that is selected is left alone.
        /// </summary>
        public static void LetGo()
        {
            Object selected = Selection.activeObject;
            bool ours = selected is DetectorPartPanel || (selected is GameObject chosen && (chosen.GetComponentInParent<DetectorPart>() != null || OrbitCamera.OfDetector(chosen)));
            if (ours) Selection.activeObject = null; // and FollowSelection lets the highlight go
            picked = default;
            // and whatever of the event is picked out: a particle (its track heavier, the rest faint),
            // a calorimeter tower or a jet cone
            EventSelection.Particle = -1;
            OutreachPick.Close();
            GeometryWindow.ChooseNone(); // the parts chosen together in the Detectors window
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
            {
                if (renderer == null) continue;
                renderer.Highlight(-1);
                renderer.HighlightSolid(-1);
            }
            SceneView.RepaintAll();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }

        public static void Pick(DetectorRenderer renderer, int subsystem, int solid)
        {
            foreach (DetectorRenderer other in DetectorRenderer.All)
            {
                if (other == null || other == renderer) continue;
                other.Highlight(-1);
                other.HighlightSolid(-1);
            }
            if (solid >= 0) renderer.HighlightSolid(solid);
            else renderer.Highlight(subsystem);
            picked = new Target { Renderer = renderer, Subsystem = subsystem, Solid = solid };
            // What is selected is the part's own object — the one listed under the detector in the
            // Hierarchy — so that the Inspector shows its component, and the move tool moves it. Only
            // selected: an Inspector that is open shows it, and no window is opened for it.
            GameObject part = renderer.ObjectOf(subsystem);
            if (part != null) InspectorAccess.Select(part);
            else DetectorPartPanel.Show(renderer, subsystem, solid, open: false);
            SceneView.RepaintAll();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews(); // the Inspector: the same object, another element of it
        }

        private static bool OnLabel(Vector2 mouse, out Drawn found)
        {
            foreach (Drawn label in lastRects)
                if (label.Rect.Contains(mouse))
                {
                    found = label;
                    return true;
                }
            found = default;
            return false;
        }

        // What is under a point of the picture: a name first (the whole subsystem), then the detector
        // itself (one solid of it).
        private static bool TargetAt(SceneView sceneView, Vector2 mouse, out Target target)
        {
            target = default;
            if (OnLabel(mouse, out Drawn label))
            {
                target = new Target { Renderer = label.Renderer, Subsystem = label.Index, Solid = label.Solid };
                return true;
            }
            Ray ray = RayThrough(sceneView, mouse);
            if (DetectorSceneInput.TryPick(sceneView.camera, ray, out Vector3 met, out DetectorRenderer renderer, out DetectorRenderer.Hit hit) &&
                hit.Subsystem >= 0 && hit.Subsystem < renderer.Subsystems.Count)
            {
                target = new Target { Renderer = renderer, Subsystem = hit.Subsystem, Solid = hit.Solid, Distance = Vector3.Dot(met - ray.origin, ray.direction) };
                return true;
            }
            return false;
        }

        // Whether a click at a point is the detector's to take, or Unity's.
        //
        // The detector is big and nearly always behind the pointer; taking every click that has it
        // behind would leave nothing else in the scene selectable there — the figure standing in
        // front of it, a cut's gizmo, the user's own objects. So Unity is asked what it would
        // select (the generated meshes are invisible to it), and if that is nearer the eye than
        // the detector's surface the click is left to Unity, which then selects it as it always does.
        private static bool DetectorIsNearest(SceneView sceneView, Vector2 mouse, out string unityWould)
        {
            unityWould = null;
            if (!TargetAt(sceneView, mouse, out Target target)) return false;
            GameObject other = HandleUtility.PickGameObject(mouse, false);
            if (other == null) return true;
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
                if (renderer != null && renderer.IsGenerated(other)) return true; // not expected: they are hidden from picking
            unityWould = other.name;
            if (target.Solid < 0) return true; // a name is drawn over everything
            Renderer[] bodies = other.GetComponentsInChildren<Renderer>();
            if (bodies.Length == 0) return false; // an icon or a gizmo: drawn over everything too
            Ray ray = RayThrough(sceneView, mouse);
            float nearest = float.MaxValue;
            foreach (Renderer body in bodies)
                if (body.bounds.IntersectRay(ray, out float distance)) nearest = Mathf.Min(nearest, Mathf.Max(0f, distance));
            return nearest > target.Distance;
        }

        private static bool Under(SceneView sceneView, Vector2 mouse, out DetectorRenderer renderer, out int index)
        {
            bool found = TargetAt(sceneView, mouse, out Target target);
            renderer = target.Renderer;
            index = target.Subsystem;
            return found;
        }

        // The eye ray through a point of the view, from the view's own camera. Not HandleUtility's:
        // that one goes through whichever camera the handles were last set up for, and before the
        // Scene view has drawn it need not be this one.
        private static Ray RayThrough(SceneView sceneView, Vector2 guiPoint)
        {
            Camera camera = sceneView.camera;
            Vector2 pixel = EditorGUIUtility.PointsToPixels(guiPoint);
            return camera.ScreenPointToRay(new Vector3(pixel.x, camera.pixelHeight - pixel.y, 0f));
        }

        /// <summary>Finds what the pointer is on, and repaints if that changed.</summary>
        private static void Look(SceneView sceneView, Vector2 mouse, bool askUnity = true)
        {
            lookedAt = mouse;
            LooksDone++;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            // A pointer that has left the picture is on nothing; asking the camera for a ray through
            // a point outside its view only earns an error in the console.
            Camera eye = sceneView.camera;
            bool inPicture = mouse.x >= 0 && mouse.y >= 0 &&
                             mouse.x <= eye.pixelWidth / EditorGUIUtility.pixelsPerPoint && mouse.y <= eye.pixelHeight / EditorGUIUtility.pixelsPerPoint;
            string found = inPicture && Under(sceneView, mouse, out DetectorRenderer renderer, out int index) ? renderer.Subsystems[index].Name : null;
            if (askUnity) takesClick = found != null && DetectorIsNearest(sceneView, mouse, out unityWouldSelect);
            // Not asked: as it was for the same part, and the detector's until a pointer event says otherwise.
            else takesClick = found != null && (found != Hovered || takesClick);
            if (found == null) unityWouldSelect = null;
            // Beside the detector's parts, the things of the scene a click selects through Unity: the
            // figure, an object carrying a cut. Unity is asked (a picking pass) only when the pointer
            // is within such a thing's box.
            if (askUnity)
            {
                bool onOther = false;
                if (inPicture && found == null)
                {
                    Ray ray = RayThrough(sceneView, mouse);
                    bool near = false;
                    void Try(Component thing)
                    {
                        if (near || thing == null || !thing.gameObject.activeInHierarchy) return;
                        foreach (Renderer body in thing.GetComponentsInChildren<Renderer>())
                            if (body.enabled && body.bounds.IntersectRay(ray)) { near = true; return; }
                    }
                    foreach (DetectorRenderer one in DetectorRenderer.All)
                        if (one != null) Try(one.GetComponentInChildren<ScaleFigure>(false));
                    foreach (DetectorCut cut in DetectorCut.All) Try(cut);
                    onOther = near && HandleUtility.PickGameObject(mouse, false) != null;
                }
                if (onOther != OverSelectable)
                {
                    OverSelectable = onOther;
                    sceneView.Repaint();
                }
            }
            LastLookMilliseconds = watch.Elapsed.TotalMilliseconds;
            if (found == Hovered) return;
            Hovered = found;
            sceneView.Repaint();
        }

        // The last presses and what was done with them: what a report of "it did not select" is checked against.
        private static readonly List<string> clickLog = new List<string>();
        public static IReadOnlyList<string> ClickLog => clickLog;

        private static void Note(string what)
        {
            clickLog.Add(System.DateTime.Now.ToString("HH:mm:ss.f") + " " + what);
            if (clickLog.Count > 40) clickLog.RemoveAt(0);
        }

        /// <summary>How many times the pointer was looked under, and how long the last look took: for checking the cost.</summary>
        public static int LooksDone { get; private set; }
        public static double LastLookMilliseconds { get; private set; }

        // ---- the names ---------------------------------------------------------------------------

        private static void OnSceneGui(SceneView sceneView)
        {
            if (DetectorRenderer.All.Count > 0) Pointer(sceneView, Event.current);
            if (Event.current.type != EventType.Repaint) return;
            LabelSpace.Begin(sceneView.GetInstanceID(), LabelSpace.Picked);
            LabelSpace.Begin(sceneView.GetInstanceID(), LabelSpace.PartNames);
            lastDrawn.Clear();
            lastRects.Clear();
            PendingAnchors = 0;
            LastBehind = 0;
            if (!Enabled) return;
            double deadline = EditorApplication.timeSinceStartup + AnchorBudget;
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
                if (renderer != null) Draw(sceneView, renderer, deadline);
            // Anchors still to find: come back for them, a few at a time.
            if (PendingAnchors > 0) sceneView.Repaint();
        }

        // What an anchor depends on: the cuts, and roughly where the view looks from (an anchor
        // found from one side can be hidden from the other).
        private static long Signature(SceneView sceneView, DetectorRenderer renderer)
        {
            unchecked
            {
                long h = 17;
                void Add(float x, float step) => h = h * 31 + Mathf.RoundToInt(x / step);
                Vector4 section = Shader.GetGlobalVector("_RVSection");
                Add(section.x, 1f); Add(section.y, 1f); Add(section.z, 0.02f); Add(section.w, 0.02f);
                Vector4 plane = Shader.GetGlobalVector("_RVCameraCut");
                Add(plane.x, 1f); Add(plane.y, 0.05f);
                foreach (DetectorCut cut in DetectorCut.All)
                {
                    Vector4 sphere = cut.Sphere;
                    Add(sphere.x, 0.05f); Add(sphere.y, 0.05f); Add(sphere.z, 0.05f); Add(sphere.w, 0.05f);
                    Vector3 half = cut.HalfExtents, turned = cut.transform.eulerAngles;
                    Add(cut.ShapeCode, 1f); Add(half.x, 0.05f); Add(half.y, 0.05f); Add(half.z, 0.05f);
                    Add(turned.x, 2f); Add(turned.y, 2f); Add(turned.z, 2f);
                }
                // Where the view looks from, in steps small against what it shows: the point nearest
                // a part's centre as seen is another point from another place.
                Vector3 forward = sceneView.camera.transform.forward;
                Add(forward.x, 0.04f); Add(forward.y, 0.04f); Add(forward.z, 0.04f);
                Vector3 eye = sceneView.camera.transform.position;
                float step = Mathf.Max(0.01f, 0.08f * sceneView.size);
                Add(eye.x, step); Add(eye.y, step); Add(eye.z, step);
                Add(renderer.LastReport.VisLevel, 1f);
                return h;
            }
        }

        // Looks for the point of the part nearest its average location as seen: rays at the part alone,
        // through what is cut away, from where its centre is on screen outward over its box. A point
        // where the part is in plain view is taken if there is one close by; otherwise the nearest
        // point at all, marked as behind something.
        private static Anchor FindAnchor(SceneView sceneView, DetectorRenderer renderer, int index, Rect box, Vector2 centre, long signature)
        {
            var anchor = new Anchor { Signature = signature };
            const int Steps = 7;
            var points = new List<Vector2> { centre };
            for (int i = 0; i < Steps; i++)
                for (int j = 0; j < Steps; j++)
                    points.Add(new Vector2(box.xMin + (i + 0.5f) / Steps * box.width, box.yMin + (j + 0.5f) / Steps * box.height));
            points.Sort((a, b) => (a - centre).sqrMagnitude.CompareTo((b - centre).sqrMagnitude));
            float near = 0.22f * Mathf.Max(box.width, box.height); // "close by": within this of the first point found
            Vector2 firstAt = default;
            foreach (Vector2 gui in points)
            {
                if (anchor.Found && (gui - firstAt).magnitude > near) break; // nothing in plain view close enough
                Ray ray = RayThrough(sceneView, gui);
                if (!DetectorSceneInput.TryPick(sceneView.camera, ray, renderer, index, out Vector3 world, out _, out _)) continue;
                // The same ray at the whole detector: if it meets another part first, this one is behind it there.
                bool behind = DetectorSceneInput.TryPick(sceneView.camera, ray, out _, out DetectorRenderer first, out DetectorRenderer.Hit firstHit) &&
                              (first != renderer || firstHit.Subsystem != index);
                if (anchor.Found && behind) continue;
                if (!anchor.Found) firstAt = gui;
                anchor.Point = renderer.Subsystems[index].FromDrawn(DetectorFrame.ToDetector(renderer.transform.InverseTransformPoint(world)));
                anchor.Found = true;
                anchor.Behind = behind;
                if (!behind) break;
            }
            return anchor;
        }

        private static void Draw(SceneView sceneView, DetectorRenderer renderer, double deadline)
        {
            Camera camera = sceneView.camera;
            long signature = Signature(sceneView, renderer);
            IReadOnlyList<DetectorRenderer.Subsystem> parts = renderer.Subsystems;
            candidates.Clear();
            for (int n = 0; n < parts.Count; n++)
            {
                // Round robin, so that when time runs out it is not always the same parts that wait.
                int index = (n + roundRobin) % parts.Count;
                DetectorRenderer.Subsystem part = parts[index];
                if (part.Solids == 0 || string.IsNullOrEmpty(part.Name)) continue;
                // The part's box on screen, where the exploded view put it.
                float left = float.MaxValue, right = float.MinValue, top = float.MaxValue, bottom = float.MinValue, nearest = float.MaxValue;
                bool behind = false;
                for (int corner = 0; corner < 8; corner++)
                {
                    var p = part.ToDrawn(new Vec3((corner & 1) == 0 ? part.Min.X : part.Max.X, (corner & 2) == 0 ? part.Min.Y : part.Max.Y,
                                     (corner & 4) == 0 ? part.Min.Z : part.Max.Z));
                    Vector3 world = renderer.transform.TransformPoint(DetectorFrame.Point(p));
                    float depth = Vector3.Dot(world - camera.transform.position, camera.transform.forward);
                    if (!camera.orthographic && depth <= camera.nearClipPlane) behind = true; // an orthographic view has nothing behind it
                    Vector2 gui = HandleUtility.WorldToGUIPoint(world);
                    left = Mathf.Min(left, gui.x); right = Mathf.Max(right, gui.x);
                    top = Mathf.Min(top, gui.y); bottom = Mathf.Max(bottom, gui.y);
                    nearest = Mathf.Min(nearest, Mathf.Max(depth, 0f));
                }
                bool hovered = part.Name == Hovered;
                bool picked = renderer.Highlighted == index || (DetectorLabels.picked.Renderer == renderer && DetectorLabels.picked.Subsystem == index && DetectorLabels.picked.Solid < 0);
                if (!hovered && !picked && (behind || Mathf.Max(right - left, bottom - top) < SmallestPartPixels)) continue;
                // Only what can be on screen is looked at.
                var box = Rect.MinMaxRect(Mathf.Max(left, 0f), Mathf.Max(top, 0f),
                                          Mathf.Min(right, sceneView.position.width), Mathf.Min(bottom, sceneView.position.height));
                if (box.width <= 0 || box.height <= 0) continue;

                anchors.TryGetValue((renderer, index), out Anchor anchor);
                if (anchor == null || anchor.Signature != signature)
                {
                    if (EditorApplication.timeSinceStartup < deadline)
                    {
                        Anchor hadBefore = anchor;
                        Vector3 centreWorld = renderer.transform.TransformPoint(DetectorFrame.Point(part.ToDrawn(part.Centre)));
                        Vector2 centre = camera.orthographic || Vector3.Dot(centreWorld - camera.transform.position, camera.transform.forward) > camera.nearClipPlane
                            ? HandleUtility.WorldToGUIPoint(centreWorld)
                            : box.center;
                        // The centre may be off screen while part of the box is not: then from the nearest point of what shows.
                        centre = new Vector2(Mathf.Clamp(centre.x, box.xMin, box.xMax), Mathf.Clamp(centre.y, box.yMin, box.yMax));
                        anchor = FindAnchor(sceneView, renderer, index, box, centre, signature);
                        // A thin part can slip between the rays from one view to the next. Its name
                        // does not go out for that: the point it had stands, while it has not been cut away.
                        if (!anchor.Found && hadBefore != null && hadBefore.Found)
                        {
                            DetectorView cuts = renderer.GetComponent<DetectorView>();
                            if (cuts == null || !cuts.isActiveAndEnabled || !cuts.IsCutAway(part.ToDrawn(hadBefore.Point), camera))
                            {
                                anchor.Found = true;
                                anchor.Point = hadBefore.Point;
                                anchor.Behind = hadBefore.Behind;
                            }
                        }
                        anchors[(renderer, index)] = anchor;
                    }
                    else PendingAnchors++;
                }
                // Until a part's point is found it has no name; once found, an older one stands in
                // while a newer is looked for, so names do not blink as the view turns.
                if (anchor == null || !anchor.Found) continue;
                Vector3 at = renderer.transform.TransformPoint(DetectorFrame.Point(part.ToDrawn(anchor.Point)));
                if (!camera.orthographic && Vector3.Dot(at - camera.transform.position, camera.transform.forward) <= camera.nearClipPlane) continue;
                candidates.Add(new Candidate
                {
                    Name = part.Name, Index = index, Solid = -1, Anchor = HandleUtility.WorldToGUIPoint(at), Behind = anchor.Behind,
                    Distance = nearest,
                    // The hovered and the picked part go first, so their names are placed whatever else
                    // is dropped; then the names that are on screen already; then the rest.
                    Priority = hovered || picked ? 1 : (holding.Contains((renderer, index)) ? 2 : 3),
                });
            }
            roundRobin++;
            // A single solid that is picked: named for itself, at its own centre, before all the rest.
            if (DetectorLabels.picked.Renderer == renderer && DetectorLabels.picked.Solid >= 0 && DetectorLabels.picked.Solid < renderer.SolidCount)
            {
                Bounds bounds = renderer.WorldBoundsOfSolid(DetectorLabels.picked.Solid);
                if (camera.orthographic || Vector3.Dot(bounds.center - camera.transform.position, camera.transform.forward) > camera.nearClipPlane)
                {
                    DetectorRenderer.Solid solid = renderer.SolidAt(DetectorLabels.picked.Solid);
                    candidates.Add(new Candidate
                    {
                        Name = renderer.Bundle.Name(renderer.Bundle.Volumes[solid.Volume].Name), Index = solid.Subsystem, Solid = DetectorLabels.picked.Solid,
                        Anchor = HandleUtility.WorldToGUIPoint(bounds.center), Distance = 0f, Priority = 0,
                    });
                }
            }
            // By standing, then nearest first, then in the file's order: never by anything that changes
            // from one frame to the next of its own accord.
            candidates.Sort((a, b) =>
            {
                if (a.Priority != b.Priority) return a.Priority.CompareTo(b.Priority);
                int byDistance = a.Distance.CompareTo(b.Distance);
                return byDistance != 0 ? byDistance : a.Index.CompareTo(b.Index);
            });

            if (style == null)
            {
                style = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleCenter, padding = new RectOffset(5, 5, 2, 2), fontSize = 11,
                    normal = { textColor = Color.white },
                };
            }
            placed.Clear();
            placedPriority.Clear();
            int space = sceneView.GetInstanceID();
            Rect window = new Rect(0, 0, sceneView.position.width, sceneView.position.height);
            Color before = GUI.color;
            Handles.BeginGUI();
            foreach (Candidate candidate in candidates)
            {
                bool solid = candidate.Solid >= 0 || candidate.Name == Hovered || renderer.Highlighted == candidate.Index ||
                             (DetectorLabels.picked.Renderer == renderer && DetectorLabels.picked.Subsystem == candidate.Index && DetectorLabels.picked.Solid < 0);
                Vector2 size = style.CalcSize(new GUIContent(candidate.Name));
                const float Lift = 18f; // the name sits this far above its point
                var rect = new Rect(candidate.Anchor.x - 0.5f * size.x, candidate.Anchor.y - size.y - Lift, size.x, size.y);
                if (solid)
                {
                    rect.x = Mathf.Clamp(rect.x, 2f, Mathf.Max(2f, window.width - rect.width - 2f));
                    rect.y = Mathf.Clamp(rect.y, 2f, Mathf.Max(2f, window.height - rect.height - 2f));
                }
                else
                {
                    var key = (renderer, candidate.Index);
                    if (!window.Overlaps(rect))
                    {
                        holding.Remove(key); // gone from the picture: its place is free
                        continue;
                    }
                    int lostTo = -1;
                    for (int k = 0; k < placed.Count; k++)
                        if (placed[k].Overlaps(rect)) { lostTo = placedPriority[k]; break; }
                    // A magnet's name and the field's values stand before a part's name: where one is
                    // written the part's name waits, and comes back when the place is free.
                    if (lostTo < 0 && !LabelSpace.Free(space, LabelSpace.PartNames, rect)) lostTo = 1;
                    if (lostTo >= 0)
                    {
                        // Pushed aside by the name under the pointer, it comes back when the pointer
                        // moves on; pushed aside by another name with standing, it has lost its place.
                        if (lostTo >= 2) holding.Remove(key);
                        continue;
                    }
                    holding.Add(key);
                }
                placed.Add(rect);
                placedPriority.Add(candidate.Priority);
                LabelSpace.Take(space, solid ? LabelSpace.Picked : LabelSpace.PartNames, rect);
                // A name whose part is behind something is fainter still, and ends in a ring instead
                // of a dot: it can be picked all the same, and picking it brings the part to the front.
                float opacity = solid ? 1f : (candidate.Behind ? 0.7f * FaintOpacity : FaintOpacity);
                // The line, and a dot on the part where it ends.
                Handles.color = new Color(1f, 1f, 1f, 0.75f * opacity);
                Handles.DrawLine(new Vector3(rect.center.x, rect.yMax), new Vector3(candidate.Anchor.x, candidate.Anchor.y));
                if (candidate.Behind)
                    Handles.DrawWireDisc(new Vector3(candidate.Anchor.x, candidate.Anchor.y), Vector3.forward, 3.5f);
                else
                    EditorGUI.DrawRect(new Rect(candidate.Anchor.x - 1.5f, candidate.Anchor.y - 1.5f, 3f, 3f), new Color(1f, 1f, 1f, 0.9f * opacity));
                EditorGUI.DrawRect(rect, solid ? new Color(0.05f, 0.05f, 0.07f, 0.92f) : new Color(0.08f, 0.08f, 0.1f, 0.8f * opacity));
                GUI.color = new Color(1f, 1f, 1f, solid ? 1f : 0.2f + opacity);
                GUI.Label(rect, candidate.Name, style);
                GUI.color = before;
                lastDrawn.Add(candidate.Name);
                if (candidate.Behind) LastBehind++;
                lastRects.Add(new Drawn { Rect = rect, Renderer = renderer, Index = candidate.Index, Solid = candidate.Solid, Name = candidate.Name });
            }
            Handles.EndGUI();
        }
    }
}
