using System.Collections.Generic;
using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// The value of each isoline written beside it in the Scene view: along a few lines across the
    /// slice the isolines are drawn on — out from the axis at the slice's middle, and along the axis a
    /// little off it — every place the field's strength crosses one of the isolines' levels gets its
    /// value ("0.75 T"), in the line's colour. Worked out again when the view or the field changes.
    /// </summary>
    [InitializeOnLoad]
    public static class FieldIsoLabels
    {
        private static readonly List<(Vector3 World, float Tesla)> labels = new List<(Vector3, float)>();
        private static Vector3 madeFor;
        private static object madeOf;
        private static GUIStyle style;
        private static readonly List<Rect> taken = new List<Rect>();

        /// <summary>How many values were written at the last drawing (for checking).</summary>
        public static int Shown { get; private set; }

        static FieldIsoLabels()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            SceneView.duringSceneGui -= Draw;
            SceneView.duringSceneGui += Draw;
        }

        private static void Draw(SceneView view)
        {
            if (UnityEngine.Event.current.type != EventType.Repaint) return;
            Shown = 0;
            int space = view.GetInstanceID();
            LabelSpace.Begin(space, LabelSpace.FieldValues);
            ToolchainSettings.SavedField s = FieldTools.Settings;
            if (!s.IsoLabels || !s.Isolines || !s.Show || s.Source == FieldSource.None || s.Look == (int)FieldLook.Haze) return;
            DetectorRenderer renderer = null;
            foreach (DetectorRenderer r in DetectorRenderer.All) if (r != null && r.LastReport != null && r.LastReport.Loaded) { renderer = r; break; }
            FieldVolume volume = renderer != null ? renderer.GetComponent<FieldVolume>() : null;
            if (volume == null || !volume.Visible || volume.Field == null) return;

            // the slice's direction across the axis, in the detector's frame
            Vector3 forward = view.camera.transform.forward;
            Vec3 look = DetectorFrame.ToDetector(renderer.transform.InverseTransformDirection(forward) * 100f);
            Vec3 across;
            if (volume.SlicePlane == FieldSlicePlane.Horizontal) across = new Vec3(1, 0, 0);
            else if (volume.SlicePlane == FieldSlicePlane.Vertical) across = new Vec3(0, 1, 0);
            else
            {
                // facing the viewer: the plane holds the axis and is square to the view's sideways part
                var sideways = new Vec3(look.X, look.Y, 0);
                across = sideways.Magnitude > 1e-9 ? new Vec3(-sideways.Y, sideways.X, 0) * (1.0 / sideways.Magnitude) : new Vec3(1, 0, 0);
            }
            // on the section's cut faces: along each face, out from the wedge's axis
            Vec3 axisAt = Vec3.Zero;
            List<double> faces = volume.SlicePlane == FieldSlicePlane.CutFaces ? FieldTools.LinePlanes(renderer, out axisAt) : null;
            if (faces != null && faces.Count == 0) { faces = null; across = new Vec3(1, 0, 0); }
            Vector3 key = faces != null ? new Vector3((float)faces[0], (float)faces[1], volume.IsoStep + 1000f) : new Vector3((float)across.X, (float)across.Y, volume.IsoStep);
            if (key != madeFor || !ReferenceEquals(madeOf, volume.Field))
            {
                if (faces == null) Make(renderer, volume, new[] { across }, Vec3.Zero, false, key);
                else Make(renderer, volume, new[] { new Vec3(System.Math.Cos(faces[0]), System.Math.Sin(faces[0]), 0), new Vec3(System.Math.Cos(faces[1]), System.Math.Sin(faces[1]), 0) }, axisAt, true, key);
            }

            // Seen from so far that the field is a spot on the screen, its values would be a heap over it: none then.
            if (OnScreen(renderer, volume.BoxMin, volume.BoxMax) < SmallestWritten) return;
            if (style == null) style = new GUIStyle(EditorStyles.miniBoldLabel) { alignment = TextAnchor.MiddleCenter };
            Handles.BeginGUI();
            taken.Clear();
            foreach ((Vector3 world, float tesla) in labels)
            {
                if (Vector3.Dot(world - view.camera.transform.position, forward) <= 0f && !view.orthographic) continue;
                Vector2 at = HandleUtility.WorldToGUIPoint(world);
                var text = new GUIContent(tesla.ToString("0.##") + " T");
                Vector2 size = style.CalcSize(text);
                var box = new Rect(at.x - size.x / 2 - 2, at.y - size.y / 2, size.x + 4, size.y);
                // a value that would cover one already written is left out
                bool covers = false;
                foreach (Rect other in taken) if (other.Overlaps(new Rect(box.x - 2, box.y - 1, box.width + 4, box.height + 2))) { covers = true; break; }
                if (covers) continue;
                // nor one that would lie on a name of higher standing (a magnet's, the picked part's)
                if (!LabelSpace.Free(space, LabelSpace.FieldValues, box)) continue;
                taken.Add(box);
                LabelSpace.Take(space, LabelSpace.FieldValues, box);
                EditorGUI.DrawRect(box, new Color(0f, 0f, 0f, 0.55f));
                Color c = RootPalette.Sample(tesla / Mathf.Max(volume.ScaleTop, 1e-6f));
                style.normal.textColor = Color.Lerp(c, Color.white, 0.25f);
                GUI.Label(box, text, style);
                Shown++;
            }
            Handles.EndGUI();
        }

        /// <summary>The field's box must be this wide or high on the screen, pixels, for its values to be written.</summary>
        public const float SmallestWritten = 160f;

        // How large a box of the detector's frame is on the screen: the longer side of what its corners span, pixels.
        internal static float OnScreen(DetectorRenderer renderer, Vec3 min, Vec3 max)
        {
            Vector2 low = new Vector2(float.MaxValue, float.MaxValue), high = new Vector2(float.MinValue, float.MinValue);
            for (int corner = 0; corner < 8; corner++)
            {
                var p = new Vec3((corner & 1) == 0 ? min.X : max.X, (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z);
                Vector2 at = HandleUtility.WorldToGUIPoint(renderer.transform.TransformPoint(DetectorFrame.Point(p)));
                low = Vector2.Min(low, at); high = Vector2.Max(high, at);
            }
            return Mathf.Max(high.x - low.x, high.y - low.y);
        }

        // along each direction (out from the axis, a half-plane each when on the cut faces)
        private static void Make(DetectorRenderer renderer, FieldVolume volume, Vec3[] directions, Vec3 axisAt, bool halfPlanes, Vector3 key)
        {
            labels.Clear();
            madeFor = key;
            madeOf = volume.Field;
            List<float> levels = volume.IsoLevels;
            if (levels.Count == 0 || levels.Count > 60) return;
            Vec3 min = volume.BoxMin, max = volume.BoxMax;
            double reach = System.Math.Max(System.Math.Max(System.Math.Abs(min.X), System.Math.Abs(max.X)), System.Math.Max(System.Math.Abs(min.Y), System.Math.Abs(max.Y)));
            double zMid = 0.5 * (min.Z + max.Z), zHalf = 0.5 * (max.Z - min.Z);
            // out from the axis at the middle and a quarter of the way along each side; along the axis at a fifth of the reach
            var paths = new List<(Vec3 From, Vec3 To)>();
            foreach (Vec3 across in directions)
            {
                var from = new Vec3(axisAt.X, axisAt.Y, 0);
                paths.Add((from + new Vec3(0, 0, zMid), from + across * reach + new Vec3(0, 0, zMid)));
                paths.Add((from + new Vec3(0, 0, zMid + 0.5 * zHalf), from + across * reach + new Vec3(0, 0, zMid + 0.5 * zHalf)));
                paths.Add((from + new Vec3(0, 0, zMid - 0.5 * zHalf), from + across * reach + new Vec3(0, 0, zMid - 0.5 * zHalf)));
                paths.Add((from + across * (0.2 * reach) + new Vec3(0, 0, min.Z), from + across * (0.2 * reach) + new Vec3(0, 0, max.Z)));
            }
            const int Samples = 400;
            foreach ((Vec3 from, Vec3 to) in paths)
            {
                double previous = volume.Field.At(from).Magnitude;
                for (int i = 1; i <= Samples; i++)
                {
                    Vec3 p = from + (to - from) * ((double)i / Samples);
                    double b = volume.Field.At(p).Magnitude;
                    foreach (float level in levels)
                    {
                        if ((previous < level) == (b < level)) continue;
                        // where along the step it crosses, by a straight line between the two samples
                        double f = System.Math.Abs(b - previous) > 1e-12 ? (level - previous) / (b - previous) : 0.5;
                        Vec3 at = from + (to - from) * ((i - 1 + f) / Samples);
                        labels.Add((renderer.transform.TransformPoint(DetectorFrame.Point(at)), level));
                    }
                    previous = b;
                }
            }
            // no two labels of the same value closer than a twentieth of the reach
            for (int i = labels.Count - 1; i > 0; i--)
                for (int j = 0; j < i; j++)
                    if (Mathf.Approximately(labels[i].Item2, labels[j].Item2) && (labels[i].Item1 - labels[j].Item1).magnitude < 0.05f * reach * 0.01f) { labels.RemoveAt(i); break; }
        }
    }
}
