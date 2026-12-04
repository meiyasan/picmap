using System.Collections.Generic;
using System.IO;
using RootView.Physics;
using RootView.Plots;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// ROOT Plot: the plots that fill as events play, on one canvas, as ROOT's TCanvas holds pads.
    /// Each plot is a pad — a histogram of one or two quantities of the particles, hits or tracks of
    /// the events shown, drawn as ROOT draws them, or a spider plot — and the canvas is divided among
    /// them: by itself (Auto), so that pads keep about the shape of a plot whatever the window's width
    /// and height, or into a number of columns chosen. Pads never get smaller than can be read; then the
    /// canvas scrolls. A pad's grip (≡) drags it to another's place; Alone shows one plot with all the canvas. The variables
    /// to draw from sit beside the canvas in a wide window, above it in a narrow one, and fold away.
    /// </summary>
    public sealed class PlotsWindow : EditorWindow
    {
        private readonly PlotCard card = new PlotCard();
        private Vector2 quantityScroll, canvasScroll;
        // The plot's height where the room is not this window's own (in the Inspector).
        [SerializeField] private float plotHeight = 260f;
        // One plot alone on the canvas, by its id; empty: every plot.
        [SerializeField] private string aloneId = string.Empty;
        [SerializeField] private int listKind;
        [SerializeField] private bool showVariables = true;
        // 0: Auto; otherwise that many columns.
        [SerializeField] private int columns;
        private double lastClick;
        private string lastClicked;

        // A pad dragged by its grip, by its plot's id, and where the canvas was last laid out.
        private string draggingId;
        private Rect canvasArea, nextArea;

        private const float MinPadWidth = 240f, MinPadHeight = 170f, PadAspect = 1.5f, SideWidth = 300f, WideEnough = 720f;

        private static ItemKind[] Kinds => PlotCard.Kinds;

        [MenuItem("Window/ROOT/Plot", priority = 3001)]
        public static void ShowWindow() => GetWindow<PlotsWindow>("ROOT Plot").Show();

        /// <summary>The ROOT Plot window with one plot alone on its canvas (from a plot's menu, "Show alone").</summary>
        public static PlotsWindow ShowAlone(string id)
        {
            var window = GetWindow<PlotsWindow>("ROOT Plot");
            window.aloneId = id ?? string.Empty;
            window.Show();
            window.Repaint();
            return window;
        }

        /// <summary>Kept for callers of the former per-plot windows: the plot alone on the canvas.</summary>
        public static PlotsWindow Another(string showing = null) => ShowAlone(showing);

        /// <summary>The plot shown alone (its id; empty for all), for checking over MCP.</summary>
        public string ShownId { get => aloneId; set => aloneId = value ?? string.Empty; }

        private void OnEnable() => titleContent = new GUIContent("ROOT Plot", "The plots, on one canvas: they fill as events play.");

        private void OnInspectorUpdate() => Repaint();

        // While an event plays the plots fill with its clock: drawn at the editor's own rate, so that they are seen to.
        private void Update()
        {
            if (EventPlayer.Playing) Repaint();
        }

        /// <summary>The painter a plot is drawn with here: for checking a drawing over MCP.</summary>
        public PlotPainter PainterOf(LiveHistogram plot) => card.PainterOf(plot);

        private void OnGUI() => DrawContent(false);

        // True while this is drawn inside the Inspector: narrow, and scrolled by the Inspector itself.
        private bool hosted;
        [SerializeField] private float variablesHeight; // the list of variables, as tall as its grip was dragged to; 0: a third of the window

        /// <summary>The window's content; <paramref name="inInspector"/>: narrow, the variables above the canvas, the canvas a fixed height.</summary>
        public void DrawContent(bool inInspector)
        {
            Toolbar();
            if (!string.IsNullOrEmpty(setStatus)) EditorGUILayout.LabelField(setStatus, EditorStyles.wordWrappedMiniLabel);
            int before = PlotTools.Plots.Count + PlotTools.Spiders.Count;
            bool side = !inInspector && showVariables && position.width >= WideEnough;
            // the variables: beside the canvas when there is room, above it when not
            hosted = inInspector || (showVariables && !side);
            if (side)
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.BeginVertical(GUILayout.Width(SideWidth));
                QuantityColumn();
                EditorGUILayout.EndVertical();
                GUILayout.Space(4);
                EditorGUILayout.BeginVertical();
                Canvas(inInspector);
                EditorGUILayout.EndVertical();
                EditorGUILayout.EndHorizontal();
            }
            else
            {
                if (showVariables) QuantityColumn();
                Canvas(inInspector);
            }
            // what was just drawn is seen: the canvas back to every plot
            if (PlotTools.Plots.Count + PlotTools.Spiders.Count > before) aloneId = string.Empty;
        }

        private void Toolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                showVariables = GUILayout.Toggle(showVariables, new GUIContent("Variables", "What can be drawn: every quantity of the event's particles, hits, tracks …, by stage. Tick some and Draw."), EditorStyles.toolbarButton, GUILayout.Width(66));
                if (GUILayout.Button(new GUIContent("New plot", "A new plot: momentum of the particles, to be changed to whatever is wanted under its Settings. Or tick quantities under Variables and Draw."), EditorStyles.toolbarButton, GUILayout.Width(62)))
                {
                    var definition = new HistogramDef { Name = "plot " + (PlotTools.Plots.Count + 1) };
                    if (PlotTools.FitRange(definition.Kind, definition.X, out double low, out double high)) definition.XBins = new Binning(40, low, high);
                    LiveHistogram added = PlotTools.Add(definition);
                    aloneId = string.Empty;
                    card.StartEditing(added);
                }
                GUILayout.Space(8);
                var divisions = new[] { "Auto", "1 column", "2 columns", "3 columns", "4 columns" };
                int now = EditorGUILayout.Popup(Mathf.Clamp(columns, 0, 4), divisions, EditorStyles.toolbarPopup, GUILayout.Width(84));
                if (now != columns) columns = now;
                if (!string.IsNullOrEmpty(aloneId))
                {
                    object alone = PlotTools.Find(aloneId);
                    if (alone == null) aloneId = string.Empty;
                    else if (GUILayout.Button(new GUIContent("All plots", "Back to every plot on the canvas."), EditorStyles.toolbarButton, GUILayout.Width(62))) aloneId = string.Empty;
                }
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("Plots ▾", "For every plot at once: empty them, remove them, save them as a set, load a set, make a detector part's reference plots."), EditorStyles.toolbarDropDown, GUILayout.Width(62)))
                {
                    var menu = new GenericMenu();
                    bool some = PlotTools.Plots.Count + PlotTools.Spiders.Count > 0;
                    if (some)
                    {
                        menu.AddItem(new GUIContent("Empty every plot"), false, () => { foreach (LiveHistogram plot in PlotTools.Plots) plot.Reset(); });
                        menu.AddItem(new GUIContent("Remove every plot"), false, RemoveEvery);
                    }
                    else
                    {
                        menu.AddDisabledItem(new GUIContent("Empty every plot"));
                        menu.AddDisabledItem(new GUIContent("Remove every plot"));
                    }
                    menu.AddSeparator(string.Empty);
                    SetsMenu(menu).ShowAsContext();
                }
            }
        }

        // Every plot and spider gone from the canvas.
        private void RemoveEvery()
        {
            foreach (LiveHistogram plot in new List<LiveHistogram>(PlotTools.Plots)) PlotTools.Remove(plot);
            foreach (SpiderPlot spider in new List<SpiderPlot>(PlotTools.Spiders)) PlotTools.Remove(spider);
            card.Clear();
        }

        /// <summary>
        /// How a canvas <paramref name="width"/> × <paramref name="height"/> is divided among
        /// <paramref name="pads"/> pads: <paramref name="fixedColumns"/> columns, or (0) the number that
        /// keeps the pads nearest a plot's shape; never narrower or lower than can be read, the rows
        /// then running past the canvas's height (it scrolls).
        /// </summary>
        public static void Divide(int pads, float width, float height, int fixedColumns, out int cols, out int rows, out float padWidth, out float padHeight)
        {
            pads = Mathf.Max(1, pads);
            int most = Mathf.Max(1, Mathf.Min(pads, Mathf.FloorToInt(width / MinPadWidth)));
            if (fixedColumns > 0) cols = Mathf.Min(fixedColumns, pads);
            else
            {
                cols = 1;
                double best = double.MaxValue;
                for (int c = 1; c <= most; c++)
                {
                    int r = Mathf.CeilToInt(pads / (float)c);
                    float w = width / c, h = Mathf.Max(MinPadHeight, height / r);
                    double off = System.Math.Abs(System.Math.Log(w / h / PadAspect));
                    if (off < best - 1e-9) { best = off; cols = c; }
                }
            }
            rows = Mathf.CeilToInt(pads / (float)cols);
            padWidth = width / cols;
            padHeight = Mathf.Max(MinPadHeight, height / rows);
        }

        // The canvas: every plot (or one alone) as a pad.
        private void Canvas(bool inInspector)
        {
            var pads = new List<object>();
            object alone = string.IsNullOrEmpty(aloneId) ? null : PlotTools.Find(aloneId);
            if (alone != null) pads.Add(alone);
            else
            {
                foreach (LiveHistogram plot in PlotTools.Plots) pads.Add(plot);
                foreach (SpiderPlot spider in PlotTools.Spiders) pads.Add(spider);
            }
            if (pads.Count == 0)
            {
                EditorGUILayout.HelpBox("No plots yet. Show an event (the ROOT Viewer's Player), then tick what to draw under Variables and press Draw, or make a New plot. Plots fill as the event plays.", MessageType.Info);
                return;
            }
            // Where the canvas is: known outside the layout pass, used in every pass so that they agree.
            Rect area = inInspector
                ? GUILayoutUtility.GetRect(10, plotHeight * Mathf.Min(pads.Count, 2), GUILayout.ExpandWidth(true))
                : GUILayoutUtility.GetRect(10, 10, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            UnityEngine.Event e = UnityEngine.Event.current;
            // A new size is taken up at the next frame's layout: every pass of one frame must lay the
            // pads out alike (GUILayout inside them), and the size is only known after the layout pass.
            if (e.type == EventType.Layout && nextArea.width > 1) canvasArea = nextArea;
            if (e.type == EventType.Repaint && area.width > 1 && area.height > 1 && area != nextArea)
            {
                nextArea = area;
                Repaint();
            }
            if (canvasArea.width < 1) return;

            float inner = canvasArea.width - 14f; // room for the scrollbar
            Divide(pads.Count, inner, canvasArea.height, alone != null ? 1 : columns, out int cols, out int rows, out float padWidth, out float padHeight);
            var content = new Rect(0, 0, inner, rows * padHeight);
            canvasScroll = GUI.BeginScrollView(canvasArea, canvasScroll, content, false, false);
            string dropOn = null;
            for (int i = 0; i < pads.Count; i++)
            {
                var pad = new Rect((i % cols) * padWidth, (i / cols) * padHeight, padWidth, padHeight);
                string id = pads[i] is LiveHistogram h ? h.Definition.Id : ((SpiderPlot)pads[i]).Definition.Id;
                Pad(pads[i], id, pad, alone != null);
                if (draggingId != null && pad.Contains(e.mousePosition)) dropOn = id;
            }
            GUI.EndScrollView();

            // a pad dropped on another takes its place
            if (draggingId != null && e.rawType == EventType.MouseUp)
            {
                if (dropOn != null && dropOn != draggingId) Swap(draggingId, dropOn);
                draggingId = null;
                Repaint();
            }
        }

        // One pad: a frame, a grip to drag it by, ⤢ (alone / all), and the plot's own card inside.
        private void Pad(object plot, string id, Rect pad, bool isAlone)
        {
            Rect inside = new Rect(pad.x + 3, pad.y + 3, pad.width - 6, pad.height - 6);
            bool dark = EditorGUIUtility.isProSkin;
            UnityEngine.Event e = UnityEngine.Event.current;
            if (e.type == EventType.Repaint)
            {
                Color edge = draggingId == id ? new Color(0.3f, 0.55f, 1f, 0.9f)
                    : draggingId != null && pad.Contains(e.mousePosition) ? new Color(0.3f, 0.55f, 1f, 0.5f)
                    : dark ? new Color(0.13f, 0.13f, 0.13f) : new Color(0.62f, 0.62f, 0.62f);
                EditorGUI.DrawRect(new Rect(inside.x - 1, inside.y - 1, inside.width + 2, inside.height + 2), edge);
                EditorGUI.DrawRect(inside, dark ? new Color(0.2f, 0.2f, 0.2f) : new Color(0.86f, 0.86f, 0.86f));
            }
            // the grip and ⤢, on the pad's top line, left of the card's own line
            var grip = new Rect(inside.x + 2, inside.y + 2, 14, 16);
            var expand = new Rect(inside.x + 18, inside.y + 1, 48, 17);
            GUI.Label(grip, new GUIContent("≡", isAlone ? "" : "Drag onto another plot to swap them."), EditorStyles.centeredGreyMiniLabel);
            if (!isAlone && e.type == EventType.MouseDown && e.button == 0 && grip.Contains(e.mousePosition))
            {
                draggingId = id;
                e.Use();
            }
            if (!isAlone) EditorGUIUtility.AddCursorRect(grip, MouseCursor.Pan);
            if (GUI.Button(expand, new GUIContent(isAlone ? "All" : "Alone", isAlone ? "Back to every plot." : "This plot alone, with all the canvas."), EditorStyles.miniButton))
            {
                aloneId = isAlone ? string.Empty : id;
                GUIUtility.ExitGUI();
            }
            GUILayout.BeginArea(new Rect(inside.x + 2, inside.y, inside.width - 4, inside.height));
            try
            {
                // the card's line (what it holds, log, Settings, More) beside the grip and button, then
                // the plot, the pad's whole width
                float plotRoom = Mathf.Max(60f, inside.height - 26f);
                if (plot is LiveHistogram histogram) card.Histogram(histogram, plotRoom, false, 66f);
                else if (plot is SpiderPlot spider) card.Spider(spider, plotRoom, false, 66f);
            }
            finally { GUILayout.EndArea(); }
        }

        private static void Swap(string a, string b)
        {
            object first = PlotTools.Find(a), second = PlotTools.Find(b);
            if (first is LiveHistogram ha && second is LiveHistogram hb)
            {
                int ia = IndexOf(PlotTools.Plots, ha), ib = IndexOf(PlotTools.Plots, hb);
                PlotTools.Move(ha, ib);
                PlotTools.Move(hb, ia);
            }
            else if (first is SpiderPlot sa && second is SpiderPlot sb)
            {
                int ia = IndexOf(PlotTools.Spiders, sa), ib = IndexOf(PlotTools.Spiders, sb);
                PlotTools.Move(sa, ib);
                PlotTools.Move(sb, ia);
            }
            // a histogram and a spider stay each among their own: histograms first, then spiders
        }

        private static int IndexOf<T>(IReadOnlyList<T> list, T item) where T : class
        {
            for (int i = 0; i < list.Count; i++) if (ReferenceEquals(list[i], item)) return i;
            return -1;
        }

        // Sets of plots: save these, load one (adding to these or in their place), and the reference
        // plots of each part of the detector, made from the event shown.
        private static string setStatus;

        private static GenericMenu SetsMenu(GenericMenu menu)
        {
            bool any = PlotTools.Plots.Count + PlotTools.Spiders.Count > 0;
            if (any)
                menu.AddItem(new GUIContent("Save these plots as a set…"), false, () =>
                {
                    Directory.CreateDirectory(PlotTools.SetsDirectory);
                    string path = EditorUtility.SaveFilePanel("Save the plots as a set", PlotTools.SetsDirectory, "plots", "json");
                    if (string.IsNullOrEmpty(path)) return;
                    PlotTools.SaveSet(path, Path.GetFileNameWithoutExtension(path));
                    setStatus = $"Saved {PlotTools.Plots.Count + PlotTools.Spiders.Count} plots to {path}";
                });
            else menu.AddDisabledItem(new GUIContent("Save these plots as a set…"));
            void Load(string path, bool replace)
            {
                int added = PlotTools.LoadSet(path, replace, out string problem);
                setStatus = added < 0 ? problem : $"{added} plots loaded from {Path.GetFileName(path)}";
            }
            foreach (string set in PlotTools.Sets())
            {
                string path = set, name = Path.GetFileNameWithoutExtension(set);
                menu.AddItem(new GUIContent("Load/" + name + "/Add to these"), false, () => Load(path, false));
                menu.AddItem(new GUIContent("Load/" + name + "/In place of these"), false, () => Load(path, true));
            }
            menu.AddItem(new GUIContent("Load/From a file…"), false, () =>
            {
                string path = EditorUtility.OpenFilePanel("A set of plots", PlotTools.SetsDirectory, "json");
                if (!string.IsNullOrEmpty(path)) Load(path, false);
            });
            menu.AddSeparator(string.Empty);
            Physics.Event e = EventQueue.Current;
            List<EventCollections.Group> groups = EventCollections.Groups(e, new EventFilter());
            bool parts = false;
            foreach (EventCollections.Group group in groups)
            {
                bool hits = false;
                foreach (EventCollections.Entry entry in group.Entries) hits |= entry.Kind == ItemKind.Hit && entry.Count > 0;
                if (!hits) continue;
                parts = true;
                EventCollections.Group g = group;
                menu.AddItem(new GUIContent("Reference plots of/" + group.Title), false, () =>
                {
                    int made = PlotTools.ReferencePlots(e, g);
                    setStatus = $"{made} reference plots of {g.Title}: energy, time and where the hits are, for each of its collections";
                });
            }
            if (!parts) menu.AddDisabledItem(new GUIContent("Reference plots of/(the event shown has no hits)"));
            return menu;
        }

        // What can be drawn, as ROOT's tree viewer lists a tree's leaves: by kind of item and by stage
        // — the generator's particles, the simulation's, the reconstruction's are each a list of their
        // own, holding only the quantities that stage's items have values for, with its own ticks.
        // Ticks in one stage: one quantity is a histogram, two are one against the other, three or
        // more a spider plot. The same quantity ticked under two or three stages: one histogram of it,
        // the stages overlaid in their colours. Two clicks on a name draw it at once.
        [SerializeField] private int listStageIndex = -1;
        private readonly Dictionary<string, List<string>> ticks = new Dictionary<string, List<string>>();
        private static readonly Stage[] ListStages = { Stage.Generator, Stage.Simulation, Stage.Reconstruction };

        private List<string> Ticks(ItemKind kind, Stage stage)
        {
            string key = kind + "/" + stage;
            if (!ticks.TryGetValue(key, out List<string> list)) ticks[key] = list = new List<string>();
            return list;
        }

        // How many of a stage's items have a value (a number, not NaN or infinite) of each quantity:
        // worked out once per event, kind and stage.
        private Physics.Event countedFor;
        private readonly Dictionary<string, Dictionary<string, int>> valueCounts = new Dictionary<string, Dictionary<string, int>>();

        private Dictionary<string, int> ValueCounts(Physics.Event e, ItemKind kind, Stage stage)
        {
            if (!ReferenceEquals(countedFor, e)) { valueCounts.Clear(); countedFor = e; }
            string key = kind + "/" + stage;
            if (valueCounts.TryGetValue(key, out Dictionary<string, int> counts)) return counts;
            counts = new Dictionary<string, int>();
            ItemTable table = e.Table(kind);
            var items = new List<int>();
            for (int i = 0; i < table.Count; i++) if (table.Stage[i] == stage) items.Add(i);
            foreach (Quantity quantity in Quantities.For(kind))
            {
                int n = 0;
                foreach (int i in items)
                {
                    double v = quantity.Evaluate(e, i);
                    if (!double.IsNaN(v) && !double.IsInfinity(v)) n++;
                }
                counts[quantity.Name] = n;
            }
            valueCounts[key] = counts;
            return counts;
        }

        /// <summary>The Variables tab's stage and ticks, for checking over MCP.</summary>
        public Stage ListStage => ListStages[Mathf.Clamp(listStageIndex, 0, 2)];
        public void Tick(ItemKind kind, Stage stage, string quantity, bool on)
        {
            List<string> list = Ticks(kind, stage);
            if (on && !list.Contains(quantity)) list.Add(quantity);
            if (!on) list.Remove(quantity);
        }

        private void QuantityColumn()
        {
            EditorGUILayout.BeginVertical();
            var kindNames = new string[Kinds.Length];
            Physics.Event current = EventQueue.Current;
            for (int k = 0; k < Kinds.Length; k++) kindNames[k] = $"{Kinds[k]}  ({current.Count(Kinds[k])})";
            listKind = EditorGUILayout.Popup(listKind, kindNames);
            ItemKind kind = Kinds[Mathf.Clamp(listKind, 0, Kinds.Length - 1)];

            // The stage: a list of its own. At first, the first stage the event has items of.
            if (listStageIndex < 0)
            {
                listStageIndex = 0;
                for (int k = 0; k < ListStages.Length; k++) if (current.Count(kind, ListStages[k]) > 0) { listStageIndex = k; break; }
            }
            var stageNames = new string[ListStages.Length];
            for (int k = 0; k < ListStages.Length; k++)
            {
                int ticked = Ticks(kind, ListStages[k]).Count;
                stageNames[k] = $"{ListStages[k]}  ({current.Count(kind, ListStages[k]):N0} {kind.ToString().ToLowerInvariant()}s)" + (ticked > 0 ? $"   ✓ {ticked}" : "");
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                Color was = GUI.color;
                GUI.color = PlotCard.StageColour(ListStage) * 1.8f;
                GUILayout.Label(new GUIContent("Stage", "Each stage of the event — the generator's, the simulation's, the reconstruction's — is a list of its own: the quantities its items have, and its own ticks. The same quantity ticked under two stages is drawn as one histogram, the stages overlaid in their colours."), EditorStyles.boldLabel, GUILayout.Width(44));
                GUI.color = was;
                listStageIndex = EditorGUILayout.Popup(Mathf.Clamp(listStageIndex, 0, 2), stageNames, GUILayout.MinWidth(0));
            }
            Stage stage = ListStage;
            List<string> chosenHere = Ticks(kind, stage);
            int items = current.Count(kind, stage);

            // above the canvas, the list takes at most about a third of the window, so the plots stay in
            // view, until its grip is dragged: then as tall as it was dragged to
            float listHeight = variablesHeight > 0f ? variablesHeight : Mathf.Clamp(position.height * 0.3f - 60f, 60f, 170f);
            quantityScroll = hosted ? EditorGUILayout.BeginScrollView(quantityScroll, EditorStyles.helpBox, GUILayout.Height(listHeight)) : EditorGUILayout.BeginScrollView(quantityScroll, EditorStyles.helpBox);
            if (items == 0)
                EditorGUILayout.LabelField($"The event shown has no {stage.ToString().ToLowerInvariant()} {kind.ToString().ToLowerInvariant()}s. Choose another stage or kind above.", EditorStyles.wordWrappedMiniLabel);
            else
            {
                Dictionary<string, int> counts = ValueCounts(current, kind, stage);
                int without = 0;
                foreach (Quantity quantity in Quantities.For(kind))
                {
                    int has = counts.TryGetValue(quantity.Name, out int n) ? n : 0;
                    if (has == 0) { without++; continue; } // nothing of this stage has it: not one of its variables
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        bool was = chosenHere.Contains(quantity.Name);
                        bool now = GUILayout.Toggle(was, GUIContent.none, GUILayout.Width(16));
                        if (now != was) Tick(kind, stage, quantity.Name, now);
                        string title = RootText.Plain(quantity.Title);
                        string line = quantity.Name + (title != quantity.Name ? "   " + title : "") + (quantity.Unit.Length > 0 ? $"  [{quantity.Unit}]" : "");
                        // where else it is ticked: the stages it will be overlaid with
                        var elsewhere = new List<string>();
                        foreach (Stage other in ListStages) if (other != stage && Ticks(kind, other).Contains(quantity.Name)) elsewhere.Add(other.ToString().ToLowerInvariant());
                        if (elsewhere.Count > 0) line += "   ✓ also " + string.Join(", ", elsewhere);
                        if (GUILayout.Button(new GUIContent(line, $"{has:N0} of {items:N0} {stage.ToString().ToLowerInvariant()} {kind.ToString().ToLowerInvariant()}s have it. Tick to choose it; click twice to draw it at once."), EditorStyles.label, GUILayout.MinWidth(0)))
                        {
                            bool twice = lastClicked == stage + quantity.Name && EditorApplication.timeSinceStartup - lastClick < 0.4;
                            lastClicked = stage + quantity.Name;
                            lastClick = EditorApplication.timeSinceStartup;
                            if (twice) PlotTools.Draw(kind, new[] { quantity.Name }, stage.ToString());
                            else Tick(kind, stage, quantity.Name, !was);
                        }
                        if (has < items) GUILayout.Label($"{has:N0}", EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                    }
                }
                if (without > 0) EditorGUILayout.LabelField($"{without} quantities left out: no {stage.ToString().ToLowerInvariant()} {kind.ToString().ToLowerInvariant()} of this event has a value of them.", EditorStyles.wordWrappedMiniLabel);
            }
            EditorGUILayout.EndScrollView();
            if (hosted) variablesHeight = EventsWindow.ListGrip(variablesHeight, listHeight, this);

            // What Draw will make, said on the button.
            var stagesTicked = new List<Stage>();
            foreach (Stage one in ListStages) if (Ticks(kind, one).Count > 0) stagesTicked.Add(one);
            string what;
            if (stagesTicked.Count == 0) what = "Draw";
            else if (stagesTicked.Count == 1)
            {
                List<string> c = Ticks(kind, stagesTicked[0]);
                string s0 = stagesTicked[0].ToString().ToLowerInvariant();
                what = c.Count == 1 ? $"Draw {c[0]} ({s0})" : c.Count == 2 ? $"Draw {c[1]} against {c[0]} ({s0})" : $"Draw a spider of {c.Count} ({s0})";
            }
            else
            {
                var all = new List<string>();
                foreach (Stage one in stagesTicked) foreach (string q in Ticks(kind, one)) if (!all.Contains(q)) all.Add(q);
                what = all.Count == 1 ? $"Draw {all[0]}: {string.Join(" against ", stagesTicked).ToLowerInvariant()}, overlaid" : $"Draw {all.Count} histograms, the stages that tick each overlaid";
            }
            // Draw, One plot each and Clear on one line, alike (Draw was a larger button on a line of its own).
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(stagesTicked.Count == 0))
                {
                    if (GUILayout.Button(new GUIContent(what, "Ticks under one stage: one quantity is a histogram, two the second against the first, three or more a spider plot. Ticks under several stages: a histogram of each quantity, the stages that tick it overlaid in their colours."), EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
                    {
                        if (stagesTicked.Count == 1) PlotTools.Draw(kind, new List<string>(Ticks(kind, stagesTicked[0])), stagesTicked[0].ToString());
                        else
                        {
                            var order = new List<string>();
                            foreach (Stage one in stagesTicked) foreach (string q in Ticks(kind, one)) if (!order.Contains(q)) order.Add(q);
                            foreach (string q in order)
                            {
                                var with = new List<Stage>();
                                foreach (Stage one in stagesTicked) if (Ticks(kind, one).Contains(q)) with.Add(one);
                                PlotTools.Draw(kind, new[] { q }, HistogramDef.StageText(with));
                            }
                        }
                    }
                    if (GUILayout.Button(new GUIContent("One plot each", "A histogram of every quantity ticked, for each stage it is ticked under, each on its own."), EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
                        foreach (Stage one in stagesTicked) foreach (string q in Ticks(kind, one)) PlotTools.Draw(kind, new[] { q }, one.ToString());
                }
                // Usable whenever there are plots: it was greyed out with nothing ticked, and only unticked,
                // so a click on it left every plot there.
                bool plotsShown = PlotTools.Plots.Count + PlotTools.Spiders.Count > 0;
                using (new EditorGUI.DisabledScope(stagesTicked.Count == 0 && !plotsShown))
                    if (GUILayout.Button(new GUIContent("Clear", "Remove every plot, and untick everything in every stage."), EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
                    {
                        foreach (Stage one in ListStages) Ticks(kind, one).Clear();
                        RemoveEvery();
                    }
                GUILayout.FlexibleSpace();
            }
            List<string> here = Ticks(kind, stage);
            if (stagesTicked.Count == 1 && here.Count == 3 && GUILayout.Button(new GUIContent($"Draw {here[0]}, {here[1]}, {here[2]} as boxes in the scene",
                    "A three-dimensional histogram (ROOT's TH3) drawn as boxes, each bin's by its content, in the scene — in the detector's own frame when the three are x, y, z, so it lights up where the hits are."), EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
            {
                LiveHistogram cube = PlotTools.DrawCube(kind, new List<string>(here));
                if (cube != null) { cube.Definition.Stage = stage.ToString(); PlotTools.Redefine(cube); }
            }
            EditorGUILayout.LabelField("Ranges are taken from the event shown. The same quantity ticked under two stages is drawn once, the stages overlaid.", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.EndVertical();
        }
    }
}
