using System.Collections.Generic;
using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;
using UnityEngine.UIElements;

namespace RootView.EditorTools
{
    /// <summary>
    /// The ROOT Viewer's Display section in the Scene view: which stages of the event are drawn, what
    /// of it is shown, the magnetic field, the outreach look and attract mode.
    /// </summary>
    // Opened from the ROOT band (RootBand): no longer an overlay of its own.
    public sealed class DisplayOverlay : Overlay
    {
        public const float WidestPx = 520f;

        private static readonly string[] StageNames = { "Generator", "Simulation", "Reconstruction" };
        private static readonly string[] StageTips =
        {
            "Generator: the event as the generator made it — its final-state particles (and the beams).",
            "Simulation: what Geant4 (RootView's run, or the experiment's own) made of it — the particles in the detector and the hits they left.",
            "Reconstruction: what the experiment's reconstruction found — its hits, clusters and particles.",
        };

        /// <summary>A stage's switch pressed: for the public (outreach on) one picture at a time — the reconstruction alone, or the generator and simulation — otherwise each stage its own.</summary>
        public static void ToggleStage(Stage stage)
        {
            EventFilter f = EventFilter.Current;
            OutreachDisplay display = OutreachTools.Current;
            bool forPublic = display != null && display.On;
            if (forPublic && stage == Stage.Reconstruction)
            {
                if (f.Reconstruction) f.Reconstruction = false;
                else f.ShowOnly(stage);
            }
            else if (forPublic)
            {
                if (f.Reconstruction) { f.Reconstruction = false; f.Generator = f.Simulation = false; }
                if (stage == Stage.Generator) f.Generator = !f.Generator; else f.Simulation = !f.Simulation;
            }
            else if (stage == Stage.Generator) f.Generator = !f.Generator;
            else if (stage == Stage.Simulation) f.Simulation = !f.Simulation;
            else f.Reconstruction = !f.Reconstruction;
            EventFilter.NotifyChanged();
        }

        public override VisualElement CreatePanelContent()
        {
            VisualElement root = OverlayRows.Root(this, WidestPx, out VisualElement controls, out Label nothing, "Nothing to draw yet: open a geometry or show an event (Window > ROOT > Viewer).");
            var rows = new OverlayRows(controls);

            // the event's stages
            // The sections of the ROOT Viewer's Display: Event, Field, Outreach.
            VisualElement stagesRow = rows.Row("Event", "The event drawn: its stages, and what of it and of the detector is shown.");
            OverlayRows.SubWord(stagesRow, "stages", "Which stages of the event are drawn.");
            var stageButtons = new Button[3];
            for (int k = 0; k < 3; k++)
            {
                Stage mine = (Stage)k;
                stageButtons[k] = OverlayRows.Pill(stagesRow, StageNames[k], StageTips[k], () => ToggleStage(mine));
            }

            // what of it is shown
            VisualElement showRow = rows.SubRow("show", "What of the event and the detector is drawn.");
            Button tracks = OverlayRows.Pill(showRow, "Tracks", "Draw the tracks, the incoming beams among them.", () => EventDrawing.ShowTracks = !EventDrawing.ShowTracks);
            Button hits = OverlayRows.Pill(showRow, "Hits", "Draw the hits. (Calorimeter towers are the outreach look's.)", () => EventDrawing.ShowHits = !EventDrawing.ShowHits);
            Button passive = OverlayRows.Pill(showRow, "Passive", "Hits in passive material: parts that hold no sensitive detector (magnets, beam pipe, supports). Off: only hits in parts that measure.", () => EventDrawing.PassiveMaterial = !EventDrawing.PassiveMaterial);
            Button outside = OverlayRows.Pill(showRow, "Outside", "What a simulation follows beyond the detector, and the energy left in the air round it. Off: tracks end at the detector's box, hits in no part are left out.", () => EventDrawing.OutsideDetector = !EventDrawing.OutsideDetector);
            Button smooth = OverlayRows.Pill(showRow, "Smooth edges", "Anti-aliasing of the Scene view's picture (FXAA): no stairs on edges, no shimmer of fine detail as one zooms.", () => EdgeSmoothingPreference.On = !EdgeSmoothingPreference.On);
            var collections = OverlayRows.Pill(showRow, "Collections ▾", "Show or hide the event's collections, grouped by the part of the detector they lie in.", () => CollectionMenu.Of(EventQueue.Current, EventFilter.Current).ShowAsContext());
            var tailLabel = new Label("Tail") { tooltip = "Only the last part of each track is drawn, fading behind its particle: this fraction of the event. 0: the whole track stays.", style = { unityTextAlign = TextAnchor.MiddleLeft } };
            showRow.Add(tailLabel);
            var tail = new Slider(0f, 1f) { tooltip = tailLabel.tooltip, style = { width = 70 } };
            tail.RegisterValueChangedCallback(e =>
            {
                TrackLayer layer = EventTools.LayerOnDetector();
                if (layer != null) layer.Tail = e.newValue;
                SceneView.RepaintAll();
            });
            showRow.Add(tail);

            // the magnetic field drawn
            // What is drawn of it in one place, as the ROOT window's Field line has it: shown, isolines, their values, haze.
            VisualElement fieldRow = rows.Row("Field", "The magnetic field drawn in the scene: its isolines, their values, its haze. Which field it is, and the magnets: the Detector panel's Magnet section.");
            OverlayRows.StartsSection(fieldRow);
            // a word of its own, as the Event lines have: the pills start where theirs do
            OverlayRows.SubWord(fieldRow, "drawn", "What of the magnetic field is drawn.");
            Button fieldShown = OverlayRows.Pill(fieldRow, "Shown", "Draw the magnetic field.", () => { FieldTools.Settings.Show = !FieldTools.Settings.Show; FieldTools.ApplyLook(); });
            // One switch for every isoline of the field: the map's (the solenoid's) and the magnets' own, at one step.
            Button isolines = OverlayRows.Pill(fieldRow, "Isolines", "Lines of equal |B|: the field map's on its slice, and each magnet's on its own planes (none in a dipole's even field, rings in a quadrupole's), all at one step.", () =>
            {
                FieldTools.Settings.Isolines = !FieldTools.Settings.Isolines;
                FieldTools.ApplyLook();
            });
            Button isoValues = OverlayRows.Pill(fieldRow, "Values", "Each isoline's value (\"0.75 T\") written beside it.", () => { FieldTools.Settings.IsoLabels = !FieldTools.Settings.IsoLabels; FieldTools.ApplyLook(); });
            Button haze = OverlayRows.Pill(fieldRow, "Haze", "A faint volume, brighter where the field is stronger.", () =>
            {
                ToolchainSettings.SavedField f = FieldTools.Settings;
                f.Look = f.Look != (int)FieldLook.Isolines ? (int)FieldLook.Isolines : (int)FieldLook.Both;
                FieldTools.ApplyLook();
            });
            VisualElement isolineRow = rows.SubRow("isolines", "Tesla between one isoline and the next.");
            var every = new Label("every") { tooltip = "Tesla between one isoline and the next.", style = { unityTextAlign = TextAnchor.MiddleLeft, marginLeft = 4 } };
            isolineRow.Add(every);
            var step = new FloatField { tooltip = "Tesla between one isoline and the next.", isDelayed = true, style = { width = 52 } };
            step.RegisterValueChangedCallback(e => { if (e.newValue > 0) { FieldTools.Settings.IsoStep = e.newValue; FieldTools.ApplyLook(); } });
            isolineRow.Add(step);
            var tesla = new Label("T") { style = { unityTextAlign = TextAnchor.MiddleLeft } };
            isolineRow.Add(tesla);

            // the public's picture
            VisualElement outreachRow = rows.Row("Outreach", "The events as experiments show them to the public: the detector as glass, tracks in one colour, towers, cones, a logo and a caption. Attract mode plays the events in it by themselves.");
            OverlayRows.StartsSection(outreachRow);
            OverlayRows.SubWord(outreachRow, "look", "The outreach look, and what it adds: towers, cones, attract mode.");
            void LookChanged(System.Action<OutreachLook> change)
            {
                OutreachDisplay shown = OutreachTools.Current;
                if (shown == null) return;
                change(shown.Look);
                OutreachTools.Changed(shown);
            }
            Button outreach = OverlayRows.Pill(outreachRow, "On", "Show the events as experiments show them to the public.", () => { OutreachDisplay d = OutreachTools.Current; OutreachTools.Switch(!(d != null && d.On)); });
            Button towers = OverlayRows.Pill(outreachRow, "Towers", "Calorimeter towers: the calorimeters' hits summed in cells of η and φ, pointing away from the vertex, as long as their energy.", () => LookChanged(l => l.Towers = !l.Towers));
            Button cones = OverlayRows.Pill(outreachRow, "Cones", "Jet cones from a simple cone finder on the stage shown — a picture, not an analysis.", () => LookChanged(l => l.Jets = !l.Jets));
            Button attract = OverlayRows.Pill(outreachRow, "Attract", "Attract mode: the simulated events one after another in a random order, in the outreach look. A pause, End or a choice of what happens at the end ends it.", () => AttractMode.Switch(!AttractMode.On));

            rows.EvenSpacing();

            root.schedule.Execute(() =>
            {
                OverlayRows.Fit(this, root, WidestPx);
                Physics.Event current = EventQueue.Current;
                bool anything = !current.IsEmpty || DetectorRenderer.All.Count > 0;
                nothing.style.display = anything ? DisplayStyle.None : DisplayStyle.Flex;
                controls.style.display = anything ? DisplayStyle.Flex : DisplayStyle.None;
                if (!anything) return;

                EventFilter f = EventFilter.Current;
                bool[] on = { f.Generator, f.Simulation, f.Reconstruction };
                for (int k = 0; k < 3; k++)
                {
                    var stage = (Stage)k;
                    int items = current.Count(ItemKind.Particle, stage) + current.Count(ItemKind.Hit, stage) + current.Count(ItemKind.Cluster, stage) + current.Count(ItemKind.Track, stage);
                    OverlayRows.Light(stageButtons[k], on[k], items > 0);
                    stageButtons[k].tooltip = StageTips[k] + (items > 0 ? (on[k] ? " Shown: click to hide." : " Hidden: click to show.") : " The event shown has none.");
                }
                OverlayRows.Light(tracks, EventDrawing.ShowTracks);
                OverlayRows.Light(hits, EventDrawing.ShowHits);
                OverlayRows.Light(passive, EventDrawing.PassiveMaterial);
                OverlayRows.Light(outside, EventDrawing.OutsideDetector);
                OverlayRows.Light(smooth, EdgeSmoothingPreference.On);
                int off = f.HiddenCollections.Count;
                collections.text = off == 0 ? "Collections ▾" : $"Collections ({off} off) ▾";
                TrackLayer layer = null;
                foreach (TrackLayer one in TrackLayer.All) if (one != null) layer = one;
                tail.SetEnabled(layer != null);
                if (layer != null) tail.SetValueWithoutNotify(layer.Tail);

                ToolchainSettings.SavedField field = FieldTools.Settings;
                bool any = field.Source != FieldSource.None;
                bool drawn = any && field.Show;
                OverlayRows.Light(fieldShown, drawn, any);
                OverlayRows.Light(isolines, drawn && field.Isolines, drawn);
                OverlayRows.Light(isoValues, drawn && field.Isolines && field.IsoLabels, drawn && field.Isolines);
                OverlayRows.Light(haze, drawn && field.Look != (int)FieldLook.Isolines, drawn);
                // the step stays in its place, usable only with the isolines shown: the line does not jump
                bool stepShown = drawn && field.Isolines;
                every.SetEnabled(stepShown);
                step.SetEnabled(stepShown);
                tesla.SetEnabled(stepShown);
                if (step.focusController?.focusedElement != step) step.SetValueWithoutNotify(field.IsoStep);

                OutreachDisplay display = OutreachTools.Current;
                bool showing = display != null && display.On;
                OutreachLayer energy = display != null ? display.GetComponent<OutreachLayer>() : null;
                OverlayRows.Light(outreach, showing, display != null);
                OverlayRows.Light(towers, showing && display.Look.Towers, showing);
                OverlayRows.Light(cones, showing && display.Look.Jets, showing);
                towers.text = showing && display.Look.Towers && energy != null ? $"Towers ({energy.Towers})" : "Towers";
                cones.text = showing && display.Look.Jets && energy != null ? $"Cones ({energy.Jets})" : "Cones";
                OverlayRows.Light(attract, AttractMode.On, EventPlayer.Events.Count > 0);
                // for the public one stage at a time, whenever outreach is on
                if (showing && f.KeepOneStage(current)) { EventFilter.NotifyChanged(); SceneView.RepaintAll(); }
            }).Every(100);
            return root;
        }
    }

    /// <summary>
    /// The ROOT Viewer's Physics section in the Scene view: Fire (generation, then simulation, as set
    /// in the Viewer's Physics ▸ Source), what the filter leaves out, and the plots.
    /// </summary>
    // Opened from the ROOT band (RootBand): no longer an overlay of its own.
    public sealed class PhysicsOverlay : Overlay
    {
        public const float WidestPx = 460f;

        public override VisualElement CreatePanelContent()
        {
            VisualElement root = OverlayRows.Root(this, WidestPx, out VisualElement controls, out Label nothing, string.Empty);
            nothing.style.display = DisplayStyle.None;
            var rows = new OverlayRows(controls);

            // The sections of the ROOT Viewer's Physics that have something to press here: Source, Filter; then the plots.
            VisualElement fireRow = rows.Row("Source", "Making events: generation from the gun or the event file, then simulation in the geometry and field shown — as set in Window > ROOT > Viewer, Physics, Source.");
            Button fire = OverlayRows.Pill(fireRow, "Fire", "Generate, then simulate, as set in Window > ROOT > Viewer, Physics, Source.", () => RootWindow.HostedInstance<EventsWindow>().FireNow());
            Button source = OverlayRows.Pill(fireRow, "Source…", "Where events come from and how: Window > ROOT > Viewer, Physics, Source.", () => RootWindow.Open(RootWindow.Section.Physics, RootWindow.SourceTab));
            Label fireNote = OverlayRows.Note(fireRow);

            VisualElement filterRow = rows.Row("Filter", "What of the event the filter leaves out — so that a picture with little in it is never a mystery — and the way back.");
            OverlayRows.StartsSection(filterRow);
            Label filterNote = OverlayRows.Note(filterRow);
            Button showAll = OverlayRows.Pill(filterRow, "Show all", "Take every filter off: all stages, charges and kinds of particle, every collection, no range, no selection.", () => EventFilter.Current = new EventFilter());
            Button filterOpen = OverlayRows.Pill(filterRow, "Filter…", "The filter: Window > ROOT > Viewer, Physics, Filter.", () => RootWindow.Open(RootWindow.Section.Physics, RootWindow.FilterTab));

            VisualElement plotsRow = rows.Row("Plots", "Histograms and spider plots of the event, filling as it plays (Window > ROOT > Plot).");
            OverlayRows.StartsSection(plotsRow);
            Label plotsNote = OverlayRows.Note(plotsRow);
            OverlayRows.Pill(plotsRow, "ROOT Plot", "The plots on their canvas: Window > ROOT > Plot.", PlotsWindow.ShowWindow);

            rows.EvenSpacing();

            root.schedule.Execute(() =>
            {
                OverlayRows.Fit(this, root, WidestPx);
                EventsWindow physics = RootWindow.HostedInstance<EventsWindow>();
                bool busy = FireRun.Running || Geant4Tools.Running || PodioTools.Reading;
                fire.text = physics.FireLabel;
                fire.SetEnabled(!busy && physics.CanFire);
                fireNote.text = FireRun.Running ? "running…" : PodioTools.Reading ? "reading…" : string.Empty;

                Physics.Event current = EventQueue.Current;
                EventFilter f = EventFilter.Current;
                bool open = f.IsOpen;
                showAll.style.display = open ? DisplayStyle.None : DisplayStyle.Flex;
                if (current.IsEmpty) filterNote.text = "no event shown";
                else if (open) filterNote.text = "nothing left out";
                else
                {
                    HitLayer hitLayer = null;
                    foreach (HitLayer one in HitLayer.All) if (one != null) hitLayer = one;
                    int hitsShown = hitLayer != null ? hitLayer.Hits : 0, hitsAll = current.Hits.Count;
                    filterNote.text = !f.Generator && !f.Simulation && !f.Reconstruction ? "every stage off"
                        : hitsAll > 0 ? $"{hitsShown:N0} of {hitsAll:N0} hits" : $"{f.CountPassing(current):N0} of {current.Particles.Count:N0} particles";
                    filterNote.style.color = (hitsAll > 0 && hitsShown == 0) || f.CountPassing(current) == 0 ? new Color(1f, 0.7f, 0.35f) : new StyleColor(StyleKeyword.Null);
                }
                int histograms = PlotTools.Plots.Count, spiders = PlotTools.Spiders.Count;
                plotsNote.text = histograms + spiders == 0 ? "none yet" : $"{histograms} histogram" + (histograms == 1 ? "" : "s") + (spiders > 0 ? $", {spiders} spider" + (spiders == 1 ? "" : "s") : "");
            }).Every(200);
            return root;
        }
    }

    /// <summary>
    /// The ROOT Viewer's Detector section in the Scene view: the geometry shown, its parts drawn and
    /// hidden, and its systems, each shown or not; the magnetic field it is in and the magnets of its
    /// description; the map scored on it (dose, fluence), painted or not. How the field is drawn is
    /// the Display panel's.
    /// </summary>
    // Opened from the ROOT band (RootBand): no longer an overlay of its own.
    public sealed class DetectorOverlay : Overlay
    {
        public const float WidestPx = 520f;
        private static DetectorRenderer Shown
        {
            get
            {
                foreach (DetectorRenderer renderer in DetectorRenderer.All)
                    if (renderer != null && renderer.Bundle != null) return renderer;
                return null;
            }
        }

        // The field in a few words: the map's name (shortened), a uniform field's strength, or none.
        private static string FieldSaid(ToolchainSettings.SavedField field)
        {
            switch (field.Source)
            {
                case FieldSource.Map:
                    string name = System.IO.Path.GetFileNameWithoutExtension(field.MapPath ?? string.Empty);
                    if (name.Length > 40) name = name.Substring(0, 39) + "…"; // a line of its own: room for most of the name
                    return name + (field.Scale != 1 ? $" × {field.Scale:G3}" : "");
                case FieldSource.Uniform:
                    return $"uniform {field.Tesla:G3} T";
                default:
                    return "no field";
            }
        }

        // The magnets of a description by kind, from the first multipole each has: 15 magnets: 4 dipoles, 11 quadrupoles.
        private static string MagnetsSaid(MagnetFields described)
        {
            string[] kinds = { "dipole", "quadrupole", "sextupole", "octupole" };
            var counts = new int[kinds.Length + 1];
            foreach (IField one in described.Magnets)
            {
                int order = kinds.Length;
                if (one is MultipoleField multipole)
                    for (int k = 0; k < multipole.Coefficients.Length; k++)
                        if (multipole.Coefficients[k] != 0 || (multipole.Skews != null && k < multipole.Skews.Length && multipole.Skews[k] != 0)) { order = Mathf.Min(k, kinds.Length); break; }
                counts[order]++;
            }
            var said = new List<string>();
            for (int k = 0; k < kinds.Length; k++)
                if (counts[k] > 0) said.Add($"{counts[k]} {kinds[k]}" + (counts[k] == 1 ? "" : "s"));
            if (counts[kinds.Length] > 0) said.Add($"{counts[kinds.Length]} other");
            return $"{described.Magnets.Count} magnet" + (described.Magnets.Count == 1 ? "" : "s") + (said.Count > 0 ? ": " + string.Join(", ", said) : "");
        }

        public override VisualElement CreatePanelContent()
        {
            VisualElement root = OverlayRows.Root(this, WidestPx, out VisualElement controls, out Label nothing, "No geometry is open: Window > ROOT > Viewer, Detector, Geometry.");
            var rows = new OverlayRows(controls);

            VisualElement geometryRow = rows.Row("Geometry", "The geometry shown and its parts.");
            Label geometryNote = OverlayRows.Note(geometryRow);
            Button showAll = OverlayRows.Pill(geometryRow, "Show all", "Show every part again.", () =>
            {
                DetectorRenderer d = Shown;
                if (d == null) return;
                DetectorKinds.ShowEvery();
                d.ShowAllSubsystems();
            });
            Button partNames = OverlayRows.Pill(geometryRow, "Names", "The name of each part of the detector written on it: faint, solid for the part under the pointer.", () => DetectorLabels.Enabled = !DetectorLabels.Enabled);
            OverlayRows.Pill(geometryRow, "Parts…", "The parts as a tree, materials, changes: Window > ROOT > Viewer, Detector, Geometry.", () => RootWindow.Open(RootWindow.Section.Detector, RootWindow.GeometryTab));
            OverlayRows.OneLine(geometryRow, geometryNote);

            VisualElement systemsRow = rows.SubRow("systems", "The detector's systems (from its description and your systems file): each drawn or not. All: every one; when all are on, none.");
            Button all = OverlayRows.Pill(systemsRow, "All", "Every system; when all are on, none: no part of the detector is drawn.", () =>
            {
                DetectorRenderer d = Shown;
                if (d != null) DetectorKinds.ToggleAll(d);
            });
            var systemButtons = new Dictionary<string, Button>();
            string systemsMade = null;

            // Three sections, as the ROOT Viewer's Detector section has them: Geometry, Magnet, Scoring.
            // Within the Magnet section a line for each thing — the field, the magnets.
            VisualElement fieldRow = rows.Row("Magnet", "The magnetic field the detector is in — a field map, a uniform field or none — and its magnets. How the field is drawn — its isolines, their values, its haze: the Display panel.");
            OverlayRows.StartsSection(fieldRow);
            OverlayRows.SubWord(fieldRow, "field", "The magnetic field the detector is in: a field map, a uniform field or none.");
            Label fieldNote = OverlayRows.Note(fieldRow);
            OverlayRows.Pill(fieldRow, "Field…", "Which field, its scale, the magnets file, further maps: Window > ROOT > Viewer, Detector, Fields.", () => RootWindow.Open(RootWindow.Section.Detector, RootWindow.FieldsTab));
            OverlayRows.OneLine(fieldRow, fieldNote);

            // The magnets: the solenoid (the field map's) and the description's beamline magnets.
            VisualElement magnetRow = rows.SubRow("magnets", "The solenoid (its field is the field map) and the beamline magnets of the detector's description (its fields file): their own fields in the field tracks follow and the simulation uses, their regions drawn, their names. (The Systems line's Magnets draws their iron.)");
            Label magnetNote = OverlayRows.Note(magnetRow);
            Button magnets = OverlayRows.Pill(magnetRow, "In the field", "The description's magnets' own fields: in the field tracks follow, their regions drawn.", () =>
            {
                ToolchainSettings.SavedField f = FieldTools.Settings;
                bool now = !(f.Magnets && f.ShowMagnets);
                f.Magnets = now;
                f.ShowMagnets = now;
                FieldTools.Apply();
            });
            Button magnetLabels = OverlayRows.Pill(magnetRow, "Names", "Each magnet's name and kind written beside it: the solenoid (its field at the centre, from the field map) and the description's magnets.", () =>
            {
                FieldTools.Settings.MagnetLabels = !FieldTools.Settings.MagnetLabels;
                FieldTools.ApplyLook();
            });

            // The map scored on the detector: what it is, painted or not, which of the file's maps.
            VisualElement scoringRow = rows.Row("Scoring", "A map scored on the detector — dose, 1 MeV-neutron-equivalent fluence, hadron fluence, energy deposited (FLUKA, Geant4 scoring, ROOT) — painted on its surfaces and cut faces, read out under the pointer.");
            OverlayRows.StartsSection(scoringRow);
            Label scoringNote = OverlayRows.Note(scoringRow);
            Button painted = OverlayRows.Pill(scoringRow, "Painted", "The map painted on the detector; off, the detector as it is (the map stays read).", () => ScoredMapsPanel.Painted = !ScoredMapsPanel.Painted);
            Button whichMap = null;
            whichMap = OverlayRows.Pill(scoringRow, "Map ▾", "Which of the file's maps is shown.", () =>
            {
                var menu = new GenericMenu();
                List<string> names = ScoredMapsPanel.MapNames;
                for (int k = 0; k < names.Count; k++)
                {
                    int mine = k;
                    menu.AddItem(new GUIContent(names[k].Replace("/", "∕")), ScoredMapsPanel.Which == k, () => ScoredMapsPanel.Which = mine);
                }
                menu.DropDown(whichMap.worldBound);
            });
            OverlayRows.Pill(scoringRow, "Scored…", "The file, its scale and unit, the colour bar, per-part values, slices: Window > ROOT > Viewer, Detector, Scored.", () => RootWindow.Open(RootWindow.Section.Detector, RootWindow.ScoredTab));

            rows.EvenSpacing();

            root.schedule.Execute(() =>
            {
                OverlayRows.Fit(this, root, WidestPx);
                DetectorRenderer shown = Shown;
                nothing.style.display = shown == null ? DisplayStyle.Flex : DisplayStyle.None;
                controls.style.display = shown == null ? DisplayStyle.None : DisplayStyle.Flex;
                if (shown == null) return;
                int drawn = 0, hidden = 0;
                foreach (DetectorRenderer.Subsystem part in shown.Subsystems)
                {
                    if (part.Solids > 0) drawn++;
                    if (part.Hidden) hidden++;
                }
                geometryNote.text = $"{System.IO.Path.GetFileNameWithoutExtension(shown.Bundle.Source)} · {drawn} parts"; // how many are hidden: on the button that shows them
                showAll.text = $"Show {hidden} hidden";
                geometryNote.tooltip = shown.Bundle.Source + $"\n{drawn} parts drawn" + (hidden > 0 ? $", {hidden} hidden" : "");
                showAll.style.display = hidden > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                OverlayRows.Light(partNames, DetectorLabels.Enabled);
                OverlayRows.Light(all, DetectorKinds.AllShown);
                string now = string.Join("|", DetectorKinds.Tops);
                if (now != systemsMade)
                {
                    systemsMade = now;
                    foreach (Button old in systemButtons.Values) old.RemoveFromHierarchy();
                    systemButtons.Clear();
                    foreach (string system in DetectorKinds.Tops)
                    {
                        string mine = system;
                        Button button = OverlayRows.Pill(systemsRow, system, null, () =>
                        {
                            DetectorRenderer d = Shown;
                            if (d != null) DetectorKinds.Toggle(d, mine);
                        });
                        button.style.marginLeft = 0;
                        button.style.marginRight = 6;
                        button.style.marginTop = button.style.marginBottom = 1;
                        systemButtons[system] = button;
                    }
                }
                foreach (KeyValuePair<string, Button> pair in systemButtons)
                {
                    int count = DetectorKinds.Count(shown, pair.Key);
                    bool on = DetectorKinds.IsShown(pair.Key);
                    pair.Value.style.display = count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                    pair.Value.tooltip = $"{count} parts. " + (on ? "Drawn: click to hide them." : "Hidden: click to draw them.");
                    OverlayRows.Light(pair.Value, on);
                }

                ToolchainSettings.SavedField field = FieldTools.Settings;
                MagnetFields described = !string.IsNullOrEmpty(field.MagnetsPath) ? FieldTools.Magnets : null;
                int magnetCount = described != null ? described.Magnets.Count : 0;
                fieldNote.text = FieldSaid(field);
                fieldNote.tooltip = field.Source == FieldSource.Map ? field.MapPath : FieldSaid(field);
                magnetNote.text = (field.Source == FieldSource.Map ? "solenoid" : "") + (magnetCount > 0 ? (field.Source == FieldSource.Map ? " + " : "") + $"{magnetCount} beamline" : "");
                if (magnetNote.text.Length == 0) magnetNote.text = "none";
                magnetNote.tooltip = magnetCount > 0 ? MagnetsSaid(described) : "No fields file of the description: Window > ROOT > Viewer, Detector, Fields.";
                OverlayRows.Light(magnets, magnetCount > 0 && field.Magnets && field.ShowMagnets, magnetCount > 0);
                magnets.style.display = magnetCount > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                // what the magnets show: only while they are drawn
                bool magnetsDrawn = magnetCount > 0 && field.ShowMagnets;
                bool anyNamed = magnetsDrawn || field.Source != FieldSource.None; // the solenoid is named from the field map
                OverlayRows.Light(magnetLabels, anyNamed && field.MagnetLabels, anyNamed);
                magnetLabels.style.display = anyNamed ? DisplayStyle.Flex : DisplayStyle.None;

                ScoredField map = ScoredMapsPanel.Current;
                int maps = ScoredMapsPanel.MapNames.Count;
                scoringNote.text = map == null
                    ? (string.IsNullOrEmpty(ScoredMapsPanel.MapFile) ? "no map read" : "not read: " + System.IO.Path.GetFileName(ScoredMapsPanel.MapFile))
                    : map.Name + (map.Quantity.Length > 0 ? " · " + map.Quantity : "") + (ScoredMapsPanel.Unit.Length > 0 ? " · " + ScoredMapsPanel.Unit : "");
                OverlayRows.Light(painted, map != null && ScoredMapsPanel.Painted, map != null);
                painted.style.display = map != null ? DisplayStyle.Flex : DisplayStyle.None;
                whichMap.style.display = maps > 1 ? DisplayStyle.Flex : DisplayStyle.None;
                if (maps > 1) whichMap.text = $"Map {Mathf.Clamp(ScoredMapsPanel.Which, 0, maps - 1) + 1} of {maps} ▾";
            }).Every(200);
            return root;
        }
    }
}
