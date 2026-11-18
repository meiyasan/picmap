using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace RootView.Bridge
{
    /// <summary>
    /// A bridge kept running between tasks: started once with its set-up arguments, it answers a
    /// first JSON line when it is ready and then one JSON line for each request line written to it
    /// (words separated by tabs). What is costly to set up — for Geant4, reading and optimising a
    /// geometry, and its first reading of data — is then paid once, not per task.
    ///
    /// Out of process like <see cref="BridgeClient"/>, for the same reasons. The process ends when
    /// <see cref="Dispose"/> is called, when its input closes, or with the program that owns it;
    /// whoever keeps a session ends it before a script reload, since an object of this class does
    /// not survive one and the process would otherwise be left running.
    /// </summary>
    public sealed class BridgeSession : IDisposable
    {
        private readonly Process process;
        private readonly Queue<string> lines = new Queue<string>();
        private readonly StringBuilder stderr = new StringBuilder();
        private readonly object gate = new object();
        private bool closed;

        /// <summary>The arguments it was started with: a session serves those and no others.</summary>
        public string Key { get; }

        /// <summary>The ready line, once it has come; null before.</summary>
        public JObject Ready { get; private set; }

        /// <summary>Why the session cannot be used, if it cannot.</summary>
        public string Problem { get; private set; }

        public bool Alive
        {
            get
            {
                try { return !closed && process != null && !process.HasExited; }
                catch (InvalidOperationException) { return false; }
            }
        }

        /// <summary>The end of what the bridge wrote on stderr, for the log.</summary>
        public string StderrTail
        {
            get
            {
                lock (stderr)
                {
                    string all = stderr.ToString();
                    return all.Length > 4000 ? all.Substring(all.Length - 4000) : all;
                }
            }
        }

        public BridgeSession(string bridgePath, IReadOnlyList<string> arguments)
        {
            Key = string.Join("\t", arguments);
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
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            process = new Process { StartInfo = start, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) =>
            {
                lock (gate)
                {
                    if (e.Data == null) closed = true;
                    else lines.Enqueue(e.Data);
                    Monitor.PulseAll(gate);
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                lock (stderr)
                {
                    stderr.AppendLine(e.Data);
                    if (stderr.Length > 200_000) stderr.Remove(0, 100_000);
                }
            };
            try
            {
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            catch (Exception failure) when (failure is System.ComponentModel.Win32Exception || failure is InvalidOperationException)
            {
                Problem = $"Could not start the bridge at '{bridgePath}': {failure.Message}";
                closed = true;
            }
        }

        /// <summary>Waits for the ready line (blocking; call off the main thread). False with <see cref="Problem"/> set if it did not come.</summary>
        public bool WaitReady(int timeoutMs)
        {
            if (Ready != null) return true;
            JObject answer = NextLine(timeoutMs, out string why);
            if (answer == null || answer.Value<bool?>("ok") != true)
            {
                Problem = answer?.Value<string>("error") ?? why;
                return false;
            }
            Ready = answer;
            return true;
        }

        /// <summary>
        /// Sends one request (its words) and waits for its answer line (blocking; call off the main
        /// thread). One request at a time: the answers come back in order and are not told apart.
        /// </summary>
        public BridgeResult Request(IReadOnlyList<string> words, int timeoutMs)
        {
            var watch = Stopwatch.StartNew();
            var result = new BridgeResult { CommandLine = string.Join(" ", words) };
            if (!WaitReady(timeoutMs))
            {
                result.Error = Problem;
                result.Stderr = StderrTail;
                return result;
            }
            try
            {
                process.StandardInput.WriteLine(string.Join("\t", words));
                process.StandardInput.Flush();
            }
            catch (Exception failure) when (failure is InvalidOperationException || failure is System.IO.IOException)
            {
                result.Error = "The bridge's session has ended: " + failure.Message;
                result.Stderr = StderrTail;
                return result;
            }
            JObject answer = NextLine(timeoutMs, out string why);
            result.Seconds = watch.Elapsed.TotalSeconds;
            result.Stderr = StderrTail;
            if (answer == null)
            {
                result.Error = why;
                result.TimedOut = why != null && why.StartsWith("no answer");
                return result;
            }
            result.Json = answer;
            result.Ok = answer.Value<bool?>("ok") == true;
            if (!result.Ok) result.Error = answer.Value<string>("error") ?? "The bridge answered without saying it was done.";
            return result;
        }

        private JObject NextLine(int timeoutMs, out string why)
        {
            why = null;
            string line = null;
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            lock (gate)
            {
                while (lines.Count == 0 && !closed)
                {
                    TimeSpan left = deadline - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero) break;
                    Monitor.Wait(gate, left);
                }
                if (lines.Count > 0) line = lines.Dequeue();
            }
            if (line == null)
            {
                why = closed ? "the bridge's session ended" + LastError() : $"no answer within {timeoutMs / 1000} s";
                return null;
            }
            try { return JObject.Parse(line); }
            catch (Newtonsoft.Json.JsonException failure)
            {
                why = $"The bridge's answer was not valid JSON ({failure.Message}).";
                return null;
            }
        }

        private string LastError()
        {
            string tail = StderrTail.Trim();
            int cut = tail.LastIndexOf('\n');
            return tail.Length == 0 ? string.Empty : ": " + (cut >= 0 ? tail.Substring(cut + 1) : tail);
        }

        /// <summary>Ends the session: asks the bridge to quit, and stops it if it does not at once.</summary>
        public void Dispose()
        {
            if (process == null) return;
            try
            {
                if (!process.HasExited)
                {
                    try { process.StandardInput.WriteLine("quit"); process.StandardInput.Close(); } catch (Exception) { }
                    if (!process.WaitForExit(1500)) process.Kill();
                }
            }
            catch (InvalidOperationException) { }
            process.Dispose();
            closed = true;
        }
    }
}
