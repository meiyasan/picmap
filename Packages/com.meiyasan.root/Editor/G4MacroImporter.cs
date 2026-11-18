using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RootView.Physics;
using RootView.Rendering;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// A Geant4 vis.mac read into RootView's look: its trajectory models (/vis/modeling/trajectories/)
    /// become the particle style table, its trajectory filters (/vis/filtering/trajectories/) the
    /// event filter. Read against the vocabulary of the Geant4 in use (<see cref="Geant4Vocabulary"/>),
    /// so a command that Geant4 does not have is said to be unknown, not guessed at.
    ///
    /// Every line about trajectories gets an outcome and a reason: mapped, approximated (and how),
    /// rejected (and why), or of no effect on the picture (understood, and nothing to draw). Lines
    /// about anything else — the viewer, the scene, the run — are left aside, counted apart.
    /// </summary>
    public static class G4MacroImporter
    {
        public enum Outcome
        {
            /// <summary>Not about trajectories: the viewer, the scene, a run.</summary>
            Aside,
            Mapped,
            Approximated,
            Rejected,
            NoEffect,
        }

        public struct Line
        {
            public int Number;
            public string Text;
            public Outcome Outcome;
            public string Reason;
            public override string ToString() => $"{Number,4}  {Outcome,-12} {Text}" + (string.IsNullOrEmpty(Reason) ? string.Empty : "    — " + Reason);
        }

        public sealed class Result
        {
            public readonly List<Line> Lines = new List<Line>();
            /// <summary>The look of the model in use at the end of the macro; null if it made none.</summary>
            public ParticleStyleTable Style;
            /// <summary>The filter the macro's trajectory filters amount to; null if it made none.</summary>
            public EventFilter Filter;
            public int Count(Outcome outcome) => Lines.Count(l => l.Outcome == outcome);
            /// <summary>Lines about trajectories: all but those left aside.</summary>
            public int AboutTrajectories => Lines.Count(l => l.Outcome != Outcome.Aside);
            public string Summary =>
                $"{AboutTrajectories} lines about trajectories: {Count(Outcome.Mapped)} mapped, {Count(Outcome.Approximated)} approximated, {Count(Outcome.Rejected)} rejected, {Count(Outcome.NoEffect)} of no effect; {Count(Outcome.Aside)} other lines left aside";
        }

        private const string ModelRoot = "/vis/modeling/trajectories/", FilterRoot = "/vis/filtering/trajectories/";

        // ---- what a macro builds -----------------------------------------------------------------

        private sealed class Model
        {
            public string Kind, Name;
            public readonly List<KeyValuePair<string, Color>> Scheme = new List<KeyValuePair<string, Color>>();
            public Color? DefaultColour;
            public Color LineColour;
            public float? LineWidth;
            public bool DrawLine = true, LineVisible = true, StepMarkers;
            public float StepSize;
            public Color StepColour;
            public string Attribute; // drawByAttribute: the quantity's name in RootView
            public double AttributeLow = double.MaxValue, AttributeHigh = double.MinValue;
        }

        private sealed class Filter
        {
            public string Kind, Name;
            public bool Invert, Active = true;
            public readonly List<string> Values = new List<string>();
            public string Attribute; // attributeFilter: the quantity's name in RootView
            public readonly List<(double Low, double High)> Intervals = new List<(double, double)>();
        }

        // Geant4 trajectory attributes that RootView has a quantity for: name, quantity, what a value is in.
        private static readonly Dictionary<string, string> Attributes = new Dictionary<string, string>
        {
            { "IMag", "p" }, { "PDG", "pdg" }, { "Ch", "charge" }, { "PN", "pdg" },
        };

        public static Result Import(string text, Geant4Vocabulary vocabulary)
        {
            var result = new Result();
            var models = new List<Model>();
            var filters = new List<Filter>();
            Model active = null;
            string[] lines = (text ?? string.Empty).Replace("\r", string.Empty).Split('\n');
            for (int n = 0; n < lines.Length; n++)
            {
                string raw = lines[n];
                string line = raw.Trim();
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line.Substring(0, hash).Trim();
                if (line.Length == 0) continue;
                var outcome = new Line { Number = n + 1, Text = line };
                if (!line.StartsWith(ModelRoot, StringComparison.Ordinal) && !line.StartsWith(FilterRoot, StringComparison.Ordinal) &&
                    !line.StartsWith("/vis/filtering/trajectories", StringComparison.Ordinal) && !line.StartsWith("/vis/modeling/trajectories", StringComparison.Ordinal))
                {
                    outcome.Outcome = Outcome.Aside;
                    result.Lines.Add(outcome);
                    continue;
                }
                if (line.Contains("{"))
                {
                    Say(ref outcome, Outcome.Rejected, "uses a macro alias ({…}), whose value is only known when Geant4 runs the macro");
                    result.Lines.Add(outcome);
                    continue;
                }
                string[] words = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                string command = words[0];
                string[] args = words.Skip(1).ToArray();
                if (command.StartsWith(ModelRoot, StringComparison.Ordinal) || command == "/vis/modeling/trajectories/list")
                    ModelLine(command, args, vocabulary, models, ref active, ref outcome);
                else
                    FilterLine(command, args, vocabulary, filters, ref outcome);
                result.Lines.Add(outcome);
            }
            if (active == null && models.Count > 0) active = models[models.Count - 1];
            if (active != null) result.Style = StyleOf(active, vocabulary);
            if (filters.Count > 0) result.Filter = FilterOf(filters, vocabulary);
            return result;
        }

        private static void Say(ref Line line, Outcome outcome, string reason)
        {
            line.Outcome = outcome;
            line.Reason = reason;
        }

        // ---- trajectory models -------------------------------------------------------------------

        private static void ModelLine(string command, string[] args, Geant4Vocabulary vocabulary, List<Model> models, ref Model active, ref Line line)
        {
            string rest = command.Length > ModelRoot.Length ? command.Substring(ModelRoot.Length) : string.Empty;
            if (rest == "list" || command == "/vis/modeling/trajectories/list")
            {
                Say(ref line, Outcome.NoEffect, "lists the models");
                return;
            }
            if (rest.StartsWith("create/", StringComparison.Ordinal))
            {
                string kind = rest.Substring("create/".Length);
                if (!vocabulary.ModelKinds.Contains(kind))
                {
                    Say(ref line, Outcome.Rejected, $"Geant4 {Short(vocabulary)} has no trajectory model '{kind}'");
                    return;
                }
                // Unnamed, Geant4 calls a model after its kind and how many of that kind came before it.
                var made = new Model { Kind = kind, Name = args.Length > 0 ? args[0] : kind + "-" + models.Count(m => m.Kind == kind) };
                Geant4Vocabulary.ModelDefaults defaults = vocabulary.Defaults.TryGetValue(kind, out Geant4Vocabulary.ModelDefaults found) ? found : new Geant4Vocabulary.ModelDefaults();
                made.Scheme.AddRange(defaults.Scheme);
                made.DefaultColour = defaults.DefaultColour;
                made.LineColour = defaults.LineColour;
                made.DrawLine = defaults.DrawLine;
                made.LineVisible = defaults.LineVisible;
                made.StepMarkers = defaults.DrawStepPoints;
                made.StepSize = defaults.StepPointSize;
                made.StepColour = defaults.StepPointColour;
                models.Add(made);
                active = made; // Geant4 uses the model made last, until another is selected
                if (kind == "drawByOriginVolume" || kind == "drawByEncounteredVolume")
                    Say(ref line, Outcome.Rejected, $"{kind} colours by the volumes a particle starts in or passes through, which RootView's events do not record");
                else Say(ref line, Outcome.Mapped, kind == "drawByAttribute" ? "colour by one of the particle's quantities" : "a new look, used from here on");
                return;
            }
            if (rest == "select")
            {
                Model chosen = args.Length > 0 ? models.FirstOrDefault(m => m.Name == args[0]) : null;
                if (chosen == null)
                {
                    Say(ref line, Outcome.Rejected, "selects a model this macro did not make");
                    return;
                }
                active = chosen;
                Say(ref line, Outcome.Mapped, "the look in use");
                return;
            }
            int slash = rest.IndexOf('/');
            string name = slash > 0 ? rest.Substring(0, slash) : rest;
            string verb = slash > 0 ? rest.Substring(slash + 1) : string.Empty;
            Model model = models.LastOrDefault(m => m.Name == name);
            if (model == null)
            {
                Say(ref line, Outcome.Rejected, $"a model named '{name}' was not made in this macro");
                return;
            }
            if (!vocabulary.Knows(ModelRoot + "{instance}/" + verb, model.Kind) && !IntervalCommand(model, verb, vocabulary))
            {
                Say(ref line, Outcome.Rejected, $"not a command of a {model.Kind} model in Geant4 {Short(vocabulary)}");
                return;
            }
            if (model.Kind == "drawByOriginVolume" || model.Kind == "drawByEncounteredVolume")
            {
                Say(ref line, Outcome.Rejected, $"belongs to a {model.Kind} model, which RootView does not reproduce");
                return;
            }
            ModelSetting(model, verb, args, vocabulary, ref line);
        }

        // drawByAttribute's intervals have commands of their own, made as they are added ("<model>/<interval>/setLineColour").
        private static bool IntervalCommand(Model model, string verb, Geant4Vocabulary vocabulary) =>
            model.Kind == "drawByAttribute" && verb.Contains("/") && vocabulary.Knows(ModelRoot + "{instance}/default/" + verb.Substring(verb.IndexOf('/') + 1), model.Kind);

        private static void ModelSetting(Model model, string verb, string[] args, Geant4Vocabulary vocabulary, ref Line line)
        {
            switch (verb)
            {
                case "set":
                case "setRGBA":
                {
                    if (args.Length < 2) { Say(ref line, Outcome.Rejected, "needs a key and a colour"); return; }
                    if (!ColourOf(args.Skip(1).ToArray(), verb == "setRGBA", vocabulary, out Color colour, out string problem)) { Say(ref line, Outcome.Rejected, problem); return; }
                    if (model.Kind == "drawByParticleID" && !KnownParticle(args[0], vocabulary, ref line)) return;
                    if (model.Kind == "drawByCharge" && !int.TryParse(args[0], out _)) { Say(ref line, Outcome.Rejected, $"'{args[0]}' is not a charge"); return; }
                    if (model.Kind == "drawByAttribute")
                    {
                        Say(ref line, Outcome.Approximated, "Geant4 gives each value or interval a colour of its own; RootView colours through the palette across the intervals' range");
                        return;
                    }
                    model.Scheme.RemoveAll(e => e.Key == args[0]);
                    model.Scheme.Add(new KeyValuePair<string, Color>(args[0], colour));
                    Say(ref line, Outcome.Mapped, model.Kind == "drawByCharge" ? $"charge {args[0]}" : args[0]);
                    return;
                }
                case "setDefault":
                case "setDefaultRGBA":
                {
                    if (!ColourOf(args, verb == "setDefaultRGBA", vocabulary, out Color colour, out string problem)) { Say(ref line, Outcome.Rejected, problem); return; }
                    model.DefaultColour = colour;
                    Say(ref line, Outcome.Mapped, "the colour of everything else");
                    return;
                }
                case "setAttribute":
                {
                    string attribute = args.Length > 0 ? args[0] : string.Empty;
                    if (!Attributes.TryGetValue(attribute, out string quantity) || attribute == "PN")
                    {
                        Say(ref line, Outcome.Rejected, $"the trajectory attribute '{attribute}' has no quantity in RootView");
                        return;
                    }
                    model.Attribute = quantity;
                    Say(ref line, Outcome.Mapped, $"colour by {quantity}");
                    return;
                }
                case "addInterval":
                case "addValue":
                {
                    if (model.Attribute == null) { Say(ref line, Outcome.Rejected, "an interval of an attribute RootView does not colour by"); return; }
                    if (!Range(args.Skip(1).ToArray(), verb == "addInterval", out double low, out double high, out string problem)) { Say(ref line, Outcome.Rejected, problem); return; }
                    model.AttributeLow = Math.Min(model.AttributeLow, low);
                    model.AttributeHigh = Math.Max(model.AttributeHigh, high);
                    Say(ref line, Outcome.Approximated, "its end widens the colour range; Geant4's colour for it is not kept");
                    return;
                }
                case "verbose":
                    Say(ref line, Outcome.NoEffect, "how much Geant4 prints");
                    return;
            }
            if (verb.Contains("/") && !verb.StartsWith("default/", StringComparison.Ordinal))
            {
                // An interval's own settings: its colour is approximated by the palette, the rest as the default's.
                Say(ref line, Outcome.Approximated, "an interval's own look: RootView colours by the palette across the range");
                return;
            }
            string setting = verb.StartsWith("default/", StringComparison.Ordinal) ? verb.Substring("default/".Length) : verb;
            bool flag = args.Length == 0 || args[0] == "1" || args[0].Equals("true", StringComparison.OrdinalIgnoreCase);
            switch (setting)
            {
                case "setDrawLine": model.DrawLine = flag; Say(ref line, Outcome.Mapped, flag ? "lines drawn" : "no lines"); return;
                case "setLineVisible": model.LineVisible = flag; Say(ref line, Outcome.Mapped, flag ? "lines shown" : "lines hidden"); return;
                case "setLineWidth":
                    if (args.Length > 0 && double.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double width)) { model.LineWidth = (float)width; Say(ref line, Outcome.Mapped, $"{width} pixels"); }
                    else Say(ref line, Outcome.Rejected, "needs a width");
                    return;
                case "setLineColour":
                case "setLineColourRGBA":
                {
                    if (!ColourOf(args, setting.EndsWith("RGBA", StringComparison.Ordinal), vocabulary, out Color colour, out string problem)) { Say(ref line, Outcome.Rejected, problem); return; }
                    model.LineColour = colour;
                    if (model.Kind == "generic") Say(ref line, Outcome.Mapped, "the colour of every track");
                    else Say(ref line, Outcome.NoEffect, $"a {model.Kind} model colours lines by its own scheme");
                    return;
                }
                case "setDrawStepPts": model.StepMarkers = flag; Say(ref line, Outcome.Mapped, flag ? "step markers drawn" : "no step markers"); return;
                case "setStepPtsVisible": if (!flag) model.StepMarkers = false; Say(ref line, Outcome.Mapped, flag ? "step markers shown" : "step markers hidden"); return;
                case "setStepPtsSize":
                    if (args.Length > 0 && double.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double size))
                    {
                        model.StepSize = (float)size;
                        if (args.Length > 1 && args[1] != "pixels") Say(ref line, Outcome.Approximated, $"{size} {args[1]} taken as {size} pixels: RootView's markers keep their size on screen");
                        else Say(ref line, Outcome.Mapped, $"{size} pixels");
                    }
                    else Say(ref line, Outcome.Rejected, "needs a size");
                    return;
                case "setStepPtsSizeType":
                    if (args.Length > 0 && args[0] == "screen") Say(ref line, Outcome.Mapped, "sizes in pixels, as RootView's are");
                    else Say(ref line, Outcome.Approximated, "sizes in the world taken as pixels: RootView's markers keep their size on screen");
                    return;
                case "setStepPtsColour":
                case "setStepPtsColourRGBA":
                {
                    if (!ColourOf(args, setting.EndsWith("RGBA", StringComparison.Ordinal), vocabulary, out Color colour, out string problem)) { Say(ref line, Outcome.Rejected, problem); return; }
                    model.StepColour = colour;
                    Say(ref line, Outcome.Mapped, "the step markers' colour");
                    return;
                }
                case "setStepPtsType":
                case "setStepPtsFillStyle":
                    Say(ref line, Outcome.Approximated, "RootView's step markers are filled dots, whatever the shape asked");
                    return;
                case "setTimeSliceInterval":
                    Say(ref line, Outcome.Rejected, "RootView reveals trajectories continuously with its clock; Geant4's time slices have no counterpart");
                    return;
            }
            if (setting.StartsWith("setDrawAuxPts", StringComparison.Ordinal) && !flag)
            {
                Say(ref line, Outcome.NoEffect, "no auxiliary points, as RootView has none");
                return;
            }
            if (setting.StartsWith("setAuxPts", StringComparison.Ordinal) || setting.StartsWith("setDrawAuxPts", StringComparison.Ordinal))
            {
                Say(ref line, Outcome.Rejected, "auxiliary points come from Geant4's rich trajectories, which RootView's events do not have");
                return;
            }
            Say(ref line, Outcome.Rejected, $"'{setting}' has no counterpart in RootView's look");
        }

        // ---- trajectory filters ------------------------------------------------------------------

        private static void FilterLine(string command, string[] args, Geant4Vocabulary vocabulary, List<Filter> filters, ref Line line)
        {
            string rest = command.Length > FilterRoot.Length ? command.Substring(FilterRoot.Length) : string.Empty;
            if (rest == "list") { Say(ref line, Outcome.NoEffect, "lists the filters"); return; }
            if (rest == "mode")
            {
                // Soft: what is filtered out is kept but not drawn — what RootView's filter does. Hard: not kept at all.
                Say(ref line, args.Length > 0 && args[0] == "hard" ? Outcome.Approximated : Outcome.Mapped,
                    args.Length > 0 && args[0] == "hard" ? "Geant4 discards what is filtered out; RootView keeps it and does not draw it" : "filtered out: kept, not drawn");
                return;
            }
            if (rest.StartsWith("create/", StringComparison.Ordinal))
            {
                string kind = rest.Substring("create/".Length);
                if (!vocabulary.FilterKinds.Contains(kind)) { Say(ref line, Outcome.Rejected, $"Geant4 {Short(vocabulary)} has no trajectory filter '{kind}'"); return; }
                filters.Add(new Filter { Kind = kind, Name = args.Length > 0 ? args[0] : kind + "-" + filters.Count(f => f.Kind == kind) });
                if (kind == "originVolumeFilter" || kind == "encounteredVolumeFilter")
                    Say(ref line, Outcome.Rejected, $"{kind} selects by volume, which RootView's events do not record");
                else Say(ref line, Outcome.Mapped, "a filter of what is drawn");
                return;
            }
            int slash = rest.IndexOf('/');
            string name = slash > 0 ? rest.Substring(0, slash) : rest;
            string verb = slash > 0 ? rest.Substring(slash + 1) : string.Empty;
            Filter filter = filters.LastOrDefault(f => f.Name == name);
            if (filter == null) { Say(ref line, Outcome.Rejected, $"a filter named '{name}' was not made in this macro"); return; }
            if (!vocabulary.Knows(FilterRoot + "{instance}/" + verb, filter.Kind)) { Say(ref line, Outcome.Rejected, $"not a command of a {filter.Kind} in Geant4 {Short(vocabulary)}"); return; }
            if (filter.Kind == "originVolumeFilter" || filter.Kind == "encounteredVolumeFilter") { Say(ref line, Outcome.Rejected, $"belongs to a {filter.Kind}, which RootView does not reproduce"); return; }
            bool flag = args.Length == 0 || args[0] == "1" || args[0].Equals("true", StringComparison.OrdinalIgnoreCase);
            switch (verb)
            {
                case "invert": filter.Invert = flag; Say(ref line, Outcome.Mapped, flag ? "what it names is left out" : "only what it names is kept"); return;
                case "active": filter.Active = flag; Say(ref line, Outcome.Mapped, flag ? "in use" : "not in use"); return;
                case "verbose": Say(ref line, Outcome.NoEffect, "how much Geant4 prints"); return;
                case "reset": filter.Values.Clear(); filter.Intervals.Clear(); Say(ref line, Outcome.Mapped, "emptied"); return;
                case "add":
                    if (args.Length == 0) { Say(ref line, Outcome.Rejected, "needs a value"); return; }
                    if (filter.Kind == "particleFilter" && !KnownParticle(args[0], vocabulary, ref line)) return;
                    if (filter.Kind == "chargeFilter" && !int.TryParse(args[0], out _)) { Say(ref line, Outcome.Rejected, $"'{args[0]}' is not a charge"); return; }
                    filter.Values.Add(args[0]);
                    Say(ref line, Outcome.Mapped, filter.Kind == "chargeFilter" ? $"charge {args[0]}" : args[0]);
                    return;
                case "setAttribute":
                {
                    string attribute = args.Length > 0 ? args[0] : string.Empty;
                    if (!Attributes.TryGetValue(attribute, out string quantity)) { Say(ref line, Outcome.Rejected, $"the trajectory attribute '{attribute}' has no quantity in RootView"); return; }
                    filter.Attribute = attribute == "PN" ? "name" : quantity;
                    Say(ref line, Outcome.Mapped, $"by {(attribute == "PN" ? "particle" : quantity)}");
                    return;
                }
                case "addInterval":
                case "addValue":
                {
                    if (filter.Attribute == null) { Say(ref line, Outcome.Rejected, "a range of an attribute RootView does not filter by"); return; }
                    if (filter.Attribute == "name")
                    {
                        if (args.Length == 0 || !vocabulary.Particles.ContainsKey(args[0])) { Say(ref line, Outcome.Rejected, "not a particle of this Geant4"); return; }
                        filter.Values.Add(args[0]);
                        Say(ref line, Outcome.Mapped, args[0]);
                        return;
                    }
                    if (!Range(args, verb == "addInterval", out double low, out double high, out string problem)) { Say(ref line, Outcome.Rejected, problem); return; }
                    filter.Intervals.Add((low, high));
                    Say(ref line, Outcome.Mapped, $"{filter.Attribute} from {low:G4} to {high:G4}");
                    return;
                }
            }
            Say(ref line, Outcome.Rejected, $"'{verb}' has no counterpart in RootView's filter");
        }

        // ---- what it all amounts to --------------------------------------------------------------

        private static ParticleStyleTable StyleOf(Model model, Geant4Vocabulary vocabulary)
        {
            float width = model.LineWidth ?? 1.5f;
            bool visible = model.DrawLine && model.LineVisible;
            var table = new ParticleStyleTable
            {
                Name = "Geant4 " + model.Kind + " (" + model.Name + ")",
                StepMarkers = model.StepMarkers,
                StepMarkerSize = Mathf.Max(0.5f, model.StepSize),
                StepMarkerColour = model.StepColour,
            };
            Color fallback = model.Kind == "generic" ? model.LineColour : model.DefaultColour ?? model.LineColour;
            table.Default = new StyleRule { Name = "everything else", Colour = fallback, Width = width, Visible = visible };
            foreach (KeyValuePair<string, Color> entry in model.Scheme)
            {
                if (model.Kind == "drawByCharge" && int.TryParse(entry.Key, out int charge))
                    table.Rules.Add(new StyleRule { Name = "charge " + entry.Key, Charge = charge > 0 ? ChargeSign.Positive : charge < 0 ? ChargeSign.Negative : ChargeSign.Neutral, Colour = entry.Value, Width = width, Visible = visible });
                else if (model.Kind == "drawByParticleID" && vocabulary.Particles.TryGetValue(entry.Key, out (int Pdg, double Charge) particle))
                    table.Rules.Add(new StyleRule { Name = entry.Key, Pdg = particle.Pdg, Colour = entry.Value, Width = width, Visible = visible });
            }
            if (model.Kind == "drawByAttribute" && model.Attribute != null)
            {
                table.ColourBy = model.Attribute;
                if (model.AttributeHigh > model.AttributeLow)
                {
                    table.ColourLow = model.AttributeLow;
                    table.ColourHigh = model.AttributeHigh;
                }
            }
            return table;
        }

        private static EventFilter FilterOf(List<Filter> filters, Geant4Vocabulary vocabulary)
        {
            var result = new EventFilter();
            var selections = new List<string>();
            foreach (Filter filter in filters.Where(f => f.Active))
            {
                switch (filter.Kind)
                {
                    case "particleFilter":
                    case "attributeFilter" when filter.Attribute == "name" || filter.Attribute == "pdg":
                    {
                        List<int> codes = filter.Kind == "particleFilter" || filter.Attribute == "name"
                            ? filter.Values.Select(v => vocabulary.Particles.TryGetValue(v, out (int Pdg, double Charge) p) ? p.Pdg : 0).Where(c => c != 0).ToList()
                            : filter.Values.Select(v => int.TryParse(v, out int c) ? c : 0).Concat(filter.Intervals.Select(i => (int)i.Low)).Where(c => c != 0).ToList();
                        if (codes.Count == 0) break;
                        if (filter.Invert) result.HiddenPdg.AddRange(codes.Where(c => !result.HiddenPdg.Contains(c)));
                        else selections.Add("(" + string.Join(" || ", codes.Select(c => "pdg == " + c.ToString(CultureInfo.InvariantCulture))) + ")");
                        break;
                    }
                    case "chargeFilter":
                    {
                        var charges = new HashSet<int>(filter.Values.Select(v => int.Parse(v, CultureInfo.InvariantCulture)));
                        bool Kept(int sign) => charges.Contains(sign) != filter.Invert;
                        result.Positive &= Kept(1);
                        result.Negative &= Kept(-1);
                        result.Neutral &= Kept(0);
                        break;
                    }
                    case "attributeFilter" when filter.Attribute != null && filter.Intervals.Count > 0:
                    {
                        string q = filter.Attribute;
                        string any = string.Join(" || ", filter.Intervals.Select(i => $"({q} >= {i.Low.ToString("R", CultureInfo.InvariantCulture)} && {q} <= {i.High.ToString("R", CultureInfo.InvariantCulture)})"));
                        selections.Add(filter.Invert ? "!(" + any + ")" : "(" + any + ")");
                        break;
                    }
                }
            }
            result.Selection = string.Join(" && ", selections);
            return result;
        }

        // A particle RootView can tell apart: one this Geant4 has, with a PDG code (RootView's events know particles by it).
        private static bool KnownParticle(string name, Geant4Vocabulary vocabulary, ref Line line)
        {
            if (!vocabulary.Particles.TryGetValue(name, out (int Pdg, double Charge) particle))
            {
                Say(ref line, Outcome.Rejected, $"'{name}' is not among the particles of Geant4 {Short(vocabulary)} as FTFP_BERT makes them: ions such as C12 are made only during a run, and phonons and Geant4-DNA chemistry species by physics of their own");
                return false;
            }
            if (particle.Pdg == 0)
            {
                Say(ref line, Outcome.Rejected, $"'{name}' has no PDG code, and RootView tells particles apart by it");
                return false;
            }
            return true;
        }

        // ---- reading values ------------------------------------------------------------------------

        private static bool ColourOf(string[] words, bool rgba, Geant4Vocabulary vocabulary, out Color colour, out string problem)
        {
            colour = Color.white;
            problem = null;
            if (!rgba && words.Length == 1)
            {
                if (vocabulary.Colours.TryGetValue(words[0], out colour)) return true;
                problem = $"'{words[0]}' is not a colour Geant4 {Short(vocabulary)} knows by name";
                return false;
            }
            var numbers = new List<float>();
            foreach (string word in words)
                if (float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)) numbers.Add(value);
            if (numbers.Count == 3 || numbers.Count == 4)
            {
                colour = new Color(numbers[0], numbers[1], numbers[2], numbers.Count == 4 ? numbers[3] : 1f);
                return true;
            }
            problem = "not a colour: a name, or red green blue (alpha)";
            return false;
        }

        // Energies and momenta in Geant4's units, to RootView's (GeV).
        private static readonly Dictionary<string, double> InGeV = new Dictionary<string, double>
        {
            { "eV", 1e-9 }, { "keV", 1e-6 }, { "MeV", 1e-3 }, { "GeV", 1 }, { "TeV", 1e3 },
            { "eV/c", 1e-9 }, { "keV/c", 1e-6 }, { "MeV/c", 1e-3 }, { "GeV/c", 1 }, { "TeV/c", 1e3 },
        };

        private static bool Range(string[] words, bool interval, out double low, out double high, out string problem)
        {
            low = high = 0;
            problem = null;
            var values = new List<double>();
            for (int i = 0; i < words.Length; i++)
            {
                if (!double.TryParse(words[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) continue;
                if (i + 1 < words.Length && InGeV.TryGetValue(words[i + 1], out double scale)) value *= scale;
                else if (i + 1 < words.Length && !double.TryParse(words[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                {
                    problem = $"'{words[i + 1]}' is not a unit RootView converts (eV to TeV)";
                    return false;
                }
                values.Add(value);
            }
            if (values.Count == 0) { problem = "no value"; return false; }
            low = values[0];
            high = interval && values.Count > 1 ? values[1] : values[0];
            if (high < low) (low, high) = (high, low);
            return true;
        }

        private static string Short(Geant4Vocabulary vocabulary)
        {
            // "$Name: geant4-11-04-patch-03 [MT]$" → "11.4.3"
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(vocabulary.Geant4 ?? string.Empty, @"geant4-(\d+)-(\d+)(?:-patch-(\d+))?");
            return m.Success ? $"{int.Parse(m.Groups[1].Value)}.{int.Parse(m.Groups[2].Value)}.{(m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0)}" : vocabulary.Geant4;
        }
    }
}
