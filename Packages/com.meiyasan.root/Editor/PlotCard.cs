using System.Collections.Generic;
using RootView.Physics;
using RootView.Plots;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// One plot as the editor draws it — its line (name, what it holds, ROOT check, reset, a tab of
    /// its own, remove), its settings when opened, and the plot itself — the same in the Plots window's
    /// Plots window (<see cref="PlotsWindow"/>), which shows one at a time. Each place that draws plots keeps one
    /// card: what is open for editing and how each plot is painted belong to that place.
    /// </summary>
    internal sealed class PlotCard
    {
        private readonly Dictionary<LiveHistogram, PlotPainter> painters = new Dictionary<LiveHistogram, PlotPainter>();
        private readonly Dictionary<LiveHistogram, RootCheck> checks = new Dictionary<LiveHistogram, RootCheck>();
        private readonly Dictionary<SpiderPlot, PlotPainter> spiderPainters = new Dictionary<SpiderPlot, PlotPainter>();
        private readonly HashSet<LiveHistogram> editing = new HashSet<LiveHistogram>();

        private static readonly Stage[] AllStages = { Stage.Generator, Stage.Simulation, Stage.Reconstruction };

        // The stages a plot can be of, as one dropdown: those shown in the scene, one stage, or two or three overlaid.
        private static readonly string[] StageChoices = { "", "Generator", "Simulation", "Reconstruction", "Generator+Simulation", "Generator+Reconstruction", "Simulation+Reconstruction", "Generator+Simulation+Reconstruction" };

        /// <summary>
        /// The stages a plot is of, as a dropdown with what the event holds of each: those shown in the
        /// scene (all in one histogram), one stage alone, or several — a histogram each, overlaid in
        /// the stage's colour. Returns the choice as <see cref="HistogramDef.Stage"/> has it.
        /// </summary>
        public static string StageSwitches(string stage, ItemKind kind, float labelWidth)
        {
            Physics.Event current = EventQueue.Current;
            string now = HistogramDef.StageText(new HistogramDef { Stage = stage ?? string.Empty }.Stages());
            var names = new string[StageChoices.Length];
            for (int k = 0; k < StageChoices.Length; k++)
            {
                List<Stage> these = new HistogramDef { Stage = StageChoices[k] }.Stages();
                if (these.Count == 0) names[k] = "Those shown in the scene (all together)";
                else if (these.Count == 1) names[k] = $"{these[0]} only  ({current.Count(kind, these[0]):N0})";
                else names[k] = string.Join(" + ", these) + ", overlaid";
            }
            int at = Mathf.Max(0, System.Array.IndexOf(StageChoices, now));
            int chosen;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent("Stage", "Which stage's items the plot is of: those shown in the scene, all in one histogram; one stage alone; or several, a histogram each in the same frame, in the stage's colour."), GUILayout.Width(labelWidth));
                chosen = EditorGUILayout.Popup(at, names, GUILayout.MinWidth(0));
            }
            return StageChoices[chosen];
        }

        /// <summary>A stage's colour wherever stages are drawn against one another in a plot.</summary>
        public static Color StageColour(Stage stage) =>
            stage == Stage.Generator ? new Color(0.10f, 0.25f, 0.80f) : stage == Stage.Simulation ? new Color(0.85f, 0.35f, 0.05f) : new Color(0.05f, 0.55f, 0.25f);

        // The histograms of each stage, for the painter, when the plot compares the stages.
        private static List<PlotPainter.Series> SeriesOf(LiveHistogram plot)
        {
            if (plot.Parts.Count == 0) return null;
            var series = new List<PlotPainter.Series>();
            for (int i = 0; i < plot.Parts.Count; i++)
                series.Add(new PlotPainter.Series { Histogram = plot.Parts[i].OneDimensional, Colour = StageColour(plot.PartStages[i]), Name = plot.PartStages[i].ToString() });
            return series;
        }

        // What a plot holds, in a line: of a comparison, each stage's own count.
        private static string Holds(LiveHistogram plot)
        {
            HistogramDef d = plot.Definition;
            string kind = d.Kind.ToString().ToLowerInvariant() + "s";
            string events = d.Accumulate ? $", {plot.Events} event" + (plot.Events == 1 ? "" : "s") : "";
            if (plot.Parts.Count > 0)
            {
                var each = new List<string>();
                for (int i = 0; i < plot.Parts.Count; i++) each.Add($"{plot.PartStages[i].ToString().ToLowerInvariant()} {plot.Parts[i].Filled:N0}");
                return string.Join(" · ", each) + " " + kind + events;
            }
            if (d.ComparesStages) return $"{plot.Filled} of {plot.Selected} {string.Join(" + ", d.Stages()).ToLowerInvariant()} {kind} together (stages are kept apart in one dimension only)" + events;
            return $"{plot.Filled} of {plot.Selected} {(d.OneStage(out Stage only) ? only.ToString().ToLowerInvariant() + " " : StagesShown())}{kind} of this event" + events;
        }

        public static readonly ItemKind[] Kinds = { ItemKind.Particle, ItemKind.Hit, ItemKind.TrackPoint, ItemKind.Cluster, ItemKind.Track };

        // Which stages a plot of "those shown" holds just now: said in its line, so that a plot of
        // two stages together is not taken for a plot of one.
        private static string StagesShown()
        {
            EventFilter f = EventFilter.Current;
            var names = new List<string>();
            if (f.Generator) names.Add("generator");
            if (f.Simulation) names.Add("simulation");
            if (f.Reconstruction) names.Add("reconstruction");
            return names.Count == 0 ? "(no stage shown) " : names.Count == 3 ? "(all stages) " : string.Join(" + ", names) + " ";
        }

        public PlotPainter PainterOf(LiveHistogram plot) => painters.TryGetValue(plot, out PlotPainter painter) ? painter : null;

        public void StartEditing(LiveHistogram plot) => editing.Add(plot);

        public void Clear()
        {
            painters.Clear();
            checks.Clear();
            spiderPainters.Clear();
            editing.Clear();
        }

        /// <summary>
        /// Draws a histogram's card. <paramref name="height"/> is the plot's height, or below zero for
        /// all the room there is. Returns the plot as it now is (a changed definition makes it anew); a
        /// plot removed ends the GUI pass (<see cref="GUIUtility.ExitGUI"/>).
        /// </summary>
        public LiveHistogram Histogram(LiveHistogram plot, float height, bool tabButton) => Histogram(plot, height, tabButton, 0f);

        /// <summary>As above; <paramref name="lead"/>: room left at the start of the card's line (a canvas pad's grip and button).</summary>
        public LiveHistogram Histogram(LiveHistogram plot, float height, bool tabButton, float lead)
        {
            HistogramDef d = plot.Definition;
            string holds = plot.Problem ?? Holds(plot);
            if (!painters.TryGetValue(plot, out PlotPainter headPainter)) painters[plot] = headPainter = new PlotPainter();
            // One line: what the plot holds, its settings, and everything else under one menu
            // (the same menu a right-click on the plot opens).
            using (new EditorGUILayout.HorizontalScope())
            {
                if (lead > 0) GUILayout.Space(lead);
                GUILayout.Label(new GUIContent(holds, holds), EditorStyles.miniLabel, GUILayout.MinWidth(0));
                GUILayout.FlexibleSpace();
                // the contents on a log scale, at once: y in one dimension, the colours in two
                if (d.Dimensions <= 2)
                {
                    bool log = GUILayout.Toggle(d.Log, new GUIContent("log", d.Dimensions == 2 ? "The colours on a logarithmic scale: a few crowded bins no longer hide the rest." : "The y axis on a logarithmic scale."), EditorStyles.miniButton, GUILayout.Width(34));
                    if (log != d.Log) d.Log = log;
                }
                bool open = editing.Contains(plot);
                bool now = GUILayout.Toggle(open, new GUIContent("Settings", "What this plot is of: its name, quantities, ranges and bins, selection, weight."), EditorStyles.miniButton, GUILayout.Width(62));
                if (now != open)
                {
                    if (now) editing.Add(plot);
                    else editing.Remove(plot);
                }
                if (GUILayout.Button(new GUIContent("More ▾", "Range, how it is drawn, fit, compare with ROOT, empty, remove… The same menu as a right-click on the plot."), EditorStyles.miniButton, GUILayout.Width(62)))
                    Menu(plot, headPainter, headPainter.LastFrame, Vector2.zero).ShowAsContext();
            }
            if (editing.Contains(plot))
            {
                LiveHistogram redefined = Edit(plot);
                if (!ReferenceEquals(redefined, plot))
                {
                    Forget(plot);
                    editing.Add(redefined);
                    plot = redefined;
                }
            }
            if (checks.TryGetValue(plot, out RootCheck check))
                EditorGUILayout.HelpBox("Against ROOT: " + check, check.Identical ? MessageType.Info : MessageType.Warning);
            if (fits.TryGetValue(d.Id, out PlotTools.FitResult fitted) && fitted.Problem != null)
                EditorGUILayout.HelpBox("The fit: " + fitted.Problem, MessageType.Warning);
            if (plot.Problem != null) EditorGUILayout.HelpBox(plot.Problem, MessageType.Warning);
            else
            {
                // LEGO, SURF and the TH3 options are things in the scene: where they stand is said here.
                if (DrawOptions.IsSpatial(d.Option, d.Dimensions))
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        bool inScene = GUILayout.Toggle(d.ShowInScene, new GUIContent(" in the scene", "LEGO, SURF and the TH3 options are things in the scene: beside the detector with axes of their own, or in the detector's frame. Off: only here."), GUILayout.Width(90));
                        if (inScene != d.ShowInScene) { d.ShowInScene = inScene; GUI.changed = true; }
                        bool inFrame = GUILayout.Toggle(d.InDetectorFrame, new GUIContent(" in the detector's frame", "The axes are the detector's x, y, z in cm: a histogram of hit positions lights up where the hits are, and the detector's cuts open it."), GUILayout.Width(170));
                        if (inFrame != d.InDetectorFrame) { d.InDetectorFrame = inFrame; GUI.changed = true; }
                        if (PlotObjects.Shown.TryGetValue(d.Id, out PlotObject obj) && obj != null)
                            GUILayout.Label($"{obj.BinsDrawn:N0} bins, {obj.Triangles:N0} triangles", EditorStyles.miniLabel);
                        GUILayout.FlexibleSpace();
                    }
                if (!painters.TryGetValue(plot, out PlotPainter painter)) painters[plot] = painter = new PlotPainter();
                painter.LogY = d.Dimensions == 1 && d.Log;
                painter.LogZ = d.Dimensions == 2 && d.Log;
                if (rootPictures.TryGetValue(plot, out Texture2D picture))
                {
                    if (picture == null) EditorGUILayout.HelpBox(rootProblems.TryGetValue(plot, out string why) ? why : "ROOT drew nothing.", MessageType.Warning);
                    else
                    {
                        // RootView's and ROOT's side by side, the same height.
                        Rect both = Area(height);
                        var left = new Rect(both.x, both.y, both.width * 0.5f - 2, both.height);
                        var right = new Rect(both.x + both.width * 0.5f + 2, both.y, both.width * 0.5f - 2, both.height);
                        painter.Fit = FitCurveOf(plot);
                        painter.Overlays = SeriesOf(plot);
                        painter.Draw(left, plot.Histogram);
                        GUI.DrawTexture(right, picture, ScaleMode.ScaleToFit, false);
                        plot = Mouse(plot, painter, left);
                    }
                }
                else
                {
                    Rect area = Area(height);
                    painter.Fit = FitCurveOf(plot);
                    painter.Overlays = SeriesOf(plot);
                    painter.Draw(area, plot.Histogram);
                    plot = Mouse(plot, painter, area);
                }
            }
            return plot;
        }

        // ---- the mouse on a plot: a drag chooses a range, the right button opens its menu ----------

        // What was fitted to each plot (by the plot's id, which a new range keeps), and the ranges it had before.
        private readonly Dictionary<string, PlotTools.FitResult> fits = new Dictionary<string, PlotTools.FitResult>();
        private readonly Dictionary<string, List<(Binning X, Binning Y)>> ranges = new Dictionary<string, List<(Binning X, Binning Y)>>();
        private string draggingId;
        private Vector2 dragFrom, dragTo;
        private bool dragX, dragY; // which of the axes the drag chooses: both on the plot itself, one on that axis' own strip
        private GUIStyle chosenText;
        private string customFormula = "[0]*exp(-x/[1])+[2]";

        private PlotPainter.Curve FitCurveOf(LiveHistogram plot)
        {
            if (!fits.TryGetValue(plot.Definition.Id, out PlotTools.FitResult fit) || fit.Problem != null) return null;
            return new PlotPainter.Curve { X = fit.X, Y = fit.Y, Lines = fit.Lines() };
        }

        // A point of the plot's frame as values of its axes (y only for a two-dimensional plot).
        private static void Values(Rect frame, HistogramDef d, Vector2 at, out double x, out double y)
        {
            x = d.XBins.Low + Mathf.Clamp01((at.x - frame.x) / frame.width) * (d.XBins.High - d.XBins.Low);
            y = d.YBins.Low + Mathf.Clamp01((frame.yMax - at.y) / frame.height) * (d.YBins.High - d.YBins.Low);
        }

        // The plot anew with other ranges (the same number of bins over them), what it had being remembered.
        private LiveHistogram SetRange(LiveHistogram plot, Binning x, Binning y, bool remember)
        {
            HistogramDef d = plot.Definition;
            if (remember)
            {
                if (!ranges.TryGetValue(d.Id, out List<(Binning, Binning)> before)) ranges[d.Id] = before = new List<(Binning, Binning)>();
                before.Add((d.XBins, d.YBins));
            }
            d.XBins = x;
            d.YBins = y;
            LiveHistogram made = PlotTools.Redefine(plot);
            if (!ReferenceEquals(made, plot))
            {
                bool editingIt = editing.Contains(plot);
                PlotPainter kept = painters.TryGetValue(plot, out PlotPainter painter) ? painter : null;
                Forget(plot);
                if (editingIt) editing.Add(made);
                if (kept != null) painters[made] = kept; // its log scale and the like stay
            }
            // what was fitted is fitted again, to the histogram as it now is
            if (fits.TryGetValue(d.Id, out PlotTools.FitResult fit) && fit.Problem == null) fits[d.Id] = PlotTools.Fit(made, fit.Formula, null, null, fit.Method == "likelihood");
            return made;
        }

        // A plot's title is its name: two clicks on it and it is written anew there, Enter (or a click
        // elsewhere) keeping it, Escape leaving it as it was. Nothing the plot holds is lost by it.
        private string renamingId, renameText = string.Empty;
        private bool renameFocus;
        private GUIStyle titleField;

        private void Title(LiveHistogram plot, Rect frame, Rect area)
        {
            HistogramDef d = plot.Definition;
            if (frame.width < 20f) return;
            var title = new Rect(frame.x, area.y + 2, frame.width, 18);
            UnityEngine.Event e = UnityEngine.Event.current;
            if (renamingId != d.Id)
            {
                EditorGUIUtility.AddCursorRect(title, MouseCursor.Text);
                if (e.type == EventType.MouseDown && e.button == 0 && e.clickCount == 2 && title.Contains(e.mousePosition))
                {
                    renamingId = d.Id;
                    renameText = d.Name;
                    renameFocus = true;
                    e.Use();
                }
                return;
            }
            bool keep = false, leave = false;
            if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)) { keep = true; e.Use(); }
            else if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape) { leave = true; e.Use(); }
            else if (e.type == EventType.MouseDown && !title.Contains(e.mousePosition)) keep = true; // the click goes on to whatever it was on
            if (!keep && !leave)
            {
                if (titleField == null) titleField = new GUIStyle(EditorStyles.textField) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 11 };
                GUI.SetNextControlName("plot-title-" + d.Id);
                renameText = GUI.TextField(title, renameText ?? string.Empty, titleField);
                if (renameFocus && e.type == EventType.Repaint)
                {
                    EditorGUI.FocusTextInControl("plot-title-" + d.Id);
                    renameFocus = false;
                }
                return;
            }
            if (keep) PlotTools.Rename(plot, renameText);
            renamingId = null;
            GUIUtility.keyboardControl = 0;
            GUI.changed = true;
        }

        private LiveHistogram Mouse(LiveHistogram plot, PlotPainter painter, Rect area)
        {
            HistogramDef d = plot.Definition;
            Rect frame = painter.LastFrame;
            Title(plot, frame, area);
            UnityEngine.Event e = UnityEngine.Event.current;
            bool two = d.Dimensions == 2;
            bool rangeable = d.Dimensions <= 2 && frame.width > 20f;
            int id = GUIUtility.GetControlID(FocusType.Passive);

            // The range being chosen: a band for one dimension, a rectangle for two.
            if (e.type == EventType.Repaint && draggingId == d.Id)
            {
                Rect chosen = Rect.MinMaxRect(
                    dragX ? Mathf.Min(dragFrom.x, dragTo.x) : frame.x, dragY ? Mathf.Min(dragFrom.y, dragTo.y) : frame.y,
                    dragX ? Mathf.Max(dragFrom.x, dragTo.x) : frame.xMax, dragY ? Mathf.Max(dragFrom.y, dragTo.y) : frame.yMax);
                EditorGUI.DrawRect(chosen, new Color(0.2f, 0.5f, 1f, 0.22f));
                Values(frame, d, dragFrom, out double x0, out double y0);
                Values(frame, d, dragTo, out double x1, out double y1);
                string says = (dragX ? $"{System.Math.Min(x0, x1):G4} … {System.Math.Max(x0, x1):G4}" : "") + (dragX && dragY ? "   ×   " : "") + (dragY ? $"{System.Math.Min(y0, y1):G4} … {System.Math.Max(y0, y1):G4}" : "");
                if (chosenText == null)
                {
                    // the plot's paper is white whatever the editor's skin: its ink, in every state
                    chosenText = new GUIStyle(EditorStyles.miniBoldLabel) { clipping = TextClipping.Overflow, wordWrap = false };
                    Color ink = new Color(0.05f, 0.1f, 0.35f, 1f);
                    chosenText.normal.textColor = chosenText.hover.textColor = chosenText.active.textColor = chosenText.focused.textColor = ink;
                }
                GUI.Label(new Rect(chosen.x + 3, chosen.y + 2, 260, 16), says, chosenText);
            }
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (e.button == 0 && rangeable && area.Contains(e.mousePosition))
                    {
                        // On the plot: its axes together. Under it, on the x axis' numbers: x alone;
                        // beside it, on the y axis' numbers of a two-dimensional plot: y alone.
                        Vector2 at = e.mousePosition;
                        bool inX = at.x >= frame.x && at.x <= frame.xMax, inY = at.y >= frame.y && at.y <= frame.yMax;
                        bool onPlot = inX && inY, underIt = inX && at.y > frame.yMax, besideIt = two && inY && at.x < frame.x;
                        if (onPlot || underIt || besideIt)
                        {
                            dragX = onPlot || underIt;
                            dragY = two && (onPlot || besideIt);
                            GUIUtility.hotControl = id;
                            draggingId = d.Id;
                            dragFrom = dragTo = new Vector2(Mathf.Clamp(at.x, frame.x, frame.xMax), Mathf.Clamp(at.y, frame.y, frame.yMax));
                            e.Use();
                        }
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        dragTo = new Vector2(Mathf.Clamp(e.mousePosition.x, frame.x, frame.xMax), Mathf.Clamp(e.mousePosition.y, frame.y, frame.yMax));
                        e.Use();
                        GUI.changed = true;
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        GUIUtility.hotControl = 0;
                        draggingId = null;
                        e.Use();
                        Values(frame, d, dragFrom, out double x0, out double y0);
                        Values(frame, d, dragTo, out double x1, out double y1);
                        bool wide = Mathf.Abs(dragTo.x - dragFrom.x) > 6f, tall = Mathf.Abs(dragTo.y - dragFrom.y) > 6f;
                        if ((!dragX || wide) && (!dragY || tall))
                        {
                            Binning x = dragX ? new Binning(d.XBins.Bins, System.Math.Min(x0, x1), System.Math.Max(x0, x1)) : d.XBins;
                            Binning y = dragY ? new Binning(d.YBins.Bins, System.Math.Min(y0, y1), System.Math.Max(y0, y1)) : d.YBins;
                            plot = SetRange(plot, x, y, true);
                            GUIUtility.ExitGUI(); // the plot drawn is not the one there now
                        }
                    }
                    break;
                case EventType.ContextClick:
                    if (area.Contains(e.mousePosition))
                    {
                        Menu(plot, painter, frame, e.mousePosition).ShowAsContext();
                        e.Use();
                    }
                    break;
            }
            return plot;
        }

        // The plot's own menu: its range, how it is drawn, a fit, and what its header's buttons do.
        private GenericMenu Menu(LiveHistogram plot, PlotPainter painter, Rect frame, Vector2 at)
        {
            var menu = new GenericMenu();
            HistogramDef d = plot.Definition;
            string id = d.Id;
            LiveHistogram Now() => PlotTools.Find(id) as LiveHistogram ?? plot;
            bool hasBefore = ranges.TryGetValue(id, out List<(Binning X, Binning Y)> before) && before.Count > 0;
            if (d.Dimensions <= 2)
            {
                if (hasBefore)
                {
                    menu.AddItem(new GUIContent("Range/Back to the range before"), false, () =>
                    {
                        (Binning X, Binning Y) last = before[before.Count - 1];
                        before.RemoveAt(before.Count - 1);
                        SetRange(Now(), last.X, last.Y, false);
                    });
                    menu.AddItem(new GUIContent("Range/Back to the first range"), false, () =>
                    {
                        (Binning X, Binning Y) first = before[0];
                        before.Clear();
                        SetRange(Now(), first.X, first.Y, false);
                    });
                }
                else
                {
                    menu.AddDisabledItem(new GUIContent("Range/Back to the range before"));
                    menu.AddDisabledItem(new GUIContent("Range/Back to the first range"));
                }
                menu.AddItem(new GUIContent("Range/As wide as this event's values"), false, () =>
                {
                    LiveHistogram p = Now();
                    HistogramDef def = p.Definition;
                    Binning x = def.XBins, y = def.YBins;
                    if (PlotTools.FitRange(def.Kind, def.X, out double low, out double high)) x = new Binning(x.Bins, low, high);
                    if (def.Dimensions == 2 && PlotTools.FitRange(def.Kind, def.Y, out double lowY, out double highY)) y = new Binning(y.Bins, lowY, highY);
                    SetRange(p, x, y, true);
                });
                foreach (int bins in new[] { 20, 40, 100, 200 })
                {
                    int n = bins;
                    menu.AddItem(new GUIContent("Range/Bins/" + n), d.XBins.Bins == n, () =>
                    {
                        LiveHistogram p = Now();
                        HistogramDef def = p.Definition;
                        SetRange(p, new Binning(n, def.XBins.Low, def.XBins.High), def.Dimensions == 2 ? new Binning(n, def.YBins.Low, def.YBins.High) : def.YBins, false);
                    });
                }
                menu.AddDisabledItem(new GUIContent("Range/(drag across the plot to choose one)"));
            }
            foreach (string option in DrawOptions.For(d.Dimensions))
            {
                string chosen = option;
                menu.AddItem(new GUIContent("Draw as/" + option), d.Option == option, () => { Now().Definition.DrawOption = chosen; PlotTools.Redefine(Now()); });
            }
            if (d.Dimensions == 2) menu.AddItem(new GUIContent("Log z (the colours)"), d.Log, () => Now().Definition.Log = !Now().Definition.Log);
            if (d.Dimensions == 1)
            {
                menu.AddItem(new GUIContent("Log y"), d.Log, () => Now().Definition.Log = !Now().Definition.Log);
                menu.AddItem(new GUIContent("Statistics box"), painter.Statistics, () => painter.Statistics = !painter.Statistics);
                menu.AddSeparator(string.Empty);
                // A fit, by ROOT, of this event's selected values in this binning.
                void FitWith(string formula, bool likelihood) => fits[id] = PlotTools.Fit(Now(), formula, null, null, likelihood);
                if (d.ComparesStages) menu.AddDisabledItem(new GUIContent("Fit (choose one stage first: Stage)"));
                if (!d.ComparesStages) foreach ((string Name, string Formula) function in PlotTools.FitFunctions)
                {
                    string formula = function.Formula;
                    menu.AddItem(new GUIContent("Fit/" + function.Name + "   (" + formula.Replace("/", "∕") + ")"), false, () => FitWith(formula, false));
                }
                if (!d.ComparesStages) menu.AddSeparator("Fit/");
                if (!d.ComparesStages) foreach ((string Name, string Formula) function in PlotTools.FitFunctions)
                {
                    string formula = function.Formula;
                    menu.AddItem(new GUIContent("Fit/By likelihood (few entries)/" + function.Name), false, () => FitWith(formula, true));
                }
                if (!d.ComparesStages) menu.AddItem(new GUIContent("Fit/A formula of my own…"), false, () => FormulaWindow.Ask(customFormula, formula => { customFormula = formula; FitWith(formula, false); }));
                if (fits.ContainsKey(id) && !d.ComparesStages)
                {
                    menu.AddItem(new GUIContent("Fit/Fit again (the histogram as it is now)"), false, () => { PlotTools.FitResult was = fits[id]; FitWith(was.Formula, was.Method == "likelihood"); });
                    menu.AddItem(new GUIContent("Fit/Remove the fit"), false, () => fits.Remove(id));
                }
            }
            {
                List<Stage> chosen = d.Stages();
                menu.AddItem(new GUIContent("Stage/Those shown in the scene (all together)"), chosen.Count == 0, () => { Now().Definition.Stage = string.Empty; PlotTools.Redefine(Now()); });
                menu.AddSeparator("Stage/");
                foreach (Stage one in AllStages)
                {
                    Stage stage = one;
                    menu.AddItem(new GUIContent("Stage/" + one), chosen.Contains(one), () =>
                    {
                        List<Stage> now = Now().Definition.Stages();
                        if (now.Contains(stage)) now.Remove(stage); else now.Add(stage);
                        Now().Definition.Stage = HistogramDef.StageText(now);
                        PlotTools.Redefine(Now());
                    });
                }
                menu.AddDisabledItem(new GUIContent("Stage/(several chosen: a histogram each, overlaid)"));
            }
            menu.AddItem(new GUIContent("Rename… (or click twice on the title)"), false, () => { renamingId = id; renameText = Now().Definition.Name; renameFocus = true; });
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("Adds up over events"), d.Accumulate, () => { Now().Definition.Accumulate = !Now().Definition.Accumulate; PlotTools.Redefine(Now()); });
            menu.AddItem(new GUIContent("Fills with the clock"), d.FillWithClock, () => { Now().Definition.FillWithClock = !Now().Definition.FillWithClock; PlotTools.Redefine(Now()); });
            menu.AddItem(new GUIContent("Empty it"), false, () => Now().Reset());
            menu.AddItem(new GUIContent("Compare with ROOT, bin for bin"), false, () => checks[Now()] = PlotTools.CheckInRoot(Now()));
            menu.AddItem(new GUIContent("ROOT's own picture beside it"), rootPictures.ContainsKey(plot), () =>
            {
                LiveHistogram p = Now();
                if (rootPictures.ContainsKey(p)) { rootPictures.Remove(p); rootProblems.Remove(p); }
                else { rootPictures[p] = PlotTools.RootPicture(p, out string why); rootProblems[p] = why; }
            });
            menu.AddItem(new GUIContent("Show alone"), false, () => PlotsWindow.ShowAlone(id));
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("Remove this plot"), false, () => { LiveHistogram p = Now(); Forget(p); fits.Remove(id); ranges.Remove(id); PlotTools.Remove(p); });
            return menu;
        }

        private readonly Dictionary<LiveHistogram, Texture2D> rootPictures = new Dictionary<LiveHistogram, Texture2D>();
        private readonly Dictionary<LiveHistogram, string> rootProblems = new Dictionary<LiveHistogram, string>();

        /// <summary>Draws a spider plot's card; a plot removed ends the GUI pass.</summary>
        public void Spider(SpiderPlot spider, float height, bool tabButton = false, float lead = 0f)
        {
            // As a histogram's line: what it holds, and the rest under one menu (a right-click on it too).
            string holds = spider.Problem ?? $"{spider.Filled} of {spider.Selected} {spider.Definition.Kind.ToString().ToLowerInvariant()}s of this event, an axis for each of {spider.Definition.Quantities.Count} quantities";
            using (new EditorGUILayout.HorizontalScope())
            {
                if (lead > 0) GUILayout.Space(lead);
                GUILayout.Label(new GUIContent(holds, "A spider plot: one axis for each quantity, every item a line through its values, their average heavier."), EditorStyles.miniLabel, GUILayout.MinWidth(0));
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("More ▾", "To a window of its own, remove. The same menu as a right-click on the plot."), EditorStyles.miniButton, GUILayout.Width(62)))
                    SpiderMenu(spider).ShowAsContext();
            }
            if (spider.Problem != null) EditorGUILayout.HelpBox(spider.Problem, MessageType.Warning);
            else
            {
                if (!spiderPainters.TryGetValue(spider, out PlotPainter painter)) spiderPainters[spider] = painter = new PlotPainter();
                System.Func<int, Color> colour = null;
                if (spider.Definition.Kind == ItemKind.Particle)
                {
                    Physics.Event e = EventQueue.Current;
                    ParticleStyleTable look = ParticleStyleTable.Current;
                    colour = i => i >= 0 && i < e.Particles.Count ? look.Resolve(e, i).Colour : Color.gray;
                }
                Rect area = Area(height);
                painter.Draw(area, spider, colour);
                UnityEngine.Event e2 = UnityEngine.Event.current;
                if (e2.type == EventType.ContextClick && area.Contains(e2.mousePosition))
                {
                    SpiderMenu(spider).ShowAsContext();
                    e2.Use();
                }
            }
        }

        private GenericMenu SpiderMenu(SpiderPlot spider)
        {
            var menu = new GenericMenu();
            string id = spider.Definition.Id;
            menu.AddItem(new GUIContent("Show alone"), false, () => PlotsWindow.ShowAlone(id));
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("Remove this plot"), false, () =>
            {
                if (!(PlotTools.Find(id) is SpiderPlot now)) return;
                spiderPainters.Remove(now);
                PlotTools.Remove(now);
            });
            return menu;
        }

        private void Forget(LiveHistogram plot)
        {
            painters.Remove(plot);
            checks.Remove(plot);
            editing.Remove(plot);
            rootPictures.Remove(plot);
            rootProblems.Remove(plot);
        }

        private static Rect Area(float height)
        {
            Rect area = height >= 0
                ? GUILayoutUtility.GetRect(100f, height, GUILayout.ExpandWidth(true))
                : GUILayoutUtility.GetRect(100f, 120f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            area.xMin += 4;
            area.xMax -= 4;
            return area;
        }

        // What a plot is of. A change makes the plot anew: it starts empty and is handed the current event.
        private LiveHistogram Edit(LiveHistogram plot)
        {
            HistogramDef d = plot.Definition;
            EditorGUI.BeginChangeCheck();
            EditorGUI.indentLevel++;
            d.Name = EditorGUILayout.DelayedTextField("Name", d.Name);
            int kind = Mathf.Max(0, System.Array.IndexOf(Kinds, d.Kind));
            var kindNames = new string[Kinds.Length];
            for (int k = 0; k < Kinds.Length; k++) kindNames[k] = Kinds[k].ToString();
            ItemKind chosenKind = Kinds[EditorGUILayout.Popup(new GUIContent("Of", "Which items of the event the plot is of."), kind, kindNames)];
            var names = new List<string>();
            foreach (Quantity quantity in Quantities.For(chosenKind)) names.Add(quantity.Name);
            if (chosenKind != d.Kind)
            {
                d.Kind = chosenKind;
                if (!names.Contains(d.X)) d.X = names.Count > 0 ? names[0] : string.Empty;
                if (!names.Contains(d.Y)) d.Y = string.Empty;
                if (!names.Contains(d.Z)) d.Z = string.Empty;
                if (!names.Contains(d.Weight)) d.Weight = string.Empty;
                d.Collection = string.Empty;
            }
            string[] xNames = names.ToArray();
            var optional = new List<string> { "—" };
            optional.AddRange(names);
            string[] optionalNames = optional.ToArray();

            Axis(new GUIContent("x"), ref d.X, ref d.XBins, xNames, d.Kind, false);
            Axis(new GUIContent("y", "A second quantity makes it a two-dimensional histogram."), ref d.Y, ref d.YBins, optionalNames, d.Kind, true);
            if (!string.IsNullOrEmpty(d.Y))
                Axis(new GUIContent("z", "A third quantity makes it a three-dimensional histogram (ROOT's TH3): boxes in the scene, by content."), ref d.Z, ref d.ZBins, optionalNames, d.Kind, true);
            else d.Z = string.Empty;
            d.Selection = EditorGUILayout.DelayedTextField(new GUIContent("Selection", "Written over the same quantities: pT > 0.2 && abs(eta) < 1. Empty: every item."), d.Selection ?? string.Empty);
            int weight = Mathf.Max(0, optional.IndexOf(string.IsNullOrEmpty(d.Weight) ? "—" : d.Weight));
            weight = EditorGUILayout.Popup(new GUIContent("Weight", "Each item counts as this much: energy deposits, for instance."), weight, optionalNames);
            d.Weight = weight == 0 ? string.Empty : optional[weight];
            var collections = new List<string> { "any" };
            Physics.Event current = EventQueue.Current;
            foreach (string name in current.Collections)
                if (!string.IsNullOrEmpty(name)) collections.Add(name);
            if (!string.IsNullOrEmpty(d.Collection) && !collections.Contains(d.Collection)) collections.Add(d.Collection);
            int collection = Mathf.Max(0, collections.IndexOf(string.IsNullOrEmpty(d.Collection) ? "any" : d.Collection));
            collection = EditorGUILayout.Popup(new GUIContent("Collection", "Only items of one collection: one layer, one detector."), collection, collections.ToArray());
            d.Collection = collection == 0 ? string.Empty : collections[collection];
            d.Stage = StageSwitches(d.Stage, d.Kind, EditorGUIUtility.labelWidth - 15f * EditorGUI.indentLevel);
            using (new EditorGUILayout.HorizontalScope())
            {
                d.FillWithClock = EditorGUILayout.ToggleLeft(new GUIContent("fills with the clock", "An item is counted when the clock reaches its time. Off: the whole event at once."), d.FillWithClock, GUILayout.Width(140));
                d.Accumulate = EditorGUILayout.ToggleLeft(new GUIContent("adds up over events", "Off: each event starts it from nothing."), d.Accumulate, GUILayout.Width(140));
                d.FollowFilter = EditorGUILayout.ToggleLeft(new GUIContent("follows the filter", "What the Physics window's filter leaves out is left out here too."), d.FollowFilter, GUILayout.Width(130));
            }
            EditorGUI.indentLevel--;
            return EditorGUI.EndChangeCheck() ? PlotTools.Redefine(plot) : plot;
        }

        // One axis: its quantity, its bins and range, and a button that sets the range from the event shown.
        private static void Axis(GUIContent label, ref string quantity, ref Binning bins, string[] names, ItemKind kind, bool optional)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                int at = Mathf.Max(0, System.Array.IndexOf(names, string.IsNullOrEmpty(quantity) ? "—" : quantity));
                at = EditorGUILayout.Popup(label, at, names, GUILayout.MinWidth(170));
                string chosen = optional && at == 0 ? string.Empty : names.Length > 0 ? names[at] : string.Empty;
                bool changed = chosen != quantity;
                quantity = chosen;
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(quantity)))
                {
                    int was = EditorGUI.indentLevel;
                    EditorGUI.indentLevel = 0;
                    bins.Bins = Mathf.Clamp(EditorGUILayout.DelayedIntField(bins.Bins, GUILayout.Width(40)), 1, 2000);
                    GUILayout.Label("bins", EditorStyles.miniLabel, GUILayout.Width(26));
                    bins.Low = EditorGUILayout.DelayedDoubleField(bins.Low, GUILayout.Width(56));
                    GUILayout.Label("to", EditorStyles.miniLabel, GUILayout.Width(14));
                    bins.High = EditorGUILayout.DelayedDoubleField(bins.High, GUILayout.Width(56));
                    bool fit = GUILayout.Button(new GUIContent("Fit", "Set the range from the event shown."), EditorStyles.miniButton, GUILayout.Width(30));
                    EditorGUI.indentLevel = was;
                    if ((fit || changed) && !string.IsNullOrEmpty(quantity) && PlotTools.FitRange(kind, quantity, out double low, out double high))
                    {
                        bins.Low = low;
                        bins.High = high;
                        GUI.changed = true;
                    }
                }
            }
        }
    }
}
