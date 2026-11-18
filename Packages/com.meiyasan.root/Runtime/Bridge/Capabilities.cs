using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace RootView.Bridge
{
    /// <summary>
    /// What a particular root-bridge binary can do, as it reports itself.
    ///
    /// Nothing in RootView assumes a ROOT version or a ROOT feature. Whether GDML can be read,
    /// whether booleans can be meshed, whether RNTuple files can be opened — all of it is asked of
    /// the bridge that was actually built, against the ROOT that was actually found, and features
    /// are offered or greyed out from the answer.
    /// </summary>
    public sealed class Capabilities
    {
        /// <summary>The protocol this build of RootView speaks. A bridge on another one is rebuilt, not guessed at.</summary>
        public const int SupportedProtocol = 1;

        public string BridgeVersion = string.Empty;
        public int Protocol;
        public int BundleSchema;

        /// <summary>The ROOT the bridge was built against.</summary>
        public string RootLinkedVersion = string.Empty;

        /// <summary>The ROOT it loaded when run. Differs from the linked one if the install was replaced in place.</summary>
        public string RootRuntimeVersion = string.Empty;

        public string RootLibraryDir = string.Empty;

        private readonly HashSet<string> features = new HashSet<string>();
        private readonly HashSet<string> commands = new HashSet<string>();

        public IEnumerable<string> Features => features;
        public IEnumerable<string> Commands => commands;

        public bool Has(string feature) => features.Contains(feature);
        public bool Supports(string command) => commands.Contains(command);

        public bool ProtocolMatches => Protocol == SupportedProtocol;

        /// <summary>The bridge runs a different ROOT from the one it was compiled against.</summary>
        public bool RootChangedUnderneath =>
            RootLinkedVersion.Length > 0 && RootRuntimeVersion.Length > 0 && RootLinkedVersion != RootRuntimeVersion;

        /// <summary>Null if the bridge is usable as it is, otherwise what is wrong, in words fit to show.</summary>
        public string Problem
        {
            get
            {
                if (!ProtocolMatches)
                    return $"The bridge speaks protocol {Protocol}; this RootView speaks {SupportedProtocol}. Rebuild the bridge.";
                if (RootChangedUnderneath)
                    return $"The bridge was built against ROOT {RootLinkedVersion} but is running ROOT {RootRuntimeVersion}. Rebuild the bridge.";
                return null;
            }
        }

        public static Capabilities Parse(JObject json)
        {
            var c = new Capabilities
            {
                BridgeVersion = json.Value<string>("bridge") ?? string.Empty,
                Protocol = json.Value<int?>("protocol") ?? 0,
                BundleSchema = json.Value<int?>("bundleSchema") ?? 0,
            };
            if (json["root"] is JObject root)
            {
                c.RootLinkedVersion = root.Value<string>("linkedVersion") ?? string.Empty;
                c.RootRuntimeVersion = root.Value<string>("runtimeVersion") ?? string.Empty;
                c.RootLibraryDir = root.Value<string>("libraryDir") ?? string.Empty;
            }
            if (json["features"] is JObject featureFlags)
                foreach (KeyValuePair<string, JToken> flag in featureFlags)
                    if (flag.Value.Type == JTokenType.Boolean && flag.Value.Value<bool>())
                        c.features.Add(flag.Key);
            if (json["commands"] is JArray names)
                foreach (JToken name in names)
                    c.commands.Add(name.ToString());
            return c;
        }

        /// <summary>Asks a bridge binary what it is. Null result means it could not be run; see <paramref name="failure"/>.</summary>
        public static Capabilities Query(string bridgePath, out BridgeResult failure)
        {
            BridgeResult result = BridgeClient.Run(bridgePath, new[] { "capabilities" }, 30_000);
            failure = result.Ok ? null : result;
            return result.Ok ? Parse(result.Json) : null;
        }
    }
}
