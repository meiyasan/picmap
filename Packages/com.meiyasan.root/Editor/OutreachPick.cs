using System.Collections.Generic;
using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// A click on a calorimeter tower or a jet cone in the Scene view selects it: the Inspector says
    /// what is in it (a tower's cell, energy, collection, the particles that left it; a cone's
    /// energy, direction, size, the particles that make the jet and the energy deposited within it),
    /// and the Scene view outlines it. Towers and cones are tested on the screen with a few pixels to
    /// spare — a forward cone is a degree wide — the one the pointer is inside winning over one it is
    /// near, the nearest to the eye among those. A click on nothing, or selecting anything else, lets go.
    /// </summary>
    [InitializeOnLoad]
    public static class OutreachPick
    {
        /// <summary>Pixels to spare around a tower or cone when pointing at it.</summary>
        public const float SlackPx = 6f;

        public static OutreachLayer.TowerRecord Tower { get; private set; }
        public static OutreachLayer.ConeRecord Cone { get; private set; }
        public static bool Open => Tower != null || Cone != null;

        private static OutreachLayer openOn;
        private static Physics.Event openFor; // the event it was picked in: another event, another tower
        private static Outreach panel;

        static OutreachPick()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            SceneView.duringSceneGui -= Outline;
            SceneView.duringSceneGui += Outline;
            Selection.selectionChanged -= SelectionChanged;
            Selection.selectionChanged += SelectionChanged;
        }

        // The layer of the outreach display shown, if it is on.
        private static OutreachLayer Layer()
        {
            OutreachDisplay display = OutreachTools.Current;
            if (display == null || !display.On) return null;
            return display.GetComponent<OutreachLayer>();
        }

        /// <summary>The tower or cone under <paramref name="mouse"/> (GUI point of the Scene view being drawn); false if none.</summary>
        public static bool At(SceneView view, Vector2 mouse, out OutreachLayer.TowerRecord tower, out OutreachLayer.ConeRecord cone)
        {
            tower = null;
            cone = null;
            OutreachLayer layer = Layer();
            if (layer == null || view == null || view.camera == null) return false;
            Camera camera = view.camera;
            double clock = EventQueue.Clock;
            // the pointer inside one (its drawn width) beats merely near one (within the pixels to
            // spare); among those it is inside, the nearest to the eye; among those it is near, the closest
            float nearest = float.MaxValue;
            bool inside = false;
            Transform frame = layer.transform;
            if (layer.ShowTowers)
                foreach (OutreachLayer.TowerRecord t in layer.TowerRecords)
                {
                    if (t.Time > clock) continue; // not there yet
                    Vector3 a = frame.TransformPoint(t.Start), b = frame.TransformPoint(t.Start + t.Axis * t.Length);
                    if (Under(camera, mouse, a, b, frame.TransformVector(t.Axis), 0.5f * t.Width, 0.5f * t.Width, out float depth, out bool within) && Better(within, depth, ref inside, ref nearest))
                    {
                        tower = t;
                        cone = null;
                    }
                }
            if (layer.ShowJets)
                foreach (OutreachLayer.ConeRecord c in layer.ConeRecords)
                {
                    if (c.Jet.Time > clock) continue;
                    Vector3 a = frame.TransformPoint(c.Apex), b = frame.TransformPoint(c.Apex + c.Axis * c.Length);
                    if (Under(camera, mouse, a, b, frame.TransformVector(c.Axis), 0f, c.Length * Mathf.Tan(c.HalfAngle), out float depth, out bool within) && Better(within, depth, ref inside, ref nearest))
                    {
                        cone = c;
                        tower = null;
                    }
                }
            return tower != null || cone != null;
        }

        // Whether a candidate beats the best so far (see At); keeps it as the best if so. For one the
        // pointer is only near, "depth" is the distance in pixels instead.
        private static bool Better(bool within, float depth, ref bool inside, ref float nearest)
        {
            if (inside && !within) return false;
            if (within == inside && depth >= nearest) return false;
            inside = within;
            nearest = depth;
            return true;
        }

        // Whether the pointer is on the drawn segment a–b, whose half-width grows from wa to wb along
        // it (a box: the same at both ends; a cone: nothing at its apex); and how far from the eye.
        private static bool Under(Camera camera, Vector2 mouse, Vector3 a, Vector3 b, Vector3 along, float wa, float wb, out float depth, out bool within)
        {
            depth = float.MaxValue;
            within = false;
            if (camera.WorldToViewportPoint(a).z <= 0 && camera.WorldToViewportPoint(b).z <= 0) return false;
            Vector2 pa = HandleUtility.WorldToGUIPoint(a), pb = HandleUtility.WorldToGUIPoint(b);
            Vector2 ab = pb - pa;
            float s = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(mouse - pa, ab) / ab.sqrMagnitude) : 0f;
            Vector2 closest = pa + ab * s;
            Vector3 point = Vector3.Lerp(a, b, s);
            // the half-width there, in pixels: across the line as the camera sees it
            Vector3 across = Vector3.Cross(camera.transform.forward, along);
            if (across.sqrMagnitude < 1e-8f) across = camera.transform.right;
            float half = Mathf.Lerp(wa, wb, s);
            float px = (HandleUtility.WorldToGUIPoint(point + across.normalized * half) - closest).magnitude;
            float off = (mouse - closest).magnitude;
            if (off > Mathf.Max(px, SlackPx)) return false;
            within = off <= px;
            depth = within ? (point - camera.transform.position).magnitude : off;
            return true;
        }

        /// <summary>Selects a tower or a cone: the Inspector says what is in it, the Scene view outlines it.</summary>
        public static void Show(OutreachLayer.TowerRecord tower, OutreachLayer.ConeRecord cone)
        {
            Tower = tower;
            Cone = cone;
            openOn = Layer();
            openFor = openOn != null ? openOn.Shown : null;
            if (panel == null)
            {
                foreach (Outreach existing in Resources.FindObjectsOfTypeAll<Outreach>()) panel = existing;
                if (panel == null) panel = ScriptableObject.CreateInstance<Outreach>();
                panel.hideFlags = HideFlags.DontSave;
            }
            panel.name = tower != null ? "Calorimeter tower" : "Jet cone";
            InspectorAccess.Show(panel);
            SceneView.RepaintAll();
        }

        /// <summary>Lets go of the tower or cone selected (and of its Inspector, if it is what is selected).</summary>
        public static void Close()
        {
            if (!Open) return;
            Tower = null;
            Cone = null;
            openOn = null;
            if (panel != null && Selection.activeObject == panel) Selection.activeObject = null;
            SceneView.RepaintAll();
        }

        private static void SelectionChanged()
        {
            if (Open && (panel == null || Selection.activeObject != panel))
            {
                Tower = null;
                Cone = null;
                openOn = null;
                SceneView.RepaintAll();
            }
        }

        // True while what is selected is still drawn. The towers and cones are made again whenever
        // the style or the filter changes: the same tower (collection and cell) or cone (its most
        // energetic particle) is found again in what was made, and kept.
        private static bool Current(out OutreachLayer layer)
        {
            layer = Layer();
            if (!Open || layer == null || layer != openOn || layer.Shown != openFor) return false;
            if (Tower != null && !layer.TowerRecords.Contains(Tower))
            {
                OutreachLayer.TowerRecord same = layer.TowerRecords.Find(t => t.Collection == Tower.Collection && System.Math.Abs(t.EtaLow - Tower.EtaLow) < 1e-9 && System.Math.Abs(t.PhiLow - Tower.PhiLow) < 1e-9);
                if (same == null) return false;
                Tower = same;
            }
            if (Cone != null && !layer.ConeRecords.Contains(Cone))
            {
                int lead = Cone.Jet.Members != null && Cone.Jet.Members.Length > 0 ? Cone.Jet.Members[0] : -1;
                OutreachLayer.ConeRecord same = layer.ConeRecords.Find(c => c.Jet.Members != null && c.Jet.Members.Length > 0 && c.Jet.Members[0] == lead);
                if (same == null) return false;
                Cone = same;
            }
            return true;
        }

        // The tower or cone selected, outlined in the Scene view through whatever is in front of it.
        private static void Outline(SceneView view)
        {
            if (UnityEngine.Event.current.type != EventType.Repaint || !Current(out OutreachLayer layer)) return;
            Transform frame = layer.transform;
            using (new Handles.DrawingScope(new Color(1f, 0.9f, 0.2f, 1f), frame.localToWorldMatrix))
            {
                Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
                if (Tower != null)
                {
                    Vector3 axis = Tower.Axis;
                    Vector3 side = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized * (0.5f * Tower.Width);
                    Vector3 up = Vector3.Cross(side, axis).normalized * (0.5f * Tower.Width);
                    Vector3 s = Tower.Start, e = Tower.Start + axis * Tower.Length;
                    Vector3[] c = { s - side - up, s + side - up, s + side + up, s - side + up, e - side - up, e + side - up, e + side + up, e - side + up };
                    int[] edges = { 0, 1, 1, 2, 2, 3, 3, 0, 4, 5, 5, 6, 6, 7, 7, 4, 0, 4, 1, 5, 2, 6, 3, 7 };
                    Handles.DrawLines(System.Array.ConvertAll(edges, k => c[k]));
                }
                else
                {
                    Vector3 axis = Cone.Axis;
                    Vector3 u = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                    Vector3 v = Vector3.Cross(axis, u);
                    Vector3 end = Cone.Apex + axis * Cone.Length;
                    float radius = Cone.Length * Mathf.Tan(Cone.HalfAngle);
                    Handles.DrawWireDisc(end, axis, radius);
                    for (int k = 0; k < 8; k++)
                    {
                        float angle = k * Mathf.PI / 4f;
                        Handles.DrawLine(Cone.Apex, end + (Mathf.Cos(angle) * u + Mathf.Sin(angle) * v) * radius);
                    }
                }
            }
        }

        // ---- the Inspector ----------------------------------------------------------------------

        private static Vector2 listScroll;

        /// <summary>The Inspector of the tower or cone selected.</summary>
        public static void DrawInspector()
        {
            if (!Current(out OutreachLayer layer))
            {
                PanelStyle.Note("Nothing selected: click a tower or a cone in the Scene view (outreach look on).");
                return;
            }
            Physics.Event shown = layer.Shown;
            if (Tower != null) TowerInspector(shown, Tower);
            else ConeInspector(shown, Cone, layer);
        }

        private static void Row(string name, string value) => EditorGUILayout.LabelField(name, value);

        private static void TowerInspector(Physics.Event shown, OutreachLayer.TowerRecord t)
        {
            HitTable hits = shown.Hits;
            PanelStyle.Header($"Tower · {Energy(t.Energy)}", "Hits of one calorimeter collection summed in one cell of pseudorapidity and azimuth, drawn as a box pointing away from the vertex.", first: true);
            Row("Cell", $"η {t.EtaLow:F2} – {t.EtaHigh:F2}    φ {t.PhiLow:F1}° – {t.PhiHigh:F1}°");
            Row("Collection", t.Collection >= 0 && t.Collection < shown.Collections.Count ? shown.Collections[t.Collection] : "?");
            Row("Hits", $"{t.Hits.Count:N0}, from {t.Time:F1} ns");
            // the particles that left the energy, most first
            var byParticle = new Dictionary<int, (double Energy, int Hits)>();
            foreach (int i in t.Hits)
            {
                int p = hits.Particle[i];
                byParticle.TryGetValue(p, out (double Energy, int Hits) was);
                byParticle[p] = (was.Energy + hits.Energy[i], was.Hits + 1);
            }
            // where the energy came from: the particle each deposit traces back to — the first of its line
            // with no parent in the event (a primary: what was fired, or what the generator made)
            var byOrigin = new Dictionary<int, double>();
            foreach (KeyValuePair<int, (double Energy, int Hits)> kv in byParticle)
            {
                int origin = Origin(shown, kv.Key);
                byOrigin.TryGetValue(origin, out double was);
                byOrigin[origin] = was + kv.Value.Energy;
            }
            var origins = new List<KeyValuePair<int, double>>(byOrigin);
            origins.Sort((x, y) => y.Value.CompareTo(x.Value));
            PanelStyle.Header($"Coming from {origins.Count} primar" + (origins.Count == 1 ? "y" : "ies"), "The particle each deposit traces back to through its parents: what entered the detector. A click on its name picks it out.");
            Columns("Primary", "Deposited", "Share", "Energy");
            foreach (KeyValuePair<int, double> kv in origins)
            {
                bool known = kv.Key >= 0 && kv.Key < shown.Particles.Count;
                string energy = "";
                if (known)
                {
                    Vec3 p = shown.Particles.Momentum[kv.Key];
                    energy = Energy(System.Math.Sqrt(p.SqrMagnitude + shown.Particles.Mass[kv.Key] * shown.Particles.Mass[kv.Key]));
                }
                ParticleRow(kv.Key, known ? NameOf(shown.Particles.Pdg[kv.Key]) : "no particle recorded", Energy(kv.Value), $"{100 * kv.Value / t.Energy:F1} %", energy);
            }

            var order = new List<KeyValuePair<int, (double Energy, int Hits)>>(byParticle);
            order.Sort((x, y) => y.Value.Energy.CompareTo(x.Value.Energy));
            PanelStyle.Header($"Left by {order.Count} particle" + (order.Count == 1 ? "" : "s"), "Each particle with the energy its own hits left in this tower — mostly a shower's electrons and photons; a click on its name picks it out.");
            Columns("Particle", "Deposited", "Share", "Hits");
            listScroll = EditorGUILayout.BeginScrollView(listScroll, GUILayout.MaxHeight(360));
            foreach (KeyValuePair<int, (double Energy, int Hits)> kv in order)
            {
                string name = kv.Key >= 0 && kv.Key < shown.Particles.Count ? NameOf(shown.Particles.Pdg[kv.Key]) : "no particle recorded";
                ParticleRow(kv.Key, name, Energy(kv.Value.Energy), $"{100 * kv.Value.Energy / t.Energy:F1} %", kv.Value.Hits.ToString("N0"));
            }
            EditorGUILayout.EndScrollView();
        }

        private static void ConeInspector(Physics.Event shown, OutreachLayer.ConeRecord c, OutreachLayer layer)
        {
            Jet jet = c.Jet;
            double pT = System.Math.Sqrt(jet.Momentum.X * jet.Momentum.X + jet.Momentum.Y * jet.Momentum.Y);
            PanelStyle.Header($"Jet · {Energy(jet.Energy)}", "Particles gathered by a seeded cone finder on the stage shown: a picture, not an analysis.", first: true);
            Row("Direction", $"η {jet.Eta:F2}    φ {jet.Phi * Mathf.Rad2Deg:F1}°");
            Row("Momentum", $"p {jet.Momentum.Magnitude:G4}    pT {pT:G4} GeV/c");
            Row("Size", $"ΔR {jet.Radius:F2}" + (layer.JetRho > 0 ? $"  (ρ / pT, ρ = {layer.JetRho:G3} GeV)" : "  (fixed)"));
            Row("Opening", jet.Particles > 1 ? $"{jet.Opening * Mathf.Rad2Deg:F1}° (90 % of its energy)" : "one particle");

            // the particles that make it
            PanelStyle.Header($"{jet.Particles} particle" + (jet.Particles == 1 ? "" : "s"), "The particles the cone finder gathered, most energetic first; a click on a name picks it out in the scene.");
            Columns("Particle", "Energy", "pT", "η · ΔR");
            if (jet.Members != null)
                foreach (int i in jet.Members)
                {
                    Vec3 p = shown.Particles.Momentum[i];
                    double energy = System.Math.Sqrt(p.SqrMagnitude + shown.Particles.Mass[i] * shown.Particles.Mass[i]);
                    ParticleRow(i, NameOf(shown.Particles.Pdg[i]), Energy(energy), $"{System.Math.Sqrt(p.X * p.X + p.Y * p.Y):G3}", $"{p.Eta:F2} · {ConeJets.Distance(jet.Momentum, p):F2}");
                }

            // the energy deposited inside it: every hit the filter shows, seen from the jet's vertex, within its ΔR
            HitTable hits = shown.Hits;
            EventFilter filter = EventFilter.Current;
            var byCollection = new Dictionary<int, (double Energy, int Hits)>();
            double total = 0;
            for (int i = 0; i < hits.Count; i++)
            {
                if (!(hits.Energy[i] > 0) || !filter.PassesHit(shown, i)) continue;
                Vec3 from = hits.Position[i] - jet.Vertex;
                if (from.SqrMagnitude <= 0 || ConeJets.Distance(jet.Momentum, from) > jet.Radius) continue;
                int k = hits.Collection[i];
                byCollection.TryGetValue(k, out (double Energy, int Hits) was);
                byCollection[k] = (was.Energy + hits.Energy[i], was.Hits + 1);
                total += hits.Energy[i];
            }
            PanelStyle.Header($"Deposited in the cone · {Energy(total)}", "Every hit shown whose position, seen from the jet's vertex, lies within the jet's ΔR of its axis — by collection, most first.");
            if (byCollection.Count == 0) PanelStyle.Note("No hit lies within it.");
            else
            {
                var order = new List<KeyValuePair<int, (double Energy, int Hits)>>(byCollection);
                order.Sort((x, y) => y.Value.Energy.CompareTo(x.Value.Energy));
                Columns("Collection", "Energy", "Share", "Hits");
                foreach (KeyValuePair<int, (double Energy, int Hits)> kv in order)
                    Line(kv.Key >= 0 && kv.Key < shown.Collections.Count ? shown.Collections[kv.Key] : "?", Energy(kv.Value.Energy), $"{100 * kv.Value.Energy / total:F1} %", kv.Value.Hits.ToString("N0"));
            }
        }

        // An energy in the unit that keeps it short: GeV, MeV, keV or eV.
        private static string Energy(double gev) =>
            gev >= 1 ? $"{gev:G4} GeV" : gev >= 1e-3 ? $"{gev * 1e3:G4} MeV" : gev >= 1e-6 ? $"{gev * 1e6:G3} keV" : $"{gev * 1e9:G3} eV";

        private static GUIStyle clipped;

        private static void Columns(string a, string b, string c, string d)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(a, EditorStyles.miniLabel, GUILayout.MinWidth(80));
                GUILayout.Label(b, EditorStyles.miniLabel, GUILayout.Width(80));
                GUILayout.Label(c, EditorStyles.miniLabel, GUILayout.Width(56));
                GUILayout.Label(d, EditorStyles.miniLabel, GUILayout.Width(72));
            }
        }

        private static void Line(string a, string b, string c, string d)
        {
            if (clipped == null) clipped = new GUIStyle(EditorStyles.label) { clipping = TextClipping.Clip };
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent(a, a), clipped, GUILayout.MinWidth(80));
                GUILayout.Label(b, GUILayout.Width(80));
                GUILayout.Label(c, GUILayout.Width(56));
                GUILayout.Label(d, GUILayout.Width(72));
            }
        }

        // A particle's row; a click on its name picks it out (its track heavier).
        private static void ParticleRow(int particle, string name, string b, string c, string d)
        {
            bool picked = particle >= 0 && EventSelection.Particle == particle;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent(name, particle >= 0 ? "Click: pick it out in the scene." : ""), picked ? EditorStyles.boldLabel : EditorStyles.label, GUILayout.MinWidth(80)) && particle >= 0)
                {
                    EventSelection.Particle = picked ? -1 : particle;
                    SceneView.RepaintAll();
                }
                GUILayout.Label(b, GUILayout.Width(80));
                GUILayout.Label(c, GUILayout.Width(56));
                GUILayout.Label(d, GUILayout.Width(72));
            }
        }

        // The first of a particle's line with no parent in the event (itself if it has none).
        private static int Origin(Physics.Event shown, int particle)
        {
            ParticleTable particles = shown.Particles;
            int at = particle;
            for (int guard = 0; guard < 10000 && at >= 0 && at < particles.Count; guard++)
            {
                int parent = particles.Parent[at];
                if (parent < 0 || parent >= particles.Count || parent == at) return at;
                at = parent;
            }
            return at;
        }

        private static string NameOf(int pdg)
        {
            ParticleInfo info = EventTools.Particle(pdg);
            return info != null ? info.Name : pdg.ToString();
        }
    }

}
