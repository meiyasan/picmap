using System.Collections.Generic;
using RootView.Geometry;
using RootView.Physics;
using RootView.Plots;
using RootView.Rendering;
using UnityEngine;

namespace RootView.Player
{
    // What the editor alone did until now, in play: the part under the pointer named and a click picking
    // it out (with its volume, solid and material); the names of the parts; the event's particles listed
    // and picked; plots made; and the field chosen. Nothing here needs the editor.
    public sealed partial class PlayPanel
    {
        // ---- the part under the pointer, and the one picked out -----------------------------------
        private int hoverPart = -1, hoverSolid = -1, pickedPart = -1, pickedSolid = -1;
        private Vec3 pickedAt;
        private Vector2 pressedAt;
        private bool pressing;
        private float lookedAt;
        private bool showNames, openPicked = true, openParticles;
        private Vector2 particlesScroll;

        // Gone with play: nothing over the game for the caption to keep clear of, and nothing picked out.
        private void OnDisable()
        {
            OutreachDisplay.KeepClearOf = default;
            PlayDirector director = PlayDirector.Current;
            if (director != null && director.Detector != null && pickedPart >= 0) LetGo(director.Detector);
        }

        /// <summary>The part picked out (its index in the detector's subsystems) and its solid; -1 for none.</summary>
        public int PickedPart => pickedPart;
        public int PickedSolid => pickedSolid;
        /// <summary>The part under the pointer, as last looked at.</summary>
        public int HoveredPart => hoverPart;

        /// <summary>The nearest drawn solid along a ray of the game's camera through a screen point (pixels from the bottom left), through what the cuts removed.</summary>
        public static bool PickAt(PlayDirector director, Vector2 screen, out DetectorRenderer.Hit hit)
        {
            hit = default;
            DetectorRenderer detector = director != null ? director.Detector : null;
            Camera camera = director != null ? director.Camera : null;
            if (detector == null || camera == null || detector.Bundle == null) return false;
            Ray ray = camera.ScreenPointToRay(new Vector3(screen.x, screen.y, 0f));
            Transform host = detector.transform;
            Vec3 origin = DetectorFrame.ToDetector(host.InverseTransformPoint(ray.origin));
            Vector3 local = host.InverseTransformDirection(ray.direction);
            var direction = new Vec3(-local.x, local.y, local.z);
            DetectorView view = director.View;
            System.Func<Vec3, bool> hidden = null;
            if (view != null && view.AnyCut) hidden = point => view.IsCutAway(point, camera);
            return detector.Pick(origin, direction, out hit, hidden);
        }

        // Looked at ten times a second while the pointer is over the picture; a click — pressed and let go
        // in one place — picks the part there out, or lets go of it on nothing.
        private void Pointing(PlayDirector director, PlayInput input)
        {
            if (director == null || director.Detector == null || !Visible) { hoverPart = -1; return; }
            bool over = !Covers(input.Pointer);
            if (over && Time.unscaledTime - lookedAt > 0.1f)
            {
                lookedAt = Time.unscaledTime;
                if (PickAt(director, input.Pointer, out DetectorRenderer.Hit hit)) { hoverPart = hit.Subsystem; hoverSolid = hit.Solid; }
                else hoverPart = hoverSolid = -1;
            }
            if (!over) hoverPart = -1;
            if (input.LeftPressed && over) { pressing = true; pressedAt = input.Pointer; }
            else if (pressing && !input.LeftHeld)
            {
                pressing = false;
                if ((input.Pointer - pressedAt).magnitude <= 6f) Pick(director, input.Pointer);
            }
        }

        private void Pick(PlayDirector director, Vector2 screen)
        {
            DetectorRenderer detector = director.Detector;
            if (PickAt(director, screen, out DetectorRenderer.Hit hit))
            {
                pickedPart = hit.Subsystem;
                pickedSolid = hit.Solid;
                pickedAt = hit.Point;
                detector.Highlight(-1);
                detector.HighlightSolid(pickedSolid);
                openPicked = true;
            }
            else LetGo(detector);
        }

        private void LetGo(DetectorRenderer detector)
        {
            pickedPart = pickedSolid = -1;
            if (detector == null) return;
            detector.Highlight(-1);
            detector.HighlightSolid(-1);
        }

        // What is picked out: the part, the solid, its volume and material, where it is.
        private void PickedSection(PlayDirector director)
        {
            DetectorRenderer detector = director.Detector;
            if (pickedPart < 0 || pickedPart >= detector.Subsystems.Count)
            {
                GUILayout.Label("Click a part to pick it out; click nothing to let go." + (hoverPart >= 0 && hoverPart < detector.Subsystems.Count ? "   Under the pointer: " + detector.Subsystems[hoverPart].Name : ""), small);
                using (new GUILayout.HorizontalScope())
                {
                    bool names = GUILayout.Toggle(showNames, " the parts' names over the view");
                    if (names != showNames) showNames = names;
                }
                return;
            }
            if (!Header(ref openPicked, "Picked", detector.Subsystems[pickedPart].Name)) return;
            DetectorBundle bundle = detector.Bundle;
            if (pickedSolid >= 0 && pickedSolid < detector.SolidCount)
            {
                DetectorRenderer.Solid solid = detector.SolidAt(pickedSolid);
                BundleVolume volume = bundle.Volumes[solid.Volume];
                GUILayout.Label("volume  " + bundle.Name(volume.Name), label);
                if (volume.Material >= 0 && volume.Material < bundle.Materials.Length)
                {
                    BundleMaterial m = bundle.Materials[volume.Material];
                    GUILayout.Label($"material  {bundle.Name(m.Name)}   {m.Density:G3} g/cm³   X₀ {m.RadiationLength:G3} cm   λ {m.InteractionLength:G3} cm", small);
                }
                Vec3 size = solid.Max - solid.Min;
                GUILayout.Label($"size {size.X:G4} × {size.Y:G4} × {size.Z:G4} cm   ·   picked at ({pickedAt.X:0.#}, {pickedAt.Y:0.#}, {pickedAt.Z:0.#}) cm", small);
            }
            using (new GUILayout.HorizontalScope())
            {
                if (GUILayout.Button("The whole part", GUILayout.Width(120))) { detector.HighlightSolid(-1); detector.Highlight(pickedPart); pickedSolid = -1; }
                if (GUILayout.Button("Hide it", GUILayout.Width(70))) { detector.SetSubsystemVisible(pickedPart, false); LetGo(detector); }
                if (GUILayout.Button("Let go", GUILayout.Width(70))) LetGo(detector);
            }
            bool showAll = GUILayout.Toggle(showNames, " the parts' names over the view");
            if (showAll != showNames) showNames = showAll;
        }

        // The name under the pointer, the picked part's, and — when asked — every part's at its middle,
        // faint, one that would cover another left out.
        private void Names(PlayDirector director, float scale)
        {
            DetectorRenderer detector = director.Detector;
            Camera camera = director.Camera;
            if (detector == null || camera == null || UnityEngine.Event.current.type != EventType.Repaint) return;
            var taken = new List<Rect>();
            var style = new GUIStyle(small) { wordWrap = false, alignment = TextAnchor.MiddleCenter, fontSize = 11 };
            void Write(int part, float alpha, bool strong)
            {
                if (part < 0 || part >= detector.Subsystems.Count) return;
                Vector3 centre = detector.WorldBoundsOf(part).center;
                Vector3 screen = camera.WorldToScreenPoint(centre);
                if (screen.z <= 0f) return;
                var at = new Vector2(screen.x / scale, (Screen.height - screen.y) / scale);
                var text = new GUIContent(detector.Subsystems[part].Name);
                Vector2 size = style.CalcSize(text);
                var box = new Rect(at.x - size.x / 2 - 3, at.y - size.y / 2, size.x + 6, size.y);
                foreach (Rect other in taken) if (other.Overlaps(box)) return;
                taken.Add(box);
                GUI.color = new Color(0f, 0f, 0f, 0.55f * alpha);
                GUI.DrawTexture(box, Texture2D.whiteTexture);
                GUI.color = new Color(1f, strong ? 0.86f : 1f, strong ? 0.4f : 1f, alpha);
                GUI.Label(box, text, style);
                GUI.color = Color.white;
            }
            Write(pickedPart, 1f, true);
            if (hoverPart != pickedPart) Write(hoverPart, 1f, false);
            if (!showNames) return;
            for (int i = 0; i < detector.Subsystems.Count; i++)
                if (i != pickedPart && i != hoverPart && detector.Subsystems[i].Solids > 0 && !detector.Subsystems[i].Hidden) Write(i, 0.55f, false);
        }

        // ---- the event's particles, the most energetic first; a click picks one out ----------------
        private void ParticlesSection()
        {
            Physics.Event current = EventQueue.Current;
            if (current.IsEmpty || current.Particles.Count == 0) return;
            ParticleTable particles = current.Particles;
            EventFilter filter = EventFilter.Current;
            if (!Header(ref openParticles, "Particles", $"{particles.Count:N0}" + (EventSelection.Particle >= 0 ? ", one picked" : ""))) return;
            // the 60 with the largest momentum among those the filter lets through
            var order = new List<int>();
            for (int i = 0; i < particles.Count; i++) if (filter.PassesParticle(current, i)) order.Add(i);
            order.Sort((a, b) => particles.Momentum[b].Magnitude.CompareTo(particles.Momentum[a].Magnitude));
            if (order.Count > 60) order.RemoveRange(60, order.Count - 60);
            GUILayout.Label($"The {order.Count} with the largest momentum of those shown; a click picks one out (its track heavier, the rest fainter).", small);
            particlesScroll = GUILayout.BeginScrollView(particlesScroll, GUILayout.Height(180));
            foreach (int i in order)
            {
                Vec3 p = particles.Momentum[i];
                string line = $"{ParticleName(particles.Pdg[i])}   {p.Magnitude:G3} GeV   η {Eta(p):0.00}   {particles.Stage[i].ToString().ToLowerInvariant()}";
                bool picked = EventSelection.Particle == i;
                if (GUILayout.Toggle(picked, " " + line, GUILayout.ExpandWidth(true)) != picked) EventSelection.Particle = picked ? -1 : i;
            }
            GUILayout.EndScrollView();
            if (EventSelection.Particle >= 0 && GUILayout.Button("Let go of it", GUILayout.Width(110))) EventSelection.Particle = -1;
        }

        private static double Eta(Vec3 p)
        {
            double m = p.Magnitude;
            return m - System.Math.Abs(p.Z) > 1e-12 ? 0.5 * System.Math.Log((m + p.Z) / (m - p.Z)) : System.Math.Sign(p.Z) * 99;
        }

        // A few names for the commonest codes; any other is written as its code (the editor asks ROOT's
        // particle table, which a built player does not have).
        private static string ParticleName(int pdg)
        {
            switch (pdg)
            {
                case 11: return "e−"; case -11: return "e+"; case 13: return "μ−"; case -13: return "μ+";
                case 22: return "γ"; case 211: return "π+"; case -211: return "π−"; case 111: return "π0";
                case 321: return "K+"; case -321: return "K−"; case 2212: return "p"; case -2212: return "p̄";
                case 2112: return "n"; case -2112: return "n̄"; case 12: case -12: case 14: case -14: return "ν";
                default: return pdg.ToString();
            }
        }

        // ---- a plot made here ----------------------------------------------------------------------
        private static readonly ItemKind[] MakerKinds = { ItemKind.Particle, ItemKind.Hit };
        private int makeKind, makeQuantity, makeStage;
        private static readonly string[] MakerStages = { "shown", "Generator", "Simulation", "Reconstruction" };

        private void PlotMaker()
        {
            Physics.Event current = EventQueue.Current;
            ItemKind kind = MakerKinds[Mathf.Clamp(makeKind, 0, MakerKinds.Length - 1)];
            var names = new List<string>();
            foreach (Quantity q in Quantities.For(kind)) names.Add(q.Name);
            if (names.Count == 0) return;
            makeQuantity = Mathf.Clamp(makeQuantity, 0, names.Count - 1);
            using (new GUILayout.HorizontalScope())
            {
                GUILayout.Label("new", small, GUILayout.Width(30));
                if (GUILayout.Button(kind == ItemKind.Particle ? "particles" : "hits", GUILayout.Width(80))) { makeKind = (makeKind + 1) % MakerKinds.Length; makeQuantity = 0; }
                if (GUILayout.Button("◀", GUILayout.Width(24))) makeQuantity = (makeQuantity + names.Count - 1) % names.Count;
                GUILayout.Label(names[makeQuantity], label, GUILayout.Width(60));
                if (GUILayout.Button("▶", GUILayout.Width(24))) makeQuantity = (makeQuantity + 1) % names.Count;
                if (GUILayout.Button(MakerStages[makeStage], GUILayout.Width(96))) makeStage = (makeStage + 1) % MakerStages.Length;
            }
            if (GUILayout.Button($"Draw {names[makeQuantity]} of the {kind.ToString().ToLowerInvariant()}s" + (makeStage == 0 ? "" : $" ({MakerStages[makeStage].ToLowerInvariant()})"), GUILayout.Width(300)))
            {
                string q = names[makeQuantity];
                var d = new HistogramDef { Name = q + (makeStage == 0 ? "" : "  (" + MakerStages[makeStage].ToLowerInvariant() + ")"), Kind = kind, X = q, Stage = makeStage == 0 ? string.Empty : MakerStages[makeStage], Accumulate = true };
                // the range from the event shown, a little room either side
                if (Quantities.TryGet(kind, q, out Quantity quantity) && current.Count(kind) > 0)
                {
                    double low = double.MaxValue, high = double.MinValue;
                    for (int i = 0; i < current.Count(kind); i++)
                    {
                        double v = quantity.Evaluate(current, i);
                        if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                        low = System.Math.Min(low, v);
                        high = System.Math.Max(high, v);
                    }
                    if (high > low) { double room = 0.05 * (high - low); d.XBins = new Binning(40, low - room, high + room); }
                    else if (high == low) d.XBins = new Binning(40, low - 0.5, high + 0.5);
                }
                d.Id = System.Guid.NewGuid().ToString("N");
                var plot = new LiveHistogram(d);
                PlotBook.Histograms.Add(plot);
                plot.Listen();
                ShowPlots = true;
            }
        }

        // ---- the field shown: as chosen in the editor, scaled, or a uniform one instead --------------
        private bool uniformInstead;
        private float uniformTesla = 1.7f, mapScale = 1f;
        private IField chosenInEditor;

        private void FieldChoice(PlayDirector director, FieldVolume field)
        {
            if (chosenInEditor == null) chosenInEditor = field.Field;
            using (new GUILayout.HorizontalScope())
            {
                GUILayout.Space(24);
                bool uniform = GUILayout.Toggle(uniformInstead, " uniform instead", GUILayout.Width(130));
                GUI.enabled = uniform;
                float tesla = GUILayout.HorizontalSlider(uniformTesla, -4f, 4f, GUILayout.Width(110));
                GUILayout.Label(tesla.ToString("0.00") + " T", small, GUILayout.Width(50));
                GUI.enabled = true;
                if (uniform != uniformInstead || !Mathf.Approximately(tesla, uniformTesla))
                {
                    uniformInstead = uniform;
                    uniformTesla = tesla;
                    ShowField(director, field);
                }
            }
            if (!uniformInstead && chosenInEditor is GridField map)
                using (new GUILayout.HorizontalScope())
                {
                    GUILayout.Space(24);
                    GUILayout.Label("map ×", small, GUILayout.Width(50));
                    float scale = GUILayout.HorizontalSlider(mapScale, 0f, 2f, GUILayout.Width(150));
                    GUILayout.Label(scale.ToString("0.00"), small, GUILayout.Width(40));
                    if (!Mathf.Approximately(scale, mapScale)) { mapScale = scale; map.Scale = scale; ShowField(director, field); }
                }
            GUILayout.Label("What is drawn; the tracks of an event were followed through the field it was made in.", small);
        }

        private void ShowField(PlayDirector director, FieldVolume field)
        {
            DetectorRenderer detector = director.Detector;
            if (detector == null || detector.LastReport == null) return;
            IField shown = uniformInstead ? new UniformField(new Vec3(0, 0, uniformTesla)) : chosenInEditor;
            if (shown != null) field.Show(shown, detector.LastReport.DetectorMin, detector.LastReport.DetectorMax);
        }
    }
}
