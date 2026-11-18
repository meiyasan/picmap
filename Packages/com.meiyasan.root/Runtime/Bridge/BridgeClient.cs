using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using Newtonsoft.Json.Linq;

namespace RootView.Bridge
{
    /// <summary>What came back from one run of root-bridge.</summary>
    public sealed class BridgeResult
    {
        /// <summary>The bridge answered and said ok.</summary>
        public bool Ok;

        /// <summary>The bridge's answer document, or null if it gave none.</summary>
        public JObject Json;

        /// <summary>Why it failed, in words fit to show: the bridge's own message when it gave one.</summary>
        public string Error;

        /// <summary>ROOT's warnings and errors during the run, as the bridge collected them.</summary>
        public IReadOnlyList<string> RootMessages = Array.Empty<string>();

        /// <summary>
        /// How many errors ROOT reported. ROOT frequently carries on after one and still returns a
        /// result — a GDML placement it could not resolve ends up at the origin — so an answer can
        /// be <see cref="Ok"/> and wrong. Anything above zero deserves to be shown.
        /// </summary>
        public int RootErrors;

        public int ExitCode;
        public bool TimedOut;

        /// <summary>Everything ROOT and the bridge printed. For the log, not for parsing.</summary>
        public string Stderr = string.Empty;

        public double Seconds;
        public string CommandLine = string.Empty;
    }

    /// <summary>
    /// Runs root-bridge, the only program in RootView that links ROOT, and reads its answer.
    ///
    /// ROOT is kept out of the Unity process on purpose. Its fatal-error paths call abort(), a
    /// loaded library can never be unloaded, and native state would outlive every domain reload.
    /// Out of process, the worst a bad geometry file can do is produce a failure document — and a
    /// different ROOT version is a different bridge binary, not a different Unity build.
    ///
    /// The protocol is one process per task: arguments in, exactly one JSON document on stdout,
    /// everything else on stderr.
    /// </summary>
    public static class BridgeClient
    {
        public const int DefaultTimeoutMs = 120_000;

        public static BridgeResult Run(string bridgePath, IEnumerable<string> arguments, int timeoutMs = DefaultTimeoutMs)
        {
            var result = new BridgeResult();
            var start = new ProcessStartInfo
            {
                FileName = bridgePath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            var shown = new StringBuilder(bridgePath);
            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
                shown.Append(' ').Append(argument.IndexOf(' ') >= 0 ? "\"" + argument + "\"" : argument);
            }
            result.CommandLine = shown.ToString();

            var watch = Stopwatch.StartNew();
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            try
            {
                using (var process = new Process { StartInfo = start })
                {
                    // Both pipes are drained as the process writes. Reading one to the end before
                    // the other deadlocks as soon as the unread one fills its buffer, and ROOT can
                    // be very talkative on stderr.
                    process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (stdout) stdout.AppendLine(e.Data); };
                    process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data); };
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    process.StandardInput.Close(); // the bridge treats end of input as "nobody is listening"

                    if (!process.WaitForExit(timeoutMs))
                    {
                        result.TimedOut = true;
                        try { process.Kill(); } catch (InvalidOperationException) { }
                        process.WaitForExit(2000);
                    }
                    else
                    {
                        process.WaitForExit(); // lets the asynchronous readers finish
                    }
                    result.ExitCode = result.TimedOut ? -1 : process.ExitCode;
                }
            }
            catch (Exception failure) when (failure is System.ComponentModel.Win32Exception || failure is InvalidOperationException)
            {
                result.Error = $"Could not start the bridge at '{bridgePath}': {failure.Message}";
                result.Seconds = watch.Elapsed.TotalSeconds;
                return result;
            }
            result.Seconds = watch.Elapsed.TotalSeconds;
            lock (stderr) result.Stderr = stderr.ToString();

            string text;
            lock (stdout) text = stdout.ToString().Trim();

            if (text.Length > 0)
            {
                try
                {
                    result.Json = JObject.Parse(text);
                }
                catch (Newtonsoft.Json.JsonException failure)
                {
                    result.Error = $"The bridge's answer was not valid JSON ({failure.Message}).";
                }
            }

            if (result.Json != null)
            {
                result.Ok = result.Json.Value<bool?>("ok") == true;
                result.RootErrors = result.Json.Value<int?>("rootErrors") ?? 0;
                if (result.Json["rootMessages"] is JArray messages)
                {
                    var list = new List<string>(messages.Count);
                    foreach (JToken message in messages) list.Add(message.ToString());
                    result.RootMessages = list;
                }
                if (!result.Ok) result.Error = result.Json.Value<string>("error") ?? "The bridge reported a failure without a reason.";
            }
            else if (result.Error == null)
            {
                result.Error = result.TimedOut
                    ? $"The bridge did not answer within {timeoutMs / 1000.0:F0} s and was stopped."
                    : $"The bridge exited with code {result.ExitCode} without an answer.";
            }
            return result;
        }
    }
}
