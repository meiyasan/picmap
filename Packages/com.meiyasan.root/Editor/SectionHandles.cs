using System.Collections.Generic;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// The section, set by hand in the Scene view.
    ///
    /// While the Section is what is selected (a click on its name in the overlay), a ring is drawn
    /// about the axis where the view is looking, with the wedge that is removed marked on it. Three
    /// handles sit on the ring: one in the middle of the wedge, which turns it (the Rotation), and
    /// one on each of its edges, which open and close it (the Opening). Dragging one moves it round
    /// the ring; the numbers beside them are the same ones the Inspector and the overlay show.
    ///
    /// With the wedge following the camera, turning it changes its offset from the camera's side —
    /// it goes on following from there.
    /// </summary>
    [InitializeOnLoad]
    public static class SectionHandles
    {
        static SectionHandles()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            SceneView.duringSceneGui -= OnSceneGui;
            SceneView.duringSceneGui += OnSceneGui;
        }

        /// <summary>What the handles were last drawn with: for checking over MCP.</summary>
        public static string LastDrawn { get; private set; }

        private static void OnSceneGui(SceneView sceneView)
        {
            if (Event.current.type == EventType.Repaint) LastDrawn = null;
            if (Event.current.type == EventType.Layout) OrbitCamera.OwnHandles.Clear();
            if (!(Selection.activeObject is DetectorViewPanel panel) || panel.Kind != ViewPanelKind.Section) return;
            DetectorView view = panel.View;
            if (view == null || !view.isActiveAndEnabled || !view.Sectional) return;
            var renderer = view.GetComponent<DetectorRenderer>();
            if (renderer == null || renderer.LastReport == null || renderer.LastReport.SolidsDrawn == 0) return;

            Camera camera = sceneView.camera;
            if (view.SectionIsPlane)
            {
                PlaneHandle(view, renderer, camera);
                return;
            }
            Vector3 axis = view.SectionAxisWorld;
            // The ring sits on the axis where the view is looking, and is as wide as the detector is across.
            Vector3 origin = view.SectionOriginWorld; // the axis passes through here: the part picked out, or the detector's origin
            Vector3 centre = origin + axis * Vector3.Dot(sceneView.pivot - origin, axis);
            Vector3 size = renderer.LastReport.WorldBounds.size;
            float longest = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            float across = Mathf.Sqrt(Mathf.Max(0f, size.sqrMagnitude - longest * longest));
            float radius = Mathf.Max(0.3f, 0.42f * across);

            double middle = view.OpeningAzimuth(camera);
            double half = 0.5 * view.OpeningDegrees * Mathf.Deg2Rad;
            Vector3 middleDirection = view.DirectionAtAzimuth(middle);
            Vector3 firstEdge = view.DirectionAtAzimuth(middle - half), secondEdge = view.DirectionAtAzimuth(middle + half);
            // Which way round the ring the azimuth grows, as Unity's arcs see it (the detector's frame is mirrored).
            Vector3 normal = Vector3.Cross(view.DirectionAtAzimuth(0), view.DirectionAtAzimuth(0.5 * Mathf.PI)).normalized;

            var gold = new Color(1f, 0.82f, 0.25f, 1f);
            Handles.color = new Color(1f, 1f, 1f, 0.35f);
            Handles.DrawWireDisc(centre, axis, radius);
            Handles.color = new Color(gold.r, gold.g, gold.b, 0.16f);
            Handles.DrawSolidArc(centre, normal, firstEdge, view.OpeningDegrees, radius);
            Handles.color = gold;
            Handles.DrawWireArc(centre, normal, firstEdge, view.OpeningDegrees, radius, 2.5f);
            Handles.DrawLine(centre, centre + firstEdge * radius, 1.5f);
            Handles.DrawLine(centre, centre + secondEdge * radius, 1.5f);
            Handles.color = new Color(1f, 1f, 1f, 0.5f);
            Handles.DrawDottedLine(centre, centre + middleDirection * radius, 3f);

            var text = new GUIStyle(EditorStyles.miniBoldLabel) { normal = { textColor = Color.white } };
            if (!view.FollowCamera)
            {
                // Fixed in the detector: one edge is the reference and stays; the other is the opening, either way round.
                double fixedEdge = view.RotationDegrees * Mathf.Deg2Rad;
                Vector3 fixedDirection = view.DirectionAtAzimuth(fixedEdge), farDirection = view.DirectionAtAzimuth(view.FarEdgeAzimuth);
                if (Drag(view, centre + fixedDirection * radius, gold, 0.085f, centre, axis, out double referenceTo))
                    Change(view, () => view.RotationDegrees = (float)(referenceTo * Mathf.Rad2Deg));
                if (Drag(view, centre + farDirection * radius, Color.white, 0.07f, centre, axis, out double openedTo))
                {
                    int side = view.OpeningSide;
                    double away = side * (openedTo - fixedEdge);
                    away -= 2 * Mathf.PI * System.Math.Floor(away / (2 * Mathf.PI));
                    // Dragged back past the reference: the wedge opens the other way.
                    if (away > 1.5 * Mathf.PI && view.OpeningDegrees < 180f)
                        Change(view, () => { view.OpeningSide = -side; view.OpeningDegrees = (float)((2 * Mathf.PI - away) * Mathf.Rad2Deg); });
                    else Change(view, () => view.OpeningDegrees = Mathf.Clamp((float)(away * Mathf.Rad2Deg), 0f, 360f));
                }
                Handles.Label(centre + fixedDirection * radius * 1.09f, $"reference {view.RotationDegrees:F0}°", text);
                Handles.Label(centre + farDirection * radius * 1.09f, $"{(view.OpeningSide > 0 ? "+" : "−")}{view.OpeningDegrees:F0}°", text);
                if (Event.current.type == EventType.Repaint)
                    LastDrawn = $"ring at {centre:F2} radius {radius:F2}; fixed edge at {view.RotationDegrees:F1}°, opening {view.OpeningSide * view.OpeningDegrees:F1}°";
                return;
            }

            // The middle: turns the wedge.
            Vector3 middleAt = centre + middleDirection * radius;
            if (Drag(view, middleAt, gold, 0.085f, centre, axis, out double turnedTo))
            {
                double origin0 = view.RotationOrigin(camera);
                Change(view, () => view.RotationDegrees = (float)((turnedTo - origin0) * Mathf.Rad2Deg));
            }
            // Its edges: open and close it, evenly about the middle.
            foreach (int side in new[] { -1, 1 })
            {
                Vector3 edgeAt = centre + (side < 0 ? firstEdge : secondEdge) * radius;
                if (!Drag(view, edgeAt, Color.white, 0.065f, centre, axis, out double draggedTo)) continue;
                // How far round from the middle, on this edge's side, in (0, 2 pi).
                double away = side * (draggedTo - middle);
                away -= 2 * Mathf.PI * System.Math.Floor(away / (2 * Mathf.PI));
                float opening = Mathf.Clamp((float)(2 * away * Mathf.Rad2Deg), 0f, 360f);
                // Past the half turn an edge has gone all the way round: that is fully open, not nearly closed.
                if (away > Mathf.PI) opening = view.OpeningDegrees > 180f ? 360f : 0f;
                Change(view, () => view.OpeningDegrees = opening);
            }

            Handles.Label(centre + middleDirection * radius * 1.09f, $"rotation {view.RotationDegrees:F0}°" + (view.FollowCamera ? " from the camera" : ""), text);
            Handles.Label(centre + secondEdge * radius * 1.09f, $"opening {view.OpeningDegrees:F0}°", text);
            if (Event.current.type == EventType.Repaint)
                LastDrawn = $"ring at {centre:F2} radius {radius:F2} about {axis:F2}; middle at {middle * Mathf.Rad2Deg:F1}°, opening {view.OpeningDegrees:F1}°, rotation {view.RotationDegrees:F1}°";
        }

        // The section as a plane: its outline where it crosses the detector's box, the side that is
        // removed marked by an arrow, and a handle that slides it along its axis (the Offset).
        private static void PlaneHandle(DetectorView view, DetectorRenderer renderer, Camera camera)
        {
            int a = view.SectionAxis;
            RootView.Physics.Vec3 min = renderer.LastReport.DetectorMin, max = renderer.LastReport.DetectorMax;
            double at = view.PlaneOffset / DetectorFrame.MetresPerCentimetre;
            // The four corners of the detector's box at that place along the axis, in order round it.
            var corners = new Vector3[5];
            for (int k = 0; k < 4; k++)
            {
                bool highU = k == 1 || k == 2, highV = k >= 2;
                double[] p = { 0, 0, 0 };
                int u = (a + 1) % 3, v = (a + 2) % 3;
                p[a] = at;
                p[u] = highU ? Part(max, u) : Part(min, u);
                p[v] = highV ? Part(max, v) : Part(min, v);
                corners[k] = view.DetectorToWorld(new RootView.Physics.Vec3(p[0], p[1], p[2]));
            }
            corners[4] = corners[0];
            Vector3 centre = 0.25f * (corners[0] + corners[1] + corners[2] + corners[3]);
            Vector3 axis = view.SectionAxisWorld;
            float side = (float)view.CutsFor(camera).Section.w; // +1: what lies beyond the plane goes

            var gold = new Color(1f, 0.82f, 0.25f, 1f);
            Handles.color = new Color(gold.r, gold.g, gold.b, 0.10f);
            Handles.DrawAAConvexPolygon(corners[0], corners[1], corners[2], corners[3]);
            Handles.color = gold;
            Handles.DrawAAPolyLine(2.5f, corners);
            float size = HandleUtility.GetHandleSize(centre);
            // Toward what is removed.
            Handles.color = new Color(1f, 1f, 1f, 0.6f);
            Handles.ArrowHandleCap(0, centre, Quaternion.LookRotation(axis * side), size * 0.9f, EventType.Repaint);

            Handles.color = gold;
            if (Event.current.type == EventType.Layout) OrbitCamera.OwnHandles.Add(new KeyValuePair<Vector3, float>(centre, size * 0.16f));
            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.Slider(centre, axis, size * 0.16f, Handles.SphereHandleCap, 0f);
            if (EditorGUI.EndChangeCheck())
            {
                float along = Vector3.Dot(moved - centre, axis); // metres along the axis' positive side
                view.PlaneRange(out float low, out float high);
                float offset = Mathf.Clamp(view.PlaneOffset + along / Mathf.Max(1e-6f, view.transform.lossyScale.x), low, high);
                Change(view, () => view.PlaneOffset = offset);
            }
            var text = new GUIStyle(EditorStyles.miniBoldLabel) { normal = { textColor = Color.white } };
            char name = "xyz"[a];
            Handles.Label(centre + axis * side * size * 1.0f, $"{name} = {view.PlaneOffset:F2} m" + (view.FollowCamera ? "  (your side removed)" : ""), text);
            if (Event.current.type == EventType.Repaint)
                LastDrawn = $"plane across {name} at {view.PlaneOffset:F3} m, centre {centre:F2}, removing the {(side > 0 ? "+" : "-")}{name} side";
        }

        private static double Part(RootView.Physics.Vec3 v, int index) => index == 0 ? v.X : index == 1 ? v.Y : v.Z;

        // A handle on the ring: dragged, it says the azimuth it was dragged to.
        private static bool Drag(DetectorView view, Vector3 at, Color colour, float relativeSize, Vector3 centre, Vector3 axis, out double azimuth)
        {
            azimuth = 0;
            Handles.color = colour;
            float handleSize = HandleUtility.GetHandleSize(at) * relativeSize * 1.6f;
            if (Event.current.type == EventType.Layout) OrbitCamera.OwnHandles.Add(new KeyValuePair<Vector3, float>(at, handleSize));
            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.FreeMoveHandle(at, handleSize, Vector3.zero, Handles.SphereHandleCap);
            if (!EditorGUI.EndChangeCheck()) return false;
            // What counts is where the pointer is round the axis: the point of the ring's own plane
            // under it. (The handle itself moves in the plane of the screen, which is another plane;
            // going by where it ended up left the wedge some degrees short of the pointer.)
            Ray pointer = HandleUtility.GUIPointToWorldRay(Event.current.mousePosition);
            float towards = Vector3.Dot(pointer.direction, axis);
            Vector3 onRing;
            if (Mathf.Abs(towards) > 0.05f)
                onRing = pointer.origin + pointer.direction * (Vector3.Dot(centre - pointer.origin, axis) / towards);
            else
                onRing = centre + Vector3.ProjectOnPlane(moved - centre, axis); // the ring seen edge-on: the best there is
            if ((onRing - centre).sqrMagnitude < 1e-10f) return false;
            azimuth = view.AzimuthOfWorld(onRing);
            return true;
        }

        // A change made with a handle: applied, written down, and shown wherever the same setting appears.
        private static void Change(DetectorView view, System.Action change)
        {
            change();
            DetectorImport.RememberView(view);
            SceneView.RepaintAll();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }
    }
}
