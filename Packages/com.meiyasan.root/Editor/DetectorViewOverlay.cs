using System.Linq;
using System.Collections.Generic;
using RootView.Rendering;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;
using UnityEngine.UIElements;

namespace RootView.EditorTools
{
    /// <summary>
    /// The ROOT Viewer's Camera section in the Scene view: what is done to the detector's view — the
    /// section, the camera's cut, every object that carries a cut (under that object's own name), the
    /// exploded view, the grids — and the camera itself: orbiting, standard views. One line each: a switch, a name, and the one setting that matters most — the
    /// section's opening, the cut's distance, a cut object's radius, the separation.
    ///
    /// The rest is in the Inspector: a click on a name shows it there — the view's own panel, or
    /// for a cut object the object itself, selected so that it can be moved.
    /// </summary>
    // Opened from the ROOT band (RootBand): no longer an overlay of its own.
    public sealed class DetectorViewOverlay : Overlay
    {
        private static DetectorView Current
        {
            get
            {
                foreach (DetectorRenderer renderer in DetectorRenderer.All)
                {
                    if (renderer == null) continue;
                    return DetectorImport.ViewOf(renderer);
                }
                return null;
            }
        }

        /// <summary>The panel's widest, in points; it is narrower in a narrow Scene view.</summary>
        public const float WidestPx = 620f;

        public override VisualElement CreatePanelContent()
        {
            var root = new VisualElement();
            // Held to a part of the Scene view, as the Event player is: a line with more on it than
            // fits (the section's) wraps instead of stretching the panel over the view and its gizmo.
            // Its size is the room the Scene view has, never more: wider or taller than that and the
            // panel's lines were squeezed into one another (a line gives up height before the panel
            // does — "still broken"). So no line shrinks, and what does not fit is scrolled.
            root.style.minWidth = 360;
            root.style.maxWidth = WidestPx;
            root.style.paddingLeft = root.style.paddingRight = 8;
            root.style.paddingTop = root.style.paddingBottom = 6;

            var nothing = new Label("Open a geometry: Window > ROOT > Viewer, Detector") { style = { opacity = 0.7f } };
            root.Add(nothing);
            var scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            scroll.style.flexShrink = 1;
            root.Add(scroll);
            VisualElement controls = scroll; // what is added goes into what it scrolls

            var opening = Setting(0f, 360f, "Opening of the wedge, in degrees.", value => Change(v => v.OpeningDegrees = value));
            var offset = Setting(-10f, 10f, "Where the plane is along its axis, in metres in the detector's frame.", value => Change(v => v.PlaneOffset = value));
            offset.style.display = DisplayStyle.None;
            var distance = Setting(0f, 10f, "Distance of the plane in front of the camera, in metres.", value => Change(v => v.CameraCutDistance = value));
            var separation = Setting(0f, DetectorView.MaxSeparation, "How far apart: 0 is the assembled detector, 100 the widest.", value => Change(v => v.Separation = value));
            var follow = new Toggle
            {
                text = "Follow", style = { marginLeft = 6 },
                tooltip = "Follow the camera: the wedge turns to face you as you move round the detector. Off: it stays where it is in the detector.",
            };
            follow.RegisterValueChangedCallback(e => Change(v => v.FollowCamera = e.newValue));
            VisualElement section = Row("Section", "A wedge removed about the axis. Click the name for the rest of its settings in the Inspector.",
                on => Change(v => v.Sectional = on), () => Open(ViewPanelKind.Section), out Toggle sectional, out _, opening);
            section.Insert(section.IndexOf(opening) + 1, offset);
            // The wedge's origin, typed: with Follow, how far round from the camera's side its middle is;
            // without, where its fixed edge is in the detector. The "0" set by hand.
            var origin = new UnityEngine.UIElements.FloatField
            {
                label = "at",
                tooltip = "The wedge's origin, in degrees. Following the camera: how far round from the camera's side its middle is (0 faces you). Not following: where its fixed edge is, as an azimuth in the detector. Type a value to set it by hand.",
                style = { width = 74, marginLeft = 4 },
            };
            origin.labelElement.style.minWidth = 16;
            origin.labelElement.style.width = 16;
            origin.isDelayed = true; // taken when typed and confirmed (Enter, or clicking elsewhere), not at every keystroke
            float originShown = float.NaN;
            origin.RegisterValueChangedCallback(e =>
            {
                originShown = e.newValue;
                Change(v => v.RotationDegrees = e.newValue);
            });
            section.Add(origin);
            section.Add(follow);
            var outline = new Toggle
            {
                text = "Outline", style = { marginLeft = 6 },
                tooltip = "Draw what is cut away as a dashed outline: one still sees where the detector was. For every cut, not the section alone.",
            };
            outline.RegisterValueChangedCallback(e => Change(v => v.OutlineRemoved = e.newValue));
            section.Add(outline);
            var inner = new Toggle
            {
                text = "Inner", style = { marginLeft = 4 },
                tooltip = "With the outline: each subsystem inside what is cut away outlined too, darker — also those behind others that were cut away. Off: the outside of the whole only.",
            };
            inner.RegisterValueChangedCallback(e => Change(v => v.OutlineInner = e.newValue));
            section.Add(inner);
            // What the section cuts along: one axis is a wedge about it, two are the plane they span.
            var axes = new Dictionary<SectionAxes, Button>();
            foreach (SectionAxes one in new[] { SectionAxes.X, SectionAxes.Y, SectionAxes.Z })
            {
                SectionAxes mine = one;
                var pick = new Button(() => Change(v => v.SectionAxes = DetectorViewPanelEditor.Toggled(v.SectionAxes, mine)))
                {
                    text = one.ToString(),
                    tooltip = "Cut along " + one.ToString().ToLowerInvariant() + ". One axis chosen: a wedge about it, set by its opening. Two: the plane they span, set by its offset along the third. None: a wedge about the view's axis.",
                };
                pick.style.width = 22;
                pick.style.marginLeft = one == SectionAxes.X ? 6 : 0;
                pick.style.marginRight = 0;
                pick.style.paddingLeft = pick.style.paddingRight = 0;
                axes[one] = pick;
                section.Add(pick);
            }
            VisualElement plane = Row("Camera cut", "Everything nearer than a plane in front of the camera is removed. Click the name for its settings in the Inspector.",
                on => Change(v => v.CameraCut = on), () => Open(ViewPanelKind.CameraCut), out Toggle cameraCut, out _, distance);
            controls.Add(section);
            controls.Add(plane);

            // One row per object carrying a cut, under the object's name; rebuilt when the set changes.
            var objects = new VisualElement();
            controls.Add(objects);
            var shown = new List<DetectorCut>();
            var refreshers = new List<System.Action<float>>();

            // Any object dropped here gets a cut of its own.
            var drop = new UnityEditor.UIElements.ObjectField
            {
                objectType = typeof(GameObject), allowSceneObjects = true,
                tooltip = "Drop an object from the Hierarchy here: the detector is cut around it, and it gets a row of its own above.",
                style = { marginLeft = 22, marginTop = 1, opacity = 0.8f, flexShrink = 0 },
            };
            drop.RegisterValueChangedCallback(e =>
            {
                if (e.newValue is GameObject target) InspectorAccess.Show(DetectorImport.PutCutOn(target).gameObject);
                drop.SetValueWithoutNotify(null);
            });
            controls.Add(drop);

            VisualElement explode = Row("Exploded", "The subsystems move apart along an axis: the detector's longest, the beam line, unless X, Y or Z is chosen. Click the name for its settings in the Inspector.",
                on => Change(v => v.SwitchExploded(on)), () => Open(ViewPanelKind.Exploded), out Toggle exploded, out _, separation);
            explode.style.marginTop = 4;
            // What it is taken apart along: its own axis, whatever the section is cut about.
            var explodeAxes = new Button[3];
            for (int a = 0; a < 3; a++)
            {
                ViewAxis mine = (ViewAxis)(a + 1);
                var pick = new Button(() => Change(v => v.ExplodeAxis = v.ExplodeAxis == mine ? ViewAxis.Auto : mine))
                {
                    text = "XYZ"[a].ToString(),
                    tooltip = "Take the detector apart along " + "xyz"[a] + ". Click again for the detector's longest extent (the beam line), which is marked faintly when none is chosen.",
                };
                pick.style.width = 22;
                pick.style.marginLeft = a == 0 ? 6 : 0;
                pick.style.marginRight = 0;
                pick.style.paddingLeft = pick.style.paddingRight = 0;
                explodeAxes[a] = pick;
                explode.Add(pick);
            }
            controls.Add(explode);
            // The field drawn, the labels and the smooth edges are the Display overlay's; the plots, Physics'; the parts and systems, Detector's.

            // Grids on fixed planes, any number at once: the floor (Y), across the beam (Z), along it (X).
            VisualElement gridRow = Row("Grid", "Grids of the detector's own, on fixed planes, any number at once: the floor (Y, at a height of its own), across the beam (Z) and along it (X), through the detector's origin. Unity's grid shows one plane, follows the view and fades as the view turns; these stay. The name opens the settings, with the background.",
                on => ChangeGrid(g => { if (on && !g.Any) { g.Floor = true; g.FacingView = true; } else if (!on) { g.Floor = false; g.Across = false; g.Along = false; g.FacingView = false; } }),
                () => Open(ViewPanelKind.Grid), out Toggle gridShown, out _);
            var gridNote = new Label { style = { flexGrow = 1, opacity = 0.75f, unityTextAlign = TextAnchor.MiddleLeft, marginLeft = 4 } };
            gridRow.Add(gridNote);
            var gridPlanes = new Button[3];
            string[] planeNames = { "Y", "Z", "X" };
            string[] planeTips = { "The floor alone: a grid across Y, at its height. Shift-click: add it to the others. Click again: back to the one facing the view.", "Across the beam alone (Z), through the origin. Shift-click: add it. Click again: back to View.", "Along the beam alone (an upright grid across X), through the origin. Shift-click: add it. Click again: back to View." };
            for (int k = 0; k < 3; k++)
            {
                int mine = k;
                // A plane chosen by hand: that plane alone, fixed (as Unity's grid button chooses one).
                // Shift adds it to those shown, or takes it away. Chosen again alone: back to View.
                var pick = new Button(() => ChangeGrid(g =>
                {
                    int axis = mine == 0 ? 1 : mine == 1 ? 2 : 0;
                    bool[] on = { g.Along, g.Floor, g.Across };
                    bool alone = !g.FacingView && on[axis] && (on[0] ? 1 : 0) + (on[1] ? 1 : 0) + (on[2] ? 1 : 0) == 1;
                    if (shiftOnPress && !g.FacingView)
                    {
                        if (axis == 0) g.Along = !g.Along; else if (axis == 1) g.Floor = !g.Floor; else g.Across = !g.Across;
                    }
                    else if (alone) g.FacingView = true;
                    else GridToolbarSync.Choose(g, axis);
                }))
                {
                    text = planeNames[k], tooltip = planeTips[k],
                };
                pick.RegisterCallback<PointerDownEvent>(e => shiftOnPress = e.shiftKey, TrickleDown.TrickleDown);
                pick.style.width = 22;
                pick.style.marginLeft = k == 0 ? 6 : 0;
                pick.style.marginRight = 0;
                pick.style.paddingLeft = pick.style.paddingRight = 0;
                gridPlanes[k] = pick;
                gridRow.Add(pick);
            }
            var gridFacing = new Button(() => ChangeGrid(g => g.FacingView = !g.FacingView))
            {
                text = "View",
                tooltip = "One grid at a time, the one facing the view: the floor (Y, at its height) whenever the view looks down or up by more than 15°; nearly level, the upright one it faces more — across the beam (Z) or along it (X). Each Scene view has its own. Off: the planes chosen with Y Z X.",
            };
            gridFacing.style.width = 40;
            gridFacing.style.marginLeft = 4;
            gridRow.Add(gridFacing);
            controls.Add(gridRow);

            // The camera held to orbiting the detector: freely, or about one of its axes.
            VisualElement orbitRow = Row("Orbit camera", "While the detector is selected, hold the Scene view's camera to orbiting it: a drag turns the view round it (the left button with any tool, the right too) and Alt (Option) + drag slides it, the reverse of Unity's camera. It goes round the part selected; clicking that part again, or double clicking the detector, selects the whole detector, and it goes round the interaction point of the event shown (the detector's origin with no event). With X, Y or Z chosen it turns about that axis of the detector only, through that point; with none, freely. Nothing selected, or off: Unity's own camera.",
                on => OrbitCamera.Locked = on, null, out Toggle orbit, out _);
            var orbitNote = new Label { style = { flexGrow = 1, opacity = 0.75f, unityTextAlign = TextAnchor.MiddleLeft, marginLeft = 4 } };
            orbitRow.Add(orbitNote);
            var centreOrbit = new Button(() => OrbitCamera.CentreOnInteractionPoint(SceneView.lastActiveSceneView))
            {
                text = "Centre",
                tooltip = "Look at the interaction point again (the origin with no event), turned as the view is now. While the lock is on, a drag orbits (left button with the hand tool, right button with any) and Alt (Option) + drag slides the view: the reverse of Unity's camera.",
            };
            centreOrbit.style.width = 52;
            orbitRow.Add(centreOrbit);
            var orbitAxes = new Button[3];
            for (int a = 0; a < 3; a++)
            {
                int mine = a;
                var pick = new Button(() => OrbitCamera.Axis = OrbitCamera.Axis == mine ? -1 : mine)
                {
                    text = "XYZ"[a].ToString(),
                    tooltip = "Turn about the detector's " + "xyz"[a] + " axis only, through the interaction point (the origin with no event). Click again for a free orbit.",
                };
                pick.style.width = 22;
                pick.style.marginLeft = a == 0 ? 6 : 0;
                pick.style.marginRight = 0;
                pick.style.paddingLeft = pick.style.paddingRight = 0;
                orbitAxes[a] = pick;
                orbitRow.Add(pick);
            }

            var views = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, flexShrink = 0, marginTop = 4 } };
            views.Add(new Button(ReturnToOrigin)
            {
                text = "Origin", style = { flexGrow = 1 },
                tooltip = "Bring the view back to the detector's origin — the interaction point — at a size that shows the central detector. The direction you look in is kept.",
            });
            AddLook(views, "End", Quaternion.LookRotation(Vector3.forward));
            AddLook(views, "Side", Quaternion.LookRotation(Vector3.left, Vector3.up)); // the beam across, +z to the right
            AddLook(views, "Top", Quaternion.LookRotation(Vector3.down, Vector3.left)); // likewise
            // Three-quarter views: the corner nearest the way the view faces now, from above or below as it
            // is; pressed again, the next corner round the vertical. Eight in all.
            views.Add(new Button(() =>
            {
                SceneView sceneView = SceneView.lastActiveSceneView;
                if (sceneView != null) sceneView.LookAt(sceneView.pivot, ThreeQuarter(sceneView.rotation), sceneView.size);
            })
            {
                text = "3/4 ↻",
                tooltip = "A three-quarter view: the corner nearest the way the view faces now (azimuth 45°, 135°, 225° or 315°, 30° from above, or below if the view looks up). Press again for the next corner round.",
                style = { flexGrow = 1 },
            });
            // The detector's cameras (End, Side, Top, far forward and backward), each with its own cut: under
            // the Grid, as the ROOT Viewer's Grid tab has them ("its grids, its cameras and the background").
            var camerasLine = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginLeft = 22, marginTop = 1, flexShrink = 0 } };
            camerasLine.Add(new Label("cameras") { style = { opacity = 0.55f, width = OverlayRows.SubWordWidth, unityTextAlign = TextAnchor.MiddleLeft } });
            Button cameras = null;
            cameras = new Button(() => ExtraViews.CamerasMenu(SceneView.lastActiveSceneView).DropDown(cameras.worldBound))
            {
                text = "Main ▾",
                tooltip = "Look through one of the detector's cameras — End, Side, Top, Far forward, Far backward — each cutting its own half away; Main brings the view back as it was. Or open them all as tabs.",
            };
            camerasLine.Add(cameras);
            camerasLine.schedule.Execute(() => cameras.text = ExtraViews.Showing(SceneView.lastActiveSceneView) + " ▾").Every(300);

            // In the ROOT Viewer's order: the orbit and the views first (its Camera section's quick row),
            // then its tabs — Section, Camera cut (with the objects that carry a cut), Exploded, Grid (with the cameras).
            views.style.marginBottom = 6;
            controls.Insert(0, orbitRow);
            controls.Insert(1, views);
            controls.Insert(controls.IndexOf(gridRow) + 1, camerasLine);


            // Follow the components: they are changed from the Inspector, by a tool, or do not exist yet.
            float reach = 10f;
            root.schedule.Execute(() =>
            {
                if (containerWindow != null)
                {
                    float wide = Mathf.Clamp(containerWindow.position.width - 60f, 360f, WidestPx);
                    if (Mathf.Abs(root.resolvedStyle.maxWidth.value - wide) > 0.5f) root.style.maxWidth = wide;
                    float tall = Mathf.Max(160f, containerWindow.position.height - 110f);
                    if (Mathf.Abs(scroll.resolvedStyle.maxHeight.value - tall) > 0.5f) scroll.style.maxHeight = tall;
                }
                DetectorView view = Current;
                nothing.style.display = view == null ? DisplayStyle.Flex : DisplayStyle.None;
                controls.style.display = view == null ? DisplayStyle.None : DisplayStyle.Flex;
                if (view == null) return;
                // The useful range of a distance is the detector's size ACROSS its longest extent: a
                // beamline a hundred metres long would leave a slider with a metre to the pixel.
                // Anything beyond can be typed in the Inspector.
                Vector3 size = view.GetComponent<DetectorRenderer>().LastReport.WorldBounds.size;
                float longest = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
                reach = Mathf.Max(1f, Mathf.Ceil(Mathf.Sqrt(Mathf.Max(0f, size.sqrMagnitude - longest * longest))));
                sectional.SetValueWithoutNotify(view.Sectional);
                bool flat = view.SectionIsPlane;
                opening.style.display = flat ? DisplayStyle.None : DisplayStyle.Flex;
                offset.style.display = flat ? DisplayStyle.Flex : DisplayStyle.None;
                opening.SetValueWithoutNotify(view.OpeningDegrees);
                opening.SetEnabled(view.Sectional);
                view.PlaneRange(out float planeLow, out float planeHigh);
                // Along a beamline a hundred metres long the slider keeps to the central detector, as
                // the distances above do; the Inspector's goes the whole way.
                offset.lowValue = Mathf.Floor(Mathf.Max(planeLow, -reach) * 10f) / 10f;
                offset.highValue = Mathf.Ceil(Mathf.Min(planeHigh, reach) * 10f) / 10f;
                offset.SetValueWithoutNotify(view.PlaneOffset);
                offset.SetEnabled(view.Sectional);
                offset.tooltip = "Where the plane is along " + "xyz"[view.SectionAxis] + ", in metres in the detector's frame.";
                foreach (KeyValuePair<SectionAxes, Button> pick in axes)
                {
                    bool chosen = (view.SectionAxes & pick.Key) != 0;
                    // The axis a wedge is about when none is chosen is marked, faintly.
                    bool implied = view.SectionAxes == SectionAxes.Auto && (int)pick.Key == 1 << view.SectionAxis;
                    pick.Value.style.backgroundColor = chosen ? new Color(0.24f, 0.49f, 0.9f, 0.9f) : implied ? new Color(0.24f, 0.49f, 0.9f, 0.25f) : new StyleColor(StyleKeyword.Null);
                    pick.Value.SetEnabled(view.Sectional);
                }
                follow.SetValueWithoutNotify(view.FollowCamera);
                // Shown whenever it changed anywhere else — the ring's handle in the Scene view, the
                // Inspector, a restored view — focused or not: waiting for the field to lose focus
                // left it showing an old number after it had been typed in once.
                float now = (float)System.Math.Round(view.RotationDegrees, 1);
                if (float.IsNaN(originShown) || Mathf.Abs(now - originShown) > 0.05f)
                {
                    originShown = now;
                    origin.SetValueWithoutNotify(now);
                }
                origin.style.display = view.SectionIsPlane ? DisplayStyle.None : DisplayStyle.Flex;
                origin.SetEnabled(view.Sectional);
                follow.SetEnabled(view.Sectional);
                outline.SetValueWithoutNotify(view.OutlineRemoved);
                inner.SetValueWithoutNotify(view.OutlineInner);
                inner.SetEnabled(view.OutlineRemoved);
                cameraCut.SetValueWithoutNotify(view.CameraCut);
                // A camera without perspective has no eye to measure from: there the setting is a depth
                // into the detector, and the whole of that depth is the slider's range.
                Camera looking = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.camera : null;
                bool depthwise = looking != null && looking.orthographic;
                // With perspective the plane is measured from the eye, and can be put anywhere up to
                // the detector's far side — a range that ended ten metres out cut nothing whenever
                // the camera stood further back than that.
                float deep = reach;
                if (looking != null) view.CameraCutRange(looking, out _, out deep);
                distance.highValue = Mathf.Ceil(deep * 10f) / 10f;
                distance.tooltip = depthwise
                    ? "Depth of the cut into the detector, in metres, from its nearest point along the view (this view has no perspective, so there is no eye to measure from)."
                    : "Distance of the plane in front of the camera, in metres.";
                distance.SetValueWithoutNotify(view.CameraCutDistance);
                distance.SetEnabled(view.CameraCut);
                exploded.SetValueWithoutNotify(view.Exploded);
                separation.SetValueWithoutNotify(view.Separation);
                separation.SetEnabled(view.Exploded);
                for (int a = 0; a < 3; a++)
                {
                    bool chosen = (int)view.ExplodeAxis == a + 1, implied = view.ExplodeAxis == ViewAxis.Auto && view.ExplodeAxisResolved == a;
                    explodeAxes[a].style.backgroundColor = chosen ? new Color(0.24f, 0.49f, 0.9f, 0.9f) : implied ? new Color(0.24f, 0.49f, 0.9f, 0.25f) : new StyleColor(StyleKeyword.Null);
                    explodeAxes[a].SetEnabled(view.Exploded);
                }
                DetectorGrid grid = DetectorImport.GridOf(view.GetComponent<DetectorRenderer>());
                if (grid != null)
                {
                    gridShown.SetValueWithoutNotify(grid.Any);
                    gridNote.text = !grid.Any ? "off" : grid.FacingView ? "the one facing the view" : string.Join(", ", new[] { grid.Floor ? $"floor at {grid.FloorHeight:0.##} m" : null, grid.Across ? "across the beam" : null, grid.Along ? "along it" : null }.Where(n => n != null));
                    bool[] on = { !grid.FacingView && grid.Floor, !grid.FacingView && grid.Across, !grid.FacingView && grid.Along };
                    for (int k = 0; k < 3; k++)
                        gridPlanes[k].style.backgroundColor = on[k] ? new Color(0.24f, 0.49f, 0.9f, 0.9f) : new StyleColor(StyleKeyword.Null);
                    gridFacing.style.backgroundColor = grid.FacingView ? new Color(0.24f, 0.49f, 0.9f, 0.9f) : new StyleColor(StyleKeyword.Null);
                }
                bool orbiting = OrbitCamera.Locked;
                orbit.SetValueWithoutNotify(orbiting);
                orbitNote.text = !orbiting ? "off: Unity's camera" : !OrbitCamera.Orbiting ? "on selection; now Unity's camera" : (OrbitCamera.Axis < 0 ? "free" : "about " + "xyz"[OrbitCamera.Axis]) + ", round " + OrbitCamera.CentreName;
                for (int a = 0; a < 3; a++)
                {
                    orbitAxes[a].SetEnabled(orbiting);
                    orbitAxes[a].style.backgroundColor = orbiting && OrbitCamera.Axis == a ? new Color(0.24f, 0.49f, 0.9f, 0.9f) : new StyleColor(StyleKeyword.Null);
                }
                List<DetectorCut> found = CutObjects();
                if (!Same(found, shown))
                {
                    shown.Clear();
                    shown.AddRange(found);
                    objects.Clear();
                    refreshers.Clear();
                    foreach (DetectorCut cut in found) objects.Add(CutRow(cut, refreshers));
                }
                foreach (System.Action<float> refresh in refreshers) refresh(reach);
            }).Every(200);
            return root;
        }

        // The one setting a line carries: a slider with its number beside it.
        private static Slider Setting(float low, float high, string tooltip, System.Action<float> changed)
        {
            var slider = new Slider(low, high) { showInputField = true, tooltip = tooltip };
            slider.style.flexGrow = 1;
            slider.style.minWidth = 110;
            slider.RegisterValueChangedCallback(e => changed(e.newValue));
            return slider;
        }

        // A switch, a name, and the line's one setting. The name is a button when there is something
        // for it to open.
        private static VisualElement Row(string title, string tooltip, System.Action<bool> switched, System.Action opened, out Toggle toggle, out Button name, Slider setting = null)
        {
            // Room to read: a line is as tall as a button and stands clear of its neighbours (it was "too compressed").
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, flexWrap = Wrap.Wrap, flexShrink = 0, minHeight = 22, marginTop = 2, marginBottom = 2 } };
            toggle = new Toggle { tooltip = tooltip, style = { marginRight = 4 } };
            toggle.RegisterValueChangedCallback(e => switched(e.newValue));
            row.Add(toggle);
            name = new Button { text = title, tooltip = tooltip };
            // Looks like a name, not like a button: it is the line's label, which can be clicked.
            name.style.width = 112;
            name.style.flexShrink = 0;
            name.style.overflow = Overflow.Hidden;
            name.style.unityTextAlign = TextAnchor.MiddleLeft;
            name.style.backgroundColor = Color.clear;
            name.style.borderTopWidth = name.style.borderBottomWidth = name.style.borderLeftWidth = name.style.borderRightWidth = 0;
            name.style.paddingLeft = 0;
            name.style.marginLeft = 0;
            if (opened != null) name.clicked += opened;
            else name.pickingMode = PickingMode.Ignore;
            row.Add(name);
            if (setting != null) row.Add(setting);
            return row;
        }

        // A line with nothing to switch or slide: a name that opens something, and a note beside it.
        private static VisualElement Plain(string title, string tooltip, System.Action opened, out Label note)
        {
            VisualElement row = Row(title, tooltip, _ => { }, opened, out Toggle unused, out _);
            unused.style.visibility = Visibility.Hidden; // keeps the names in one column
            note = new Label { style = { flexGrow = 1, opacity = 0.75f, unityTextAlign = TextAnchor.MiddleLeft, marginLeft = 4 } };
            row.Add(note);
            return row;
        }

        // An object that carries a cut, under its own name: switched and sized here, and set up in
        // the Inspector with the object selected.
        private static VisualElement CutRow(DetectorCut cut, List<System.Action<float>> refreshers)
        {
            var radius = Setting(0f, 10f, "Size of what is removed around the object, in metres: a sphere's radius; a box's or cylinder's half extents are this times its proportions (in the Inspector).",
                value => { if (cut != null) { cut.Radius = value; SceneView.RepaintAll(); } });
            VisualElement row = Row(cut.gameObject.name, "The detector is cut around this object. Click the name to select it: its cut is in the Inspector, and the move tool moves it.",
                on => { if (cut != null) { cut.enabled = on; SceneView.RepaintAll(); } },
                () =>
                {
                    if (cut == null) return;
                    InspectorAccess.Show(cut.gameObject);
                    Tools.current = UnityEditor.Tool.Move;
                }, out Toggle toggle, out Button name, radius);
            row.style.marginLeft = 22; // within the Camera cut section, as the drop field under it
            var shapes = new List<string> { "Sphere", "Box", "Cylinder" };
            var shape = new DropdownField(shapes, 0) { tooltip = "The shape removed around the object. A box and a cylinder turn with the object; their proportions are in the Inspector (click the name)." };
            shape.style.width = 86;
            shape.style.marginLeft = 4;
            shape.RegisterValueChangedCallback(e =>
            {
                if (cut == null) return;
                cut.Shape = (CutShape)Mathf.Max(0, shapes.IndexOf(e.newValue));
                SceneView.RepaintAll();
            });
            row.Add(shape);
            refreshers.Add(reach =>
            {
                if (cut == null) return;
                shape.SetValueWithoutNotify(shapes[Mathf.Clamp((int)cut.Shape, 0, shapes.Count - 1)]);
                shape.SetEnabled(cut.enabled);
                toggle.SetValueWithoutNotify(cut.enabled);
                name.text = cut.gameObject.name;
                name.tooltip = cut.enabled && !cut.IsActing
                    ? $"Not acting: only {DetectorCut.Limit} cut objects act at once."
                    : "Click to select the object: its cut is in the Inspector, and the move tool moves it.";
                name.style.opacity = cut.enabled && !cut.IsActing ? 0.5f : 1f;
                radius.highValue = 0.5f * reach;
                radius.SetValueWithoutNotify(cut.Radius);
                radius.SetEnabled(cut.enabled);
            });
            return row;
        }

        private static void Open(ViewPanelKind kind)
        {
            DetectorView view = Current;
            if (view != null) DetectorViewPanel.Show(view, kind);
        }

        /// <summary>Every object in the open scenes that carries a cut, enabled or not, in a stable order.</summary>
        public static List<DetectorCut> CutObjects()
        {
            var found = new List<DetectorCut>();
            // Not FindObjectsByType, and no test of which scene: the figure beside the detector is a
            // transient object, which the first skips and which belongs to no scene at all. What is
            // left out is what is not in front of the user: assets, and objects hidden from the Hierarchy.
            foreach (DetectorCut cut in Resources.FindObjectsOfTypeAll<DetectorCut>())
                if (cut != null && !EditorUtility.IsPersistent(cut) && (cut.gameObject.hideFlags & HideFlags.HideInHierarchy) == 0) found.Add(cut);
            found.Sort((a, b) => a.GetInstanceID().CompareTo(b.GetInstanceID()));
            return found;
        }

        private static bool Same(List<DetectorCut> a, List<DetectorCut> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private static bool shiftOnPress; // Shift held when a grid plane's button was pressed: add it rather than choose it alone

        // A change to the grids: applied, kept with the view, shown at once.
        private static void ChangeGrid(System.Action<DetectorGrid> change)
        {
            DetectorView view = Current;
            if (view == null) return;
            DetectorGrid grid = DetectorImport.GridOf(view.GetComponent<DetectorRenderer>());
            if (grid == null) return;
            bool was = grid.Any;
            change(grid);
            if (!was && grid.Any) foreach (SceneView sceneView in SceneView.sceneViews) sceneView.showGrid = false; // one grid, not two
            DetectorImport.RememberView(view);
            SceneView.RepaintAll();
        }

        private static void Change(System.Action<DetectorView> apply)
        {
            DetectorView view = Current;
            if (view == null) return;
            apply(view);
            DetectorImport.RememberView(view);
            SceneView.RepaintAll();
            // The Inspector may be showing the same settings.
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }

        /// <summary>
        /// Brings the Scene view back to the detector's origin, sized to its extent across its longest
        /// axis (the central detector, not the whole beamline). The viewing direction is kept.
        /// </summary>
        public static void ReturnToOrigin()
        {
            SceneView sceneView = SceneView.lastActiveSceneView;
            DetectorView view = Current;
            if (sceneView == null || view == null) return;
            Vector3 size = view.GetComponent<DetectorRenderer>().LastReport.WorldBounds.size;
            float longest = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            float across = Mathf.Sqrt(Mathf.Max(0f, size.sqrMagnitude - longest * longest));
            sceneView.LookAt(view.transform.position, sceneView.rotation, Mathf.Max(0.5f, 0.6f * across));
        }

        /// <summary>The three-quarter view for a view turned so: the nearest corner, or the next if it is at one already.</summary>
        public static Quaternion ThreeQuarter(Quaternion now)
        {
            Vector3 euler = now.eulerAngles;
            float pitch = Mathf.DeltaAngle(0f, euler.x), yaw = Mathf.Repeat(euler.y, 360f);
            float corner = 45f + 90f * Mathf.Round((yaw - 45f) / 90f);
            float elevation = pitch < -1f ? -30f : 30f;
            if (Mathf.Abs(Mathf.DeltaAngle(yaw, corner)) < 1f && Mathf.Abs(pitch - elevation) < 1f) corner += 90f;
            return Quaternion.Euler(elevation, Mathf.Repeat(corner, 360f), 0f);
        }

        private static void AddLook(VisualElement row, string label, Quaternion rotation)
        {
            row.Add(new Button(() =>
            {
                SceneView view = SceneView.lastActiveSceneView;
                if (view != null) view.LookAt(view.pivot, rotation, view.size);
            }) { text = label, style = { flexGrow = 1 } });
        }
    }
}
