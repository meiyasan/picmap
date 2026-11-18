using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using RootView.Bridge;
using RootView.EditorTools;

namespace RootView.Tests
{
    /// <summary>
    /// The toolchain and the bridge, exercised for real on whatever is installed. Nothing here
    /// names a path or a version: the tests ask the machine, as the plugin does. Where ROOT or the
    /// bridge is absent the tests are inconclusive, not failed — that is a fact about the machine.
    /// </summary>
    public sealed class ToolchainTests
    {
        private static void NeedBridge()
        {
            Tool root = Toolchain.Get("root");
            Assume.That(root != null && root.Found, "ROOT (root-config) is not installed on this machine");
            Assume.That(Toolchain.BridgeIsBuilt, "the bridge has not been built: ROOT > Toolchain > Build Bridge");
        }

        [OneTimeSetUp]
        public void Discover() => Toolchain.Refresh();

        [Test]
        public void EveryToolIsEitherFoundWithAPathOrReportedMissing()
        {
            Assert.That(Toolchain.Tools, Is.Not.Empty);
            foreach (Tool tool in Toolchain.Tools)
            {
                if (tool.Found)
                {
                    Assert.That(File.Exists(tool.Path), $"{tool.Key} was reported at {tool.Path}");
                    Assert.That(tool.FoundVia, Is.Not.Null.And.Not.Empty);
                }
                else
                {
                    Assert.That(tool.Purpose, Is.Not.Null.And.Not.Empty, $"{tool.Key} is missing and nothing says what it is for");
                }
            }
            StringAssert.Contains("RootView toolchain", Toolchain.Report());
        }

        [Test]
        public void RootIsAskedForItsOwnVersionPrefixAndFeatures()
        {
            Tool root = Toolchain.Get("root");
            Assume.That(root != null && root.Found, "ROOT is not installed on this machine");
            Assert.That(root.Version, Does.Match(@"^\d+\.\d+"));
            Assert.That(Directory.Exists(root.Prefix), $"prefix {root.Prefix}");
            Assert.That(root.Features, Is.Not.Empty);
        }

        [Test]
        public void TheBridgeLivesInADirectoryNamedAfterTheRootItWasBuiltFor()
        {
            Tool root = Toolchain.Get("root");
            Assume.That(root != null && root.Found, "ROOT is not installed on this machine");
            StringAssert.Contains("root-" + root.Version, Toolchain.BridgePath);
            Assert.That(Toolchain.BridgePath, Does.StartWith(Toolchain.VarDirectory));
        }

        [Test]
        public void TheBridgeSpeaksThisProtocolAndRunsTheRootItWasBuiltAgainst()
        {
            NeedBridge();
            Capabilities c = Toolchain.BridgeCapabilities;
            Assert.That(c, Is.Not.Null);
            Assert.That(c.Problem, Is.Null);
            Assert.That(c.Protocol, Is.EqualTo(Capabilities.SupportedProtocol));
            Assert.That(c.RootRuntimeVersion, Is.EqualTo(Toolchain.Get("root").Version));
            Assert.That(c.Supports("inspect"));
        }

        [Test]
        public void RootsLookIsQueriedNotAssumed()
        {
            NeedBridge();
            BridgeResult style = Toolchain.RunBridge("style");
            Assert.That(style.Ok, style.Error);
            Assert.That(((JArray)style.Json["colors"]).Count, Is.GreaterThan(100));
            Assert.That(((JArray)style.Json["palettes"]).Count, Is.GreaterThan(10));
            var defaultPalette = (JObject)style.Json["defaultPalette"];
            Assert.That(defaultPalette.Value<string>("name"), Is.Not.Empty, "ROOT's startup palette was identified by name");
            // Style 1 is solid; every other defined style is a list of on/off lengths.
            var lineStyles = (JArray)style.Json["lineStyles"];
            Assert.That(lineStyles[0].Value<string>("dash"), Is.Empty);
            foreach (JToken dashed in lineStyles.Skip(1))
                Assert.That(dashed.Value<string>("dash"), Does.Match(@"^\d+( \d+)+$"));
        }

        [Test]
        public void TheParticleTableComesFromRoot()
        {
            NeedBridge();
            Assume.That(Toolchain.BridgeCapabilities.Has("pdg"), "this ROOT has no particle database");
            BridgeResult pdg = Toolchain.RunBridge("pdg");
            Assert.That(pdg.Ok, pdg.Error);
            JToken proton = pdg.Json["particles"].First(p => p.Value<int>("pdg") == 2212);
            Assert.That(proton.Value<double>("charge"), Is.EqualTo(1));
            Assert.That(proton.Value<double>("mass"), Is.EqualTo(0.938).Within(0.001));
            JToken electron = pdg.Json["particles"].First(p => p.Value<int>("pdg") == 11);
            Assert.That(electron.Value<double>("charge"), Is.EqualTo(-1));
        }

        [Test]
        public void AGeometryWrittenHereIsLoadedCountedAndMeshed()
        {
            NeedBridge();
            Assume.That(Toolchain.BridgeCapabilities.Has("gdml"), "this ROOT cannot read GDML");

            // World box holding a tube with a box cut through it: a primitive, and a boolean when
            // the bridge can do them. Volumes in closed form: tube pi r^2 h = pi * 25 * 20.
            string gdml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<gdml>
 <define/>
 <materials>
  <element name=""H"" formula=""H"" Z=""1""><atom value=""1.008""/></element>
  <material name=""Gas""><D value=""1e-5""/><fraction n=""1"" ref=""H""/></material>
 </materials>
 <solids>
  <box name=""worldBox"" x=""100"" y=""100"" z=""100"" lunit=""cm""/>
  <tube name=""pipe"" rmax=""5"" z=""20"" deltaphi=""360"" aunit=""deg"" lunit=""cm""/>
  <box name=""slot"" x=""2"" y=""2"" z=""40"" lunit=""cm""/>
  <subtraction name=""slotted""><first ref=""pipe""/><second ref=""slot""/></subtraction>
 </solids>
 <structure>
  <volume name=""Pipe""><materialref ref=""Gas""/><solidref ref=""pipe""/></volume>
  <volume name=""Slotted""><materialref ref=""Gas""/><solidref ref=""slotted""/></volume>
  <volume name=""World""><materialref ref=""Gas""/><solidref ref=""worldBox""/>
   <physvol name=""a""><volumeref ref=""Pipe""/><position name=""pa"" x=""-20"" unit=""cm""/></physvol>
   <physvol name=""b""><volumeref ref=""Pipe""/><position name=""pb"" x=""0"" unit=""cm""/></physvol>
   <physvol name=""c""><volumeref ref=""Slotted""/><position name=""pc"" x=""20"" unit=""cm""/></physvol>
  </volume>
 </structure>
 <setup name=""Default"" version=""1.0""><world ref=""World""/></setup>
</gdml>";
            string file = Path.Combine(Path.GetTempPath(), "rootview-test-" + Guid.NewGuid().ToString("N") + ".gdml");
            File.WriteAllText(file, gdml);
            try
            {
                // A fixed segment count, so the faceted volumes below are known in closed form.
                BridgeResult result = Toolchain.RunBridge("inspect", file, "--per-shape", "--nseg", "24");
                Assert.That(result.Ok, result.Error + "\n" + result.Stderr);
                Assert.That(result.RootErrors, Is.EqualTo(0), string.Join("\n", result.RootMessages));
                JToken counts = result.Json["counts"], meshes = result.Json["meshes"];

                Assert.That(result.Json.Value<string>("lengthUnit"), Is.EqualTo("cm"));
                Assert.That(counts.Value<int>("placedNodes"), Is.EqualTo(4), "the world and three placements");
                Assert.That(counts.Value<int>("uniqueVolumes"), Is.EqualTo(3), "the pipe is one volume placed twice");
                Assert.That(counts.Value<int>("uniqueShapes"), Is.EqualTo(3));
                Assert.That(counts.Value<int>("rootCountNodes"), Is.EqualTo(4), "the same count by ROOT's own method");

                bool booleans = Toolchain.BridgeCapabilities.Has("csg");
                Assert.That(meshes.Value<int>("meshed"), Is.EqualTo(booleans ? 3 : 2));
                Assert.That(meshes.Value<int>("closed"), Is.EqualTo(meshes.Value<int>("meshed")));

                int n = meshes.Value<int>("nsegments");
                double faceted = n / (2 * Math.PI) * Math.Sin(2 * Math.PI / n);
                JToken pipe = meshes["perShape"].First(s => s.Value<string>("name") == "pipe");
                Assert.That(pipe.Value<double>("volume"), Is.EqualTo(Math.PI * 25 * 20 * faceted).Within(1e-6),
                    "a tube meshed as an n-gon prism has exactly the n-gon's share of the circle");
                Assert.That(pipe.Value<string>("capacityMethod"), Is.EqualTo("analytic"));

                if (booleans)
                {
                    JToken slotted = meshes["perShape"].First(s => s.Value<string>("name") == "slotted");
                    Assert.That(slotted.Value<string>("route"), Is.EqualTo("csg"));
                    Assert.That(slotted.Value<bool>("closed"));
                    Assert.That(slotted.Value<double>("volume"), Is.EqualTo((Math.PI * 25 * faceted - 4) * 20).Within(1e-3),
                        "the tube less a 2 x 2 slot along its whole length");
                    Assert.That(slotted.Value<string>("capacityMethod"), Is.EqualTo("sampled"),
                        "ROOT only estimates the volume of a boolean, and the report says so");
                }
            }
            finally
            {
                File.Delete(file);
            }
        }

        [Test]
        public void AFileRootCannotReadComesBackAsAReasonNotACrash()
        {
            NeedBridge();
            string file = Path.Combine(Path.GetTempPath(), "rootview-test-" + Guid.NewGuid().ToString("N") + ".gdml");
            File.WriteAllText(file, "<gdml><solids><box name= \"b\" x=\"1\"/></solids>");
            try
            {
                BridgeResult result = Toolchain.RunBridge("inspect", file);
                Assert.That(result.Ok, Is.False);
                Assert.That(result.Json, Is.Not.Null, "the bridge always answers");
                Assert.That(result.Error, Is.Not.Empty);
                Assert.That(result.RootMessages, Is.Not.Empty, "ROOT's own explanation is passed on");
            }
            finally
            {
                File.Delete(file);
            }
        }

        [Test]
        public void AMissingFileIsAFailureDocument()
        {
            NeedBridge();
            BridgeResult result = Toolchain.RunBridge("inspect", Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N") + ".gdml"));
            Assert.That(result.Ok, Is.False);
            StringAssert.Contains("not found", result.Error);
        }

        [Test]
        public void NoInstallPathOrToolVersionIsWrittenIntoTheCode()
        {
            // ROOT and Geant4 change version and live somewhere different on every machine. A path
            // or version that works here and is typed into the source is a bug waiting for the next
            // upgrade; everything of the kind must be discovered or asked for.
            string package = Toolchain.PackageDirectory;
            Assert.That(package, Is.Not.Null);
            // A Windows drive is a single letter standing alone before ":\" and a folder name;
            // "describes:\n" in a log message is not one.
            var forbiddenPath = new Regex(@"(/Users/|/home/|/opt/|/usr/local/|/Applications/|(?<![A-Za-z])[A-Za-z]:\\{1,2}[A-Za-z0-9_]{2,})");
            var versionLiteral = new Regex("\"[^\"\\n]*\\b\\d+\\.\\d+[./]\\d+[^\"\\n]*\"");
            var offences = new List<string>();
            foreach (string folder in new[] { "Runtime", "Editor" })
            {
                foreach (string file in Directory.GetFiles(Path.Combine(package, folder), "*.cs", SearchOption.AllDirectories))
                {
                    string[] lines = File.ReadAllLines(file);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string code = StripComment(lines[i]);
                        if (forbiddenPath.IsMatch(code) || versionLiteral.IsMatch(code))
                            offences.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
                    }
                }
            }
            Assert.That(offences, Is.Empty, "hard-coded install paths or tool versions:\n" + string.Join("\n", offences));
        }

        private static string StripComment(string line)
        {
            bool inString = false;
            for (int i = 0; i + 1 < line.Length; i++)
            {
                if (line[i] == '"' && (i == 0 || line[i - 1] != '\\')) inString = !inString;
                if (!inString && line[i] == '/' && line[i + 1] == '/') return line.Substring(0, i);
            }
            return line;
        }
    }
}
