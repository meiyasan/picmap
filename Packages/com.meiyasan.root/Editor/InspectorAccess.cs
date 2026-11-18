using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    public enum ViewPanelKind
    {
        Section,
        CameraCut,
        Exploded,
        /// <summary>The magnetic field: which, and how it is drawn.</summary>
        Field,
        /// <summary>Events: the gun, the player, the filter, how particles are drawn.</summary>
        Events,
        /// <summary>The plots that fill as events play.</summary>
        Plots,
        /// <summary>The geometry's tree: show, hide, pick out.</summary>
        Geometry,
        /// <summary>The outreach display: the public's picture of an event, with a logo and a caption.</summary>
        Outreach,
        /// <summary>The detector's grids (floor, across and along the beam) and the background.</summary>
        Grid,
    }

    /// <summary>
    /// Shows an object's settings where they can actually be read.
    ///
    /// The object is selected, so the Inspector shows it. But an Inspector can be closed, hidden
    /// behind another tab, or squeezed by the layout into a strip too narrow to show a slider —
    /// docked windows are not held to their minimum size — and then a click that "opens the
    /// settings" appears to do nothing. In that case the same settings are also shown in a small
    /// window of RootView's own, floating over the editor.
    /// (Unity's Properties window was tried for this first: it opens for a view's panel and then
    /// closes itself, the panel not being an object saved anywhere.)
    /// </summary>
    public static class InspectorAccess
    {
        private const float NarrowestUsable = 250f;

        private static System.Type InspectorType => typeof(Editor).Assembly.GetType("UnityEditor.InspectorWindow");

        /// <summary>The widest Inspector that is open, or null.</summary>
        public static EditorWindow Inspector
        {
            get
            {
                EditorWindow best = null;
                System.Type type = InspectorType;
                if (type == null) return null;
                foreach (Object candidate in Resources.FindObjectsOfTypeAll(type))
                    if (candidate is EditorWindow window && (best == null || window.position.width > best.position.width)) best = window;
                return best;
            }
        }

        /// <summary>True if there is an Inspector wide enough to show settings in.</summary>
        public static bool InspectorIsUsable
        {
            get
            {
                EditorWindow inspector = Inspector;
                return inspector != null && inspector.position.width >= NarrowestUsable && inspector.position.height >= 120f;
            }
        }

        /// <summary>
        /// Selects an object and nothing more: an Inspector that is open shows it; none is opened, and no
        /// window of its own stands in for one. What a click in the Scene view does — a click picks, it
        /// does not open windows.
        /// </summary>
        public static void Select(Object target)
        {
            if (target == null) return;
            Selection.activeObject = target;
            EditorWindow inspector = Inspector;
            if (inspector != null) inspector.Repaint();
        }

        /// <summary>Selects an object and makes sure its settings are on screen. Returns the window they are shown in.</summary>
        public static EditorWindow Show(Object target, bool focus = true)
        {
            if (target == null) return null;
            Selection.activeObject = target;
            if (InspectorIsUsable)
            {
                EditorWindow inspector = Inspector;
                inspector.ShowTab(); // in front of whatever shares its dock
                inspector.Repaint();
                // The floating window was only ever a stand-in for this.
                if (EditorWindow.HasOpenInstances<DetectorSettingsWindow>()) EditorWindow.GetWindow<DetectorSettingsWindow>(true, null, false).Close();
                return inspector;
            }
            return DetectorSettingsWindow.Show(target, focus);
        }
    }

    [CustomEditor(typeof(DetectorPartPanel))]
    public sealed class DetectorPartPanelEditor : Editor
    {
        public override bool RequiresConstantRepaint() => false;

        private static void Line(string label, string value) => EditorGUILayout.LabelField(label, value);
        private static string Cm(double x) => x.ToString(System.Math.Abs(x) >= 100 ? "F1" : "F2", System.Globalization.CultureInfo.InvariantCulture);
        private static string Three(Physics.Vec3 v) => Cm(v.X) + ",  " + Cm(v.Y) + ",  " + Cm(v.Z);

        public override void OnInspectorGUI()
        {
            var panel = (DetectorPartPanel)target;
            Draw(panel.Renderer, panel.Subsystem, panel.Solid);
        }

        /// <summary>
        /// What a part of the detector is: the solid picked in it, if one is (-1: none), and the
        /// subsystem. Drawn in the Inspector for the part's own object (<see cref="DetectorPart"/>).
        /// </summary>
        public static void Draw(DetectorRenderer renderer, int subsystemIndex, int solidIndex)
        {
            var panel = new { Renderer = renderer, Subsystem = subsystemIndex, Solid = solidIndex };
            if (renderer == null || renderer.Bundle == null || panel.Subsystem < 0 || panel.Subsystem >= renderer.Subsystems.Count)
            {
                EditorGUILayout.HelpBox("That part is no longer shown. Click a part of the detector, or its name, in the Scene view.", MessageType.Info);
                return;
            }
            Geometry.DetectorBundle bundle = renderer.Bundle;
            DetectorRenderer.Subsystem part = renderer.Subsystems[panel.Subsystem];
            SceneView sceneView = SceneView.lastActiveSceneView;

            if (panel.Solid >= 0 && panel.Solid < renderer.SolidCount)
            {
                DetectorRenderer.Solid solid = renderer.SolidAt(panel.Solid);
                Geometry.BundleVolume volume = bundle.Volumes[solid.Volume];
                Geometry.BundleShape shape = bundle.Shapes[solid.Shape];
                EditorGUILayout.LabelField("Element", EditorStyles.boldLabel);
                Line("Volume", bundle.Name(volume.Name));
                Line("Solid", bundle.Name(shape.ClassName) + "   " + bundle.Name(shape.Name));
                if (volume.Material >= 0 && volume.Material < bundle.Materials.Length)
                {
                    Geometry.BundleMaterial material = bundle.Materials[volume.Material];
                    Line("Material", bundle.Name(material.Name));
                    Line(" ", $"{material.Density:G4} g/cm³   Z {material.Z:G4}   A {material.A:G4}");
                    Line(" ", $"X₀ {material.RadiationLength:G4} cm   λ {material.InteractionLength:G4} cm");
                }
                using (new EditorGUI.DisabledScope(true))
                    EditorGUILayout.ColorField(new GUIContent("Colour", "As ROOT draws it" + (volume.RootColor >= 0 ? $": colour {volume.RootColor}." : ".")),
                        new Color32((byte)(solid.Rgba & 0xff), (byte)((solid.Rgba >> 8) & 0xff), (byte)((solid.Rgba >> 16) & 0xff), (byte)(solid.Rgba >> 24)));
                Line("Size (cm)", Three(solid.Max - solid.Min));
                Line("Centre (cm)", Three(part.ToDrawn((solid.Min + solid.Max) * 0.5)));
                Line("Triangles", solid.Triangles.ToString("N0"));
                if (sceneView != null && GUILayout.Button("Go to it", GUILayout.ExpandWidth(false))) sceneView.Frame(renderer.WorldBoundsOfSolid(panel.Solid), false);
                EditorGUILayout.Space(8);
                EditorGUILayout.LabelField("Part of", EditorStyles.boldLabel);
            }
            else EditorGUILayout.LabelField("Subsystem", EditorStyles.boldLabel);

            Line("Subsystem", part.Name);
            Line("Solids", part.Solids.ToString("N0") + "   (" + part.Triangles.ToString("N0") + " triangles)");
            Line("Size (cm)", Three(part.Max - part.Min));
            Line("Centre (cm)", Three(part.ToDrawn((part.Min + part.Max) * 0.5)));
            using (new EditorGUILayout.HorizontalScope())
            {
                if (sceneView != null && GUILayout.Button("Go to the subsystem", GUILayout.ExpandWidth(false))) sceneView.Frame(renderer.WorldBoundsOf(panel.Subsystem), false);
                if (panel.Solid >= 0 && GUILayout.Button("Pick the whole subsystem", GUILayout.ExpandWidth(false))) DetectorLabels.Pick(renderer, panel.Subsystem, -1);
            }
        }
    }

    [CustomEditor(typeof(DetectorViewPanel))]
    public sealed class DetectorViewPanelEditor : Editor
    {
        // Redrawn when a setting changes (the overlay asks for it), not all the time: a panel that
        // repaints constantly has the whole editor updating some two hundred times a second.
        // (While an event plays, its panel and the plots follow it.)
        public override bool RequiresConstantRepaint()
        {
            var shown = target as DetectorViewPanel;
            return shown != null && RootView.Physics.EventPlayer.Playing && (shown.Kind == ViewPanelKind.Events || shown.Kind == ViewPanelKind.Plots);
        }

        // What a window shows, shown here: the same code and the same settings, in the Inspector.
        // The window object is made but never opened; if the user opens that window from the menu
        // it is this one that appears, with what was set here.
        // the one hidden instance of each window whose pages the panels draw, shared with the ROOT window
        private static T Hosted<T>() where T : EditorWindow => RootWindow.HostedInstance<T>();

        public override void OnInspectorGUI()
        {
            var panel = (DetectorViewPanel)target;
            switch (panel.Kind)
            {
                case ViewPanelKind.Field:
                    Hosted<FieldWindow>().DrawContent(true);
                    OpenAsWindow("Open as a window", FieldWindow.ShowWindow);
                    return;
                case ViewPanelKind.Events:
                    Hosted<EventsWindow>().DrawContent(true);
                    OpenAsWindow("Open as a window", EventsWindow.ShowWindow);
                    return;
                case ViewPanelKind.Plots:
                    Hosted<PlotsWindow>().DrawContent(true);
                    OpenAsWindow("Open as a window", PlotsWindow.ShowWindow);
                    return;
                case ViewPanelKind.Outreach:
                    OutreachTools.Draw(OutreachTools.Current);
                    return;
                case ViewPanelKind.Geometry:
                    Hosted<GeometryWindow>().DrawContent(true);
                    OpenAsWindow("Open as a window", GeometryWindow.ShowWindow);
                    return;
            }
            DrawView(panel.View, panel.Kind);
        }

        /// <summary>One of a detector's views — section, camera cut, exploded, grid and background — with all its settings (the Inspector panel's, and the ROOT Viewer's Camera section).</summary>
        public static void DrawView(DetectorView view, ViewPanelKind kind)
        {
            if (view == null)
            {
                EditorGUILayout.HelpBox("No detector is shown. Open one in the ROOT Viewer's Detector section.", MessageType.Info);
                return;
            }
            if (kind == ViewPanelKind.Grid)
            {
                GridPanel(view);
                return;
            }
            EditorGUI.BeginChangeCheck();
            switch (kind)
            {
                case ViewPanelKind.Section: Section(view); break;
                case ViewPanelKind.CameraCut: CameraCut(view); break;
                default: Exploded(view); break;
            }
            if (EditorGUI.EndChangeCheck())
            {
                DetectorImport.RememberView(view);
                SceneView.RepaintAll();
            }
        }

        private static void OpenAsWindow(string label, System.Action open)
        {
            if (GUILayout.Button(new GUIContent(label, "The same settings in a window of their own, with more room."), EditorStyles.miniButton, GUILayout.Width(120))) open();
        }

        /// <summary>
        /// Puts the floor grid at the lowest point of the parts drawn and stands the figure on it.
        /// Returns that height (m), or NaN when no part is drawn.
        /// </summary>
        public static float FloorUnderDetector(DetectorView view)
        {
            DetectorRenderer renderer = view.GetComponent<DetectorRenderer>();
            DetectorGrid grid = DetectorImport.GridOf(renderer);
            if (renderer == null || grid == null) return float.NaN;
            float lowest = float.PositiveInfinity;
            foreach (DetectorPart part in renderer.GetComponentsInChildren<DetectorPart>(false))
                foreach (MeshRenderer mesh in part.GetComponentsInChildren<MeshRenderer>(false))
                    if (mesh.enabled) lowest = Mathf.Min(lowest, mesh.bounds.min.y);
            if (float.IsInfinity(lowest)) return float.NaN;
            grid.FloorHeight = lowest;
            ScaleFigure figure = renderer.GetComponentInChildren<ScaleFigure>(true);
            if (figure != null)
            {
                // by its drawn feet, wherever its pivot is
                float feet = float.PositiveInfinity;
                foreach (Renderer drawn in figure.GetComponentsInChildren<Renderer>(true)) feet = Mathf.Min(feet, drawn.bounds.min.y);
                if (!float.IsInfinity(feet)) figure.transform.position += new Vector3(0f, lowest - feet, 0f);
            }
            DetectorImport.RememberView(view);
            SceneView.RepaintAll();
            return lowest;
        }

        // The grids of the detector's own, on fixed planes, and what is behind everything.
        private static void GridPanel(DetectorView view)
        {
            DetectorGrid grid = DetectorImport.GridOf(view.GetComponent<DetectorRenderer>());
            DetectorStage stage = view.GetComponent<DetectorStage>();
            if (grid == null) return;
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.LabelField("Grids", EditorStyles.boldLabel);
            bool floor = EditorGUILayout.Toggle(new GUIContent("Floor (across Y)", "A grid across Y at the height below: it stays the floor however the view turns."), grid.Floor);
            float height;
            using (new EditorGUI.DisabledScope(!floor))
            using (new EditorGUILayout.HorizontalScope())
            {
                height = EditorGUILayout.FloatField(new GUIContent("  at height (m)", "Where the floor grid is, up the world's Y. 0: level with the beam, through the middle of the detector."), grid.FloorHeight);
                if (GUILayout.Button(new GUIContent("Under the detector", "The floor at the detector's lowest point, as a hall's floor would be, and the figure stood on it. At beam height the grid passes through the detector and is drawn across it."), EditorStyles.miniButton, GUILayout.Width(120)))
                {
                    FloorUnderDetector(view);
                    height = grid.FloorHeight;
                    GUI.changed = true;
                }
            }
            bool across = EditorGUILayout.Toggle(new GUIContent("Across the beam (Z)", "A grid across the beam through the detector's origin: what one sees looking along the beam."), grid.Across);
            bool along = EditorGUILayout.Toggle(new GUIContent("Along the beam (X)", "An upright grid along the beam through the detector's origin."), grid.Along);
            bool facing = EditorGUILayout.Toggle(new GUIContent("Only the one facing the view", "One grid at a time, the floor (at its height) whenever the view looks down or up by more than 15°; nearly level, the upright plane it faces more (Z across the beam, X along it). Each Scene view its own. Off: the planes above."), grid.FacingView);
            float opacity = EditorGUILayout.Slider(new GUIContent("Strength"), grid.Opacity, 0f, 1f);
            if (EditorGUI.EndChangeCheck())
            {
                grid.Floor = floor;
                grid.FloorHeight = height;
                grid.Across = across;
                grid.Along = along;
                grid.FacingView = facing;
                grid.Opacity = opacity;
                DetectorImport.RememberView(view);
                SceneView.RepaintAll();
            }
            SceneView sceneView = SceneView.lastActiveSceneView;
            if (sceneView != null)
            {
                bool unity = EditorGUILayout.Toggle(new GUIContent("Unity's own grid", "The Scene view's grid: one plane at a time, following the view. Switched off when these are switched on."), sceneView.showGrid);
                if (unity != sceneView.showGrid) { sceneView.showGrid = unity; sceneView.Repaint(); }
            }
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Cameras", EditorStyles.boldLabel);
            bool cut = EditorGUILayout.Toggle(new GUIContent("Each cuts its own half", "End, Side, Top, Far forward and Far backward each cut away the half of the detector on their side of a plane across their axis (through the origin; the far ones through the middle of what they frame). Off: they show the main view's cuts."), ExtraViews.Cut);
            if (cut != ExtraViews.Cut) ExtraViews.Cut = cut;
            bool horizontal = EditorGUILayout.Toggle(new GUIContent("Beam across Top and Bottom", "Unity's Top and Bottom views (the orientation gizmo's) put the beam up the screen; on, they are turned so that it runs across, +z to the right, as in RootView's own Top camera."), HorizontalBeam.On);
            if (horizontal != HorizontalBeam.On) HorizontalBeam.On = horizontal;
            // Where the far views begin: the user's, or worked out from the detector (0).
            DetectorRenderer far = view != null ? view.GetComponent<DetectorRenderer>() : null;
            if (far != null)
            {
                ToolchainSettings settings = ToolchainSettings.Load();
                EditorGUI.BeginChangeCheck();
                using (new EditorGUILayout.HorizontalScope())
                {
                    double forward = EditorGUILayout.DoubleField(new GUIContent("Far +z from (m)", "“Far forward” frames the parts lying wholly beyond this distance along +z. 0: twice the half-length of the widest part about the collision point."), settings.FarForwardFromCm / 100);
                    GUILayout.Label($"now {ExtraViews.FarFrom(far, +1) / 100:F1} m", EditorStyles.miniLabel, GUILayout.Width(70));
                    settings.FarForwardFromCm = forward * 100;
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    double backward = EditorGUILayout.DoubleField(new GUIContent("Far −z from (m)", "“Far backward” frames the parts lying wholly before this distance along −z (a negative number). 0: from the detector, as above."), settings.FarBackwardFromCm / 100);
                    GUILayout.Label($"now {ExtraViews.FarFrom(far, -1) / 100:F1} m", EditorStyles.miniLabel, GUILayout.Width(70));
                    settings.FarBackwardFromCm = backward * 100;
                }
                if (EditorGUI.EndChangeCheck())
                {
                    settings.Save();
                    ExtraViews.EnsureCameras();
                }
            }
            if (GUILayout.Button("Open the cameras as tabs", GUILayout.ExpandWidth(false))) ExtraViews.OpenAll();
            if (stage == null) return;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Background", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            bool dark = EditorGUILayout.Toggle(new GUIContent("Scene view too", "The Scene view drawn on this background rather than Unity's sky or the editor's grey."), stage.SceneView);
            Color background = EditorGUILayout.ColorField(new GUIContent("Colour", "Behind the detector. The outreach look has its own while it is on."), stage.Background);
            if (EditorGUI.EndChangeCheck())
            {
                stage.SceneView = dark;
                stage.Background = background;
                SceneView.RepaintAll();
            }
        }

        private static void Section(DetectorView view)
        {
            EditorGUILayout.HelpBox(view.SectionIsPlane
                ? "Everything on one side of a plane is removed. Solids it passes through show their cross-sections."
                : "A wedge removed about an axis. Solids it passes through show their cross-sections.", MessageType.None);
            view.Sectional = EditorGUILayout.Toggle("On", view.Sectional);
            using (new EditorGUI.DisabledScope(!view.Sectional))
            {
                SectionAxesField(view);
                if (view.SectionIsPlane)
                {
                    view.PlaneRange(out float low, out float high);
                    char normal = "xyz"[view.SectionAxis];
                    view.PlaneOffset = EditorGUILayout.Slider(new GUIContent($"Offset: {normal} (m)", $"Where the plane is along {normal}, in the detector's own frame."), view.PlaneOffset, low, high);
                    view.FollowCamera = EditorGUILayout.Toggle(new GUIContent("Follow camera", "On: the side toward whoever looks is removed. Off: the side further along the axis."), view.FollowCamera);
                    view.PlaneFlip = EditorGUILayout.Toggle(new GUIContent("Other side", "Remove the other side instead."), view.PlaneFlip);
                }
                else
                {
                    view.FollowCamera = EditorGUILayout.Toggle(new GUIContent("Follow camera", "On: the wedge turns to face whoever looks, opening evenly about the rotation from there. Off: one edge is fixed in the detector (the reference) and the wedge opens from it."), view.FollowCamera);
                    if (view.FollowCamera)
                    {
                        view.OpeningDegrees = EditorGUILayout.Slider(new GUIContent("Opening (°)", "Angle of the wedge removed, evenly about its middle. 180 cuts the detector in half through its axis."), view.OpeningDegrees, 0f, 360f);
                        view.RotationDegrees = EditorGUILayout.Slider(new GUIContent("Rotation (°)", "Turns the wedge about the axis from the camera's side, without moving the camera."), view.RotationDegrees, -180f, 180f);
                    }
                    else
                    {
                        view.RotationDegrees = EditorGUILayout.Slider(new GUIContent("Reference (°)", "Where the fixed edge is, as an azimuth about the axis in the detector. It stays there as the wedge opens."), view.RotationDegrees, -180f, 180f);
                        float signed = view.OpeningSide * view.OpeningDegrees;
                        float asked = EditorGUILayout.Slider(new GUIContent("Opening (± °)", "How far the wedge opens from the reference, and which way round: + the way azimuth grows, − the other. In the Scene view, drag the white handle; past the reference it opens the other way."), signed, -360f, 360f);
                        if (!Mathf.Approximately(asked, signed))
                        {
                            view.OpeningSide = asked < 0 ? -1 : 1;
                            view.OpeningDegrees = Mathf.Abs(asked);
                        }
                    }
                }
            }
            view.OutlineRemoved = EditorGUILayout.Toggle(new GUIContent("Outline what is removed", "Dashed lines where the cut-away part of the detector had its edges: one still sees where it was. For every cut — the section, the camera's, the cut objects'."), view.OutlineRemoved);
            using (new EditorGUI.DisabledScope(!view.OutlineRemoved))
            {
                view.OutlineInner = EditorGUILayout.Toggle(new GUIContent("Inner lines", "Each subsystem inside what was cut away outlined too, darker — also those behind others that were cut away — not only the outside of the whole."), view.OutlineInner);
                view.OutlineColour = EditorGUILayout.ColorField(new GUIContent("Outline colour"), view.OutlineColour, true, false, false);
                view.OutlineDash = EditorGUILayout.Slider(new GUIContent("Dash length (px)", "One dash and its gap together, in pixels on screen."), view.OutlineDash, 3f, 60f);
                view.OutlineOpacity = EditorGUILayout.Slider(new GUIContent("Outline strength"), view.OutlineOpacity, 0f, 1f);
            }
            Axis(view);
        }

        // The axes the section cuts along, as three switches: one is a wedge about that axis, two
        // are the plane they span.
        private static void SectionAxesField(DetectorView view)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(new GUIContent("Cut along", "One axis: a wedge about it, with an opening and a rotation. Two axes: the plane they span, with an offset. None: a wedge about the view's axis."));
                SectionAxes now = view.SectionAxes;
                foreach (SectionAxes one in new[] { SectionAxes.X, SectionAxes.Y, SectionAxes.Z })
                {
                    bool was = (now & one) != 0;
                    if (GUILayout.Toggle(was, one.ToString(), EditorStyles.miniButton, GUILayout.Width(34)) != was) view.SectionAxes = Toggled(now, one);
                }
                GUILayout.Label(Describe(view), EditorStyles.miniLabel);
            }
        }

        /// <summary>The choice of axes after one of them is clicked: see <see cref="DetectorView.ToggledAxes"/>.</summary>
        public static SectionAxes Toggled(SectionAxes now, SectionAxes clicked) => DetectorView.ToggledAxes(now, clicked);

        /// <summary>What the chosen axes make the section, in a few words.</summary>
        public static string Describe(DetectorView view)
        {
            char axis = "xyz"[view.SectionAxis];
            if (view.SectionIsPlane) return $"the {view.SectionAxes.ToString().ToLowerInvariant()} plane, moved along {axis}";
            return view.SectionAxes == SectionAxes.Auto ? $"a wedge about the view's axis ({axis})" : $"a wedge about {axis}";
        }

        private static void CameraCut(DetectorView view)
        {
            EditorGUILayout.HelpBox("Everything nearer than a plane in front of the camera is removed: move in, and the detector opens where you look.", MessageType.None);
            view.CameraCut = EditorGUILayout.Toggle("On", view.CameraCut);
            using (new EditorGUI.DisabledScope(!view.CameraCut))
            {
                float reach = Mathf.Max(1f, Mathf.Ceil(view.GetComponent<DetectorRenderer>().LastReport.WorldBounds.size.magnitude));
                Camera looking = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.camera : null;
                if (looking != null && looking.orthographic)
                {
                    view.CameraCutRange(looking, out _, out float deep);
                    view.CameraCutDistance = EditorGUILayout.Slider(new GUIContent("Depth (m)", "How deep into the detector the plane is, from the detector's nearest point along the view."), view.CameraCutDistance, 0f, Mathf.Ceil(deep * 10f) / 10f);
                    EditorGUILayout.LabelField(" ", "The Scene view has no perspective: measured from the detector, not from an eye.", EditorStyles.miniLabel);
                }
                else
                {
                    if (looking != null)
                    {
                        view.CameraCutRange(looking, out _, out float farSide);
                        reach = Mathf.Max(1f, Mathf.Ceil(farSide)); // as far as the detector's far side from where the view is now
                    }
                    view.CameraCutDistance = EditorGUILayout.Slider(new GUIContent("Distance (m)", "How far in front of the camera the plane is. Never nearer than the camera's own near plane."), view.CameraCutDistance, 0f, reach);
                }
                view.CameraCutDistance = EditorGUILayout.FloatField(new GUIContent("Exactly", "The same distance, typed."), view.CameraCutDistance);
            }
        }

        private static void Exploded(DetectorView view)
        {
            EditorGUILayout.HelpBox("The subsystems move apart along the axis: parts beside the centre outward, nested layers telescoping.", MessageType.None);
            bool exploded = EditorGUILayout.Toggle("On", view.Exploded);
            if (exploded != view.Exploded) view.SwitchExploded(exploded);
            using (new EditorGUI.DisabledScope(!view.Exploded))
                view.Separation = EditorGUILayout.Slider(new GUIContent("Separation", "0 is the assembled detector, 100 the widest."), view.Separation, 0f, DetectorView.MaxSeparation);
            view.ExplosionSeconds = EditorGUILayout.Slider(new GUIContent("Seconds", "How long the parts take to come apart, or back together. 0: at once."), view.ExplosionSeconds, 0f, DetectorView.MaxExplosionSeconds);
            using (new EditorGUI.DisabledScope(!view.Exploded))
            {
                view.ExplodeAxis = (ViewAxis)EditorGUILayout.EnumPopup(new GUIContent("Along", "The axis the parts move apart along. Auto takes the detector's longest extent: the beam line. It is the exploded view's own: what a section is cut about does not change it."), view.ExplodeAxis);
                if (view.ExplodeAxis == ViewAxis.Auto) EditorGUILayout.LabelField(" ", "Auto: " + "xyz"[view.ExplodeAxisResolved] + ", the detector's longest extent", EditorStyles.miniLabel);
                else if (view.ExplodeAxisResolved != view.LongestAxis)
                    EditorGUILayout.HelpBox("The detector is longest along " + "xyz"[view.LongestAxis] + ". Taken apart along " + "xyz"[view.ExplodeAxisResolved] + ", parts that sit one inside another slide across each other instead of coming out of each other.", MessageType.Info);
            }
            DetectorLabels.Enabled = EditorGUILayout.Toggle(new GUIContent("Labels", "Show the name of each part."), DetectorLabels.Enabled);
        }

        private static void Axis(DetectorView view)
        {
            EditorGUILayout.Space(4);
            view.Axis = (ViewAxis)EditorGUILayout.EnumPopup(new GUIContent("View axis", "The axis a section is cut about when it is given none of its own (no X, Y or Z chosen). Auto takes the detector's longest extent: the beam line."), view.Axis);
            if (view.Axis == ViewAxis.Auto) EditorGUILayout.LabelField(" ", "Auto: " + "xyz"[view.ResolvedAxis], EditorStyles.miniLabel);
        }
    }

    /// <summary>The detector's own component, when its object is selected: everything, and remembered.</summary>
    [CustomEditor(typeof(DetectorView))]
    public sealed class DetectorViewEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            EditorGUI.BeginChangeCheck();
            DrawDefaultInspector();
            if (!EditorGUI.EndChangeCheck()) return;
            // The component brings itself in line when its values change; this only writes them down.
            EditorApplication.delayCall += () => DetectorImport.RememberView((DetectorView)target);
            SceneView.RepaintAll();
        }
    }

    /// <summary>A cut carried by an object: shape, size and centre, acting as they are changed.</summary>
    [CustomEditor(typeof(DetectorCut))]
    public sealed class DetectorCutEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            var cut = (DetectorCut)target;
            EditorGUILayout.HelpBox("The detector is opened around this object and follows it. Switch the component off to stop cutting; move the object to move the cut.", MessageType.None);
            if (cut.enabled && !cut.IsActing)
                EditorGUILayout.HelpBox($"Not acting: only {DetectorCut.Limit} cut objects act at once, and {DetectorCut.Limit} came before this one.", MessageType.Warning);
            EditorGUI.BeginChangeCheck();
            DrawDefaultInspector();
            if (EditorGUI.EndChangeCheck()) SceneView.RepaintAll();
        }
    }
}
