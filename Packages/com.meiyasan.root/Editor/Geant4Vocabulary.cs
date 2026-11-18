using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using RootView.Bridge;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// What a vis.mac may say about drawing trajectories, as the Geant4 in use says it: its
    /// /vis/modeling/ and /vis/filtering/ commands, the kinds of model and filter it can make, the
    /// colours it knows by name, its particles by name, and each model's defaults — all asked of that
    /// Geant4 through the bridge (<c>g4-bridge vis</c>), never typed in here. Kept under
    /// Library/RootView, one file per bridge build.
    /// </summary>
    public sealed class Geant4Vocabulary
    {
        public string Geant4 = string.Empty;
        public readonly List<string> ModelKinds = new List<string>();
        public readonly List<string> FilterKinds = new List<string>();
        public readonly Dictionary<string, Color> Colours = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, (int Pdg, double Charge)> Particles = new Dictionary<string, (int, double)>();
        public readonly Dictionary<string, ModelDefaults> Defaults = new Dictionary<string, ModelDefaults>();

        // Command paths with the probe's instance name replaced by "{kind}": "/vis/modeling/trajectories/{drawByCharge}/set".
        private readonly HashSet<string> commands = new HashSet<string>();

        /// <summary>What a model of one kind starts with, as Geant4 lists it.</summary>
        public sealed class ModelDefaults
        {
            /// <summary>Its colour scheme: a key (a charge, a particle's name) to a colour, in the order listed.</summary>
            public readonly List<KeyValuePair<string, Color>> Scheme = new List<KeyValuePair<string, Color>>();
            public Color? DefaultColour;
            public Color LineColour = new Color(0.5f, 0.5f, 0.5f, 1f);
            public bool DrawLine = true, LineVisible = true, DrawStepPoints;
            public float StepPointSize = 2f;
            public Color StepPointColour = new Color(1f, 1f, 0f, 1f);
        }

        /// <summary>True if this Geant4 has the command, for a model or filter of the given kind (null: a command of no instance).</summary>
        public bool Knows(string path, string kind = null) => commands.Contains(kind == null ? path : path.Replace("{instance}", "{" + kind + "}"));

        public int CommandCount => commands.Count;

        public static Geant4Vocabulary FromJson(JObject json)
        {
            var vocabulary = new Geant4Vocabulary { Geant4 = json.Value<string>("geant4") ?? string.Empty };
            var probeNames = new Dictionary<string, string>(); // probe instance name -> kind
            foreach (string what in new[] { "models", "filters" })
                if (json[what] is JArray list)
                    foreach (JToken one in list)
                    {
                        string kind = one.Value<string>("kind"), name = one.Value<string>("name");
                        (what == "models" ? vocabulary.ModelKinds : vocabulary.FilterKinds).Add(kind);
                        probeNames[name] = kind;
                    }
            if (json["commands"] is JArray commandList)
                foreach (JToken command in commandList)
                {
                    string path = command.Value<string>("path") ?? string.Empty;
                    foreach (KeyValuePair<string, string> probe in probeNames)
                        path = path.Replace("/" + probe.Key + "/", "/{" + probe.Value + "}/");
                    vocabulary.commands.Add(path);
                }
            if (json["colours"] is JObject colours)
                foreach (JProperty colour in colours.Properties())
                    if (colour.Value is JArray rgba && rgba.Count == 4)
                        vocabulary.Colours[colour.Name] = new Color((float)rgba[0], (float)rgba[1], (float)rgba[2], (float)rgba[3]);
            if (json["particles"] is JObject particles)
                foreach (JProperty particle in particles.Properties())
                    if (particle.Value is JArray pair && pair.Count == 2)
                        vocabulary.Particles[particle.Name] = ((int)pair[0], (double)pair[1]);
            vocabulary.ReadListing(json.Value<string>("listing") ?? string.Empty, probeNames);
            return vocabulary;
        }

        private static readonly Regex ProbeName = new Regex(@"probe_\w+");
        private static readonly Regex ColourText = new Regex(@"\(([-0-9.eE]+),([-0-9.eE]+),([-0-9.eE]+),([-0-9.eE]+)\)");

        private static Color? ColourIn(string text)
        {
            Match match = ColourText.Match(text);
            if (!match.Success) return null;
            float F(int i) => float.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture);
            return new Color(F(1), F(2), F(3), F(4));
        }

        // Each model's own account of itself (/vis/modeling/trajectories/list): its colour scheme and
        // the defaults no command reports.
        private void ReadListing(string listing, Dictionary<string, string> probeNames)
        {
            string[] lines = listing.Replace("\r", string.Empty).Split('\n');
            ModelDefaults current = null;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                // A model's section begins where its probe instance is named: "... model probe_drawByCharge ...".
                Match header = ProbeName.Match(line);
                if (header.Success && probeNames.TryGetValue(header.Value, out string kind) && ModelKinds.Contains(kind))
                {
                    current = new ModelDefaults();
                    Defaults[kind] = current;
                    int inline = line.IndexOf("Default (", StringComparison.Ordinal);
                    if (inline >= 0) current.DefaultColour = ColourIn(line.Substring(inline));
                    continue;
                }
                if (current == null) continue;
                if (line.StartsWith("Default colour:", StringComparison.Ordinal)) current.DefaultColour = ColourIn(line);
                else if (line.StartsWith("Line colour", StringComparison.Ordinal)) current.LineColour = ColourIn(line) ?? current.LineColour;
                else if (line.StartsWith("Draw line ?", StringComparison.Ordinal)) current.DrawLine = line.EndsWith("1");
                else if (line.StartsWith("Line visibile ?", StringComparison.Ordinal) || line.StartsWith("Line visible ?", StringComparison.Ordinal)) current.LineVisible = line.EndsWith("1");
                else if (line.StartsWith("Draw step points ?", StringComparison.Ordinal)) current.DrawStepPoints = line.EndsWith("1");
                else if (line.StartsWith("Step points size", StringComparison.Ordinal))
                {
                    string[] words = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (float.TryParse(words[words.Length - 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float size)) current.StepPointSize = size;
                }
                else if (line.StartsWith("Step points colour", StringComparison.Ordinal)) current.StepPointColour = ColourIn(line) ?? current.StepPointColour;
                else
                {
                    // "key : (r,g,b,a) (name)": one entry of the colour scheme.
                    int colon = line.IndexOf(" : (", StringComparison.Ordinal);
                    Color? colour = colon > 0 ? ColourIn(line.Substring(colon)) : null;
                    if (colour.HasValue) current.Scheme.Add(new KeyValuePair<string, Color>(line.Substring(0, colon).Trim(), colour.Value));
                }
            }
        }

        // ---- asked of the bridge, and kept ---------------------------------------------------------

        private static Geant4Vocabulary loaded;
        private static string loadedFor;

        /// <summary>The vocabulary of the Geant4 the bridge was built against; null with a reason if there is none.</summary>
        public static Geant4Vocabulary Current(out string problem)
        {
            problem = null;
            string bridge = Geant4Tools.BridgePath;
            if (bridge == null || !File.Exists(bridge))
            {
                problem = "No Geant4 bridge is built (ROOT > Physics, Sources, Geant4): its Geant4 is what a vis.mac is read against.";
                return null;
            }
            string stamp = File.GetLastWriteTimeUtc(bridge).Ticks.ToString(CultureInfo.InvariantCulture);
            if (loaded != null && loadedFor == stamp) return loaded;
            string cache = Path.Combine(Toolchain.ProjectDirectory, "Library", "RootView", "geant4-vis-" + stamp + ".json");
            JObject json = null;
            if (File.Exists(cache))
            {
                try { json = JObject.Parse(File.ReadAllText(cache)); }
                catch (Exception) { json = null; }
            }
            if (json == null)
            {
                BridgeResult result = BridgeClient.Run(bridge, new[] { "vis" });
                if (!result.Ok || result.Json == null)
                {
                    problem = "The Geant4 bridge could not say what its Geant4 accepts: " + result.Error + " (rebuild the bridge if it predates this).";
                    return null;
                }
                json = result.Json;
                Directory.CreateDirectory(Path.GetDirectoryName(cache));
                File.WriteAllText(cache, json.ToString());
            }
            loaded = FromJson(json);
            loadedFor = stamp;
            return loaded;
        }
    }
}
