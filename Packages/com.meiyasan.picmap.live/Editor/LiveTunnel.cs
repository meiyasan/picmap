using System;
using System.Diagnostics;
using UnityEditor;

namespace Picmap.Live
{
    /// <summary>
    /// The ssh tunnel a Redis source asks for (PicmapLive.tunnelTo): `ssh -N -L port:localhost:remotePort host`, run by
    /// the editor in the background, opened when the source is followed and closed with it or when the editor quits.
    /// A script reload keeps it: its process id is kept for the session and taken back after the reload.
    /// </summary>
    [InitializeOnLoad]
    public static class LiveTunnel
    {
        const string PidKey = "Picmap.Live.Tunnel.Pid", WhatKey = "Picmap.Live.Tunnel.What";
        static Process ssh;
        static string what = "";              // "host local remote" of the tunnel running
        static string error = "";             // ssh's last words when it stopped
        static double started, failedAt = -100;

        static LiveTunnel()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            Adopt();
            EditorApplication.update += Keep;
            EditorApplication.quitting += Stop;
        }

        /// <summary>The tunnel running for this host and these ports.</summary>
        public static bool Running(string host, int local, int remote) { return Alive && what == Key(host, local, remote); }

        /// <summary>Whether ssh runs (for any tunnel).</summary>
        public static bool Alive { get { try { return ssh != null && !ssh.HasExited; } catch (Exception) { return false; } } }

        /// <summary>Seconds since the tunnel was opened.</summary>
        public static double Age { get { return EditorApplication.timeSinceStartup - started; } }

        /// <summary>Why the last tunnel stopped or did not open ("" when it did not fail).</summary>
        public static string Error { get { return error; } }

        static string Key(string host, int local, int remote) { return host + " " + local + " " + remote; }

        /// <summary>The command it runs, to show or copy.</summary>
        public static string Command(string host, int local, int remote) { return "ssh -N -L " + local + ":localhost:" + remote + " " + host; }

        public static void Start(string host, int local, int remote)
        {
            Stop();
            error = "";
            try
            {
                var info = new ProcessStartInfo("/usr/bin/ssh",
                    "-N -o BatchMode=yes -o ExitOnForwardFailure=yes -o ServerAliveInterval=15 -o ServerAliveCountMax=3 -o ConnectTimeout=15 " +
                    "-L " + local + ":localhost:" + remote + " " + host)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                ssh = new Process { StartInfo = info, EnableRaisingEvents = true };
                ssh.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) error = e.Data.Trim(); };
                ssh.Start();
                ssh.BeginErrorReadLine();
                what = Key(host, local, remote);
                started = EditorApplication.timeSinceStartup;
                SessionState.SetInt(PidKey, ssh.Id);
                SessionState.SetString(WhatKey, what);
            }
            catch (Exception e) { error = e.Message; ssh = null; what = ""; failedAt = EditorApplication.timeSinceStartup; }
        }

        public static void Stop()
        {
            try { if (ssh != null && !ssh.HasExited) { ssh.Kill(); ssh.WaitForExit(2000); } } catch (Exception) { }
            ssh = null;
            what = "";
            SessionState.EraseInt(PidKey);
            SessionState.EraseString(WhatKey);
        }

        // after a script reload: the ssh started before, if it still runs
        static void Adopt()
        {
            int pid = SessionState.GetInt(PidKey, 0);
            if (pid == 0) return;
            try
            {
                Process p = Process.GetProcessById(pid);
                if (!p.HasExited && p.ProcessName.Contains("ssh")) { ssh = p; what = SessionState.GetString(WhatKey, ""); started = EditorApplication.timeSinceStartup; return; }
            }
            catch (Exception) { }
            SessionState.EraseInt(PidKey);
        }

        // the tunnel the scene's source asks for kept open while it is followed; closed when it no longer asks for one
        static void Keep()
        {
            PicmapLive live = PicmapLive.Current;
            bool wanted = live != null && live.source == PicmapLive.Source.Producer && live.Running && !string.IsNullOrEmpty(live.tunnelTo);
            if (!wanted) { if (ssh != null) Stop(); return; }
            if (Running(live.tunnelTo, live.port, live.tunnelRemotePort)) return;
            if (ssh != null && !Alive) { failedAt = EditorApplication.timeSinceStartup; ssh = null; what = ""; }
            if (EditorApplication.timeSinceStartup - failedAt < 10) return;         // a failed ssh is tried again every 10 s
            Start(live.tunnelTo, live.port, live.tunnelRemotePort);
        }
    }
}
