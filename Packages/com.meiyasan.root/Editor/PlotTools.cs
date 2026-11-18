using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using RootView.Bridge;
using RootView.Physics;
using RootView.Plots;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>What comparing a live histogram with ROOT's of the same definition found.</summary>
    public sealed class RootCheck
    {
        public bool Ran;
        public string Problem;
        /// <summary>Bins (under- and overflow included) compared, and how many differ.</summary>
        public int Bins, Different;
        public double LargestDifference;
        /// <summary>The largest difference between the bins' errors here and in ROOT (rounding: see where it is filled).</summary>
        public double LargestErrorDifference;
        public double RootEntries, RootMean, RootStdDev;
        public bool Identical => Ran && Problem == null && Different == 0;

        public override string ToString() => !Ran ? "not checked" : Problem ?? (Different == 0
            ? $"identical to ROOT's in all {Bins} bins (under- and overflow included)" + (LargestErrorDifference > 0 ? $", errors to {LargestErrorDifference:G2}" : "") + $"; ROOT: {RootEntries:0} entries, mean {RootMean:G6}, std dev {RootStdDev:G6}"
            : $"{Different} of {Bins} bins differ from ROOT's, by up to {LargestDifference:G4}");
    }

    /// <summary>
    /// The plots that are being filled: live histograms following the event queue. Their
    /// definitions are kept between sessions with the rest of what is being looked at. Any of them
    /// can be booked in ROOT itself, with the same binning and the same values, and compared.
    /// </summary>
    [InitializeOnLoad]
    public static class PlotTools
    {
        // The lists themselves are in the runtime (PlotBook), so that a panel over the game can draw
        // the same plots; adding, removing and keeping them is done here.
        private static List<LiveHistogram> plots => PlotBook.Histograms;

        [Serializable]
        private sealed class Kept
        {
            public List<HistogramDef> Plots = new List<HistogramDef>();
            public List<SpiderDef> Spiders = new List<SpiderDef>();
        }

        static PlotTools()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            AssemblyReloadEvents.beforeAssemblyReload -= Save;
            AssemblyReloadEvents.beforeAssemblyReload += Save;
            // The plots drawn as things in the scene follow the list: added, removed, redefined, or
            // given another option. Cheap when nothing changed.
            EditorApplication.update -= SyncScene;
            EditorApplication.update += SyncScene;
            EditorApplication.quitting -= Save;
            EditorApplication.quitting += Save;
            Restore();
        }

        public static IReadOnlyList<LiveHistogram> Plots => plots;

        private static List<SpiderPlot> spiders => PlotBook.Spiders;
        public static IReadOnlyList<SpiderPlot> Spiders => spiders;

        public static SpiderPlot Add(SpiderDef definition)
        {
            if (string.IsNullOrEmpty(definition.Id)) definition.Id = Guid.NewGuid().ToString("N");
            var spider = new SpiderPlot(definition);
            spiders.Add(spider);
            spider.Listen();
            Changed?.Invoke();
            Added?.Invoke(definition.Id);
            return spider;
        }

        public static void Remove(SpiderPlot spider)
        {
            if (!spiders.Remove(spider)) return;
            spider.StopListening();
            Changed?.Invoke();
            Removed?.Invoke(spider.Definition.Id);
        }

        /// <summary>Raised with a plot's <c>Id</c> when it is added (drawn, or made with "+ plot").</summary>
        public static event Action<string> Added;

        /// <summary>Raised with a plot's <c>Id</c> when it is removed.</summary>
        public static event Action<string> Removed;

        /// <summary>The plot (a <see cref="LiveHistogram"/> or a <see cref="SpiderPlot"/>) with this id, or null.</summary>
        public static object Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (LiveHistogram plot in plots)
                if (plot.Definition.Id == id) return plot;
            foreach (SpiderPlot spider in spiders)
                if (spider.Definition.Id == id) return spider;
            return null;
        }

        /// <summary>
        /// Draws some quantities of one kind of item, the way ROOT's tree viewer does from the
        /// leaves that are chosen: one quantity is a histogram of it, two are one against the
        /// other, three or more are a spider plot. Ranges are taken from the event shown.
        /// </summary>
        public static void Draw(ItemKind kind, IReadOnlyList<string> quantities) => Draw(kind, quantities, string.Empty);

        /// <summary>
        /// As <see cref="Draw(ItemKind, IReadOnlyList{string})"/>, of one stage's items ("Generator",
        /// "Simulation", "Reconstruction"), of each stage overlaid (<see cref="HistogramDef.EachStage"/>),
        /// or of the stages shown, all together (empty). A spider plot has no stage of its own.
        /// </summary>
        public static void Draw(ItemKind kind, IReadOnlyList<string> quantities, string stage)
        {
            if (quantities == null || quantities.Count == 0) return;
            if (quantities.Count < 3 && !string.IsNullOrEmpty(stage))
            {
                HistogramDef staged = Define(kind, quantities);
                staged.Stage = stage;
                if (staged.OneStage(out Stage only))
                {
                    // ranges from that stage's own values
                    if (FitRange(kind, staged.X, out double low, out double high, only)) staged.XBins = new Binning(staged.XBins.Bins, low, high);
                    if (staged.Dimensions == 2 && FitRange(kind, staged.Y, out double ylow, out double yhigh, only)) staged.YBins = new Binning(staged.YBins.Bins, ylow, yhigh);
                    staged.Name += "  (" + only.ToString().ToLowerInvariant() + ")";
                }
                else if (staged.ComparesStages) staged.Name += "  (" + string.Join(" and ", staged.Stages()).ToLowerInvariant() + ")";
                Add(staged);
                return;
            }
            if (quantities.Count >= 3)
            {
                Add(new SpiderDef { Name = string.Join(", ", quantities), Kind = kind, Quantities = new List<string>(quantities) });
                return;
            }
            Add(Define(kind, quantities));
        }

        /// <summary>
        /// A histogram of three quantities (ROOT's TH3), drawn as boxes in the scene: of hit positions
        /// x, y, z, in the detector's own frame when those are the quantities, so that it lights up
        /// where the hits are.
        /// </summary>
        public static LiveHistogram DrawCube(ItemKind kind, IReadOnlyList<string> quantities)
        {
            if (quantities == null || quantities.Count < 3) return null;
            HistogramDef definition = Define(kind, new[] { quantities[0], quantities[1] });
            definition.Z = quantities[2];
            FitRange(kind, quantities[2], out double zlow, out double zhigh);
            definition.ZBins = new Binning(24, zlow, zhigh);
            definition.XBins.Bins = definition.YBins.Bins = 24;
            definition.DrawOption = DrawOptions.Box2;
            definition.InDetectorFrame = quantities[0] == "x" && quantities[1] == "y" && quantities[2] == "z";
            definition.Name = $"{quantities[0]}, {quantities[1]}, {quantities[2]}";
            return Add(definition);
        }

        private static HistogramDef Define(ItemKind kind, IReadOnlyList<string> quantities)
        {
            var definition = new HistogramDef { Kind = kind, X = quantities[0], Accumulate = true };
            FitRange(kind, quantities[0], out double low, out double high);
            definition.XBins = new Binning(quantities.Count == 1 ? 40 : 48, low, high);
            if (quantities.Count == 2)
            {
                definition.Y = quantities[1];
                FitRange(kind, quantities[1], out double ylow, out double yhigh);
                definition.YBins = new Binning(36, ylow, yhigh);
                definition.Name = $"{quantities[1]} against {quantities[0]}";
            }
            else definition.Name = quantities[0];
            return definition;
        }

        // ---- sets of plots: saved, shared, loaded again --------------------------------------------

        /// <summary>
        /// A set of plots as a file: what each is of, how it is binned and drawn — the definitions and
        /// nothing of any event. Saved from the plots that are there and loaded into any session, so
        /// that a group shows the same plots: a reference set for the trackers, one for the
        /// calorimeters, a shift's standard page. A plot that names a collection applies to files that
        /// have it; one that names none applies anywhere.
        /// </summary>
        [Serializable]
        public sealed class PlotSet
        {
            public int rootviewPlotSet = 1;
            public string Name = string.Empty;
            public string Note = string.Empty;
            public List<HistogramDef> Plots = new List<HistogramDef>();
            public List<SpiderDef> Spiders = new List<SpiderDef>();
        }

        /// <summary>Where sets are kept by default and listed from: beside the project's other per-user settings; a set can be saved anywhere and shared.</summary>
        public static string SetsDirectory => Path.Combine(Toolchain.ProjectDirectory, "UserSettings", "RootView-plot-sets");

        /// <summary>The sets in <see cref="SetsDirectory"/>, by file.</summary>
        public static List<string> Sets()
        {
            var found = new List<string>();
            if (Directory.Exists(SetsDirectory)) found.AddRange(Directory.GetFiles(SetsDirectory, "*.json"));
            found.Sort(StringComparer.OrdinalIgnoreCase);
            return found;
        }

        /// <summary>A set as the text of its file.</summary>
        public static string Write(PlotSet set) => JsonUtility.ToJson(set, true);

        /// <summary>A set from the text of its file, or null with the reason.</summary>
        public static PlotSet Read(string text, out string problem)
        {
            problem = null;
            PlotSet set;
            try
            {
                set = JsonUtility.FromJson<PlotSet>(text);
            }
            catch (Exception failure)
            {
                problem = "The set could not be read: " + failure.Message;
                return null;
            }
            if (set == null || set.rootviewPlotSet < 1 || set.Plots == null || set.Spiders == null || (set.Plots.Count == 0 && set.Spiders.Count == 0))
            {
                problem = "That file holds no plots of RootView's.";
                return null;
            }
            return set;
        }

        /// <summary>Writes the plots that are there as a set.</summary>
        public static void SaveSet(string path, string name, string note = "")
        {
            var set = new PlotSet { Name = name ?? string.Empty, Note = note ?? string.Empty };
            foreach (LiveHistogram plot in plots) set.Plots.Add(plot.Definition);
            foreach (SpiderPlot spider in spiders) set.Spiders.Add(spider.Definition);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, Write(set));
        }

        /// <summary>Loads a set: its plots are added to those there, or take their place. How many were added; -1 with the reason if the file is not a set.</summary>
        public static int LoadSet(string path, bool replace, out string problem)
        {
            PlotSet set;
            try
            {
                set = Read(File.ReadAllText(path), out problem);
            }
            catch (IOException failure)
            {
                problem = "The set could not be read: " + failure.Message;
                return -1;
            }
            if (set == null) return -1;
            if (replace)
            {
                foreach (LiveHistogram plot in new List<LiveHistogram>(plots)) Remove(plot);
                foreach (SpiderPlot spider in new List<SpiderPlot>(spiders)) Remove(spider);
            }
            int added = 0;
            foreach (HistogramDef definition in set.Plots)
            {
                if (definition == null) continue;
                definition.Id = string.Empty; // a plot of this session, with an id of its own
                Add(definition);
                added++;
            }
            foreach (SpiderDef definition in set.Spiders)
            {
                if (definition == null || definition.Quantities == null) continue;
                definition.Id = string.Empty;
                Add(definition);
                added++;
            }
            return added;
        }

        /// <summary>
        /// Reference plots of the hits of one part of the detector, made from the event shown: for each
        /// of the part's hit collections its energy deposits, its hit times, and where the hits are —
        /// along z and round φ when the collection is longer than it is wide (a barrel), across x and y
        /// when it is not (a disk, a wall). Ranges are the collection's own. The axes come from where
        /// the hits lie, not from what anything is called: the same for any detector. How many plots.
        /// </summary>
        public static int ReferencePlots(Physics.Event e, EventCollections.Group part)
        {
            int made = 0;
            foreach (EventCollections.Entry entry in part.Entries)
            {
                if (entry.Kind != ItemKind.Hit || entry.Count == 0) continue;
                double Low(string q) => Range(e, entry.Name, q).low;
                double High(string q) => Range(e, entry.Name, q).high;
                (double low, double high) z = Range(e, entry.Name, "z"), r = Range(e, entry.Name, "r");
                bool barrel = z.high - z.low > 2 * (r.high - r.low);
                Add(new HistogramDef
                {
                    Name = entry.Name + ": energy", Kind = ItemKind.Hit, Collection = entry.Name, X = "edep", XBins = new Binning(50, 0, Math.Max(High("edep"), 1e-9)), Accumulate = true,
                });
                Add(new HistogramDef
                {
                    Name = entry.Name + ": time", Kind = ItemKind.Hit, Collection = entry.Name, X = "t", XBins = new Binning(50, Low("t"), High("t")), Accumulate = true,
                });
                Add(barrel
                    ? new HistogramDef
                    {
                        Name = entry.Name + ": φ against z", Kind = ItemKind.Hit, Collection = entry.Name, X = "z", Y = "phi", XBins = new Binning(48, z.low, z.high),
                        YBins = new Binning(36, -Math.PI, Math.PI), Accumulate = true,
                    }
                    : new HistogramDef
                    {
                        Name = entry.Name + ": y against x", Kind = ItemKind.Hit, Collection = entry.Name, X = "x", Y = "y", XBins = new Binning(40, Low("x"), High("x")),
                        YBins = new Binning(40, Low("y"), High("y")), Accumulate = true,
                    });
                made += 3;
            }
            return made;
        }

        // The range of a quantity over one collection's hits, with a little room; 0..1 if it has none.
        private static (double low, double high) Range(Physics.Event e, string collection, string quantity)
        {
            if (!Quantities.TryGet(ItemKind.Hit, quantity, out Quantity q)) return (0, 1);
            double low = double.MaxValue, high = double.MinValue;
            for (int i = 0; i < e.Hits.Count; i++)
            {
                if (e.CollectionName(ItemKind.Hit, i) != collection) continue;
                double v = q.Evaluate(e, i);
                if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                low = Math.Min(low, v);
                high = Math.Max(high, v);
            }
            if (!(high >= low)) return (0, 1);
            double room = high > low ? 0.05 * (high - low) : Math.Max(1e-9, Math.Abs(high) * 0.05);
            return (quantity == "edep" ? 0 : low - room, high + room);
        }

        /// <summary>Raised when a plot was added, removed or redefined.</summary>
        public static event Action Changed;

        private static void SyncScene()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            PlotObjects.Sync(plots);
        }

        public static LiveHistogram Add(HistogramDef definition)
        {
            if (string.IsNullOrEmpty(definition.Id)) definition.Id = Guid.NewGuid().ToString("N");
            var plot = new LiveHistogram(definition);
            plots.Add(plot);
            plot.Listen();
            Changed?.Invoke();
            Added?.Invoke(definition.Id);
            return plot;
        }

        /// <summary>Puts a plot at another place in the list (the canvas draws them in this order).</summary>
        public static void Move(LiveHistogram plot, int toIndex)
        {
            int from = plots.IndexOf(plot);
            if (from < 0) return;
            toIndex = Mathf.Clamp(toIndex, 0, plots.Count - 1);
            if (toIndex == from) return;
            plots.RemoveAt(from);
            plots.Insert(toIndex, plot);
            Changed?.Invoke();
        }

        /// <summary>Puts a spider plot at another place among the spiders.</summary>
        public static void Move(SpiderPlot spider, int toIndex)
        {
            int from = spiders.IndexOf(spider);
            if (from < 0) return;
            toIndex = Mathf.Clamp(toIndex, 0, spiders.Count - 1);
            if (toIndex == from) return;
            spiders.RemoveAt(from);
            spiders.Insert(toIndex, spider);
            Changed?.Invoke();
        }

        public static void Remove(LiveHistogram plot)
        {
            if (!plots.Remove(plot)) return;
            plot.StopListening();
            Changed?.Invoke();
            Removed?.Invoke(plot.Definition.Id);
        }

        /// <summary>Gives a plot another name (its title), keeping what it holds; saved with the plots.</summary>
        public static void Rename(LiveHistogram plot, string name)
        {
            if (plot == null || string.IsNullOrWhiteSpace(name) || name.Trim() == plot.Definition.Name) return;
            plot.Rename(name);
            Changed?.Invoke();
        }

        /// <summary>A plot made anew from its (edited) definition, in the same place in the list.</summary>
        public static LiveHistogram Redefine(LiveHistogram plot)
        {
            int at = plots.IndexOf(plot);
            if (at < 0) return plot;
            plot.StopListening();
            var made = new LiveHistogram(plot.Definition);
            plots[at] = made;
            made.Listen();
            Changed?.Invoke();
            return made;
        }

        /// <summary>The range the current event's values of a quantity have, with a little room: for setting an axis.</summary>
        public static bool FitRange(ItemKind kind, string quantity, out double low, out double high) => FitRange(kind, quantity, out low, out high, null);

        /// <summary>As <see cref="FitRange(ItemKind, string, out double, out double)"/>, over the items of one stage alone.</summary>
        public static bool FitRange(ItemKind kind, string quantity, out double low, out double high, Stage? only)
        {
            low = 0;
            high = 1;
            Physics.Event current = EventQueue.Current;
            if (!Quantities.TryGet(kind, quantity, out Quantity q) || current.Count(kind) == 0) return false;
            double least = double.PositiveInfinity, most = double.NegativeInfinity;
            ItemTable table = current.Table(kind);
            for (int i = 0; i < current.Count(kind); i++)
            {
                if (only.HasValue && table.Stage[i] != only.Value) continue;
                double value = q.Evaluate(current, i);
                if (double.IsNaN(value) || double.IsInfinity(value)) continue;
                least = Math.Min(least, value);
                most = Math.Max(most, value);
            }
            if (least > most) return false;
            double room = most > least ? 0.05 * (most - least) : Math.Max(0.5, 0.05 * Math.Abs(most));
            // Round outward to the tick spacing, so that the axis ends on round numbers.
            double step = AxisTicks.Step(least - room, most + room, 8);
            low = least >= 0 && least - room < 0 ? 0 : Math.Floor((least - room) / step) * step;
            high = Math.Ceiling((most + room) / step) * step;
            return true;
        }

        // ---- the same histogram, made by ROOT -----------------------------------------------------

        /// <summary>
        /// Books the plot's histogram in ROOT (through the bridge) and fills it with the same values
        /// in the same order — the current event's selected items, all of them — and compares it,
        /// bin by bin, with a histogram filled here from the same values.
        /// </summary>
        public static RootCheck CheckInRoot(LiveHistogram plot)
        {
            var check = new RootCheck { Ran = true };
            if (plot.Problem != null)
            {
                check.Problem = plot.Problem;
                return check;
            }
            if (!Toolchain.BridgeIsBuilt || !Toolchain.BridgeCapabilities.Has("histCheck"))
            {
                check.Problem = "The bridge to ROOT is not built, or was built before it could do this: ROOT > Toolchain > Build Bridge.";
                return check;
            }
            plot.Selection(out double[] xs, out double[] ys, out double[] zs, out double[] ws);
            return CheckInRoot(plot.Definition, xs, ys, ws, zs);
        }

        /// <summary>
        /// ROOT's own picture of a plot's histogram — booked and filled through the bridge with the
        /// same values, drawn with the plot's option (COLZ, LEGO2, BOX2 …) on a canvas — as a texture,
        /// or null with the reason. ROOT's rendering of the same thing, beside RootView's.
        /// </summary>
        public static Texture2D RootPicture(LiveHistogram plot, out string problem, int width = 800, int height = 600)
        {
            problem = null;
            if (plot.Problem != null) { problem = plot.Problem; return null; }
            if (!Toolchain.BridgeIsBuilt || !Toolchain.BridgeCapabilities.Has("histCheck")) { problem = "The bridge to ROOT is not built: ROOT > Toolchain > Build Bridge."; return null; }
            plot.Selection(out double[] xs, out double[] ys, out double[] zs, out double[] ws);
            HistogramDef d = plot.Definition;
            IHistogram h = plot.Histogram;
            string png = Path.Combine(Path.GetTempPath(), "rootview-hist-" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                var more = new List<string> { "--draw", d.Option, "--png", png, "--size", $"{width},{height}", "--title", d.Name, "--xtitle", h.XLabel ?? "", "--ytitle", h.YLabel ?? "" };
                if (d.Dimensions >= 3) { more.Add("--ztitle"); more.Add(h.ZLabel ?? ""); }
                RootCheck check = CheckInRoot(d, xs, ys, ws, zs, more);
                if (check.Problem != null && !File.Exists(png)) { problem = check.Problem; return null; }
                if (!File.Exists(png)) { problem = "ROOT drew nothing."; return null; }
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, name = "ROOT: " + d.Name };
                texture.LoadImage(File.ReadAllBytes(png));
                return texture;
            }
            finally
            {
                try { if (File.Exists(png)) File.Delete(png); } catch (IOException) { }
            }
        }

        /// <summary>The same for any values: a histogram of a definition's binning filled here and in ROOT.</summary>
        /// <summary>A fit of a plot's histogram, by ROOT: its parameters with their errors, its chi-square, and its curve.</summary>
        public sealed class FitResult
        {
            public string Formula, Method, Problem;
            public double Low, High, Chi2, Probability;
            public int Ndf, Status;
            public string[] Names = new string[0];
            public double[] Values = new double[0], Errors = new double[0], X = new double[0], Y = new double[0];

            /// <summary>The lines a plot writes beside the curve: as ROOT's fit box.</summary>
            public string[] Lines()
            {
                var lines = new List<string> { Formula + (Status != 0 ? "  (did not converge)" : ""), $"χ² / ndf   {Chi2:G4} / {Ndf}", Ndf > 0 ? $"Prob   {Probability:G3}" : "Prob   – (no degree of freedom)" };
                for (int i = 0; i < Names.Length; i++) lines.Add($"{Names[i]}   {Values[i]:G4} ± {Errors[i]:G2}");
                return lines.ToArray();
            }
        }

        /// <summary>
        /// The functions offered for a fit, as ROOT names them; any other formula a TF1 takes can be
        /// written too ("[0]*exp(-x/[1])+[2]").
        /// </summary>
        public static readonly (string Name, string Formula)[] FitFunctions =
        {
            ("Gaussian", "gaus"), ("Exponential", "expo"), ("Landau", "landau"),
            ("Straight line", "pol1"), ("Parabola", "pol2"), ("Cubic", "pol3"),
            ("Gaussian on a line", "gaus(0)+pol1(3)"), ("Two Gaussians", "gaus(0)+gaus(3)"),
        };

        /// <summary>
        /// Fits a one-dimensional plot's histogram in ROOT (the bridge books it, fills it with this
        /// event's selected values, and fits it: TH1::Fit), over its whole axis or a part of it.
        /// </summary>
        public static FitResult Fit(LiveHistogram plot, string formula, double? low = null, double? high = null, bool likelihood = false)
        {
            var fit = new FitResult { Formula = formula };
            if (plot.Problem != null) { fit.Problem = plot.Problem; return fit; }
            if (plot.Definition.Dimensions != 1) { fit.Problem = "Only a one-dimensional histogram is fitted so far."; return fit; }
            if (!Toolchain.BridgeIsBuilt || !Toolchain.BridgeCapabilities.Has("histFit")) { fit.Problem = "The bridge to ROOT is not built, or was built before it could fit: ROOT > Toolchain > Build Bridge."; return fit; }
            plot.Selection(out double[] xs, out double[] ys, out double[] zs, out double[] ws);
            var number = System.Globalization.CultureInfo.InvariantCulture;
            var more = new List<string> { "--fit", formula, "--fit-method", likelihood ? "likelihood" : "chi2" };
            if (low.HasValue && high.HasValue && high.Value > low.Value)
            {
                more.Add("--fit-range");
                more.Add(string.Format(number, "{0:R},{1:R}", low.Value, high.Value));
            }
            JObject answer = null;
            RootCheck check = CheckInRoot(plot.Definition, xs, ys, ws, zs, more, json => answer = json);
            if (answer == null || !(answer["fit"] is JObject f)) { fit.Problem = check.Problem ?? "ROOT returned no fit."; return fit; }
            if (f["problem"] != null) { fit.Problem = f.Value<string>("problem") + ": " + formula; return fit; }
            fit.Method = f.Value<string>("method");
            fit.Low = f.Value<double>("low");
            fit.High = f.Value<double>("high");
            fit.Status = f.Value<int>("status");
            fit.Chi2 = f.Value<double>("chi2");
            fit.Ndf = f.Value<int>("ndf");
            fit.Probability = f.Value<double>("probability");
            fit.Names = f["names"].ToObject<string[]>();
            fit.Values = f["values"].ToObject<double[]>();
            fit.Errors = f["errors"].ToObject<double[]>();
            fit.X = f["x"].ToObject<double[]>();
            fit.Y = f["y"].ToObject<double[]>();
            return fit;
        }

        public static RootCheck CheckInRoot(HistogramDef definition, double[] xs, double[] ys, double[] ws, double[] zs = null, List<string> more = null, Action<JObject> answered = null)
        {
            var check = new RootCheck { Ran = true };
            string file = Path.Combine(Path.GetTempPath(), "rootview-hist-" + Guid.NewGuid().ToString("N") + ".bin");
            try
            {
                int dimensions = definition.Dimensions;
                bool two = dimensions >= 2, three = dimensions >= 3 && zs != null;
                using (var w = new BinaryWriter(File.Create(file)))
                {
                    w.Write((long)xs.Length);
                    foreach (double v in xs) w.Write(v);
                    if (two)
                        foreach (double v in ys) w.Write(v);
                    if (three)
                        foreach (double v in zs) w.Write(v);
                    foreach (double v in ws) w.Write(v);
                }
                var number = System.Globalization.CultureInfo.InvariantCulture;
                string Bins(Binning b) => string.Format(number, "{0},{1:R},{2:R}", b.Bins, b.Low, b.High);
                var arguments = new List<string> { "hist", "--values", file, "--bins", Bins(definition.XBins) };
                if (two)
                {
                    arguments.Add("--ybins");
                    arguments.Add(Bins(definition.YBins));
                }
                if (three)
                {
                    arguments.Add("--zbins");
                    arguments.Add(Bins(definition.ZBins));
                }
                if (more != null) arguments.AddRange(more);
                BridgeResult result = Toolchain.RunBridge(arguments.ToArray());
                if (!result.Ok)
                {
                    check.Problem = "ROOT could not make the histogram: " + result.Error;
                    return check;
                }
                answered?.Invoke(result.Json);
                var contents = (JArray)result.Json["contents"];
                check.RootEntries = result.Json.Value<double>("entries");
                check.RootMean = result.Json.Value<double>("mean");
                check.RootStdDev = two ? 0 : result.Json.Value<double>("stdDev");
                check.Bins = contents.Count;
                if (three)
                {
                    var mine = new Hist3D("check", definition.XBins, definition.YBins, definition.ZBins);
                    for (int i = 0; i < xs.Length; i++) mine.Fill(xs[i], ys[i], zs[i], ws[i]);
                    for (int g = 0; g < contents.Count && g < mine.GlobalBins; g++) Compare(check, mine.ContentAt(g), (double)contents[g]);
                    if (contents.Count != mine.GlobalBins) check.Problem = $"ROOT has {contents.Count} bins, this histogram {mine.GlobalBins}";
                    else if (Math.Abs(mine.Entries - check.RootEntries) > 0) check.Problem = $"entries differ: {mine.Entries} here, {check.RootEntries} in ROOT";
                }
                else if (two)
                {
                    var mine = new Hist2D("check", definition.XBins, definition.YBins);
                    for (int i = 0; i < xs.Length; i++) mine.Fill(xs[i], ys[i], ws[i]);
                    int nx = definition.XBins.Bins + 2;
                    for (int g = 0; g < contents.Count; g++) Compare(check, mine.Content(g % nx - 1, g / nx - 1), (double)contents[g]);
                    if (Math.Abs(mine.Entries - check.RootEntries) > 0) check.Problem = $"entries differ: {mine.Entries} here, {check.RootEntries} in ROOT";
                }
                else
                {
                    var mine = new Hist1D("check", definition.XBins);
                    for (int i = 0; i < xs.Length; i++) mine.Fill(xs[i], ws[i]);
                    var errors = (JArray)result.Json["errors"];
                    for (int bin = 0; bin < contents.Count; bin++)
                    {
                        Compare(check, mine.Content(bin - 1), (double)contents[bin]);
                        // Errors are roots of sums of w * w, which a compiler may work out in one fused
                        // step or in two: equal to the last bit or two, and held to that.
                        double error = mine.Error(bin - 1), rootError = (double)errors[bin];
                        check.LargestErrorDifference = Math.Max(check.LargestErrorDifference, Math.Abs(error - rootError));
                        if (Math.Abs(error - rootError) > 1e-13 * Math.Max(1, Math.Abs(rootError))) check.Different++;
                    }
                    if (Math.Abs(mine.Entries - check.RootEntries) > 0) check.Problem = $"entries differ: {mine.Entries} here, {check.RootEntries} in ROOT";
                    else if (Math.Abs(mine.Mean - check.RootMean) > 1e-12 * Math.Max(1, Math.Abs(check.RootMean))) check.Problem = $"means differ: {mine.Mean:R} here, {check.RootMean:R} in ROOT";
                    else if (Math.Abs(mine.StdDev - check.RootStdDev) > 1e-9 * Math.Max(1, Math.Abs(check.RootStdDev))) check.Problem = $"standard deviations differ: {mine.StdDev:R} here, {check.RootStdDev:R} in ROOT";
                }
                return check;
            }
            catch (Exception failure)
            {
                check.Problem = "The comparison with ROOT failed: " + failure.Message;
                return check;
            }
            finally
            {
                try
                {
                    if (File.Exists(file)) File.Delete(file);
                }
                catch (IOException)
                {
                    // left in the temporary directory
                }
            }
        }

        // Contents are sums of the same doubles in the same order on both sides: equal, not nearly equal.
        private static void Compare(RootCheck check, double mine, double roots)
        {
            double difference = Math.Abs(mine - roots);
            if (difference == 0) return;
            check.Different++;
            check.LargestDifference = Math.Max(check.LargestDifference, difference);
        }

        // ---- kept ------------------------------------------------------------------------------------

        // Each experiment's scene keeps its own plots (ExperimentScenes): the home workspace's in
        // plots.json, an experiment's in plots-<workspace>.json. Which workspace's are held now:
        private static string workspace;

        private static string PathFor(string ws)
        {
            string directory = Path.Combine(Toolchain.ProjectDirectory, "Library", "RootView");
            if (string.IsNullOrEmpty(ws) || ws == ExperimentScenes.Home) return Path.Combine(directory, "plots.json");
            return Path.Combine(directory, "plots-" + string.Join("_", ws.Split(Path.GetInvalidFileNameChars())) + ".json");
        }

        private static string KeptPath => PathFor(workspace ?? ExperimentScenes.Current);

        /// <summary>
        /// Another experiment's scene is open: the plots of the one left are kept, and the new one's
        /// taken up — or, the first time there, the same plots, emptied, to begin from.
        /// </summary>
        public static void SwitchWorkspace(string was, string now)
        {
            workspace = was;
            Save();
            workspace = now;
            if (File.Exists(KeptPath))
            {
                foreach (LiveHistogram plot in plots.ToArray()) Remove(plot);
                foreach (SpiderPlot spider in spiders.ToArray()) Remove(spider);
                Restore();
            }
            else
                foreach (LiveHistogram plot in plots) plot.Reset();
            Save();
            Changed?.Invoke();
        }

        private static void Save()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // see ToolchainSettings.Save
            try
            {
                var kept = new Kept();
                foreach (LiveHistogram plot in plots) kept.Plots.Add(plot.Definition);
                foreach (SpiderPlot spider in spiders) kept.Spiders.Add(spider.Definition);
                Directory.CreateDirectory(Path.GetDirectoryName(KeptPath));
                File.WriteAllText(KeptPath, JsonUtility.ToJson(kept));
            }
            catch (Exception failure)
            {
                Debug.LogWarning("RootView: the plots could not be kept for next time. " + failure.Message);
            }
        }

        private static void Restore()
        {
            try
            {
                // an experiment's scene with no plots of its own yet begins from the home ones
                string path = File.Exists(KeptPath) ? KeptPath : PathFor(ExperimentScenes.Home);
                if (!File.Exists(path)) return;
                Kept kept = JsonUtility.FromJson<Kept>(File.ReadAllText(path));
                if (kept == null || kept.Plots == null) return;
                foreach (HistogramDef definition in kept.Plots)
                    if (definition != null)
                    {
                        if (string.IsNullOrEmpty(definition.Id)) definition.Id = Guid.NewGuid().ToString("N");
                        var plot = new LiveHistogram(definition);
                        plots.Add(plot);
                        plot.Listen();
                    }
                if (kept.Spiders != null)
                    foreach (SpiderDef definition in kept.Spiders)
                        if (definition != null && definition.Quantities != null)
                        {
                            if (string.IsNullOrEmpty(definition.Id)) definition.Id = Guid.NewGuid().ToString("N");
                            var spider = new SpiderPlot(definition);
                            spiders.Add(spider);
                            spider.Listen();
                        }
            }
            catch (Exception failure)
            {
                Debug.LogWarning("RootView: the plots kept from last time could not be read. " + failure.Message);
            }
        }
    }
}
