using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RootView.Bridge;
using RootView.Rendering;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>A material as ROOT holds it, composition included.</summary>
    public sealed class MaterialInfo
    {
        public string Name, State;
        /// <summary>g/cm3; cm; kelvin.</summary>
        public double Density, Z, A, RadiationLengthCm, InteractionLengthCm, TemperatureK;
        public bool Mixture;
        /// <summary>How many volumes of the geometry are made of it.</summary>
        public int Volumes;
        public readonly List<(string name, double z, double a, double fraction)> Elements = new List<(string, double, double, double)>();

        /// <summary>What it is made of, by mass: "N 75.4 %, O 23.4 %, Ar 1.2 %".</summary>
        public string Composition
        {
            get
            {
                var parts = new List<string>();
                foreach ((string name, double _, double _, double fraction) in Elements) parts.Add($"{name} {100 * fraction:0.#} %");
                return string.Join(", ", parts);
            }
        }
    }

    /// <summary>
    /// Changes to a geometry, kept apart from the file it came from: volumes given another material,
    /// parts left out. The file is never touched. The changes are a small JSON file of their own —
    /// saved, loaded, handed to someone else — and are applied by ROOT, in the bridge, to whatever is
    /// made from the geometry: a GDML file for Geant4, a ROOT file, the bundle that is drawn.
    ///
    /// One set of changes for each geometry file, kept under <c>var/edits</c> beside the project's
    /// other data and taken up again when that geometry is opened.
    /// </summary>
    public sealed class GeometryEdits
    {
        /// <summary>Volume name to the name of the material it is given.</summary>
        [JsonProperty("materials")] public Dictionary<string, string> Materials = new Dictionary<string, string>();
        /// <summary>Daughters of the world left out, by name.</summary>
        [JsonProperty("remove")] public List<string> Remove = new List<string>();

        /// <summary>Daughters of the world moved from where the file puts them: name to (dx, dy, dz) in cm, detector frame.</summary>
        [JsonProperty("move")] public Dictionary<string, double[]> Moves = new Dictionary<string, double[]>();
        /// <summary>Parts turned about the detector's origin before any move: nine numbers, a rotation matrix row by row, in the detector's frame.</summary>
        [JsonProperty("turn")] public Dictionary<string, double[]> Turns = new Dictionary<string, double[]>();

        [JsonIgnore] public bool IsEmpty => Materials.Count == 0 && Remove.Count == 0 && Moves.Count == 0 && Turns.Count == 0;

        /// <summary>The changes in a few words: "1 part moved, 1 turned" — every kind, not the materials alone.</summary>
        public string Summary()
        {
            string Count(int n, string one, string many) => n == 0 ? null : n + " " + (n == 1 ? one : many);
            var parts = new List<string>();
            foreach (string said in new[] { Count(Materials.Count, "material change", "material changes"), Count(Remove.Count, "part left out", "parts left out"),
                                            Count(Moves.Count, "part moved", "parts moved"), Count(Turns.Count, "part turned", "parts turned") })
                if (said != null) parts.Add(said);
            return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
        }

        private static readonly Dictionary<string, GeometryEdits> known = new Dictionary<string, GeometryEdits>();
        private static readonly Dictionary<string, List<MaterialInfo>> materialLists = new Dictionary<string, List<MaterialInfo>>();

        public static string PathFor(string source) =>
            Path.Combine(Toolchain.VarDirectory, "edits", Path.GetFileName(source) + ".edits.json");

        /// <summary>The changes made to a geometry file; empty if there are none.</summary>
        public static GeometryEdits For(string source)
        {
            if (string.IsNullOrEmpty(source)) return new GeometryEdits();
            if (known.TryGetValue(source, out GeometryEdits edits)) return edits;
            edits = Load(PathFor(source)) ?? new GeometryEdits();
            known[source] = edits;
            return edits;
        }

        public static GeometryEdits Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                GeometryEdits read = JsonConvert.DeserializeObject<GeometryEdits>(File.ReadAllText(path));
                if (read == null) return null;
                read.Materials = read.Materials ?? new Dictionary<string, string>();
                read.Remove = read.Remove ?? new List<string>();
                read.Moves = read.Moves ?? new Dictionary<string, double[]>();
                read.Turns = read.Turns ?? new Dictionary<string, double[]>();
                return read;
            }
            catch (Exception failure)
            {
                Debug.LogWarning("RootView: the geometry's changes could not be read from " + path + ". " + failure.Message);
                return null;
            }
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonConvert.SerializeObject(this, Formatting.Indented));
        }

        /// <summary>Keeps the changes for a geometry where they are found again (or removes the file if there are none).</summary>
        public void Keep(string source)
        {
            string path = PathFor(source);
            if (IsEmpty)
            {
                if (File.Exists(path)) File.Delete(path);
            }
            else Save(path);
            materialLists.Remove(source); // how many volumes each material has may have changed
        }

        /// <summary>Replaces a geometry's changes with those read from a file.</summary>
        public static bool Import(string source, string path)
        {
            GeometryEdits read = Load(path);
            if (read == null) return false;
            known[source] = read;
            read.Keep(source);
            return true;
        }

        // The changes as the bridge is handed them, with parts to leave out added for this once.
        private string BridgeFile(IEnumerable<string> alsoRemove)
        {
            var all = new GeometryEdits { Materials = Materials, Remove = new List<string>(Remove), Moves = Moves, Turns = Turns };
            if (alsoRemove != null)
                foreach (string name in alsoRemove)
                    if (!all.Remove.Contains(name)) all.Remove.Add(name);
            if (all.IsEmpty) return null;
            string path = Path.Combine(Path.GetTempPath(), "rootview-edits-" + Guid.NewGuid().ToString("N") + ".json");
            all.Save(path);
            return path;
        }

        /// <summary>What an export did.</summary>
        public sealed class ExportResult
        {
            public bool Ok;
            public string Problem, Path;
            public long Bytes;
            public double Seconds;
            public int Parts, MaterialsChanged, Moved, Turned;
            public List<string> Removed = new List<string>(), NotFound = new List<string>();

            public override string ToString() => !Ok ? Problem : $"{System.IO.Path.GetFileName(Path)}: {Bytes / 1048576.0:F1} MB in {Seconds:F1} s; {Parts} parts" +
                (Removed.Count > 0 ? $", {Removed.Count} left out" : "") + (MaterialsChanged > 0 ? $", {MaterialsChanged} volumes given another material" : "") + (Moved > 0 ? $", {Moved} moved" : "") + (Turned > 0 ? $", {Turned} turned" : "") +
                (NotFound.Count > 0 ? $"; not found: {string.Join(", ", NotFound)}" : "");
        }

        /// <summary>
        /// Writes a geometry out through ROOT — .gdml, .root or .C by the file's extension — with
        /// these changes in it, and optionally without some parts (those hidden in the scene).
        /// </summary>
        public ExportResult Export(string source, string output, IEnumerable<string> alsoRemove = null)
        {
            var done = new ExportResult { Path = output };
            if (!Toolchain.BridgeIsBuilt || !Toolchain.BridgeCapabilities.Has("geometryExport"))
            {
                done.Problem = "The bridge to ROOT is not built, was built before it could export, or this ROOT has no GDML: ROOT > Toolchain > Build Bridge.";
                return done;
            }
            string edits = BridgeFile(alsoRemove);
            try
            {
                var arguments = new List<string> { "export", source, "--out", output };
                if (edits != null)
                {
                    arguments.Add("--edits");
                    arguments.Add(edits);
                }
                BridgeResult result = Toolchain.RunBridge(arguments.ToArray());
                if (!result.Ok)
                {
                    done.Problem = "ROOT could not write the geometry: " + result.Error;
                    return done;
                }
                done.Ok = true;
                done.Bytes = result.Json.Value<long>("bytes");
                done.Seconds = result.Json.Value<double>("seconds");
                done.Parts = result.Json.Value<int>("parts");
                if (result.Json["edits"] is JObject report)
                {
                    done.MaterialsChanged = report.Value<int>("materialsChanged");
                    done.Moved = report.Value<int?>("moved") ?? 0;
                    done.Turned = report.Value<int?>("turned") ?? 0;
                    foreach (JToken name in (JArray)report["removed"]) done.Removed.Add(name.ToString());
                    foreach (JToken name in (JArray)report["notFound"]) done.NotFound.Add(name.ToString());
                }
                return done;
            }
            finally
            {
                if (edits != null && File.Exists(edits)) File.Delete(edits);
            }
        }

        /// <summary>
        /// Every material of a geometry as ROOT holds it, with these changes applied (which only
        /// alters how many volumes each has). Asked of the bridge once and kept until the changes do.
        /// </summary>
        public List<MaterialInfo> MaterialList(string source, out string problem)
        {
            problem = null;
            if (materialLists.TryGetValue(source, out List<MaterialInfo> kept)) return kept;
            var list = new List<MaterialInfo>();
            if (!Toolchain.BridgeIsBuilt || !Toolchain.BridgeCapabilities.Has("materialList"))
            {
                problem = "The bridge to ROOT is not built, or was built before it could list materials: ROOT > Toolchain > Build Bridge.";
                return list;
            }
            if (!File.Exists(source))
            {
                problem = "The geometry's own file is no longer where it was: " + source;
                return list;
            }
            string edits = BridgeFile(null);
            try
            {
                var arguments = new List<string> { "materials", source };
                if (edits != null)
                {
                    arguments.Add("--edits");
                    arguments.Add(edits);
                }
                BridgeResult result = Toolchain.RunBridge(arguments.ToArray());
                if (!result.Ok)
                {
                    problem = "ROOT could not list the materials: " + result.Error;
                    return list;
                }
                foreach (JToken row in (JArray)result.Json["materials"])
                {
                    var one = new MaterialInfo
                    {
                        Name = row.Value<string>("name"), State = row.Value<string>("state"), Density = row.Value<double>("density"),
                        Z = row.Value<double>("z"), A = row.Value<double>("a"), RadiationLengthCm = row.Value<double>("radiationLengthCm"),
                        InteractionLengthCm = row.Value<double>("interactionLengthCm"), TemperatureK = row.Value<double>("temperatureK"),
                        Mixture = row.Value<bool>("mixture"), Volumes = row.Value<int>("volumes"),
                    };
                    foreach (JToken element in (JArray)row["elements"])
                        one.Elements.Add((element.Value<string>("name"), element.Value<double>("z"), element.Value<double>("a"), element.Value<double>("fraction")));
                    list.Add(one);
                }
                materialLists[source] = list;
                return list;
            }
            finally
            {
                if (edits != null && File.Exists(edits)) File.Delete(edits);
            }
        }

        /// <summary>The names of the parts of a shown detector that are hidden: what "export what is shown" leaves out.</summary>
        public static List<string> HiddenParts(DetectorRenderer renderer)
        {
            var names = new List<string>();
            foreach (DetectorRenderer.Subsystem part in renderer.Subsystems)
                if (part.Hidden) names.Add(part.Name);
            return names;
        }
    }
}
