using System;
using System.Collections.Generic;
using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// The Physics window: making events and looking into them. The event shown in one line at the
    /// top; then tabs — Gun (the events kept, playing them, and where they come from: an event file,
    /// the particle gun, a Geant4 run), Particles and Hits (the tables of what the event holds,
    /// <see cref="EventBrowserWindow"/>), Filter. How events are drawn — stages, tracks and hits,
    /// the particle style — is the Detectors window's (its top, and its Style tab), with the field.
    /// </summary>
    public sealed class EventsWindow : EditorWindow
    {
        public const int EventsTab = 0, ParticlesTab = 1, HitsTab = 2, FilterTab = 3;
        /// <summary>The sources (event file, gun, Geant4) are on the Gun tab, under the events kept.</summary>
        public const int SourcesTab = EventsTab;

        private static readonly int[] Common = { 11, -11, 13, -13, 211, -211, 321, -321, 2212, -2212, 2112, 22 };

        [SerializeField] private int pdg = 211;
        [SerializeField] private float momentum = 1f, theta = 90f, phi = 0f;
        [SerializeField] private Vector3 vertexCm;
        [SerializeField] private int count = 1;
        [SerializeField] private float spread = 20f;
        [SerializeField] private int seed = 1;
        [SerializeField] private int preset;
        [SerializeField] private int events = 1;
        [SerializeField] private bool showScoring, showBeams, showCollections = true;
        private string geant4Config;
        private string geant4Build;
        private Vector2 scroll, listScroll;

        // The Physics window is now the ROOT Viewer's Physics section (RootWindow); these open it there.
        public static void ShowWindow() => RootWindow.Open(RootWindow.Section.Physics, RootWindow.SourceTab);

        /// <summary>Opens the ROOT window's Physics section on the page of this tab (<see cref="SourcesTab"/> … <see cref="FilterTab"/>).</summary>
        public static void ShowWindow(int onTab) =>
            RootWindow.Open(RootWindow.Section.Physics, onTab == ParticlesTab ? RootWindow.ParticlesTab : onTab == HitsTab ? RootWindow.HitsTab : onTab == FilterTab ? RootWindow.FilterTab : RootWindow.SourceTab);

        // The tables of the event shown, drawn on the Particles and Hits tabs.
        private EventBrowserWindow browser;
        internal EventBrowserWindow Browser
        {
            get
            {
                if (browser == null) browser = RootWindow.HostedInstance<EventBrowserWindow>();
                return browser;
            }
        }

        private void OnInspectorUpdate() => Repaint();

        private static IField Field => FieldTools.Current;

        private void OnGUI() => DrawContent(false);

        private void OnEnable() => wantsMouseMove = true; // the events table lights the row under the pointer

        // True while this is drawn inside the Inspector, which scrolls by itself.
        private bool hosted;

        /// <summary>
        /// The window's content. <paramref name="inInspector"/>: drawn inside the Inspector (from the
        /// overlay's Event line), without a scroll view of its own and without the field, which has
        /// its own panel there.
        /// </summary>
        public void DrawContent(bool inInspector)
        {
            hosted = inInspector;
            if (!Toolchain.BridgeIsBuilt)
                EditorGUILayout.HelpBox("The bridge to ROOT has not been built (ROOT > Toolchain > Build Bridge): particle properties and line styles come from it.", MessageType.Warning);

            // The field, the detector's systems and the outreach look are the Detector window's (Geometry and Fields tabs).
            // Playing the event shown, its speed and attract mode: fixed at the top, whichever tab is open
            // (which event it is, and the others: the Gun tab's table)
            PlayControls(EventQueue.Current);
            EditorGUILayout.Space(2);

            // The lines above and the tabs stay put; what a tab holds scrolls beneath them.
            tab = PanelStyle.Tabs(Mathf.Clamp(tab, 0, TabNames.Length - 1), TabNames);
            // Up and down only: a row too wide for a narrow window is clipped, never scrolled sideways.
            if (!hosted) scroll = EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            Physics.Event current = EventQueue.Current;
            TrackLayer layer = EventTools.LayerOnDetector();
            switch (tab)
            {
                case EventsTab:
                    // where events come from; Fire (generation, simulation, reconstruction) and what each step
                    // did; the events kept, where what was fired or read lands; then each step's settings
                    EventFileSection();
                    GunSection();
                    FireSection();
                    Geant4Section();
                    EventList(titled: true);
                    break;
                case ParticlesTab:
                    Browser.DrawContent(EventBrowserWindow.Table.Particles);
                    break;
                case HitsTab:
                    Browser.DrawContent(EventBrowserWindow.Table.Hits);
                    break;
                default:
                    Filter(current, layer);
                    break;
            }
            if (!hosted) EditorGUILayout.EndScrollView();
        }

        [SerializeField] private int tab;

        private static readonly GUIContent[] TabNames =
        {
            new GUIContent("Gun", "The events kept and playing them; below, where events come from — a podio file, the particle gun, a Geant4 run. How they are drawn: the top of the Detectors window, and its Style tab."),
            new GUIContent("Particles", "The event's particles as a table; a click picks one out in the scene."),
            new GUIContent("Hits", "The event's hits by collection."),
            new GUIContent("Filter", "Which particles, stages and collections are shown."),
        };

        // The gun: one kind of particle, aimed, through the field; the beams and scoring surfaces with it.
        internal void GunSection()
        {
            PanelStyle.Header("Particle gun", "The generator stage made by hand: what a particle of that momentum does in that field with nothing in its way.");
            var names = new List<string>();
            var codes = new List<int>();
            foreach (int code in Common)
            {
                ParticleInfo info = EventTools.Particle(code);
                if (info == null) continue;
                codes.Add(code);
                names.Add($"{info.Name}   ({code})");
            }
            if (codes.Count > 0)
            {
                int chosen = Mathf.Max(0, codes.IndexOf(pdg));
                int picked = EditorGUILayout.Popup("Particle", chosen, names.ToArray());
                if (picked != chosen || !codes.Contains(pdg)) pdg = codes[picked];
            }
            pdg = EditorGUILayout.IntField(new GUIContent("PDG code", "Any code ROOT's particle table knows."), pdg);
            ParticleInfo particle = EventTools.Particle(pdg);
            if (particle != null)
            {
                // In the field where the particle starts, taken as along z there (as a solenoid's is).
                double tesla = Math.Abs(Field.At(new Vec3(vertexCm.x, vertexCm.y, vertexCm.z)).Z);
                double radius = Math.Abs(particle.Charge) > 0 && tesla > 1e-6
                    ? LorentzStepper.Radius(momentum * Math.Sin(theta * Mathf.Deg2Rad), tesla, particle.Charge) / 100
                    : double.PositiveInfinity;
                PanelStyle.Note($"{particle.Name}: charge {particle.Charge:+0;-0;0}, mass {particle.Mass:G5} GeV" +
                                (double.IsInfinity(radius) ? "; straight" : $"; starts turning with R = {radius:F3} m"));
            }
            else EditorGUILayout.HelpBox("ROOT's particle table has no such code.", MessageType.Warning);
            momentum = EditorGUILayout.Slider("Momentum (GeV/c)", momentum, 0.05f, 20f);
            theta = EditorGUILayout.Slider(new GUIContent("Polar angle (°)", "From the +z axis. 90 is across the beam."), theta, 0f, 180f);
            phi = EditorGUILayout.Slider(new GUIContent("Azimuth (°)", "About the z axis, from +x toward +y."), phi, -180f, 180f);
            vertexCm = EditorGUILayout.Vector3Field("Vertex (cm)", vertexCm);
            count = EditorGUILayout.IntSlider(new GUIContent("How many", "How many particles an event has, each spread about the direction above."), count, 1, 60);
            spread = EditorGUILayout.Slider(new GUIContent("Spread (°)", "Half-width of the spread in both angles: every particle fired, a single one too, goes at random within it about the direction above. 0: exactly where it is aimed."), spread, 0f, 90f);

            BeamsSection();
            ScoringSection();
        }

        // How particles are drawn: a preset or a Geant4 macro, the rules, colour by a quantity, markers.
        /// <summary>The particle style, drawn in the Detectors window's Style tab.</summary>
        public void StyleContent() => StyleSection();

        internal void StyleSection()
        {
            PanelStyle.Header("Particle style", "Colour, width and line style by particle, charge or stage; or every particle coloured by a quantity.", first: true);
            ParticleStyleTable table = ParticleStyleTable.Current;
            // The preset line says what is in use: one of the presets as it came, or the table's own name.
            string[] presets = { "By charge (Geant4 drawByCharge)", "By particle" };
            int shownAt = table.Name == ParticleStyleTable.ByCharge().Name ? 0 : table.Name == ParticleStyleTable.ByParticle().Name ? 1 : 2;
            string[] lines = { presets[0], presets[1], "In use: " + (string.IsNullOrEmpty(table.Name) ? "a table of its own" : table.Name) };
            int picked = EditorGUILayout.Popup(new GUIContent("Preset", "Replaces the rules below."), shownAt, shownAt == 2 ? lines : presets);
            if (picked != shownAt && picked < 2)
            {
                preset = picked;
                ParticleStyleTable.Current = picked == 0 ? ParticleStyleTable.ByCharge() : ParticleStyleTable.ByParticle();
            }
            StyleFiles();
            MacroImport();
            EditorGUI.BeginChangeCheck();
            table = ParticleStyleTable.Current;
            table.WidthScale = EditorGUILayout.Slider(new GUIContent("Width scale", "Multiplies every width, as Geant4's globalLineWidthScale."), table.WidthScale, 0.25f, 5f);
            using (new EditorGUILayout.HorizontalScope())
            {
                table.StepMarkers = EditorGUILayout.Toggle(new GUIContent("Step markers", "A dot at every point of a track, as Geant4's step points (setDrawStepPts)."), table.StepMarkers);
                using (new EditorGUI.DisabledScope(!table.StepMarkers))
                {
                    table.StepMarkerSize = EditorGUILayout.Slider(table.StepMarkerSize, 0.5f, 12f, GUILayout.MinWidth(80));
                    table.StepMarkerColour = EditorGUILayout.ColorField(GUIContent.none, table.StepMarkerColour, true, true, false, GUILayout.Width(50));
                }
            }
            // Colour by a quantity through the palette, instead of by the rules below.
            var byNames = new List<string> { "the rules below" };
            foreach (Quantity quantity in Quantities.For(ItemKind.Particle)) byNames.Add(quantity.Name);
            int by = Mathf.Max(0, byNames.IndexOf(string.IsNullOrEmpty(table.ColourBy) ? "the rules below" : table.ColourBy));
            by = EditorGUILayout.Popup(new GUIContent("Colour by", "A quantity colours every particle through the palette (Geant4's drawByAttribute); width, line style and visibility stay the rules'."), by, byNames.ToArray());
            table.ColourBy = by == 0 ? string.Empty : byNames[by];
            if (by != 0)
            {
                table.ColourRange(EventQueue.Current, out Quantity colouring, out double from, out double to);
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.PrefixLabel(new GUIContent("From, to", "The values at the two ends of the palette. Leave both 0 for the smallest and largest in the event shown."));
                    table.ColourLow = EditorGUILayout.DoubleField(table.ColourLow);
                    table.ColourHigh = EditorGUILayout.DoubleField(table.ColourHigh);
                }
                ColourBar((float)from, (float)to, colouring != null ? colouring.Unit : "", $"{RootText(colouring)} from {from:G4} to {to:G4} through {RootView.Rendering.RootPalette.Name}");
            }
            RuleEditor(table);
            if (EditorGUI.EndChangeCheck())
            {
                ParticleStyleTable.NotifyChanged();
                SceneView.RepaintAll();
            }
            PanelStyle.Note("Line styles: " + EventTools.EnsureLineStyles());
        }

        private static string RootText(Quantity quantity) => quantity == null ? string.Empty : RootView.Plots.RootText.Plain(quantity.AxisLabel);

        /// <summary>A colour scale from zero to a value, drawn with the palette the scene uses.</summary>
        public static void ColourBar(float top, string unit, string caption) => ColourBar(0f, top, unit, caption);

        /// <summary>The same between two values.</summary>
        public static void ColourBar(float low, float top, string unit, string caption)
        {
            Rect bar = EditorGUILayout.GetControlRect(false, 12f);
            bar.xMin += 2;
            bar.xMax -= 2;
            GUI.DrawTexture(bar, RootView.Rendering.RootPalette.Ramp, ScaleMode.StretchToFill);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"{low:G3}", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                GUILayout.Label($"{0.5f * (low + top):G3}", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                GUILayout.Label($"{top:G4} {unit}", EditorStyles.miniLabel);
            }
            EditorGUILayout.LabelField(caption, EditorStyles.wordWrappedMiniLabel);
        }

        // The two beams shown coming in to the vertex before the event's particles leave it.
        private void BeamsSection()
        {
            BeamSetup beams = EventTools.Gun.Beams;
            showBeams = EditorGUILayout.Foldout(showBeams, new GUIContent(beams.On ? $"Beams: {NameOf(beams.LeptonPdg)} {beams.LeptonGeV:G4} GeV on {NameOf(beams.HadronPdg)} {beams.HadronGeV:G4} GeV" : "Beams: not shown",
                "The two beams drawn coming in and meeting at the vertex as the event begins. They are drawn, not simulated: what leaves the vertex is what the gun was asked for. Applies to what is fired next."), true, PanelStyle.SubFoldout);
            if (!showBeams) return;
            beams.On = EditorGUILayout.Toggle(new GUIContent("Show the beams", "Each event then begins with the beams arriving."), beams.On);
            using (new EditorGUI.DisabledScope(!beams.On))
            {
                Beam("Toward −z", ref beams.LeptonPdg, ref beams.LeptonCharge, ref beams.LeptonMass, ref beams.LeptonGeV);
                Beam("Toward +z", ref beams.HadronPdg, ref beams.HadronCharge, ref beams.HadronMass, ref beams.HadronGeV);
                beams.CrossingMrad = EditorGUILayout.DoubleField(new GUIContent("Crossing angle (mrad)", "Between the two beams; the sign chooses the side."), beams.CrossingMrad);
                beams.CrossingVertical = EditorGUILayout.Popup(new GUIContent("Crossing plane", "The plane the beams cross in: an interaction region's own choice."), beams.CrossingVertical ? 1 : 0, new[] { "Horizontal (x, z)", "Vertical (y, z)" }) == 1;
                beams.CrossingShared = EditorGUILayout.Toggle(new GUIContent("Both beams tilted", "On: each beam by half the angle, opposite ways (a symmetric crossing, as at the LHC). Off: the beam toward +z by the whole angle, the other along the axis (as at a lepton-hadron collider laid out along the lepton beam)."), beams.CrossingShared);
                beams.LeadCm = EditorGUILayout.Slider(new GUIContent("Seen from (cm)", "How far before the vertex the beams are first drawn."), (float)beams.LeadCm, 50f, 2000f);
            }
        }

        // One beam: its particle (anything ROOT's table knows) and its energy.
        private static void Beam(string label, ref int pdg, ref double charge, ref double mass, ref double energy)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(label);
                int was = pdg;
                pdg = EditorGUILayout.DelayedIntField(pdg, GUILayout.Width(70));
                ParticleInfo info = EventTools.Particle(pdg);
                GUILayout.Label(info != null ? info.Name : "unknown", EditorStyles.miniLabel, GUILayout.Width(64));
                if (info != null && (pdg != was || charge != info.Charge || mass != info.Mass))
                {
                    charge = info.Charge;
                    mass = info.Mass;
                }
                energy = EditorGUILayout.DoubleField(energy, GUILayout.MinWidth(50));
                GUILayout.Label("GeV", GUILayout.Width(28));
            }
        }

        // Surfaces that score where the gun's particles cross them: hits without a simulation.
        private void ScoringSection()
        {
            List<ScoringSurface> surfaces = EventTools.Gun.Surfaces;
            int on = 0;
            foreach (ScoringSurface surface in surfaces)
                if (surface != null && surface.On) on++;
            showScoring = EditorGUILayout.Foldout(showScoring, new GUIContent(surfaces.Count == 0 ? "Scoring surfaces: none" : $"Scoring surfaces: {on} of {surfaces.Count} on",
                "Cylinders about the beam and disks across it that record where the gun's particles cross them. Each crossing is a hit: position and time, no energy (there is no material). Applies to what is fired next."), true, PanelStyle.SubFoldout);
            if (!showScoring) return;
            int remove = -1;
            for (int i = 0; i < surfaces.Count; i++)
            {
                ScoringSurface surface = surfaces[i];
                using (new EditorGUILayout.HorizontalScope())
                {
                    surface.On = GUILayout.Toggle(surface.On, GUIContent.none, GUILayout.Width(16));
                    surface.Name = EditorGUILayout.TextField(surface.Name, GUILayout.Width(74));
                    surface.Shape = (ScoringShape)EditorGUILayout.EnumPopup(surface.Shape, GUILayout.Width(74));
                    if (surface.Shape == ScoringShape.Cylinder)
                    {
                        GUILayout.Label(new GUIContent("r", "Radius, cm"), GUILayout.Width(10));
                        surface.Radius = EditorGUILayout.DoubleField(surface.Radius, GUILayout.MinWidth(34));
                        GUILayout.Label(new GUIContent("±z", "Half length, cm"), GUILayout.Width(18));
                        surface.HalfLength = EditorGUILayout.DoubleField(surface.HalfLength, GUILayout.MinWidth(34));
                    }
                    else
                    {
                        GUILayout.Label(new GUIContent("z", "Where it stands along the beam, cm"), GUILayout.Width(10));
                        surface.Z = EditorGUILayout.DoubleField(surface.Z, GUILayout.MinWidth(34));
                        GUILayout.Label(new GUIContent("r", "Inner and outer radius, cm"), GUILayout.Width(10));
                        surface.InnerRadius = EditorGUILayout.DoubleField(surface.InnerRadius, GUILayout.MinWidth(28));
                        surface.Radius = EditorGUILayout.DoubleField(surface.Radius, GUILayout.MinWidth(28));
                    }
                    GUILayout.Label("cm", EditorStyles.miniLabel, GUILayout.Width(18));
                    if (GUILayout.Button("−", EditorStyles.miniButton, GUILayout.Width(20))) remove = i;
                }
            }
            if (remove >= 0) surfaces.RemoveAt(remove);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(16);
                if (GUILayout.Button("+ cylinder", EditorStyles.miniButton, GUILayout.Width(74))) surfaces.Add(ScoringSurface.Cylinder("layer " + (surfaces.Count + 1), 50, 100));
                if (GUILayout.Button("+ disk", EditorStyles.miniButton, GUILayout.Width(56))) surfaces.Add(ScoringSurface.Disk("disk " + (surfaces.Count + 1), 120, 60));
                if (GUILayout.Button(new GUIContent("Example tracker", "Four barrel layers out to 70 cm and two disks each side: something to try hits and plots on."), EditorStyles.miniButton, GUILayout.Width(104)))
                {
                    surfaces.Clear();
                    surfaces.AddRange(ScoringSurface.Example());
                }
            }
        }

        // How hits are drawn.
        private static void HitsSection(Physics.Event current)
        {
            if (current.Hits.Count == 0) return;
            HitLayer hits = EventTools.HitsOnDetector();
            if (hits == null) return;
            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(new GUIContent("Hits: colour by, size", "A mark at each hit, appearing when the clock reaches its time: what colours it, and how large it is on screen (pixels)."));
                var by = (HitColour)EditorGUILayout.EnumPopup(hits.ColourBy, GUILayout.Width(84));
                float size = EditorGUILayout.Slider(hits.Size, 2f, 24f);
                GUILayout.Label("px", GUILayout.Width(16));
                if (by != hits.ColourBy) hits.ColourBy = by;
                if (!Mathf.Approximately(size, hits.Size)) hits.Size = size;
            }
            if (EditorGUI.EndChangeCheck()) SceneView.RepaintAll();
            PanelStyle.Note($"{hits.Reached} of {hits.Hits} hits reached by the clock" + (hits.Filtered > 0 ? $"; {hits.Filtered} filtered out" : "") +
                            (hits.InNoPart > 0 ? $"; {hits.InNoPart} in no part of the detector " + (EventDrawing.OutsideDetector ? "(grey)" : "(not drawn)") : "") + $"; {current.Collections.Count} collections");
        }

        // Geant4: the same particles sent through the detector as it stands, material and all.
        internal void Geant4Section()
        {
            PanelStyle.Header("Simulation", "Simulate the generator's particles in the detector that is shown — with the changes made to it — in the field in use. What comes back is played, filtered and plotted beside the theory.");
            // Which simulation: RootView's own Geant4 run, or the user's npsim (an option, never installed here).
            {
                ToolchainSettings.SavedGeant4 chosen = Geant4Tools.Settings;
                string[] simulators = { "Geant4", "npsim", "ddsim" };
                int was = chosen.Simulator == "ddsim" ? 2 : Geant4Tools.UsesNpsim ? 1 : 0;
                int now = EditorGUILayout.Popup(new GUIContent("Simulator", "RootView's own run of the discovered Geant4 on the geometry as it is shown (with your changes), or an npsim or ddsim you already have — on PATH, or given below. RootView installs none of them."), was, simulators);
                if (now != was)
                {
                    chosen.Simulator = now == 2 ? "ddsim" : now == 1 ? "npsim" : "geant4";
                    Geant4Tools.KeepSettings();
                    npsimPath = null;
                }
                if (Geant4Tools.UsesNpsim)
                {
                    NpsimSettings(chosen);
                    return;
                }
            }
            Tool tool = Geant4Tools.Geant4;
            string unavailable = Geant4Tools.Unavailable;
            if (unavailable != null)
            {
                EditorGUILayout.HelpBox(unavailable, MessageType.Info);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (geant4Config == null) geant4Config = tool != null && tool.Found ? tool.Path : string.Empty;
                    geant4Config = EditorGUILayout.TextField(new GUIContent("geant4-config", "The geant4-config of the Geant4 to use. Kept with your settings, not with the project."), geant4Config);
                    if (GUILayout.Button("Use", GUILayout.Width(40)))
                    {
                        Geant4Tools.UseGeant4(geant4Config);
                        geant4Config = null;
                    }
                }
                if (tool != null && tool.Found && Geant4Tools.HasGdml && !Geant4Tools.BridgeIsBuilt && GUILayout.Button($"Build the bridge to Geant4 {tool.Version}", GUILayout.Width(260)))
                {
                    geant4Build = Geant4Tools.BuildBridge(out bool built);
                    if (built) geant4Build = null;
                    else Debug.LogError("RootView: the bridge to Geant4 was not built.\n" + geant4Build);
                }
                if (!string.IsNullOrEmpty(geant4Build)) EditorGUILayout.HelpBox("The build failed; its output is in the Console.", MessageType.Warning);
                return;
            }

            ToolchainSettings.SavedGeant4 g4 = Geant4Tools.Settings;
            EditorGUI.BeginChangeCheck();
            List<string> lists = Geant4Tools.PhysicsLists;
            int list = Mathf.Max(0, lists.IndexOf(g4.PhysicsList));
            g4.PhysicsList = lists[EditorGUILayout.Popup(new GUIContent("Physics list", "Geant4's reference physics lists, as this Geant4 offers them."), list, lists.ToArray())];
            g4.MinKineticMeV = EditorGUILayout.DoubleField(new GUIContent("Record above (MeV)", "Secondaries born with less kinetic energy than this are not kept as particles with tracks; what they deposit still is, under the particle they came from."), g4.MinKineticMeV);
            g4.MaxTimeNs = EditorGUILayout.DoubleField(new GUIContent("Follow up to (ns)", "Nothing is followed beyond this time: a neutron wandering for microseconds would stretch the event's clock a thousandfold. 0: no end."), g4.MaxTimeNs);
            g4.Seed = Math.Max(0L, EditorGUILayout.LongField(new GUIContent("Seed", "0: random, a seed drawn afresh for every run (and for the gun's spread). Otherwise the next run's seed: it moves on by one with every run, so the same particles fired again give another event. Put a seed back to have its events again: the same seed, geometry, field and particles give the same events."), g4.Seed));
            g4.Threads = EditorGUILayout.IntSlider(new GUIContent("Threads", $"Events run in parallel on this many threads (0: one for each core, {UnityEngine.SystemInfo.processorCount} here). Several events go at once; one event stays on one thread. Another number starts Geant4 afresh."), g4.Threads, 0, Mathf.Max(1, UnityEngine.SystemInfo.processorCount));
            g4.WithoutHidden = EditorGUILayout.Toggle(new GUIContent("Without hidden parts", "Parts hidden in the scene are left out of what is simulated: what you see is what is there."), g4.WithoutHidden);
            if (EditorGUI.EndChangeCheck()) Geant4Tools.KeepSettings();

            Physics.Event shown = EventQueue.Current;
            int primaries = Geant4Tools.Primaries(shown).Count;
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(Geant4Tools.Running || primaries == 0))
                    if (GUILayout.Button(new GUIContent("Fire again", "The event shown fired again: its generator particles, through Geant4. The event then holds both — generation and simulation — drawn together."), GUILayout.ExpandWidth(false)))
                        Geant4Tools.Simulate(new[] { shown });
                var generatorOnly = new List<Physics.Event>();
                foreach (Physics.Event one in EventPlayer.Events)
                    if (one.Count(ItemKind.Particle, Stage.Simulation) == 0 && Geant4Tools.Primaries(one).Count > 0) generatorOnly.Add(one);
                using (new EditorGUI.DisabledScope(Geant4Tools.Running || generatorOnly.Count == 0))
                    if (GUILayout.Button(new GUIContent($"Fire {generatorOnly.Count} unsimulated", "Every kept event that has no simulation yet, in one run."), GUILayout.ExpandWidth(false)))
                        Geant4Tools.Simulate(generatorOnly);
            }
            if (Geant4Tools.Running)
            {
                Rect bar = EditorGUILayout.GetControlRect(false, 16f);
                EditorGUI.ProgressBar(bar, (float)(Geant4Tools.RunningFor % 4.0 / 4.0), $"Geant4 running… {Geant4Tools.RunningFor:F0} s");
                Repaint();
            }
            // the last run in a line (all of it on pointing at it, and in Generation's log); a failure in full
            string status = Geant4Tools.Status;
            if (!string.IsNullOrEmpty(status))
            {
                if (Geant4Tools.LastFailed) EditorGUILayout.HelpBox(status, MessageType.Warning);
                else
                {
                    int cut = status.IndexOf(';');
                    PanelStyle.Note("Last run: " + (cut > 0 ? status.Substring(0, cut) : status), $"{status}\n\nGeant4 {Geant4Tools.Geant4.Version} ({Geant4Tools.Geant4.FoundVia}). The generator's particles are sent as they are; the gun's scoring surfaces are not.");
                }
            }
        }

        // The events kept and which of them is shown. Playing — the clock, speed, loop, in turn, end,
        // tail — is the player bar's, along the bottom of the Scene view; it is not repeated here.
        // Playing the event shown — step, play, the clock, loop, end — its speed and attract mode: at the
        // top of the window, outside what scrolls, so they stay in sight on every tab.
        internal static void PlayControls(Physics.Event current)
        {
            if (EventPlayer.Events.Count == 0) { PanelStyle.Note("No event yet."); return; }
            EditorGUILayout.Space(3);
            // the event shown — which of how many, where it came from, what it holds — and whether it plays
            if (EventPlayer.Index >= 0 && current != null && !current.IsEmpty)
                using (new EditorGUILayout.HorizontalScope())
                {
                    string holds = $"{current.Particles.Count:N0} particles, {current.Hits.Count:N0} hits" + (current.Tracks.Count > 0 ? $", {current.Tracks.Count:N0} tracks" : "");
                    GUILayout.Label(new GUIContent($"{EventPlayer.Index + 1} / {EventPlayer.Events.Count}", (EventPlayer.Playing ? "Playing" : "Shown") + $": event {EventPlayer.Index + 1} of the {EventPlayer.Events.Count} kept."), EditorStyles.boldLabel, GUILayout.ExpandWidth(false));
                    GUILayout.Label(new GUIContent(EventName(current), holds + "\n\n" + Describe(current)),
                        new GUIStyle(EditorStyles.label) { clipping = TextClipping.Clip }, GUILayout.MinWidth(0));
                }
            PlayRow(current);
            PlaybackRow(current);
        }

        // The events kept, where what was fired or read lands; a click shows one.
        // Forget all is in its title's line; a click picks one and shows it, Ctrl or Cmd adds or takes
        // one, Shift a run, and the × of a picked row forgets all those picked.
        internal void EventList(bool titled = false)
        {
            IReadOnlyList<Physics.Event> kept = EventPlayer.Events;
            bool forgetAll = false;
            void ForgetAll()
            {
                using (new EditorGUI.DisabledScope(kept.Count == 0))
                    forgetAll = GUILayout.Button(new GUIContent("Forget all", "Forget every event kept."), EditorStyles.miniButton, GUILayout.ExpandWidth(false));
            }
            if (titled) PanelStyle.Header("Events", "The events kept: what was fired or read lands here. A click shows one; Ctrl/Cmd and Shift pick out several, and the × of one of them forgets them all.", ForgetAll);
            else
            {
                EditorGUILayout.Space(6);
                // Fire here too (the Player's own list): new events as Generation's settings have them
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(FireRun.Running || Geant4Tools.Running || PodioTools.Reading || !CanFire))
                        if (GUILayout.Button(new GUIContent(FireLabel, "New events, as Physics > Source > Generation has them set: generated, then simulated in the geometry and field shown."), GUILayout.Width(90)))
                        {
                            FireNow();
                            Shown();
                        }
                    replaceOnFire = GUILayout.Toggle(replaceOnFire, new GUIContent("Replace", "On: the events a Fire makes take the place of those kept. Off: they are added after them."), GUILayout.ExpandWidth(false));
                    GUILayout.FlexibleSpace();
                    ForgetAll();
                }
            }
            if (forgetAll)
            {
                EventPlayer.Clear();
                picked.Clear();
                Shown();
            }
            picked.RemoveWhere(one => !Contains(kept, one));
            if (kept.Count > 0) EventTable(kept);
            else if (titled) PanelStyle.Note("None yet.");
            // How the event is drawn: the top of the Detectors window (StagesAndShow, DrawingMore)
        }

        /// <summary>The event's stages and what of it is shown, as rows of switches: the Detectors window's top.</summary>
        public static void StagesAndShow()
        {
            Physics.Event current = EventQueue.Current;
            StagesRow(current);
            ShowRow(current, EventTools.LayerOnDetector());
        }

        /// <summary>What is set once and seldom (the Detectors window's More): tail, tracks behind parts, hits, and the account of every hit.</summary>
        public static void DrawingMore() => MoreDrawing(EventQueue.Current, EventTools.LayerOnDetector());

        // The slow-down: one number, how many milliseconds of play one nanosecond of the event takes.
        private static void PlaybackRow(Physics.Event current)
        {
            using (new EditorGUI.DisabledScope(!(current.TimeMax > current.TimeMin)))
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent("Speed", "How many milliseconds of play one nanosecond of the event takes. Type it, or step by ten with − and +. Every event plays in proportion to its own length."), GUILayout.ExpandWidth(false));
                GUILayout.Label("1 ns =", GUILayout.ExpandWidth(false));
                double ms = EditorGUILayout.DoubleField(EventPlayer.SecondsPerNanosecond * 1000.0, GUILayout.Width(48));
                if (Math.Abs(ms - EventPlayer.SecondsPerNanosecond * 1000.0) > 1e-9 && ms > 0) EventPlayer.SecondsPerNanosecond = ms / 1000.0;
                GUILayout.Label("ms", GUILayout.ExpandWidth(false));
                if (GUILayout.Button(new GUIContent("−", "Ten times faster"), EditorStyles.miniButtonLeft, GUILayout.Width(24))) { EventPlayer.SecondsPerNanosecond = EventPlayer.SecondsPerNanosecond / 10.0; GUI.FocusControl(null); }
                if (GUILayout.Button(new GUIContent("+", "Ten times slower"), EditorStyles.miniButtonRight, GUILayout.Width(24))) { EventPlayer.SecondsPerNanosecond = EventPlayer.SecondsPerNanosecond * 10.0; GUI.FocusControl(null); }
                GUILayout.Space(4);
                EventPlayer.SkipQuiet = GUILayout.Toggle(EventPlayer.SkipQuiet, new GUIContent(" Skip", "Skip quiet: stretches where nothing new appears are not waited through, and once 99 % of the event has appeared the rest is shown at once. While things happen, the pace is the one set here."), GUILayout.ExpandWidth(false));
                double whole = EventPlayer.DurationOf(current), played = EventPlayer.PlayedSecondsOf(current);
                PanelStyle.InlineNote(EventPlayer.SkipQuiet && played < 0.95 * whole ? $" {Seconds(played)} of {Seconds(whole)}" : $" {Seconds(whole)}", GUILayout.MinWidth(0));
            }
        }

        // A length of play in a few characters: 0.4 s, 12 s, 3 min, 2.5 h.
        private static string Seconds(double seconds) =>
            seconds < 10 ? $"{seconds:0.#} s" : seconds < 120 ? $"{seconds:0} s" : seconds < 7200 ? $"{seconds / 60:0} min" : $"{seconds / 3600:0.#} h";

        // What is set once and seldom: the tail, tracks seen through the detector, how hits are drawn,
        // and the account of every hit.
        private static void MoreDrawing(Physics.Event current, TrackLayer layer)
        {
            EditorGUI.indentLevel++;
            if (layer != null)
            {
                EditorGUI.BeginChangeCheck();
                float tail = EditorGUILayout.Slider(new GUIContent("Tail", "Only the last part of each track is drawn, fading behind its particle: this fraction of the event. 0: the whole track stays."), layer.Tail, 0f, 1f);
                int percent = EditorGUILayout.IntSlider(new GUIContent("Behind parts (%)", "How opaque a track is drawn where a part of the detector is in front of it: 0 % hidden, 100 % as bright as in the open."), Mathf.RoundToInt(layer.HiddenOpacity * 100f), 0, 100);
                if (EditorGUI.EndChangeCheck())
                {
                    layer.Tail = tail;
                    layer.HiddenOpacity = percent / 100f;
                    SceneView.RepaintAll();
                }
            }
            else EditorGUILayout.HelpBox("No detector is shown: open a geometry (ROOT > Detectors) to see tracks in it.", MessageType.Info);
            HitsSection(current);
            // where every hit of the event went: nothing is hidden without saying so
            HitLayer hits = EventTools.HitsOnDetector();
            if (hits != null && hits.Hits + hits.Filtered + hits.InNoPart + hits.InPassive > 0)
                PanelStyle.Note($"Hits: {current.Hits.Count:N0} in the event; {hits.Hits:N0} drawn" +
                    (hits.Filtered > 0 ? $"; {hits.Filtered:N0} left out by the filter" : "") +
                    (hits.InNoPart > 0 ? $"; {hits.InNoPart:N0} outside the detector " + (EventDrawing.OutsideDetector ? "(grey)" : "(not drawn)") : "") +
                    (hits.InPassive > 0 ? $"; {hits.InPassive:N0} in passive material " + (EventDrawing.PassiveMaterial ? "(drawn)" : "(not drawn)") : "") +
                    (layer != null && layer.Outside > 0 ? $". Tracks cut at the detector: {layer.Outside}" : ""));
            EditorGUI.indentLevel--;
        }

        private static void Shown()
        {
            SceneView.RepaintAll();
            GUIUtility.ExitGUI(); // the list this was drawn from has changed
        }

        // What of the event is drawn: tracks, hits, what lies outside the detector, hits in passive
        // material; the parts' labels; and which collections.
        private static void ShowRow(Physics.Event current, TrackLayer layer)
        {
            EventFilter filter = EventFilter.Current;
            HitLayer hits = EventTools.HitsOnDetector();
            var pills = new List<PanelStyle.Pill>
            {
                PanelStyle.Pill.Switch("Tracks", "The tracks, the incoming beams among them.", EventDrawing.ShowTracks, () => { EventDrawing.ShowTracks = !EventDrawing.ShowTracks; SceneView.RepaintAll(); }),
                PanelStyle.Pill.Switch("Hits", "The hits. (Calorimeter towers, made of hits, are the outreach display's own switch.)", EventDrawing.ShowHits, () => { EventDrawing.ShowHits = !EventDrawing.ShowHits; SceneView.RepaintAll(); }),
                PanelStyle.Pill.Switch("Part names", "The parts' names in the Scene view. Off: only the part picked out is named.", DetectorLabels.Enabled, () => { DetectorLabels.Enabled = !DetectorLabels.Enabled; SceneView.RepaintAll(); }),
                PanelStyle.Pill.Switch("Outside detector", "What a simulation follows beyond the detector — escaping muons, neutrons, photons, through the world's air for tens of metres — and the energy it leaves there. Nothing measures it. Off: tracks end at the detector's box, hits in no part are left out; on: all of it, those hits grey.", EventDrawing.OutsideDetector, () => { EventDrawing.OutsideDetector = !EventDrawing.OutsideDetector; SceneView.RepaintAll(); }),
                PanelStyle.Pill.Switch("Passive material", "Hits in parts that hold no sensitive detector (magnets, beam pipe, supports). A simulation that scores every volume, as RootView's Geant4 run does, leaves most of the energy there; no detector measures it.", EventDrawing.PassiveMaterial, () => { EventDrawing.PassiveMaterial = !EventDrawing.PassiveMaterial; SceneView.RepaintAll(); }),
                PanelStyle.Pill.MenuButton(filter.HiddenCollections.Count == 0 ? "All collections" : $"{filter.HiddenCollections.Count} collections hidden", "Show or hide the event's collections — one detector's hits, one algorithm's tracks — grouped by the part of the detector they lie in.", () => CollectionMenu.Of(current, filter).ShowAsContext(), !current.IsEmpty),
            };
            PanelStyle.Pills(new GUIContent("Show", "What is drawn. Green is on."), pills);
        }

        // The three stages, with what the event holds of each; the same switches as the player bar's.
        private static void StagesRow(Physics.Event current)
        {
            EventFilter filter = EventFilter.Current;
            var pills = new List<PanelStyle.Pill>();
            foreach (Stage stage in new[] { Stage.Generator, Stage.Simulation, Stage.Reconstruction })
            {
                Stage mine = stage;
                bool on = filter.Passes(stage);
                int particles = current.Count(ItemKind.Particle, stage), hits = current.Count(ItemKind.Hit, stage), tracks = current.Count(ItemKind.Track, stage);
                bool any = particles + hits + tracks > 0;
                string holds = any ? $"{particles:N0} particles, {hits:N0} hits" + (tracks > 0 ? $", {tracks:N0} tracks" : "") : "nothing in this event";
                pills.Add(PanelStyle.Pill.Switch(stage.ToString(), holds, on, () =>
                {
                    if (mine == Stage.Generator) filter.Generator = !on;
                    else if (mine == Stage.Simulation) filter.Simulation = !on;
                    else filter.Reconstruction = !on;
                    EventFilter.NotifyChanged();
                    SceneView.RepaintAll();
                }, any));
            }
            PanelStyle.Pills(new GUIContent("Stages", "Generator: the initial interaction. Simulation: the transport through the detector (Geant4), which takes over from the generator. Reconstruction: what the algorithms concluded."), pills);
        }

        [SerializeField] private float listHeight; // 0: as many rows as fit, up to eight

        private const float RowHeight = 20f, HeaderHeight = 16f;
        private int listShownBefore = -2, listCountBefore = -1;
        // The events picked out in the list (to forget together), and where a Shift click's run begins.
        private readonly HashSet<Physics.Event> picked = new HashSet<Physics.Event>();
        private Physics.Event pickedFrom;
        [SerializeField] private bool replaceOnFire; // a Fire's events take the place of those kept

        private static bool Contains(IReadOnlyList<Physics.Event> kept, Physics.Event one)
        {
            for (int i = 0; i < kept.Count; i++)
                if (ReferenceEquals(kept[i], one)) return true;
            return false;
        }

        private static int IndexIn(IReadOnlyList<Physics.Event> kept, Physics.Event one)
        {
            for (int i = 0; i < kept.Count; i++)
                if (ReferenceEquals(kept[i], one)) return i;
            return -1;
        }
        private static GUIStyle cell, cellRight, cellIndex, badge;

        // The events kept as a table, newest at the bottom: number, where it came from, which stages it
        // holds, particles, hits, and × to forget it. A click shows one. Up to eight rows before it
        // scrolls (the grip beneath gives it more or less room); the one shown is kept in sight when
        // another is shown or more are added.
        private void EventTable(IReadOnlyList<Physics.Event> kept)
        {
            if (cell == null)
            {
                cell = new GUIStyle(EditorStyles.label) { clipping = TextClipping.Clip, padding = new RectOffset(2, 2, 0, 0) };
                cellRight = new GUIStyle(cell) { alignment = TextAnchor.MiddleRight };
                cellIndex = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight, clipping = TextClipping.Clip };
                badge = new GUIStyle(EditorStyles.miniBoldLabel) { alignment = TextAnchor.MiddleCenter, padding = new RectOffset(0, 0, 0, 0) };
            }
            // (narrower, with a shorter title, in a narrow window: the event's name keeps most of the room)
            bool narrow = EditorGUIUtility.currentViewWidth < 400f;
            float Index = narrow ? 20f : 30f, Particles = narrow ? 40f : 70f, HitsWidth = narrow ? 40f : 62f;
            const float Badges = 54f, Forget = 20f;
            // the columns, right to left, within a row's rect
            void Columns(Rect r, out Rect index, out Rect name, out Rect stages, out Rect particles, out Rect hits, out Rect forget)
            {
                forget = new Rect(r.xMax - Forget, r.y, Forget, r.height);
                hits = new Rect(forget.x - HitsWidth - 4f, r.y, HitsWidth, r.height);
                particles = new Rect(hits.x - Particles, r.y, Particles, r.height);
                stages = new Rect(particles.x - Badges - 6f, r.y, Badges, r.height);
                index = new Rect(r.x, r.y, Index, r.height);
                name = Rect.MinMaxRect(index.xMax + 4f, r.y, stages.x - 4f, r.yMax);
            }

            // titles over the columns
            Rect head = EditorGUILayout.GetControlRect(false, HeaderHeight);
            head.xMin += 4f; head.xMax -= 4f + 14f; // the box's edge and its scrollbar
            Columns(head, out Rect hIndex, out Rect hName, out Rect hStages, out Rect hParticles, out Rect hHits, out _);
            GUI.Label(hIndex, "#", cellIndex);
            GUI.Label(hName, "Event", EditorStyles.miniLabel);
            GUI.Label(hStages, new GUIContent("Stages", "G generator, S simulation, R reconstruction: what the event holds."), EditorStyles.centeredGreyMiniLabel);
            GUI.Label(hParticles, new GUIContent(narrow ? "Part." : "Particles", "Particles"), new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight });
            GUI.Label(hHits, "Hits", new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight });

            float content = kept.Count * RowHeight;
            float height = listHeight > 0 ? listHeight : Mathf.Min(kept.Count, 8) * RowHeight + EditorStyles.helpBox.padding.vertical + 2f;
            // keep the one shown in sight when it changes or more come
            float view = height - EditorStyles.helpBox.padding.vertical - 2f;
            if (EventPlayer.Index != listShownBefore || kept.Count != listCountBefore)
            {
                if (EventPlayer.Index >= 0)
                {
                    float top = EventPlayer.Index * RowHeight;
                    if (top < listScroll.y) listScroll.y = top;
                    else if (top + RowHeight > listScroll.y + view) listScroll.y = top + RowHeight - view;
                }
                listShownBefore = EventPlayer.Index;
                listCountBefore = kept.Count;
            }
            listScroll = EditorGUILayout.BeginScrollView(listScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, EditorStyles.helpBox, GUILayout.Height(height));
            UnityEngine.Event e = UnityEngine.Event.current;
            Color selected = EditorGUIUtility.isProSkin ? new Color(0.17f, 0.36f, 0.53f) : new Color(0.24f, 0.49f, 0.91f, 0.45f);
            Color stripe = EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.03f) : new Color(0f, 0f, 0f, 0.04f);
            Color hover = EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.07f) : new Color(0f, 0f, 0f, 0.07f);
            Color pickedColour = new Color(selected.r, selected.g, selected.b, 0.45f);
            int forget = -1, show = -1;
            for (int i = 0; i < kept.Count; i++)
            {
                Rect r = GUILayoutUtility.GetRect(10f, RowHeight, GUILayout.ExpandWidth(true));
                // rows out of sight are laid out but not drawn
                if (r.yMax < listScroll.y || r.y > listScroll.y + view) continue;
                Physics.Event one = kept[i];
                bool isShown = i == EventPlayer.Index;
                Columns(r, out Rect index, out Rect name, out Rect stages, out Rect particles, out Rect hits, out Rect cross);
                if (e.type == EventType.Repaint)
                {
                    if (isShown) EditorGUI.DrawRect(r, selected);
                    else if (picked.Contains(one)) EditorGUI.DrawRect(r, pickedColour);
                    else if (r.Contains(e.mousePosition)) EditorGUI.DrawRect(r, hover);
                    else if (i % 2 == 1) EditorGUI.DrawRect(r, stripe);
                }
                GUI.Label(index, (i + 1).ToString(), cellIndex);
                GUI.Label(name, new GUIContent(EventName(one), Describe(one)), isShown ? new GUIStyle(cell) { fontStyle = FontStyle.Bold } : cell);
                // a badge per stage: lit in the stage's colour when the event holds some of it
                float x = stages.x;
                foreach (Stage stage in new[] { Stage.Generator, Stage.Simulation, Stage.Reconstruction })
                {
                    var b = new Rect(x, r.y + 3f, 16f, r.height - 6f);
                    x += 19f;
                    int n = one.Count(ItemKind.Particle, stage) + one.Count(ItemKind.Hit, stage) + one.Count(ItemKind.Track, stage);
                    string letter = stage == Stage.Generator ? "G" : stage == Stage.Simulation ? "S" : "R";
                    if (e.type == EventType.Repaint)
                    {
                        Color c = PlotCard.StageColour(stage);
                        EditorGUI.DrawRect(b, n > 0 ? c : new Color(c.r, c.g, c.b, 0.12f));
                    }
                    Color was = GUI.contentColor;
                    GUI.contentColor = n > 0 ? Color.white : new Color(1f, 1f, 1f, 0.3f);
                    string holds = $"{stage}: " + (n > 0 ? $"{one.Count(ItemKind.Particle, stage):N0} particles, {one.Count(ItemKind.Hit, stage):N0} hits" : "none");
                    if (stage == Stage.Simulation)
                    {
                        // the one stage RootView runs itself: a click simulates the event (again) in the geometry and field shown
                        bool can = Geant4Tools.Primaries(one).Count > 0 && FireRun.SimulationUnavailable == null && !Geant4Tools.Running;
                        string tip = holds + "\n\n" + (can ? (n > 0 ? "Click: simulate it again in the geometry and field shown (Geant4); the new simulation takes this one's place." : "Click: simulate it in the geometry and field shown (Geant4).")
                            : Geant4Tools.Running ? "Geant4 is running." : Geant4Tools.Primaries(one).Count == 0 ? "No generator particles to simulate." : FireRun.SimulationUnavailable);
                        GUI.Label(b, new GUIContent(letter, tip), badge);
                        if (can) EditorGUIUtility.AddCursorRect(b, MouseCursor.Link);
                        if (can && e.type == EventType.MouseDown && e.button == 0 && b.Contains(e.mousePosition))
                        {
                            e.Use();
                            Geant4Tools.Simulate(new[] { one });
                        }
                    }
                    else GUI.Label(b, new GUIContent(letter, holds + (stage == Stage.Reconstruction ? "\n\nRead from event files: an experiment's own algorithms, not run here." : "")), badge);
                    GUI.contentColor = was;
                }
                GUI.Label(particles, one.Particles.Count.ToString("N0"), cellRight);
                GUI.Label(hits, one.Hits.Count.ToString("N0"), cellRight);
                if (GUI.Button(new Rect(cross.x + 2f, r.y + 2f, cross.width - 2f, r.height - 4f), new GUIContent("×", picked.Count > 1 && picked.Contains(one) ? $"Forget the {picked.Count} events picked." : "Forget this event."), EditorStyles.miniButton)) forget = i;
                else if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
                {
                    if (e.shift && pickedFrom != null && IndexIn(kept, pickedFrom) >= 0)
                    {
                        // a run, from the one last clicked to this one
                        int from = IndexIn(kept, pickedFrom);
                        if (!(e.control || e.command)) picked.Clear();
                        for (int k = Mathf.Min(from, i); k <= Mathf.Max(from, i); k++) picked.Add(kept[k]);
                    }
                    else if (e.control || e.command)
                    {
                        // one more, or one fewer; the one shown counts as picked from the start
                        if (picked.Count == 0 && EventPlayer.Index >= 0 && EventPlayer.Index < kept.Count && EventPlayer.Index != i) picked.Add(kept[EventPlayer.Index]);
                        if (!picked.Remove(one)) picked.Add(one);
                        pickedFrom = one;
                    }
                    else
                    {
                        picked.Clear();
                        picked.Add(one);
                        pickedFrom = one;
                        show = i;
                    }
                    e.Use();
                    Repaint();
                }
            }
            EditorGUILayout.EndScrollView();
            listHeight = ListGrip(listHeight, height, this);
            if (forget >= 0)
            {
                if (picked.Count > 1 && picked.Contains(kept[forget])) EventPlayer.Remove(new HashSet<Physics.Event>(picked));
                else EventPlayer.Remove(forget);
                picked.Clear();
                Shown();
            }
            if (show >= 0 && show != EventPlayer.Index && EventPlayer.Show(show)) Shown();
            if (e.type == EventType.MouseMove) Repaint(); // the hover follows the pointer
        }

        // An event's name in a line: where it came from and its number there; RootView's own Geant4 runs
        // as "Geant4" (the version and physics list are in the tooltip, with everything else).
        private static string EventName(Physics.Event one)
        {
            string source = string.IsNullOrEmpty(one.Header.Source) ? "event" : one.Header.Source;
            source = System.Text.RegularExpressions.Regex.Replace(source, @"Geant4 \d[\d.]*( \S+)?", "Geant4");
            return $"{source} #{one.Header.Entry}";
        }

        /// <summary>
        /// A grip under a list: dragged, it gives the list more or less room. Returns the list's height
        /// (<paramref name="height"/> until it is first dragged, from <paramref name="heightNow"/> then).
        /// </summary>
        internal static float ListGrip(float height, float heightNow, EditorWindow window)
        {
            Rect grip = EditorGUILayout.GetControlRect(false, 7f);
            var handle = new Rect(grip.center.x - 18f, grip.y + 2f, 36f, 3f);
            EditorGUI.DrawRect(handle, EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.3f) : new Color(0f, 0f, 0f, 0.3f));
            EditorGUIUtility.AddCursorRect(grip, MouseCursor.ResizeVertical);
            int id = GUIUtility.GetControlID(FocusType.Passive);
            UnityEngine.Event e = UnityEngine.Event.current;
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (grip.Contains(e.mousePosition)) { GUIUtility.hotControl = id; height = heightNow; e.Use(); }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id) { height = Mathf.Clamp(height + e.delta.y, 32f, 1200f); e.Use(); window.Repaint(); }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id) { GUIUtility.hotControl = 0; e.Use(); }
                    break;
            }
            return height;
        }

        // One of the editor's own icons (its dark-skin form in the dark skin), with a tooltip.
        private static GUIContent Icon(string name, string tooltip)
        {
            Texture image = EditorGUIUtility.FindTexture(EditorGUIUtility.isProSkin ? "d_" + name : name) ?? EditorGUIUtility.FindTexture(name);
            return image != null ? new GUIContent(image, tooltip) : new GUIContent(name, tooltip);
        }

        // Playing the event shown, as the player bar along the Scene view does it: step, play,
        // the clock, speed, loop, end. The same EventPlayer behind both.
        private static GUIStyle rightLabel;
        private static GUIStyle RightLabel => rightLabel ?? (rightLabel = new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleRight, clipping = TextClipping.Clip });

        private static void PlayRow(Physics.Event current)
        {
            bool playable = current != null && !current.IsEmpty && current.TimeMax > current.TimeMin;
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!playable))
                {
                    // the event before and after on the outside, a step back and on beside play
                    using (new EditorGUI.DisabledScope(EventPlayer.Events.Count < 2))
                        if (GUILayout.Button(Icon("Animation.FirstKey", "The event before (from the first, the last)"), EditorStyles.miniButtonLeft, GUILayout.Width(26), GUILayout.Height(20)) && EventPlayer.Previous()) Shown();
                    if (GUILayout.Button(Icon("Animation.PrevKey", "A step back: a fiftieth of the event"), EditorStyles.miniButtonMid, GUILayout.Width(26), GUILayout.Height(20))) { EventPlayer.Step(-0.02); SceneView.RepaintAll(); }
                    if (GUILayout.Button(Icon(EventPlayer.Playing ? "PauseButton" : "PlayButton", EventPlayer.Playing ? "Pause" : "Play"), EditorStyles.miniButtonMid, GUILayout.Width(30), GUILayout.Height(20)))
                    {
                        if (EventPlayer.Playing) EventTools.Pause(); else EventTools.Play();
                        SceneView.RepaintAll();
                    }
                    if (GUILayout.Button(Icon("Animation.NextKey", "A step on: a fiftieth of the event"), EditorStyles.miniButtonMid, GUILayout.Width(26), GUILayout.Height(20))) { EventPlayer.Step(0.02); SceneView.RepaintAll(); }
                    using (new EditorGUI.DisabledScope(EventPlayer.Events.Count < 2))
                        if (GUILayout.Button(Icon("Animation.LastKey", "The event after (from the last, the first)"), EditorStyles.miniButtonRight, GUILayout.Width(26), GUILayout.Height(20)) && EventPlayer.Next()) Shown();
                    // The clock, even along the slider at the pace set; the reading in ns.
                    EditorGUI.BeginChangeCheck();
                    float progress = GUILayout.HorizontalSlider((float)EventPlayer.Progress, 0f, 1f, GUILayout.MinWidth(80), GUILayout.ExpandWidth(true));
                    if (EditorGUI.EndChangeCheck())
                    {
                        EventPlayer.Pause();
                        EventPlayer.SeekProgress(progress);
                        SceneView.RepaintAll();
                    }
                    double clock = EventQueue.Clock, span = playable ? current.TimeMax - current.TimeMin : 0;
                    // in the unit the event's length is best read in, and as wide as that length written twice
                    double unit = span >= 1e9 ? 1e9 : span >= 1e6 ? 1e6 : span >= 1e3 ? 1e3 : 1;
                    string unitName = unit == 1e9 ? "s" : unit == 1e6 ? "ms" : unit == 1e3 ? "µs" : "ns";
                    string digits = span / unit >= 100 ? "F1" : "F2";
                    string whole = (span / unit).ToString(digits);
                    float reading = playable ? RightLabel.CalcSize(new GUIContent($"{whole} / {whole} {unitName}")).x + 4f : 0f;
                    GUILayout.Label(new GUIContent(playable ? $"{((clock - current.TimeMin) / unit).ToString(digits)} / {whole} {unitName}" : "", $"The clock, of the event's length ({span:N1} ns)."), RightLabel, GUILayout.Width(reading));
                }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!playable))
                {
                    // at the end: stop there, play it again, or the next event — one choice
                    GUILayout.Label(new GUIContent("At end", "What happens when the event has played to its end. (Attract mode plays the events at random whatever is set here.)"), GUILayout.ExpandWidth(false));
                    string[] tips = { "Stop at the end, the event whole.", "Play this event again and again.", "Go on to the next event; after the last, the first again." };
                    EventPlayer.EndAction now = EventPlayer.AtTheEnd;
                    Color was = GUI.backgroundColor;
                    for (int k = 0; k < 3; k++)
                    {
                        var choice = (EventPlayer.EndAction)k;
                        GUI.backgroundColor = choice == now ? new Color(0.55f, 0.75f, 1.25f) : was;
                        GUIStyle style = k == 0 ? EditorStyles.miniButtonLeft : k == 2 ? EditorStyles.miniButtonRight : EditorStyles.miniButtonMid;
                        if (GUILayout.Toggle(choice == now, new GUIContent(k == 2 ? "Next" : EventPlayer.EndActionNames[k], tips[k]), style, GUILayout.ExpandWidth(false)) && choice != now) EventPlayer.AtTheEnd = choice;
                    }
                    GUI.backgroundColor = was;
                    GUILayout.Space(4);
                    EventPlayer.KeepTime = GUILayout.Toggle(EventPlayer.KeepTime, new GUIContent(" Keep time", "Before, after or picking an event keeps the time into it."), GUILayout.ExpandWidth(false));
                    GUILayout.FlexibleSpace();
                    // lit while held: every event gone to is shown at its end, until Play, a step or a scrub
                    Color before = GUI.backgroundColor;
                    if (EventPlayer.AtEnd) GUI.backgroundColor = Lit;
                    if (GUILayout.Button(new GUIContent("End", "Every event at its end, whole: every track drawn, every hit shown — this one and any you go to next, until Play, a step or the slider."), EditorStyles.miniButton, GUILayout.Width(44))) { EventPlayer.End(); SceneView.RepaintAll(); }
                    GUI.backgroundColor = before;
                }
            }
            if (EventPlayer.Playing) EditorWindow.focusedWindow?.Repaint();
        }

        // An event in a line: its source and number, and what it is made of.
        private static string Describe(Physics.Event one)
        {
            var counts = new SortedDictionary<int, int>();
            for (int i = 0; i < one.Particles.Count; i++)
            {
                counts.TryGetValue(one.Particles.Pdg[i], out int n);
                counts[one.Particles.Pdg[i]] = n + 1;
            }
            var parts = new List<string>();
            foreach (KeyValuePair<int, int> kind in counts)
            {
                if (parts.Count == 4)
                {
                    parts.Add("…");
                    break;
                }
                parts.Add((kind.Value > 1 ? kind.Value + " " : "") + NameOf(kind.Key));
            }
            return EventPlayer.Describe(one) + (parts.Count > 0 ? "  (" + string.Join(", ", parts) + ")" : "");
        }

        private long podioFirst;
        private int podioCount = 5;
        private static string askedWhatItHolds;

        // Events from a podio file (EDM4hep and models built on it): a simulation's or a reconstruction's output.
        // The stage each way of reading a collection puts it in. Particles carry both: the generator's
        // (generator status) and those the simulation added.
        private static string StageOfKind(string kind)
        {
            switch (kind)
            {
                case "particles": return "Generation and simulation";
                case "simTrackerHits":
                case "simCalorimeterHits":
                case "calorimeterContributions": return "Simulation";
                case "trackerHits":
                case "calorimeterHits":
                case "clusters":
                case "reconstructedParticles":
                case "helixTracks":
                case "tracks":
                case "trackSegments": return "Reconstruction";
                case "associations": return "Truth ↔ reconstruction links";
                default: return "Not read";
            }
        }

        private static readonly string[] StageOrder = { "Generation and simulation", "Simulation", "Reconstruction", "Truth ↔ reconstruction links", "Not read" };
        private static bool branchesOpen;

        // A file's branches spread out by stage: what each collection is read as, decided by its data
        // type (EDM4hep's, or the types file's for an experiment's own), never by its name.
        private static void BranchesByStage(Newtonsoft.Json.Linq.JObject holds)
        {
            if (!(holds?["collections"] is Newtonsoft.Json.Linq.JArray list) || list.Count == 0) return;
            var byStage = new Dictionary<string, List<(string Name, string Type)>>();
            foreach (Newtonsoft.Json.Linq.JToken c in list)
            {
                string stage = StageOfKind(c.Value<string>("kind"));
                if (!byStage.TryGetValue(stage, out List<(string Name, string Type)> of)) byStage[stage] = of = new List<(string Name, string Type)>();
                of.Add((c.Value<string>("name"), c.Value<string>("type")));
            }
            var said = new List<string>();
            foreach (string stage in StageOrder)
                if (byStage.TryGetValue(stage, out List<(string Name, string Type)> of)) said.Add($"{stage.ToLowerInvariant()} {of.Count}");
            branchesOpen = EditorGUILayout.Foldout(branchesOpen, new GUIContent($"Branches: {list.Count}",
                string.Join(", ", said) + ".\n\n" + "Every collection of the file, by the stage it is read into. Decided by its data type — EDM4hep's own, or the types file's for an experiment's model — not by its name: any file of any experiment is spread out the same way. A simulation's output holds generation and simulation; a reconstruction's usually all three."), true, PanelStyle.SubFoldout);
            if (!branchesOpen) return;
            foreach (string stage in StageOrder)
            {
                if (!byStage.TryGetValue(stage, out List<(string Name, string Type)> of)) continue;
                PanelStyle.Group($"{stage} ({of.Count})");
                // the names in a flowing line each, the type on pointing
                float room = EditorGUIUtility.currentViewWidth - 40f, used = 0;
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(12);
                foreach ((string name, string type) in of)
                {
                    var content = new GUIContent(name, type);
                    float width = EditorStyles.miniLabel.CalcSize(content).x + 10f;
                    if (used > 0 && used + width > room)
                    {
                        EditorGUILayout.EndHorizontal();
                        EditorGUILayout.BeginHorizontal();
                        GUILayout.Space(12);
                        used = 0;
                    }
                    GUILayout.Label(content, EditorStyles.miniLabel, GUILayout.Width(width));
                    used += width;
                }
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();
            }
        }

        internal void EventFileSection()
        {
            PanelStyle.Header("Event file", "Events from a podio file — EDM4hep (key4hep: npsim, ddsim, k4run…) and models built on it — read with ROOT alone, TTree or RNTuple. Generator and simulated particles, simulated and reconstructed hits, clusters, reconstructed tracks and the links between truth and reconstruction: each under its own stage.", first: true);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(new GUIContent("File"), new GUIContent(string.IsNullOrEmpty(PodioTools.File) ? "none chosen" : System.IO.Path.GetFileName(PodioTools.File), PodioTools.File ?? string.Empty));
                if (GUILayout.Button("Choose…", GUILayout.Width(80)))
                {
                    string chosen = EditorUtility.OpenFilePanel("A podio file (EDM4hep)", string.IsNullOrEmpty(PodioTools.File) ? string.Empty : System.IO.Path.GetDirectoryName(PodioTools.File), "root");
                    if (!string.IsNullOrEmpty(chosen)) PodioTools.Choose(chosen);
                }
            }
            if (string.IsNullOrEmpty(PodioTools.File)) return;
            // What the file holds is asked as soon as it is named (once per file; after a reload too).
            if (PodioTools.Holds == null && !PodioTools.LastFailed && !PodioTools.Reading && askedWhatItHolds != PodioTools.File)
            {
                askedWhatItHolds = PodioTools.File;
                PodioTools.Choose(PodioTools.File);
            }
            if (PodioTools.Holds == null && PodioTools.LastFailed && GUILayout.Button("Ask again what it holds", GUILayout.Width(170))) PodioTools.Choose(PodioTools.File);
            long entries = PodioTools.Holds != null ? PodioTools.Holds.Value<long>("entries") : 0;
            BranchesByStage(PodioTools.Holds);
            // Types of the file's own data model that RootView does not know: the user says what each is read as.
            IReadOnlyList<string> unknown = PodioTools.UnknownTypes;
            if (unknown.Count > 0)
            {
                PanelStyle.Note($"{unknown.Count} type" + (unknown.Count == 1 ? "" : "s") + " of this file's data model RootView does not know — read each as:",
                    "An experiment's own types on top of EDM4hep. Choose the EDM4hep kind whose fields a type has, and it is read as that from now on (kept in UserSettings/RootView-podio-types.json, which can be shared). Other: left alone.");
                foreach (string type in unknown)
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Space(16);
                        GUILayout.Label(type, EditorStyles.miniLabel, GUILayout.MinWidth(160));
                        var options = new List<string> { "—" };
                        options.AddRange(PodioTools.Kinds);
                        int at = Mathf.Max(0, options.IndexOf(PodioTools.KindOf(type) ?? "—"));
                        int chosen = EditorGUILayout.Popup(at, options.ToArray(), GUILayout.Width(170));
                        if (chosen != at)
                        {
                            PodioTools.AssignType(type, chosen == 0 ? null : options[chosen]);
                            GUIUtility.ExitGUI();
                        }
                    }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                string example = PodioTools.ExampleSelection();
                string where = EditorGUILayout.DelayedTextField(new GUIContent("Selection",
                    "Which events to read: an RDataFrame expression on the file's own columns — a collection's field is an array per event. " +
                    (example.Length > 0 ? "For example  " + example + "  . " : "") +
                    "Sum(), Max(), abs(), size() and the rest of ROOT's RVec functions are there. Empty: every event."), PodioTools.Where);
                if (where != PodioTools.Where) PodioTools.Where = where;
                using (new EditorGUI.DisabledScope(PodioTools.Reading || string.IsNullOrWhiteSpace(PodioTools.Where)))
                    if (GUILayout.Button(new GUIContent("Count", "How many events the selection keeps (ROOT's RDataFrame over the whole file)."), GUILayout.Width(60))) PodioTools.Select();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(new GUIContent("From event", "The first event read, counted from 0. With a selection, the first kept event from here on."));
                podioFirst = EditorGUILayout.LongField(podioFirst, GUILayout.MinWidth(40));
                GUILayout.Label(new GUIContent("how many", "Events read (kept by the selection, if there is one); each goes to the player. A time frame with pileup can hold tens of thousands of particles."), GUILayout.Width(64));
                podioCount = EditorGUILayout.IntField(podioCount, GUILayout.MinWidth(40));
                podioFirst = System.Math.Max(0, entries > 0 ? System.Math.Min(podioFirst, entries - 1) : podioFirst);
                podioCount = Mathf.Max(1, podioCount);
                using (new EditorGUI.DisabledScope(PodioTools.Reading))
                    if (GUILayout.Button("Read", GUILayout.Width(60))) PodioTools.Read(podioFirst, podioCount);
            }
            if (PodioTools.Reading) Repaint();
            if (!string.IsNullOrEmpty(PodioTools.Status))
            {
                // a failure in full; else what it says first, and all of it on pointing
                if (PodioTools.LastFailed) EditorGUILayout.HelpBox(PodioTools.Status, MessageType.Warning);
                else
                {
                    int cut = PodioTools.Status.IndexOf(':');
                    PanelStyle.Note(cut > 0 ? PodioTools.Status.Substring(0, cut) : PodioTools.Status, PodioTools.Status);
                }
            }
        }

        private string npsimPath;

        // npsim, as the user has it: where it is, what to source first, which detector description.
        private void NpsimSettings(ToolchainSettings.SavedGeant4 chosen)
        {
            Tool npsim = Geant4Tools.Npsim;
            string which = Geant4Tools.ExternalKey;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (npsimPath == null) npsimPath = npsim != null && npsim.Found ? npsim.Path : string.Empty;
                npsimPath = EditorGUILayout.TextField(new GUIContent(which, $"The {which} to run: found on PATH, or the path you give (kept with your settings, not the project). Empty and Use: back to what is on PATH."), npsimPath);
                if (GUILayout.Button("Use", GUILayout.Width(40)))
                {
                    Geant4Tools.UseNpsim(npsimPath);
                    npsimPath = null;
                }
            }
            EditorGUI.BeginChangeCheck();
            chosen.NpsimSetup = EditorGUILayout.TextField(new GUIContent("Setup script", $"Sourced before {which} runs, for its environment: the geometry's own setup script, or that of a container shell. Empty: {which}'s environment as found."), chosen.NpsimSetup ?? string.Empty);
            chosen.NpsimCompact = EditorGUILayout.TextField(new GUIContent("Detector (compact XML)", $"The DD4hep description {which} simulates. Empty: $DETECTOR_PATH/$DETECTOR_CONFIG.xml, as the setup script sets them."), chosen.NpsimCompact ?? string.Empty);
            if (EditorGUI.EndChangeCheck()) Geant4Tools.KeepSettings();
            string found = npsim != null && npsim.Found ? $"{which} found: {npsim.Path} ({npsim.FoundVia})" : $"No {which} found on PATH, and none given above.";
            EditorGUILayout.HelpBox(found + $"\n\n{which} writes EDM4hep (podio) files, which the Event file section above reads. Running it from here is not wired yet. {which} simulates your experiment's DD4hep description, not the geometry as shown here: moves, turns and material changes made in Unity do not apply to it.", npsim != null && npsim.Found ? MessageType.Info : MessageType.Warning);
        }

        private static string NameOf(int code)
        {
            ParticleInfo info = EventTools.Particle(code);
            return info != null ? info.Name : code.ToString();
        }

        // How many of an event's particles one range keeps by itself.
        private static string KeptBy(Physics.Event current, QuantityRange range, Quantity quantity)
        {
            if (quantity == null || current.Particles.Count == 0) return string.Empty;
            int kept = 0, valued = 0;
            for (int i = 0; i < current.Particles.Count; i++)
            {
                double value = quantity.Evaluate(current, i);
                if (double.IsNaN(value)) continue;
                valued++;
                if (value >= range.Min && value <= range.Max) kept++;
            }
            return $"keeps {kept} of {valued}";
        }

        // Which particles are shown: switches, the kinds present, quantities kept in a range, and a
        // written selection. All of it is one EventFilter, which the track layer asks.
        internal void Filter(Physics.Event current, TrackLayer layer)
        {
            EventFilter filter = EventFilter.Current;
            bool reset = false;
            PanelStyle.Header("Filter", "Which particles are shown: by charge, stage, kind, collection, a quantity's range or a written selection. One filter, for every event, the plots too.", () =>
            {
                int passing = filter.CountPassing(current);
                PanelStyle.InlineNote(current.Particles.Count == 0 ? "" : filter.IsOpen ? $"all {current.Particles.Count:N0} particles shown" : $"{passing:N0} of {current.Particles.Count:N0} particles shown");
                using (new EditorGUI.DisabledScope(filter.IsOpen))
                    if (GUILayout.Button(new GUIContent("Show all", "Take every filter off."), EditorStyles.miniButton, GUILayout.Width(64))) reset = true;
            }, first: true);
            if (reset)
            {
                EventFilter.Current = new EventFilter();
                SceneView.RepaintAll();
                return;
            }

            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel("Charge");
                filter.Positive = GUILayout.Toggle(filter.Positive, " positive", GUILayout.Width(74));
                filter.Negative = GUILayout.Toggle(filter.Negative, " negative", GUILayout.Width(78));
                filter.Neutral = GUILayout.Toggle(filter.Neutral, " neutral");
            }
            // the stages are switched at the top of the Detectors window, with what else is drawn
            filter.PrimariesOnly = EditorGUILayout.Toggle(new GUIContent("Primaries only", "Only what the generator made: nothing produced in the detector."), filter.PrimariesOnly);
            filter.GeneratorOnlyWhereNotSimulated = EditorGUILayout.Toggle(new GUIContent("Simulation takes over", "The generator shows the initial interaction — the incoming beams and what leaves the vertex — and the simulation takes over from there: a generator particle that was simulated is drawn as Geant4 transported it, not again as the generator's ideal path. Off: both paths, the theory's beside Geant4's."), filter.GeneratorOnlyWhereNotSimulated);

            // A window of time about the impact (or a time given): what is outside is not shown, and the clock runs over it alone.
            filter.TimeWindow = EditorGUILayout.Toggle(new GUIContent("Time window", "Only what happens within a window of time is shown — particles born in it, hits made in it — and the clock runs over that window alone. For a time frame, it keeps the collision and leaves out the background around it. A scene of an experiment keeps it too (its Experiment Scene component, in the Inspector)."), filter.TimeWindow);
            if (filter.TimeWindow)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(16);
                    GUILayout.Label("±", GUILayout.ExpandWidth(false));
                    filter.TimeHalfWidth = Math.Max(0.1, EditorGUILayout.DoubleField(filter.TimeHalfWidth, GUILayout.Width(52)));
                    GUILayout.Label("ns about", GUILayout.ExpandWidth(false));
                    filter.TimeAtImpact = EditorGUILayout.Popup(filter.TimeAtImpact ? 0 : 1, new[] { "the impact", "a time" }, GUILayout.Width(92)) == 0;
                    if (filter.TimeAtImpact) GUILayout.Label(new GUIContent($"{EventFilter.ImpactTime(current):F0} ns", "This event's impact: when its simulated primaries start, else where its hits are densest."), GUILayout.ExpandWidth(false));
                    else filter.TimeCentre = EditorGUILayout.DoubleField(filter.TimeCentre, GUILayout.MinWidth(40));
                    GUILayout.FlexibleSpace();
                }

            // The kinds of particle in this event, each with a switch.
            var kinds = new SortedDictionary<int, int>();
            for (int i = 0; i < current.Particles.Count; i++)
            {
                kinds.TryGetValue(current.Particles.Pdg[i], out int n);
                kinds[current.Particles.Pdg[i]] = n + 1;
            }
            foreach (int hiddenCode in filter.HiddenPdg)
                if (!kinds.ContainsKey(hiddenCode)) kinds[hiddenCode] = 0;
            if (kinds.Count > 0)
            {
                EditorGUILayout.LabelField(new GUIContent("Particles", "The kinds in the event shown. Switch one off to hide it in every event."));
                const int perLine = 3;
                int column = 0;
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(16);
                foreach (KeyValuePair<int, int> kind in kinds)
                {
                    if (column == perLine)
                    {
                        EditorGUILayout.EndHorizontal();
                        EditorGUILayout.BeginHorizontal();
                        GUILayout.Space(16);
                        column = 0;
                    }
                    bool was = !filter.HiddenPdg.Contains(kind.Key);
                    bool now = GUILayout.Toggle(was, $" {NameOf(kind.Key)}" + (kind.Value > 1 ? $" ×{kind.Value}" : ""), GUILayout.Width(124));
                    if (now != was)
                    {
                        if (now) filter.HiddenPdg.Remove(kind.Key);
                        else filter.HiddenPdg.Add(kind.Key);
                    }
                    column++;
                }
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();
            }

            // The event's collections, grouped by the detector part their items lie in: each a switch, each
            // part a switch for all of its own and an "only". The same list as the player bar's menu.
            List<EventCollections.Group> groups = EventCollections.Groups(current, filter);
            if (groups.Count > 0)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    showCollections = EditorGUILayout.Foldout(showCollections, new GUIContent($"Collections ({filter.HiddenCollections.Count} off)",
                        "Show or hide the event's collections — one detector's hits, one algorithm's tracks — grouped by the part of the detector they lie in (found from where they are, not from their names). Hidden collections are hidden in every event, and in the plots."), true, PanelStyle.SubFoldout);
                    GUILayout.FlexibleSpace();
                    if (filter.HiddenCollections.Count > 0 && GUILayout.Button("All on", EditorStyles.miniButton, GUILayout.Width(52))) filter.HiddenCollections.Clear();
                }
                if (showCollections)
                    foreach (EventCollections.Group group in groups)
                    {
                        EditorGUI.indentLevel++;
                        // a part holding one collection of its own name is one line, not a heading over itself
                        bool single = group.Entries.Count == 1 && group.Entries[0].Name == group.Title;
                        if (single)
                        {
                            EventCollections.Entry entry = group.Entries[0];
                            using (new EditorGUILayout.HorizontalScope())
                            {
                                bool on = !filter.HiddenCollections.Contains(entry.Name);
                                bool now = EditorGUILayout.ToggleLeft(new GUIContent(EventCollections.Describe(entry), entry.Name), on);
                                if (now != on) EventCollections.Set(filter, entry.Name, now);
                                if (GUILayout.Button(new GUIContent("only", "This collection alone; every other off."), EditorStyles.miniButton, GUILayout.Width(40))) EventCollections.Only(filter, groups, group);
                            }
                            EditorGUI.indentLevel--;
                            continue;
                        }
                        bool grouped = group.Part.Length > 0 || group.Entries.Count > 1;
                        if (grouped)
                            using (new EditorGUILayout.HorizontalScope())
                            {
                                bool all = group.AllOn(filter), any = group.AnyOn(filter);
                                EditorGUI.showMixedValue = any && !all;
                                bool now = EditorGUILayout.ToggleLeft(new GUIContent(group.Title, "All of this part's collections."), all, EditorStyles.boldLabel);
                                EditorGUI.showMixedValue = false;
                                if (now != all) EventCollections.Set(filter, group, now);
                                if (GUILayout.Button(new GUIContent("only", "This part's collections alone; every other off."), EditorStyles.miniButton, GUILayout.Width(40))) EventCollections.Only(filter, groups, group);
                            }
                        if (grouped) EditorGUI.indentLevel++;
                        foreach (EventCollections.Entry entry in group.Entries)
                        {
                            bool on = !filter.HiddenCollections.Contains(entry.Name);
                            bool now = EditorGUILayout.ToggleLeft(new GUIContent(EventCollections.Describe(entry), entry.Name), on);
                            if (now != on) EventCollections.Set(filter, entry.Name, now);
                        }
                        if (grouped) EditorGUI.indentLevel--;
                        EditorGUI.indentLevel--;
                    }
            }

            // Quantities kept in a range.
            if (filter.Ranges.Count > 0)
                EditorGUILayout.LabelField(new GUIContent("Keep only particles whose", "Each line, when ticked, keeps the particles whose quantity lies between its two values; the lines all apply together. Touching a line's values ticks it. The bar spans the event's own smallest and largest values."));
            var names = new List<string>();
            foreach (Quantity quantity in Quantities.For(ItemKind.Particle)) names.Add(quantity.Name);
            string[] nameArray = names.ToArray();
            int remove = -1;
            for (int r = 0; r < filter.Ranges.Count; r++)
            {
                QuantityRange range = filter.Ranges[r];
                if (range == null) continue;
                using (new EditorGUILayout.HorizontalScope())
                {
                    range.On = GUILayout.Toggle(range.On, GUIContent.none, GUILayout.Width(16));
                    int which = Mathf.Max(0, names.IndexOf(range.Quantity));
                    int chosen = EditorGUILayout.Popup(which, nameArray, GUILayout.Width(64));
                    if (chosen != which || names[chosen] != range.Quantity)
                    {
                        range.Quantity = names[chosen];
                        Limits(current, range.Quantity, out double low, out double high);
                        range.Min = low;
                        range.Max = high;
                    }
                    Limits(current, range.Quantity, out double least, out double most);
                    least = Math.Min(least, range.Min);
                    most = Math.Max(most, range.Max);
                    // An unticked line is faded, not locked: moving its values ticks it (a locked slider looked broken).
                    Color was = GUI.color;
                    if (!range.On) GUI.color = new Color(was.r, was.g, was.b, was.a * 0.5f);
                    float min = (float)range.Min, max = (float)range.Max;
                    // Only an edit by hand counts (a change check, not a comparison of values, which
                    // drawing the window could trip and so switch lines on that nobody touched).
                    EditorGUI.BeginChangeCheck();
                    min = EditorGUILayout.FloatField(min, GUILayout.Width(52));
                    EditorGUILayout.MinMaxSlider(ref min, ref max, (float)least, (float)most, GUILayout.MinWidth(60));
                    max = EditorGUILayout.FloatField(max, GUILayout.Width(52));
                    bool edited = EditorGUI.EndChangeCheck();
                    GUI.color = was;
                    if (edited)
                    {
                        range.Min = min;
                        range.Max = max;
                        range.On = true;
                    }
                    Quantities.TryGet(ItemKind.Particle, range.Quantity, out Quantity described);
                    GUILayout.Label(described != null ? described.Unit : "", EditorStyles.miniLabel, GUILayout.Width(30));
                    GUILayout.Label(new GUIContent(range.On ? KeptBy(current, range, described) : "off", "How many of the event's particles this line keeps on its own."), EditorStyles.miniLabel, GUILayout.Width(70));
                    if (GUILayout.Button(new GUIContent("−", "Remove this line"), EditorStyles.miniButton, GUILayout.Width(20))) remove = r;
                }
            }
            if (remove >= 0) filter.Ranges.RemoveAt(remove);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(16);
                if (GUILayout.Button(new GUIContent("+ a quantity in a range", "p, pT, eta, theta, phi, E, vertex position ..."), EditorStyles.miniButton, GUILayout.Width(150)))
                {
                    Limits(current, "theta", out double low, out double high);
                    filter.Ranges.Add(new QuantityRange("theta", low, high, true));
                }
            }

            filter.Selection = EditorGUILayout.DelayedTextField(new GUIContent("Selection", "Written out, over the same quantities: pT > 0.2 && abs(eta) < 1. Functions: abs sqrt log exp sin cos atan2 min max pow ..."), filter.Selection ?? string.Empty);
            bool changed = EditorGUI.EndChangeCheck();
            if (!string.IsNullOrEmpty(filter.SelectionError))
                EditorGUILayout.HelpBox(filter.SelectionError + ". Nothing is selected by it until it reads.\nQuantities: " + string.Join(", ", nameArray), MessageType.Warning);
            if (changed)
            {
                EventFilter.NotifyChanged();
                // the scene's own time window follows (its Experiment Scene component, in the Inspector)
                ExperimentScene scene = ExperimentScene.OfActiveScene();
                if (scene != null && (scene.TimeWindow != filter.TimeWindow || scene.TimeWindowNs != filter.TimeHalfWidth))
                {
                    Undo.RecordObject(scene, "Time window");
                    scene.TimeWindow = filter.TimeWindow;
                    scene.TimeWindowNs = filter.TimeHalfWidth;
                    EditorUtility.SetDirty(scene);
                }
                SceneView.RepaintAll();
            }
            if (layer != null)
                PanelStyle.Note($"{layer.Tracks} tracks, {layer.Points:N0} points drawn" + (layer.Filtered > 0 ? $"; {layer.Filtered} filtered out" : "") +
                                (layer.Hidden > 0 ? $"; {layer.Hidden} hidden by the style" : "") + $"; {current.TimeMin:F2} to {current.TimeMax:F2} ns");
        }

        // The span a quantity has in the event shown, with a little room: what a range slider runs over.
        private static void Limits(Physics.Event current, string name, out double low, out double high)
        {
            low = double.PositiveInfinity;
            high = double.NegativeInfinity;
            if (Quantities.TryGet(ItemKind.Particle, name, out Quantity quantity))
                for (int i = 0; i < current.Particles.Count; i++)
                {
                    double value = quantity.Evaluate(current, i);
                    if (double.IsNaN(value) || double.IsInfinity(value)) continue;
                    low = Math.Min(low, value);
                    high = Math.Max(high, value);
                }
            if (low > high)
            {
                low = 0;
                high = 1;
            }
            double room = Math.Max(0.05 * (high - low), 1e-3 * Math.Max(Math.Abs(low), Math.Abs(high)));
            if (room <= 0) room = 0.5;
            // A quantity that cannot be negative starts its slider at zero.
            low = low >= 0 ? Math.Max(0, low - room) : low - room;
            high += room;
        }

        // ---- the style table as a file: an asset of the project, or JSON to share outside it ----------
        [SerializeField] private ParticleStyleAsset styleAsset;
        private string styleStatus;

        private void StyleFiles()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                styleAsset = (ParticleStyleAsset)EditorGUILayout.ObjectField(new GUIContent("Asset", "A particle style kept as an asset of the project (Create > ROOT > Particle style, or Save as asset). Use: the table in use becomes a copy of it. Save: the table in use is written into it."), styleAsset, typeof(ParticleStyleAsset), false);
                using (new EditorGUI.DisabledScope(styleAsset == null))
                {
                    if (GUILayout.Button(new GUIContent("Use", "The table in use becomes a copy of the asset's."), EditorStyles.miniButtonLeft, GUILayout.Width(40)))
                    {
                        ParticleStyleTable.Current = styleAsset.Table.Copy();
                        styleStatus = $"Using {styleAsset.name} ({styleAsset.Table.Rules.Count} rules).";
                    }
                    if (GUILayout.Button(new GUIContent("Save", "Writes the table in use into the asset."), EditorStyles.miniButtonRight, GUILayout.Width(44)))
                    {
                        Undo.RecordObject(styleAsset, "Save particle style");
                        styleAsset.Table = ParticleStyleTable.Current.Copy();
                        EditorUtility.SetDirty(styleAsset);
                        AssetDatabase.SaveAssetIfDirty(styleAsset);
                        styleStatus = $"Saved into {AssetDatabase.GetAssetPath(styleAsset)}.";
                    }
                }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Save as asset…", "The table in use as a new asset of the project."), EditorStyles.miniButtonLeft, GUILayout.ExpandWidth(false)))
                {
                    string path = EditorUtility.SaveFilePanelInProject("Particle style", ParticleStyleTable.Current.Name, "asset", "Where to keep the particle style");
                    if (!string.IsNullOrEmpty(path))
                    {
                        var made = CreateInstance<ParticleStyleAsset>();
                        made.Table = ParticleStyleTable.Current.Copy();
                        AssetDatabase.CreateAsset(made, path);
                        AssetDatabase.SaveAssets();
                        styleAsset = made;
                        styleStatus = "Saved as " + path + ".";
                    }
                    GUIUtility.ExitGUI();
                }
                if (GUILayout.Button(new GUIContent("Export JSON…", "The table in use as a JSON file, to share outside Unity."), EditorStyles.miniButtonMid, GUILayout.ExpandWidth(false)))
                {
                    string path = EditorUtility.SaveFilePanel("Particle style as JSON", "", ParticleStyleTable.Current.Name + ".json", "json");
                    if (!string.IsNullOrEmpty(path)) { System.IO.File.WriteAllText(path, JsonUtility.ToJson(ParticleStyleTable.Current, true)); styleStatus = "Written to " + path + "."; }
                    GUIUtility.ExitGUI();
                }
                if (GUILayout.Button(new GUIContent("Import JSON…", "A table written by Export JSON becomes the table in use."), EditorStyles.miniButtonRight, GUILayout.ExpandWidth(false)))
                {
                    string path = EditorUtility.OpenFilePanel("Particle style (JSON)", "", "json");
                    if (!string.IsNullOrEmpty(path))
                    {
                        try
                        {
                            var read = JsonUtility.FromJson<ParticleStyleTable>(System.IO.File.ReadAllText(path));
                            if (read == null || read.Rules == null) styleStatus = "Not a particle style: " + path;
                            else { ParticleStyleTable.Current = read; styleStatus = $"Read {read.Rules.Count} rules from {path}."; }
                        }
                        catch (System.Exception e) { styleStatus = "Could not be read: " + e.Message; }
                    }
                    GUIUtility.ExitGUI();
                }
            }
            if (!string.IsNullOrEmpty(styleStatus)) PanelStyle.Note(styleStatus);
        }

        // ---- the rules: the first that matches a particle draws it -------------------------------
        private static readonly HashSet<StyleRule> openRules = new HashSet<StyleRule>();

        private static void RuleEditor(ParticleStyleTable table)
        {
            PanelStyle.Header("Rules", "In order: the first rule that matches a particle draws it; what none matches is drawn by the last line. Open a rule to say what it matches.");
            int move = -1, by = 0, remove = -1, duplicate = -1;
            for (int i = 0; i < table.Rules.Count; i++)
            {
                StyleRule rule = table.Rules[i];
                if (rule == null) continue;
                using (new EditorGUILayout.HorizontalScope())
                {
                    bool open = openRules.Contains(rule);
                    bool now = EditorGUILayout.Foldout(open, GUIContent.none, true, PanelStyle.SubFoldout);
                    if (now != open) { if (now) openRules.Add(rule); else openRules.Remove(rule); }
                    RuleLook(rule, Describe(rule));
                }
                if (!openRules.Contains(rule)) continue;
                // opened: its order and copies first (on the line itself they ran off a narrow window), then what it matches
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(30);
                    using (new EditorGUI.DisabledScope(i == 0))
                        if (GUILayout.Button(new GUIContent("▲ earlier", "Matched before the rules below it."), EditorStyles.miniButtonLeft, GUILayout.ExpandWidth(false))) { move = i; by = -1; }
                    using (new EditorGUI.DisabledScope(i == table.Rules.Count - 1))
                        if (GUILayout.Button(new GUIContent("▼ later"), EditorStyles.miniButtonMid, GUILayout.ExpandWidth(false))) { move = i; by = 1; }
                    if (GUILayout.Button(new GUIContent("Copy", "A copy, just after it."), EditorStyles.miniButtonMid, GUILayout.ExpandWidth(false))) duplicate = i;
                    if (GUILayout.Button(new GUIContent("Remove", "Remove this rule."), EditorStyles.miniButtonRight, GUILayout.ExpandWidth(false))) remove = i;
                }
                RuleMatch(rule);
            }
            RuleLook(table.Default, "everything else");
            if (GUILayout.Button(new GUIContent("+ rule", "A new rule at the end (before \"everything else\"): matches every particle until told otherwise."), EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
            {
                var made = new StyleRule { Name = "rule " + (table.Rules.Count + 1), Colour = Color.white, Width = 2f };
                table.Rules.Add(made);
                openRules.Add(made);
                GUI.changed = true;
            }
            if (move >= 0 && move + by >= 0 && move + by < table.Rules.Count)
            {
                StyleRule moving = table.Rules[move];
                table.Rules.RemoveAt(move);
                table.Rules.Insert(move + by, moving);
                GUI.changed = true;
            }
            if (duplicate >= 0)
            {
                StyleRule copy = JsonUtility.FromJson<StyleRule>(JsonUtility.ToJson(table.Rules[duplicate]));
                copy.Name += " (copy)";
                table.Rules.Insert(duplicate + 1, copy);
                GUI.changed = true;
            }
            if (remove >= 0)
            {
                openRules.Remove(table.Rules[remove]);
                table.Rules.RemoveAt(remove);
                GUI.changed = true;
            }
        }

        // What a rule matches, in a few words.
        private static string Describe(StyleRule rule)
        {
            var parts = new List<string>();
            if (rule.Pdg != 0) parts.Add(NameOf(rule.Pdg));
            if (rule.Charge != ChargeSign.Any) parts.Add(rule.Charge.ToString().ToLowerInvariant());
            if (rule.OneStage) parts.Add(rule.Stage.ToString().ToLowerInvariant());
            if (rule.Origin != ParticleOrigin.Any) parts.Add(rule.Origin == ParticleOrigin.Primary ? "primaries" : "secondaries");
            if (rule.MinP > 0 || rule.MaxP > 0) parts.Add(rule.MaxP > 0 ? $"p {rule.MinP:G3}–{rule.MaxP:G3} GeV" : $"p ≥ {rule.MinP:G3} GeV");
            return rule.Name + (parts.Count > 0 ? "  (" + string.Join(", ", parts) + ")" : "  (every particle)");
        }

        // What a rule matches, opened under its line.
        private static void RuleMatch(StyleRule rule)
        {
            EditorGUI.indentLevel++;
            rule.Name = EditorGUILayout.TextField("Name", rule.Name);
            using (new EditorGUILayout.HorizontalScope())
            {
                string typed = EditorGUILayout.DelayedTextField(new GUIContent("Particle", "A PDG code (211, −11, 1000020040) or a name as ROOT's particle table has it (pi+, e-, proton, gamma); 0 or empty: any."), rule.Pdg == 0 ? "" : rule.Pdg.ToString());
                int code = rule.Pdg;
                if (string.IsNullOrWhiteSpace(typed)) code = 0;
                else if (!int.TryParse(typed.Trim(), out code))
                {
                    code = rule.Pdg;
                    foreach (ParticleInfo info in EventTools.Particles) if (string.Equals(info.Name, typed.Trim(), System.StringComparison.OrdinalIgnoreCase)) { code = info.Pdg; break; }
                }
                rule.Pdg = code;
                GUILayout.Label(rule.Pdg == 0 ? "any" : NameOf(rule.Pdg), EditorStyles.miniLabel, GUILayout.Width(90));
            }
            rule.Charge = (ChargeSign)EditorGUILayout.EnumPopup(new GUIContent("Charge"), rule.Charge);
            int stage = rule.OneStage ? 1 + (int)rule.Stage : 0;
            stage = EditorGUILayout.Popup(new GUIContent("Stage"), stage, new[] { "any", "Generator", "Simulation", "Reconstruction" });
            rule.OneStage = stage > 0;
            if (stage > 0) rule.Stage = (Stage)(stage - 1);
            rule.Origin = (ParticleOrigin)EditorGUILayout.EnumPopup(new GUIContent("Origin", "Primaries: no parent in the event (what the generator or the gun made). Secondaries: made by another particle."), rule.Origin);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(new GUIContent("Momentum (GeV)", "At the vertex: from, below; 0 for no limit."));
                rule.MinP = System.Math.Max(0, EditorGUILayout.DoubleField(rule.MinP));
                rule.MaxP = System.Math.Max(0, EditorGUILayout.DoubleField(rule.MaxP));
            }
            EditorGUI.indentLevel--;
            EditorGUILayout.Space(2);
        }

        // One rule's look on one line: shown, what it is, colour, width, ROOT line style.
        private static void RuleLook(StyleRule rule, string label)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                rule.Visible = EditorGUILayout.Toggle(rule.Visible, GUILayout.Width(16));
                EditorGUILayout.LabelField(new GUIContent(label, label), GUILayout.MinWidth(60));
                rule.Colour = EditorGUILayout.ColorField(GUIContent.none, rule.Colour, false, false, false, GUILayout.Width(44));
                rule.Width = EditorGUILayout.Slider(rule.Width, 0.5f, 8f, GUILayout.MinWidth(90));
                GUILayout.Label("px", GUILayout.Width(16));
                rule.LineStyle = EditorGUILayout.IntPopup(rule.LineStyle, StyleNames, StyleValues, GUILayout.Width(96));
            }
        }

        private static readonly int[] StyleValues = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };
        private static string[] StyleNames
        {
            get
            {
                var names = new string[10];
                for (int i = 0; i < 10; i++)
                {
                    IReadOnlyList<float> pattern = RootLineStyles.Pattern(i + 1);
                    names[i] = pattern.Count == 0 ? $"{i + 1}  solid" : $"{i + 1}  {string.Join(" ", pattern)}";
                }
                return names;
            }
        }

        // ---- Fire: generation, simulation, reconstruction ------------------------------------------

        [SerializeField] private int generateFrom; // 0: the particle gun; 1: the generator particles of the event file
        [SerializeField] private long generationEntry;
        private static readonly Color Lit = new Color(0.45f, 1.1f, 0.6f);

        internal void FireSection()
        {
            PanelStyle.Header("Generation", "Fire: generation, then simulation (Geant4) in the geometry and field shown. What each step did is listed under the button, with its log. Reconstruction is an experiment's own: it is read from event files, not run here.");
            generateFrom = EditorGUILayout.Popup(new GUIContent("From", "What Fire generates from: the particle gun as set above, or the generator particles of the event file chosen above, entry after entry (its simulation and reconstruction are left out: they are made again)."), generateFrom, new[] { "Particle gun", "Event file" });
            if (generateFrom == 1)
            {
                EditorGUILayout.LabelField("File", string.IsNullOrEmpty(PodioTools.File) ? "none chosen (Event file, above)" : System.IO.Path.GetFileName(PodioTools.File));
                generationEntry = Math.Max(0, EditorGUILayout.LongField(new GUIContent("Next entry", "The entry Fire takes next; it moves on by the events fired."), generationEntry));
            }
            events = EditorGUILayout.IntSlider(new GUIContent("Events per Fire", "How many events one Fire makes: each is kept and can be played again."), events, 1, 50);
            bool busy = FireRun.Running || Geant4Tools.Running || PodioTools.Reading;
            using (new EditorGUILayout.HorizontalScope())
            {
                bool can = generateFrom == 1 ? !string.IsNullOrEmpty(PodioTools.File) : EventTools.Particle(pdg) != null;
                using (new EditorGUI.DisabledScope(busy || !can))
                    if (GUILayout.Button(new GUIContent(events > 1 ? $"Fire {events}" : "Fire", "Generate, then simulate in the geometry and field shown: the steps and their logs below."), GUILayout.Width(90))) Fire();
                if (generateFrom == 0)
                    using (new EditorGUI.DisabledScope(busy || EventTools.Particles.Count == 0))
                        if (GUILayout.Button(new GUIContent("One of each", "One of each common particle, fanned in azimuth at this momentum and polar angle; then simulated as Fire is."), GUILayout.ExpandWidth(false)))
                            FireRun.Start("One of each", () => Collect(FireOneOfEach, replaceOnFire));
                replaceOnFire = GUILayout.Toggle(replaceOnFire, new GUIContent("Replace", "On: the events a Fire makes take the place of those kept (forgotten once the new ones are there). Off: they are added after them."), GUILayout.ExpandWidth(false));
                GUILayout.FlexibleSpace();
            }
            FireLog();
        }

        /// <summary>Fire's label as the Physics page has it ("Fire", "Fire 5"): for the Physics overlay.</summary>
        internal string FireLabel => events > 1 ? $"Fire {events}" : "Fire";

        /// <summary>Whether Fire has something to generate from: the gun's particle, or an event file.</summary>
        internal bool CanFire => generateFrom == 1 ? !string.IsNullOrEmpty(PodioTools.File) : EventTools.Particle(pdg) != null;

        /// <summary>Fire as the Physics page's button does, from its settings (the Physics overlay's Fire).</summary>
        internal void FireNow()
        {
            if (FireRun.Running || Geant4Tools.Running || PodioTools.Reading || !CanFire) return;
            Fire();
        }

        private void Fire()
        {
            if (generateFrom == 1)
            {
                long from = generationEntry;
                int n = events;
                string file = System.IO.Path.GetFileName(PodioTools.File);
                FireRun.Start(n > 1 ? $"{file}, entries {from}–{from + n - 1}" : $"{file}, entry {from}", () =>
                {
                    List<Physics.Event> made = PodioTools.ReadGeneration(from, n, out string problem);
                    if (made != null && made.Count > 0)
                    {
                        if (replaceOnFire) EventPlayer.Clear();
                        int at = EventPlayer.Events.Count;
                        foreach (Physics.Event one in made) EventPlayer.Add(one);
                        EventTools.LayerOnDetector();
                        EventTools.HitsOnDetector();
                        EventPlayer.Show(at);
                        EventTools.Play();
                        generationEntry = from + n;
                    }
                    return (made, problem);
                });
                return;
            }
            ParticleInfo info = EventTools.Particle(pdg);
            string what = $"Particle gun, {(count > 1 ? count + " × " : "")}{info?.Name ?? pdg.ToString()} at {momentum:G3} GeV/c";
            FireRun.Start(what, () => Collect(FireGun, replaceOnFire));
        }

        // The events a firing added to the player.
        // (<paramref name="inPlace"/>: those kept before are forgotten once the new ones are there.)
        private static (List<Physics.Event> Made, string Problem) Collect(Action fire, bool inPlace = false)
        {
            var before = new HashSet<Physics.Event>(EventPlayer.Events);
            fire();
            var made = new List<Physics.Event>();
            foreach (Physics.Event one in EventPlayer.Events)
                if (!before.Contains(one)) made.Add(one);
            if (inPlace && made.Count > 0) EventPlayer.Remove(before);
            return (made, made.Count == 0 ? "The gun made no event." : null);
        }

        private static readonly HashSet<string> logsClosed = new HashSet<string>();
        private static Vector2[] logScrolls = new Vector2[3];

        // What the last Fire did, step by step, each in its stage's colour: what came of it and its log.
        private static void FireLog()
        {
            if (FireRun.Generation.State == FireRun.State.Idle) return;
            EditorGUILayout.Space(4);
            for (int k = 0; k < FireRun.Steps.Count; k++)
            {
                FireRun.Step step = FireRun.Steps[k];
                Color colour = PlotCard.StageColour(step.Stage);
                string mark, state;
                switch (step.State)
                {
                    case FireRun.State.Running: mark = "…"; state = "running"; break;
                    case FireRun.State.Done: mark = "✓"; state = "done"; break;
                    case FireRun.State.Failed: mark = "✗"; state = "failed"; break;
                    case FireRun.State.Skipped: mark = "–"; state = "not run"; break;
                    default: mark = "·"; state = "waiting"; break;
                }
                Rect box = EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                if (UnityEngine.Event.current.type == EventType.Repaint)
                {
                    EditorGUI.DrawRect(box, new Color(colour.r, colour.g, colour.b, step.Stage == Stage.Reconstruction ? 0.16f : 0.08f));
                    EditorGUI.DrawRect(new Rect(box.x, box.y, 3f, box.height), colour);
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(4);
                    var title = new GUIStyle(EditorStyles.boldLabel) { normal = { textColor = Color.Lerp(colour, Color.white, EditorGUIUtility.isProSkin ? 0.45f : 0f) } };
                    GUILayout.Label($"{mark}  {step.Name}", title, GUILayout.ExpandWidth(false));
                    GUILayout.Label(state + (step.Seconds > 0.05 ? $", {step.Seconds:F1} s" : ""), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                    GUILayout.FlexibleSpace();
                }
                if (!string.IsNullOrEmpty(step.Summary))
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Space(8);
                        GUILayout.Label(step.Summary, EditorStyles.wordWrappedMiniLabel);
                    }
                if (!string.IsNullOrEmpty(step.Log))
                {
                    bool open = !logsClosed.Contains(step.Name);
                    bool now = EditorGUILayout.Foldout(open, "Log", true, PanelStyle.SubFoldout);
                    if (now != open) { if (now) logsClosed.Remove(step.Name); else logsClosed.Add(step.Name); }
                    if (now)
                    {
                        var text = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true, richText = false };
                        float width = EditorGUIUtility.currentViewWidth - 60f;
                        float tall = text.CalcHeight(new GUIContent(step.Log), width);
                        logScrolls[k] = EditorGUILayout.BeginScrollView(logScrolls[k], GUILayout.Height(Mathf.Min(tall + 6f, 180f)));
                        EditorGUILayout.SelectableLabel(step.Log, text, GUILayout.Height(tall), GUILayout.Width(width));
                        EditorGUILayout.EndScrollView();
                    }
                }
                EditorGUILayout.EndVertical();
            }
            if (FireRun.Running) EditorWindow.focusedWindow?.Repaint();
        }

        // Attract mode: the events kept played at random, each in a few seconds; its switch and pace here.
        private void FireGun()
        {
            // (with the simulation's seed at 0, random: the spread is drawn afresh too)
            var random = Geant4Tools.Settings.Seed == 0 ? new System.Random() : new System.Random(seed++);
            var vertex = new Vec3(vertexCm.x, vertexCm.y, vertexCm.z);
            int first = EventPlayer.Events.Count;
            for (int n = 0; n < events; n++)
            {
                var shots = new List<Shot>();
                // Every particle, a single one too, is spread about where it is aimed (not at all with a spread of 0).
                bool spreading = spread > 0f;
                for (int i = 0; i < count; i++)
                {
                    double dTheta = spreading ? (random.NextDouble() * 2 - 1) * spread : 0;
                    double dPhi = spreading ? (random.NextDouble() * 2 - 1) * spread : 0;
                    shots.Add(EventTools.ShotOf(pdg, momentum, Mathf.Clamp((float)(theta + dTheta), 0.5f, 179.5f), phi + dPhi, vertex));
                }
                EventTools.Fire(shots, Field, false);
            }
            // Several were made: begin with the first of them.
            if (events > 1) EventPlayer.Show(Mathf.Min(first, EventPlayer.Events.Count - 1));
            EventTools.Play();
        }

        private void FireOneOfEach()
        {
            var shots = new List<Shot>();
            var vertex = new Vec3(vertexCm.x, vertexCm.y, vertexCm.z);
            int n = 0;
            foreach (int code in Common)
                if (EventTools.Particle(code) != null) n++;
            int k = 0;
            foreach (int code in Common)
            {
                if (EventTools.Particle(code) == null) continue;
                shots.Add(EventTools.ShotOf(code, momentum, theta, -180.0 + 360.0 * k / n, vertex));
                k++;
            }
            EventTools.Fire(shots, Field);
        }

        // ---- a Geant4 vis.mac, read into the style and the filter ----------------------------------

        [SerializeField] private string macroReport = string.Empty;
        [SerializeField] private Vector2 macroScroll;
        [SerializeField] private bool macroOpen;

        private void MacroImport()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Read a Geant4 vis.mac…", "Its trajectory models become the particle style, its trajectory filters the filter — read against the commands of the Geant4 in use. Every line about trajectories is reported: mapped, approximated, rejected, or of no effect."), GUILayout.Width(190)))
                {
                    string path = EditorUtility.OpenFilePanel("A Geant4 macro", string.Empty, "mac");
                    if (!string.IsNullOrEmpty(path)) macroReport = ReadMacro(path);
                    macroOpen = true;
                }
                if (macroReport.Length > 0) macroOpen = EditorGUILayout.Foldout(macroOpen, "what was read", true);
            }
            if (macroOpen && macroReport.Length > 0)
            {
                macroScroll = EditorGUILayout.BeginScrollView(macroScroll, GUILayout.MaxHeight(220));
                EditorGUILayout.SelectableLabel(macroReport, EditorStyles.wordWrappedMiniLabel, GUILayout.MinHeight(EditorStyles.wordWrappedMiniLabel.CalcHeight(new GUIContent(macroReport), 400)));
                EditorGUILayout.EndScrollView();
            }
        }

        /// <summary>Reads a macro into the style and the filter in use; returns the report.</summary>
        public static string ReadMacro(string path)
        {
            Geant4Vocabulary vocabulary = Geant4Vocabulary.Current(out string problem);
            if (vocabulary == null) return problem;
            G4MacroImporter.Result result = G4MacroImporter.Import(System.IO.File.ReadAllText(path), vocabulary);
            if (result.Style != null) ParticleStyleTable.Current = result.Style;
            if (result.Filter != null) EventFilter.Current = result.Filter;
            var report = new System.Text.StringBuilder();
            report.AppendLine(System.IO.Path.GetFileName(path) + ": " + result.Summary + ".");
            report.AppendLine(result.Style != null ? "The style is now " + result.Style.Name + "." : "It makes no trajectory model: the style is as it was.");
            if (result.Filter != null) report.AppendLine("The filter is now the macro's" + (string.IsNullOrEmpty(result.Filter.Selection) ? "." : ": " + result.Filter.Selection));
            foreach (G4MacroImporter.Line line in result.Lines)
                if (line.Outcome != G4MacroImporter.Outcome.Aside) report.AppendLine(line.ToString());
            SceneView.RepaintAll();
            return report.ToString();
        }
    }
}