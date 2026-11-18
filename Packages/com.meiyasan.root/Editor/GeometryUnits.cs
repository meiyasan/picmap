using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEditor;

namespace RootView.EditorTools
{
    /// <summary>
    /// The real length unit of a geometry file that has it wrong — a geometry written in millimetres
    /// into a ROOT file, which ROOT then reads as centimetres (LHCb's Run 1/2 TGeo on root.cern is so:
    /// a detector ten times its size). Kept per file, for the user, in
    /// UserSettings/RootView-geometry-units.json; every bridge command that reads that file is told
    /// (<c>--unit</c>), so conversion, export to Geant4, materials and the ROOT comparisons agree.
    /// A file not listed is read in the unit ROOT used.
    /// </summary>
    public static class GeometryUnits
    {
        public static readonly string[] Units = { "mm", "cm", "m" };

        // the bridge commands whose second argument is a geometry file
        private static readonly HashSet<string> ReadGeometry = new HashSet<string> { "convert", "export", "materials", "inspect", "raycast" };

        private static Dictionary<string, string> stated;

        private static string FilePath => Path.Combine(Toolchain.ProjectDirectory, "UserSettings", "RootView-geometry-units.json");

        private static Dictionary<string, string> Stated
        {
            get
            {
                if (stated != null) return stated;
                stated = new Dictionary<string, string>(StringComparer.Ordinal);
                try
                {
                    if (File.Exists(FilePath))
                        stated = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? stated;
                }
                catch (Exception failure)
                {
                    UnityEngine.Debug.LogWarning("RootView: the geometry units file could not be read: " + failure.Message);
                }
                return stated;
            }
        }

        private static string Key(string geometryFile) => string.IsNullOrEmpty(geometryFile) ? string.Empty : Path.GetFullPath(geometryFile);

        /// <summary>The unit stated for a geometry file, or null: read in the unit ROOT used.</summary>
        public static string Of(string geometryFile) =>
            Stated.TryGetValue(Key(geometryFile), out string unit) && !string.IsNullOrEmpty(unit) ? unit : null;

        /// <summary>States a file's unit (null or empty: back to ROOT's). True if this changed anything.</summary>
        public static bool Set(string geometryFile, string unit)
        {
            if (string.IsNullOrEmpty(geometryFile)) return false;
            if (string.IsNullOrEmpty(unit)) unit = null;
            if (unit != null && Array.IndexOf(Units, unit) < 0) throw new ArgumentException("A length unit is mm, cm or m, not " + unit);
            if (Of(geometryFile) == unit) return false;
            if (unit == null) Stated.Remove(Key(geometryFile));
            else Stated[Key(geometryFile)] = unit;
            if (AssetDatabase.IsAssetImportWorkerProcess()) return true;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(FilePath, JsonConvert.SerializeObject(Stated, Formatting.Indented));
            return true;
        }

        /// <summary>A bridge command's arguments with <c>--unit</c> added when it reads a file whose unit is stated.</summary>
        public static string[] Arguments(string[] arguments)
        {
            if (arguments == null || arguments.Length < 2 || !ReadGeometry.Contains(arguments[0])) return arguments;
            if (Array.IndexOf(arguments, "--unit") >= 0) return arguments;
            string unit = Of(arguments[1]);
            if (unit == null) return arguments;
            var with = new string[arguments.Length + 2];
            arguments.CopyTo(with, 0);
            with[arguments.Length] = "--unit";
            with[arguments.Length + 1] = unit;
            return with;
        }
    }
}
