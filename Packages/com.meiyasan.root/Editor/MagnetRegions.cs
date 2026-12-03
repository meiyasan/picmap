using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// The magnets of the detector description (<see cref="FieldTools.Magnets"/>) drawn in the Scene
    /// view as the regions their fields fill — a wire tube or box along each magnet's tilted axis —
    /// coloured by what the magnet is (dipole, quadrupole, higher, or off at this beam setting), with
    /// its name and strength beside it. Where the fields are, not the iron: the yokes are the geometry's.
    /// The detector's own magnet — the solenoid, whose field is the field map, not one of the
    /// description's multipoles — is named too, beside its parts, with the field at the centre.
    /// </summary>
    [InitializeOnLoad]
    public static class MagnetRegions
    {
        static MagnetRegions()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // see ToolchainSettings.Save
            SceneView.duringSceneGui -= Draw;
            SceneView.duringSceneGui += Draw;
        }

        private static readonly Color Dipole = new Color(0.35f, 0.75f, 1f, 0.9f), Quadrupole = new Color(1f, 0.62f, 0.2f, 0.9f),
            Higher = new Color(0.85f, 0.45f, 1f, 0.9f), Off = new Color(0.6f, 0.6f, 0.6f, 0.45f);

        public static Color ColourOf(MultipoleField m)
        {
            int strongest = -1;
            for (int n = 0; n < Mathf.Max(m.Coefficients.Length, m.Skews.Length); n++)
                if ((n < m.Coefficients.Length && m.Coefficients[n] != 0) || (n < m.Skews.Length && m.Skews[n] != 0)) { strongest = n; break; }
            if (strongest < 0 && m.AlongAxis == 0) return Off;
            return strongest == 0 || strongest < 0 ? Dipole : strongest == 1 ? Quadrupole : Higher;
        }

        private static GUIStyle label;

        /// <summary>A magnet must be this large on the screen, pixels, for its name to be written.</summary>
        public const float SmallestNamed = 48f;

        // The solenoid's label: the parts of the geometry named so (barrel and endcaps), and the field
        // map's value at the centre — the field it makes, which the description's magnets do not hold.
        private static void Solenoid(SceneView view, DetectorRenderer detector, ToolchainSettings.SavedField s)
        {
            int space = view.GetInstanceID();
            if (s.Source == FieldSource.None) return;
            Bounds? around = null;
            string name = null;
            for (int i = 0; i < detector.Subsystems.Count; i++)
            {
                DetectorRenderer.Subsystem part = detector.Subsystems[i];
                if (part.Hidden || part.Name.IndexOf("solenoid", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                Bounds b = detector.WorldBoundsOf(i);
                if (b.size.sqrMagnitude <= 0f) continue;
                if (around == null) around = b;
                else { Bounds grown = around.Value; grown.Encapsulate(b); around = grown; }
                if (name == null || part.Name.IndexOf("barrel", System.StringComparison.OrdinalIgnoreCase) >= 0) name = part.Name;
            }
            if (around == null) return; // no solenoid in this geometry: nothing to put the name on
            Vec3 centre = FieldTools.Base.At(Vec3.Zero);
            string source = s.Source == FieldSource.Map ? System.IO.Path.GetFileNameWithoutExtension(s.MapPath ?? string.Empty) : "uniform field";
            if (source.Length > 24) source = source.Substring(0, 23) + "…";
            var text = new GUIContent("Solenoid\n" + $"solenoid Bz {centre.Z:0.###} T at the centre · {source}" + (s.Source == FieldSource.Map ? " map" : ""));
            // Above the solenoid as it lies on screen, centred over it: clear of the beamline's magnets,
            // whose names are written along the beam. (On top of the barrel in the world was the middle of
            // the picture in a view from above, over the B0 magnet's name.)
            Bounds whole = around.Value;
            float top = float.MaxValue, bottom = float.MinValue, left = float.MaxValue, right = float.MinValue;
            for (int corner = 0; corner < 8; corner++)
            {
                var p = new Vector3((corner & 1) == 0 ? whole.min.x : whole.max.x, (corner & 2) == 0 ? whole.min.y : whole.max.y, (corner & 4) == 0 ? whole.min.z : whole.max.z);
                Vector2 at = HandleUtility.WorldToGUIPoint(p);
                top = Mathf.Min(top, at.y); bottom = Mathf.Max(bottom, at.y);
                left = Mathf.Min(left, at.x); right = Mathf.Max(right, at.x);
            }
            // Seen from far the solenoid is smaller than what is written of it: its name alone while it
            // is much narrower than the line about its field, and nothing once it is a spot.
            float across = Mathf.Max(right - left, bottom - top);
            if (across < SmallestNamed) return;
            Vector2 size = label.CalcSize(text);
            if (across < 0.6f * size.x) { text = new GUIContent("Solenoid"); size = label.CalcSize(text); }
            Vector2 middle = HandleUtility.WorldToGUIPoint(whole.center);
            var rect = new Rect(middle.x - size.x * 0.5f, top - size.y - 4f, size.x, size.y);
            // Whole in the picture while the solenoid is: not cut by the view's edge.
            rect.x = Mathf.Clamp(rect.x, 4f, Mathf.Max(4f, view.position.width - size.x - 4f));
            rect.y = Mathf.Max(rect.y, 4f);
            if (!LabelSpace.Free(space, LabelSpace.Magnets, rect)) return;
            LabelSpace.Take(space, LabelSpace.Magnets, rect);
            Handles.BeginGUI();
            GUI.Label(rect, text, label);
            Handles.EndGUI();
        }

        private static void Draw(SceneView view)
        {
            if (UnityEngine.Event.current.type != EventType.Repaint) return;
            int space = view.GetInstanceID();
            LabelSpace.Begin(space, LabelSpace.Magnets);
            ToolchainSettings.SavedField s = FieldTools.Settings;
            DetectorRenderer detector = null;
            foreach (DetectorRenderer one in DetectorRenderer.All) if (one != null) detector = one;
            if (detector == null) return;
            if (label == null) label = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(0.9f, 0.92f, 1f) } };
            if (s.MagnetLabels) Solenoid(view, detector, s);
            if (!s.ShowMagnets || string.IsNullOrEmpty(s.MagnetsPath)) return;
            MagnetFields magnets = FieldTools.Magnets;
            if (magnets == null || magnets.Magnets.Count == 0) return;
            Transform frame = detector.transform;
            Vector3 World(Vec3 p) => frame.TransformPoint(DetectorFrame.Point(p));
            // Labels of magnets that overlap along the beam go on opposite sides, so that two magnets
            // side by side (two beamlines at the same z) are both read.
            var order = new System.Collections.Generic.List<MultipoleField>(magnets.Magnets);
            order.Sort((p, q) => p.Centre.Z.CompareTo(q.Centre.Z));
            var side = new System.Collections.Generic.Dictionary<MultipoleField, int>();
            for (int i = 0; i < order.Count; i++)
            {
                int mine = 1;
                for (int j = 0; j < i; j++)
                    if (System.Math.Abs(order[j].Centre.Z - order[i].Centre.Z) < order[j].HalfZ + order[i].HalfZ) mine = -side[order[j]];
                side[order[i]] = mine;
            }
            using (new Handles.DrawingScope())
            {
                Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
                foreach (MultipoleField m in magnets.Magnets)
                {
                    Color colour = ColourOf(m);
                    if (!s.Magnets) colour.a *= 0.35f; // not in the field: fainter
                    Handles.color = colour;
                    const int sides = 24;
                    Vec3 Local(double angle, double z) => m.Tube
                        ? m.ToDetector(new Vec3(m.RMax * System.Math.Cos(angle), m.RMax * System.Math.Sin(angle), z))
                        : m.ToDetector(new Vec3(System.Math.Cos(angle) >= 0 ? m.HalfX : -m.HalfX, System.Math.Sin(angle) >= 0 ? m.HalfY : -m.HalfY, z));
                    for (int end = -1; end <= 1; end += 2)
                    {
                        double z = end * m.HalfZ;
                        for (int k = 0; k < sides; k++)
                            Handles.DrawLine(World(Local(2 * System.Math.PI * k / sides, z)), World(Local(2 * System.Math.PI * (k + 1) / sides, z)));
                    }
                    for (int k = 0; k < 4; k++)
                    {
                        double a = 2 * System.Math.PI * k / 4 + System.Math.PI / 4;
                        Handles.DrawLine(World(Local(a, -m.HalfZ)), World(Local(a, m.HalfZ)));
                    }
                    if (!s.MagnetLabels) continue; // the region drawn, its name not written
                    // Beside the magnet along its own x, on its side; the label's anchor is its left edge, so the left side is pushed further.
                    // The label beside the magnet on the screen, on its side: measured and placed wholly to
                    // the left or the right of the magnet's edge (the detector's frame is mirrored in Unity's,
                    // so which way a side falls on screen is asked of the screen).
                    double reach = m.Tube ? m.RMax : m.HalfX;
                    Vector2 centre = HandleUtility.WorldToGUIPoint(World(m.Centre));
                    Vector2 edge = HandleUtility.WorldToGUIPoint(World(m.ToDetector(new Vec3(side[m] * reach, 0, 0))));
                    bool right = edge.x >= centre.x;
                    var text = new GUIContent(m.Name.Replace("_Magnet", "").Replace("_field", "").Replace("_Field", "") + "\n" + m.Kind);
                    Vector2 size = label.CalcSize(text);
                    float gap = 8f;
                    var rect = new Rect(right ? Mathf.Max(edge.x, centre.x) + gap : Mathf.Min(edge.x, centre.x) - gap - size.x, centre.y - size.y * 0.5f, size.x, size.y);
                    // One magnet's name is not written over another's, nor over the picked part's.
                    if (!LabelSpace.Free(space, LabelSpace.Magnets, rect) || !LabelSpace.FreeAmongItsOwn(space, LabelSpace.Magnets, rect, 0f)) continue;
                    LabelSpace.Take(space, LabelSpace.Magnets, rect);
                    Handles.BeginGUI();
                    GUI.Label(rect, text, label);
                    Handles.EndGUI();
                }
            }
        }
    }
}
