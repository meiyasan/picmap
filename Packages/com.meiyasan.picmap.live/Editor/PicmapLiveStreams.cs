using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>
    /// The Picmap window's Live > Source page, the Live group's first (the Picmap toolbar's wave icon): where the data
    /// come from - the built-in test stream, a Redis (on this computer, or on another through an ssh tunnel the editor
    /// opens), an archive - its state, each stream's last arrival, the map and its refit. The time series and the
    /// player are the group's other pages (Picmap > Live > Traces). The built-in test stream is started and stopped
    /// here, and comes back after a script reload when it was running.
    /// </summary>
    [InitializeOnLoad]
    public static class PicmapLiveStreams
    {
        /// <summary>The page's name in the Picmap window's Live group.</summary>
        public const string Page = "Source";
        const string RunKey = "Picmap.Live.TestServer.Running", OptKey = "Picmap.Live.TestServer.Options", SourceKey = "Picmap.Live.Streams.Source";
        const string RecentKey = "Picmap.Live.Redis.Recent", LastKey = "Picmap.Live.Redis.Last";
        const int RedisPort = 6379;                     // a Redis's own port, when nothing was remembered
        // short: the three share the window's width; each said in a line under them
        static readonly GUIContent[] Sources =
        {
            new GUIContent("Built-in", "Made-up detector data, made in this editor: nothing to install or run."),
            new GUIContent("Redis", "A producer's Redis: on this computer, or on another through an ssh tunnel the editor opens itself."),
            new GUIContent("Archive", "A folder a producer wrote, read from disk: nothing to connect to."),
        };
        static readonly string[] SourceLines =
        {
            "made-up detector data, made in this editor. Nothing to install or run: Start, or press Play.",
            "a producer's Redis (glitch_live.py on weber). On this computer: its Host and Port. On another: its ssh name in SSH Host and its Redis port there; the editor opens the tunnel itself.",
            "a folder a producer wrote (glitch_live.py --archive), read from disk: nothing to connect to.",
        };
        const string KafkaLine = "Kafka is not read: Picmap Live reads Redis streams. A Kafka topic needs a bridge that writes it into a Redis in the producer's layout (LIVE_PROMPT.md).";
        static LiveTestOptions options;
        static string problem = "";
        static readonly PicmapDraw table = new PicmapDraw();
        static Vector2 scroll;
        static PicmapMainWindow shown;
        static double lastRepaint;

        static PicmapLiveStreams()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;             // an import worker runs start-up code too
            PicmapMainWindow.AddTab(Page, PicmapLiveTabs.Group, -10, Tab);     // the Live group's first page
            AssemblyReloadEvents.beforeAssemblyReload += LiveTestServer.StopCurrent;   // its port free again for after the reload
            EditorApplication.quitting += LiveTestServer.StopCurrent;
            PicmapLive.Changed += Repaint;
            EditorApplication.update += () => { if (LiveTestServer.Current != null) { Repaint(); FollowShown(); } };   // the server's counts move on their own
            if (EditorPrefs.GetBool(RunKey, false)) StartWhenShown();
            EditorApplication.playModeStateChanged += StartForPlay;
        }

        // Play pressed with Picmap Live reading the test stream's port on this machine, the stream stopped: started,
        // so that a copy of the project shows detections from Play on, with nothing to set (kept across the reload
        // into Play by RunKey)
        static void StartForPlay(PlayModeStateChange change)
        {
            if (change != PlayModeStateChange.ExitingEditMode || LiveTestServer.Current != null) return;
            PicmapLive live = PicmapLive.Current;
            if (live == null || live.source != PicmapLive.Source.Producer || !live.connect || live.port != Options.port || !Local(live.host)) return;
            if (EditorPrefs.GetInt(SourceKey, 0) == 1 || !string.IsNullOrEmpty(live.tunnelTo)) return;   // a Redis chosen on purpose, or the port a tunnel's
            StartServer();
        }

        // the tab shown again at most four times a second for the live data
        static void Repaint()
        {
            if (shown == null || shown.Chosen != Page) return;
            double now = EditorApplication.timeSinceStartup;
            if (now - lastRepaint < 0.25) return;
            lastRepaint = now;
            shown.Repaint();
        }

        public static void Open() { PicmapMainWindow.Open(Page); }

        /// <summary>The built-in test stream's settings, kept on this machine.</summary>
        public static LiveTestOptions Options
        {
            get
            {
                if (options == null)
                {
                    options = new LiveTestOptions();
                    string json = EditorPrefs.GetString(OptKey, "");
                    if (json.Length > 0) JsonUtility.FromJsonOverwrite(json, options);
                }
                return options;
            }
        }

        static void SaveOptions() { EditorPrefs.SetString(OptKey, JsonUtility.ToJson(Options)); }

        /// <summary>Why the built-in test stream did not start, when it did not; empty otherwise.</summary>
        public static string Problem { get { return problem; } }

        /// <summary>The test stream's options, its reference collection the dataset the scene's viewer shows (a
        /// .picmap opened, another data folder), so that its glitches are placed on the map on the screen: their
        /// neighbours are that dataset's items and their place is on one of its 3-D maps - the one shown when it is
        /// 3-D. Kept as they are when the viewer shows nothing that can be read here, or a data folder was set.</summary>
        static LiveTestOptions OnShown(LiveTestOptions o)
        {
            if (!string.IsNullOrEmpty(o.dataFolder)) return o;
            PicmapViewer v = PicmapLive.Current != null ? PicmapLive.Current.Viewer : null;
            if (v == null) v = UnityEngine.Object.FindFirstObjectByType<PicmapViewer>();
            PicDataset ds = v != null ? v.Dataset : null;
            if (ds == null || ds.maps == null || ds.fields == null || string.IsNullOrEmpty(v.DataFolder)) return o;
            if (!System.IO.File.Exists(System.IO.Path.Combine(v.DataFolder, ds.folder, "dataset.json"))) return o;   // (a dataset on the web)
            PicMap map = Array.Find(ds.maps, m => m != null && m.name == v.MapName && m.dims == 3)
                ?? Array.Find(ds.maps, m => m != null && m.dims == 3 && string.IsNullOrEmpty(m.group) && m.method != "pca")
                ?? Array.Find(ds.maps, m => m != null && m.dims == 3 && m.group != "planes");
            PicField field = Array.Find(ds.fields, f => f != null && f.type == "category" && f.name == o.field)
                ?? Array.Find(ds.fields, f => f != null && f.type == "category" && (f.name == "class" || f.name == "label" || f.name == "cluster_name"))
                ?? Array.Find(ds.fields, f => f != null && f.type == "category");
            if (map == null || field == null) return o;
            o.dataFolder = v.DataFolder;
            o.dataset = ds.folder;
            o.map = map.name;
            o.field = field.name;
            return o;
        }

        // the test stream running on another dataset than the one shown (a .picmap opened since it started): started
        // again on the one shown, so that what it finds lands on the map on the screen
        static double nextFollow;
        static void FollowShown()
        {
            LiveTestServer s = LiveTestServer.Current;
            if (s == null || EditorApplication.timeSinceStartup < nextFollow) return;
            nextFollow = EditorApplication.timeSinceStartup + 2.0;
            LiveTestOptions o = OnShown(JsonUtility.FromJson<LiveTestOptions>(JsonUtility.ToJson(Options)));
            if (string.IsNullOrEmpty(o.dataFolder)) return;          // nothing shown that it could use (the dataset being read)
            string want = o.dataset + " / ";
            if (s.Collection.StartsWith(want, StringComparison.Ordinal)) return;
            Debug.Log("Picmap Live: the test stream now places its glitches on " + o.dataset + " / " + o.map + ", the dataset shown.");
            StopServer();
            StartServer();
            // another producer at the same address: what the first one sent (its clusters and their names, its
            // detections placed on another map) let go, so that nothing of it names or places the new one's
            if (PicmapLive.Current != null) PicmapLive.Current.Forget();
        }

        // Started again after a script reload (entering Play, say) once the viewer has read its dataset, not before:
        // started before, it would place its glitches on the default collection and start again on the one shown
        // a moment later (ten seconds at most are waited)
        static double startBy;
        static void StartWhenShown()
        {
            startBy = EditorApplication.timeSinceStartup + 10.0;
            EditorApplication.update -= WaitShown;
            EditorApplication.update += WaitShown;
        }

        static void WaitShown()
        {
            PicmapViewer v = PicmapLive.Current != null ? PicmapLive.Current.Viewer : UnityEngine.Object.FindFirstObjectByType<PicmapViewer>();
            bool reading = v != null && v.isActiveAndEnabled && v.Dataset == null && !v.DataMissing && !string.IsNullOrEmpty(v.dataset);
            if (reading && EditorApplication.timeSinceStartup < startBy) return;
            EditorApplication.update -= WaitShown;
            if (LiveTestServer.Current == null) StartServer();
        }

        public static void StartServer()
        {
            try
            {
                LiveTestServer.Start(OnShown(JsonUtility.FromJson<LiveTestOptions>(JsonUtility.ToJson(Options))));
                problem = "";
                EditorPrefs.SetBool(RunKey, true);
            }
            catch (Exception e) { problem = e.Message; EditorPrefs.SetBool(RunKey, false); }
        }

        public static void StopServer()
        {
            LiveTestServer.StopCurrent();
            EditorPrefs.SetBool(RunKey, false);
        }

        static Editor liveEditor;

        static void Tab(PicmapMainWindow w)
        {
            shown = w;
            PicmapLive live = PicmapLive.Current;
            if (live == null)
            {
                GUILayout.Label("No Picmap Live on the viewer shown.", EditorStyles.boldLabel);
                if (GUILayout.Button(new GUIContent("Add Picmap Live", "The live detections on the map: Picmap Live added to the viewer the Picmap window shows (the scene's, else the window's own)."), GUILayout.Width(200f))) PicmapLiveMenu.Add();
                return;
            }
            // the settings only: the time series and the player are Picmap > Live > Traces (the Player section's Traces)
            scroll = EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);     // no sideways scrolling: text wraps to the window
            EditorGUILayout.BeginVertical(GUILayout.Width(Mathf.Max(200f, w.Area.width - 30f)));
            int src = Source(live);
            if (src == 0) Server();              // the built-in test stream's own settings, under its choice only
            Streams(live);
            Map(live);
            // Picmap Live's own settings (player, placing, encoder): its Inspector, here
            PicmapMainWindow.Host(live, typeof(PicmapLiveEditor), ref liveEditor);
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndScrollView();
        }

        static int SourceOf(PicmapLive live)
        {
            if (live.source == PicmapLive.Source.Archive) return 2;
            int kept = EditorPrefs.GetInt(SourceKey, -1);
            if (kept == 0 || kept == 1) return kept;
            if (!string.IsNullOrEmpty(live.tunnelTo)) return 1;
            return Local(live.host) && live.port == Options.port ? 0 : 1;
        }

        // the choice's line under the three, and Kafka's: what each is, in words
        static GUIStyle lineStyle, chosenStyle;
        static void SourceLegend(int src)
        {
            if (lineStyle == null)
            {
                lineStyle = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true, richText = true };
                chosenStyle = new GUIStyle(lineStyle) { normal = { textColor = EditorStyles.label.normal.textColor } };
            }
            for (int i = 0; i < Sources.Length; i++)
                GUILayout.Label((i == src ? "<b>" : "") + Sources[i].text + (i == src ? "</b>" : "") + ": " + SourceLines[i], i == src ? chosenStyle : lineStyle);
            GUILayout.Label(KafkaLine, lineStyle);
            GUILayout.Space(4f);
        }

        // -- Redis connections kept on this machine: the last one typed, and the ones that opened ------------------

        // a connection as kept: host, port, password file, ssh host, its Redis port
        static string Entry(PicmapLive l) { return string.Join("|", l.host, l.port.ToString(), l.passwordFile, l.tunnelTo, l.tunnelRemotePort.ToString()); }

        static List<string> Recent()
        {
            string kept = EditorPrefs.GetString(RecentKey, "");
            return kept.Length == 0 ? new List<string>() : new List<string>(kept.Split('\n'));
        }

        // one that opened, first in the list (six kept)
        static void Remember(PicmapLive l)
        {
            string e = Entry(l);
            List<string> r = Recent();
            if (r.Count > 0 && r[0] == e) return;
            r.Remove(e);
            r.Insert(0, e);
            if (r.Count > 6) r.RemoveRange(6, r.Count - 6);
            EditorPrefs.SetString(RecentKey, string.Join("\n", r));
        }

        static bool Apply(PicmapLive l, string e)
        {
            string[] p = e.Split('|');
            int port, remote;
            if (p.Length < 5 || !int.TryParse(p[1], out port) || !int.TryParse(p[4], out remote)) return false;
            l.host = p[0]; l.port = port; l.passwordFile = p[2]; l.tunnelTo = p[3]; l.tunnelRemotePort = remote;
            return true;
        }

        // as the list says it (no '/': a popup would make a submenu of it)
        static string Said(string e)
        {
            string[] p = e.Split('|');
            if (p.Length < 5) return e.Replace('/', '\u2215');
            return (p[3].Length > 0 ? p[3] + ", its Redis port " + p[4] + " (through ssh)" : p[0] + ":" + p[1]).Replace('/', '\u2215');
        }

        // the Redis chosen: the one typed last, else the last that opened, else a Redis of this computer on its own port
        static void ChooseRedis(PicmapLive live)
        {
            string last = EditorPrefs.GetString(LastKey, "");
            List<string> r = Recent();
            if (last.Length > 0 && Apply(live, last)) return;
            if (r.Count > 0 && Apply(live, r[0])) return;
            if (string.IsNullOrEmpty(live.tunnelTo) && live.port == Options.port) live.port = RedisPort;     // not the test stream's
        }

        // greyed words in an empty text field: what leaving it empty means
        static GUIStyle hintStyle;
        static void Hint(string hint)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (hintStyle == null) hintStyle = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = Color.grey } };
            Rect r = GUILayoutUtility.GetLastRect();
            r.xMin += EditorGUIUtility.labelWidth + 4f;
            GUI.Label(r, hint, hintStyle);
        }

        /// <summary>The Source section: the three choices, each said in a line, the chosen one's settings, what it is
        /// doing, Start and Stop. Returns the choice (0 built-in, 1 Redis, 2 archive).</summary>
        static int Source(PicmapLive live)
        {
            int src = SourceOf(live);
            string where = src == 2 ? "archive " + live.archiveFolder : src == 1 && !string.IsNullOrEmpty(live.tunnelTo) ? live.tunnelTo + ":" + live.tunnelRemotePort + " (ssh)" : live.host + ":" + live.port;
            string state = live.source == PicmapLive.Source.Archive ? "read" : live.State == LiveRedis.State.Open ? "open" : live.State == LiveRedis.State.Off ? "off" : "connecting";
            PicmapStyle.Heading("Source", Sources[src].text + "  ·  " + where + "  ·  " + state,
                    "Where the data come from: the built-in test stream (made up, in this editor), a producer's Redis (here, or on another computer through ssh), or an archive folder.");
            int now = GUILayout.Toolbar(src, Sources);
            SourceLegend(now);
            if (now != src)
            {
                EditorPrefs.SetInt(SourceKey, now);
                Undo.RecordObject(live, "Picmap Live source");
                if (src == 1) EditorPrefs.SetString(LastKey, Entry(live));      // the Redis typed, back when it is chosen again
                if (now == 2) live.source = PicmapLive.Source.Archive;
                else
                {
                    live.source = PicmapLive.Source.Producer;
                    // the test stream's port on this computer, and no tunnel: one would open on that very port
                    if (now == 0) { live.host = "127.0.0.1"; live.port = Options.port; live.tunnelTo = ""; if (LiveTestServer.Current == null) StartServer(); }
                    else ChooseRedis(live);
                }
                // a Redis or an archive chosen: the built-in test stream stopped, so it is not what is read (it listens
                // on 6380, the tunnel's own port), and what it sent is let go with it (PicmapLive.Forget)
                if (now != 0 && LiveTestServer.Current != null) StopServer();
                if (now != 1) LiveTunnel.Stop();
                live.Forget();
                src = now;
            }
            if (src == 1)
            {
                // the connections that opened before, one pick away
                List<string> recent = Recent();
                if (recent.Count > 0)
                {
                    string[] said = new string[recent.Count + 1];
                    said[0] = "Pick one...";
                    for (int i = 0; i < recent.Count; i++) said[i + 1] = Said(recent[i]);
                    int picked = EditorGUILayout.Popup(new GUIContent("Recent", "The Redis connections that opened on this machine, the last first: one picked is connected to at once."), 0, said);
                    if (picked > 0)
                    {
                        Undo.RecordObject(live, "Picmap Live source");
                        if (Apply(live, recent[picked - 1])) Restart(live, 1);
                    }
                }
                // where the Redis is: on another computer, its ssh name and its port there; on this one, host and port
                EditorGUI.BeginChangeCheck();
                string tunnel = EditorGUILayout.TextField(new GUIContent("SSH Host", "The computer the producer's Redis is on, as ssh knows it (an alias of ~/.ssh/config: fermi-weber for weber). The editor opens the tunnel itself, from Local Port here to Redis Port there, and keeps it open while this source is followed. Empty: a Redis on this computer (or DevShare's forward)."), live.tunnelTo);
                if (string.IsNullOrEmpty(tunnel)) Hint("empty: a Redis on this computer");
                bool through = !string.IsNullOrEmpty(tunnel.Trim());
                string host = live.host;
                int port = live.port, remote = live.tunnelRemotePort;
                if (through)
                {
                    remote = EditorGUILayout.IntField(new GUIContent("Redis Port There", "The Redis port on the ssh host (weber's producer: 6391)."), live.tunnelRemotePort);
                    port = EditorGUILayout.IntField(new GUIContent("Local Port", "The port of this computer the tunnel starts from: any free one (not the built-in test stream's while it runs)."), live.port);
                }
                else
                {
                    host = EditorGUILayout.TextField(new GUIContent("Host", "127.0.0.1 for a Redis on this computer or DevShare's forward; a name a DevShare session gives (.test)."), live.host);
                    port = EditorGUILayout.IntField(new GUIContent("Port", "The Redis's port (a Redis's own: 6379)."), live.port);
                }
                string pass = EditorGUILayout.TextField(new GUIContent("Password File", "A file holding the password, outside the project (~/.config/picmap/redis.pass, mode 600); empty: none sent."), live.passwordFile);
                if (string.IsNullOrEmpty(pass)) Hint("empty: no password");
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(live, "Picmap Live source");
                    live.host = host; live.port = port; live.passwordFile = pass; live.tunnelTo = tunnel.Trim(); live.tunnelRemotePort = remote;
                    if (!string.IsNullOrEmpty(live.tunnelTo) && !Local(live.host)) live.host = "127.0.0.1";     // a tunnel ends on this computer
                }
                if (live.State == LiveRedis.State.Open) Remember(live);
            }
            else if (src == 2)
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUI.BeginChangeCheck();
                string folder = EditorGUILayout.TextField("Folder", live.archiveFolder);
                if (GUILayout.Button("Browse", EditorStyles.miniButton, GUILayout.Width(60f)))
                {
                    string picked = EditorUtility.OpenFolderPanel("An archive the producer wrote", live.archiveFolder, "");
                    if (!string.IsNullOrEmpty(picked)) folder = picked;
                }
                if (EditorGUI.EndChangeCheck() || folder != live.archiveFolder) { Undo.RecordObject(live, "Picmap Live archive"); live.archiveFolder = folder; }
                EditorGUILayout.EndHorizontal();
                EditorGUI.BeginChangeCheck();
                string reference = EditorGUILayout.TextField(new GUIContent("Reference", "The collection its triggers belong to."), live.archiveCollection);
                string itsMap = EditorGUILayout.TextField(new GUIContent("Its Map", "The map of that collection the triggers were placed on."), live.archiveMap);
                if (EditorGUI.EndChangeCheck()) { Undo.RecordObject(live, "Picmap Live archive"); live.archiveCollection = reference; live.archiveMap = itsMap; }
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(" ", live.ArchiveNote, EditorStyles.miniLabel);
                if (GUILayout.Button("Read again", EditorStyles.miniButton, GUILayout.Width(72f))) live.ReloadArchive();
                EditorGUILayout.EndHorizontal();
            }
            if (src == 1 && LiveTestServer.Current != null && live.port == Options.port && Local(live.host))
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.HelpBox("The built-in test stream listens on " + live.host + ":" + live.port + ": this reads it, not a tunnel to that port.", MessageType.Warning);
                if (GUILayout.Button("Stop it", GUILayout.Width(60f), GUILayout.Height(38f))) StopServer();
                EditorGUILayout.EndHorizontal();
            }
            if (live.Proprietary) EditorGUILayout.HelpBox("LVK proprietary data: nothing received is written anywhere.", MessageType.Warning);
            // what is happening, in words, and what to do about it
            string copy;
            MessageType kind;
            string say = Explain(live, src, out kind, out copy);
            if (say.Length > 0) EditorGUILayout.HelpBox(say, kind);
            if (src != 2 && !Application.isPlaying && !live.runOutsidePlay && GUILayout.Button(new GUIContent("Read it without Play", "Turn on Run Outside Play: the source is read in the editor too."), GUILayout.Width(160f)))
            {
                Undo.RecordObject(live, "Run Outside Play");
                live.runOutsidePlay = true;
            }
            if (copy.Length > 0)
            {
                EditorGUILayout.BeginHorizontal();
                GUIStyle wrap = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };
                float cw = Mathf.Max(120f, EditorGUIUtility.currentViewWidth - 80f);
                EditorGUILayout.SelectableLabel(copy, wrap, GUILayout.Width(cw), GUILayout.Height(wrap.CalcHeight(new GUIContent(copy), cw)));
                if (GUILayout.Button("Copy", EditorStyles.miniButton, GUILayout.Width(44f))) EditorGUIUtility.systemCopyBuffer = copy;
                EditorGUILayout.EndHorizontal();
            }
            if (src != 2)
            {
                EditorGUILayout.BeginHorizontal();
                bool on = src == 0 ? LiveTestServer.Current != null && live.connect : live.connect;
                if (GUILayout.Button(new GUIContent(on ? "Restart" : "Start", on
                        ? "Let go of everything received, " + (src == 0 ? "start the test stream again" : string.IsNullOrEmpty(live.tunnelTo) ? "and connect again" : "open the tunnel again") + " and read from the beginning."
                        : "Start reading this source."), GUILayout.Width(80f)))
                    Restart(live, src);
                using (new EditorGUI.DisabledScope(!on))
                    if (GUILayout.Button(new GUIContent("Stop", "Stop reading (and stop the test stream or close the tunnel)."), GUILayout.Width(60f)))
                    {
                        Undo.RecordObject(live, "Stop");
                        live.connect = false;
                        if (src == 0) StopServer();
                        LiveTunnel.Stop();
                    }
                EditorGUILayout.EndHorizontal();
            }
            PicmapStyle.End();
            return src;
        }

        /// <summary>Everything received let go and the source read again from the beginning: the test stream started
        /// anew, or the tunnel opened anew, and the link connected again.</summary>
        public static void Restart(PicmapLive live, int src)
        {
            Undo.RecordObject(live, "Restart");
            live.connect = true;
            if (src == 0) { live.host = "127.0.0.1"; live.port = Options.port; StopServer(); StartServer(); }
            else if (!string.IsNullOrEmpty(live.tunnelTo)) LiveTunnel.Start(live.tunnelTo, live.port, live.tunnelRemotePort);
            live.Forget();
        }

        /// <summary>What the source is doing, in one or two sentences, and what to do when nothing comes; `copy` a
        /// command to run elsewhere ("" none).</summary>
        static string Explain(PicmapLive live, int src, out MessageType kind, out string copy)
        {
            kind = MessageType.Info;
            copy = "";
            bool open = live.State == LiveRedis.State.Open;
            string got = open ? live.Mode + "  ·  " + string.Join(" ", live.SourceDetectors) + "  ·  " + (live.Received / 1048576.0).ToString("0.0") + " MB received" : "";
            if (src == 2) return "";
            if (src == 0)
            {
                if (LiveTestServer.Current == null) { kind = MessageType.Warning; return "The test stream is stopped. Start makes up detector data in this editor; nothing has to run anywhere else."; }
                if (!live.connect) return "The test stream runs, but is not read. Start reads it.";
                if (!Application.isPlaying && !live.runOutsidePlay) { kind = MessageType.Warning; return "The test stream runs; this scene reads it only while playing (Run Outside Play is off): press Play."; }
                return open ? "Made-up data from this editor: " + got : "Connecting to the test stream...";
            }
            string at = live.host + ":" + live.port;
            if (!live.connect)
            {
                kind = MessageType.Warning;
                return "Stopped. Start " + (string.IsNullOrEmpty(live.tunnelTo) ? "connects to " + at : "opens the tunnel to " + live.tunnelTo + " and reads its Redis") + ".";
            }
            if (!Application.isPlaying && !live.runOutsidePlay) { kind = MessageType.Warning; return "Read only while playing (Run Outside Play is off): press Play."; }
            if (!string.IsNullOrEmpty(live.tunnelTo))
            {
                string there = live.tunnelTo + "'s port " + live.tunnelRemotePort;
                if (open && live.SourceDetectors.Count == 0) { kind = MessageType.Warning; return "Connected to " + there + " through the tunnel, but nothing has come yet: is the producer there sending?"; }
                if (open) return "Receiving from " + there + " through the tunnel: " + got;
                if (!LiveTunnel.Running(live.tunnelTo, live.port, live.tunnelRemotePort))
                {
                    if (LiveTunnel.Error.Length > 0)
                    {
                        kind = MessageType.Error;
                        copy = LiveTunnel.Command(live.tunnelTo, live.port, live.tunnelRemotePort);
                        return "The tunnel to " + live.tunnelTo + " did not open: " + LiveTunnel.Error + ". It is tried again every 10 s; the same command in a terminal shows more.";
                    }
                    return "Opening the tunnel to " + live.tunnelTo + "...";
                }
                if (LiveTunnel.Age < 8) return "Tunnel to " + live.tunnelTo + " open; connecting...";
                kind = MessageType.Warning;
                return "The tunnel to " + live.tunnelTo + " is open, but nothing answers at " + there + (live.Problem.Length > 0 ? " (" + live.Problem + ")" : "") + ". Is the producer running there?";
            }
            if (open && live.SourceDetectors.Count == 0) { kind = MessageType.Warning; return "Connected to " + at + ", but nothing has come yet: is the producer sending?"; }
            if (open) return "Receiving from " + at + ": " + got;
            kind = MessageType.Warning;
            if (Local(live.host))
            {
                copy = MockCommand(live);
                return "Nothing listens at " + at + ". Either start the mock on this computer with the command below (made-up data, Python), " +
                       "or give an SSH Host (fermi-weber, Redis Port There 6391) to read weber's producer.";
            }
            return "Connecting to " + at + (live.Problem.Length > 0 ? ": " + live.Problem : "...");
        }

        // the Python mock on this computer, for this scene's reference collection and map, on the port read
        static string MockCommand(PicmapLive live)
        {
            string mock = System.IO.Path.GetFullPath("Packages/com.meiyasan.picmap.live/Mock~/mock_server.py");
            UnityEditor.PackageManager.PackageInfo pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(PicmapLive).Assembly);
            if (pkg != null) mock = System.IO.Path.Combine(pkg.resolvedPath, "Mock~", "mock_server.py");
            string cmd = "python3 -I \"" + mock + "\" --port " + live.port;
            PicmapViewer v = live.Viewer;
            if (v != null)
            {
                string root = string.IsNullOrEmpty(v.dataRoot) ? Application.streamingAssetsPath + "/Picmap"
                    : System.IO.Path.IsPathRooted(v.dataRoot) ? v.dataRoot : System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.dataPath), v.dataRoot));
                cmd += " --data \"" + root + "\"";
                if (!string.IsNullOrEmpty(v.dataset)) cmd += " --dataset " + v.dataset;
                if (!string.IsNullOrEmpty(v.map)) cmd += " --map " + v.map;
            }
            if (!string.IsNullOrEmpty(live.classField)) cmd += " --field " + live.classField;
            return cmd;
        }

        static bool Local(string host) { return host == "127.0.0.1" || host == "localhost" || host == "::1"; }

        static void Server()
        {
            LiveTestServer s = LiveTestServer.Current;
            LiveTestOptions o = Options;
            string holds = s == null ? "stopped" : "port " + o.port + "  ·  " + s.Clients + " client" + (s.Clients == 1 ? "" : "s") + "  ·  " + s.Seconds + " s  ·  " + s.Triggers + " triggers  ·  " + Size(s.Bytes);
            if (!PicmapStyle.Section("live.testserver", "Built-in Test Stream", holds,
                    "A small Redis and a producer of made-up detector data in this editor (the mock's, without Python): connect to it with Source Built-in, or any Redis client.")) return;
            EditorGUILayout.BeginHorizontal();
            if (s == null) { if (GUILayout.Button("Start", GUILayout.Width(80f))) StartServer(); }
            else if (GUILayout.Button("Stop", GUILayout.Width(80f))) StopServer();
            if (s != null)
                GUILayout.Label(s.Collection + "  ·  " + (s.Strips > 0 ? s.Strips + " real glitch strips" : "drawn stand-ins") + "  ·  map v" + s.MapVersion + (s.Refitting ? ", refitting" : "") + "  ·  " + s.Commands + " commands", EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();
            if (problem.Length > 0) EditorGUILayout.HelpBox(problem, MessageType.Warning);
            GUIStyle note = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };

            EditorGUI.BeginChangeCheck();
            // what the stream is made of: taken when it starts
            o.port = EditorGUILayout.IntField("Port", o.port);
            o.ifos = EditorGUILayout.TextField(new GUIContent("Detectors", "Comma separated: H1,L1,V1,K1,G1."), o.ifos);
            int planes = EditorGUILayout.Popup(new GUIContent("Channels", "The planes of the bands and the wavelet tiles: the six Q planes of gravityspy_mj6 (Q 1 to Q 316), or the three Morse betas (3, 30, 300)."),
                o.channels == 3 ? 1 : 0, new[] { new GUIContent("6 Q planes (gravityspy_mj6)"), new GUIContent("3 betas (3, 30, 300)") });
            o.channels = planes == 1 ? 3 : 6;
            EditorGUILayout.BeginHorizontal();
            o.strips = EditorGUILayout.TextField(new GUIContent("Strips", "A folder of real glitch strips (index.json and PNGs); empty: <project>/MockData/strips_128. Without them, drawn stand-ins."), o.strips);
            if (GUILayout.Button("Browse", EditorStyles.miniButton, GUILayout.Width(60f)))
            {
                string picked = EditorUtility.OpenFolderPanel("A folder of glitch strips", o.strips, "");
                if (!string.IsNullOrEmpty(picked)) o.strips = picked;
            }
            EditorGUILayout.EndHorizontal();
            if (s != null) GUILayout.Label("Port, Detectors, Channels and Strips apply at the next Start.", note);

            // what the producer reads as it goes: the running stream takes it at once (LiveTestOptions.TakeLive)
            o.rate = EditorGUILayout.Slider(new GUIContent("Rate", "Glitches a minute, per detector: a Poisson count each second, each glitch at its own time. None comes within 1 s of another detector's, so with several detectors fewer come than asked (with four at 6 a minute, about 5 each)."), o.rate, 0.5f, 120f);
            o.waveEvery = EditorGUILayout.Slider(new GUIContent("Wave Every (s)", "Seconds between injected gravitational waves, on average, seen by every detector at once (0: none). A glitch belongs to one detector."), o.waveEvery, 0f, 600f);
            int keptMinutes = Mathf.Clamp(Mathf.RoundToInt(o.keepSeconds / 60f), 1, 120);
            int keep = EditorGUILayout.IntSlider(new GUIContent("Keep (min)", "Minutes of every stream kept, rolling: the oldest seconds dropped (the seconds round a detection are kept longer, Keep Around). About 0.3 MB a second per detector with six Q planes, 0.17 MB with three."), keptMinutes, 1, 120);
            if (keep != keptMinutes) o.keepSeconds = 60 * keep;
            o.keepAround = EditorGUILayout.IntSlider(new GUIContent("Keep Around (s)", "Seconds kept on each side of a detection's second, in every stream of its detector (an injected wave's: every detector), after the rolling Keep has passed: its CWT and Q-transform stay at the source while the display shows it (0: none)."), o.keepAround, 0, 30);
            o.keepAroundMinutes = EditorGUILayout.Slider(new GUIContent("Keep Around For (min)", "Minutes the seconds round a detection are kept at most, from its time: older ones are let go, so what they take stays bounded (0: none kept past Keep)."), o.keepAroundMinutes, 0f, 480f);
            o.keepAroundMegabytes = EditorGUILayout.Slider(new GUIContent("Keep Around At Most (MB)", "Megabytes the seconds round the detections may take at most: past it the oldest detections' are let go first, whatever the rate and the detectors (0: the minutes alone)."), o.keepAroundMegabytes, 0f, 8192f);
            o.proprietary = EditorGUILayout.Toggle(new GUIContent("Proprietary", "Say the data are proprietary: the display shows its banner."), o.proprietary);
            o.refitAfter = EditorGUILayout.IntField(new GUIContent("Refit After", "New triggers after which a refit is due."), o.refitAfter);
            o.autoRefit = EditorGUILayout.Toggle(new GUIContent("Refit By Itself", "Refit when that many have come, without being asked."), o.autoRefit);
            o.refitSeconds = EditorGUILayout.Slider(new GUIContent("Refit Takes", "Seconds a refit takes; its progress is sent as it goes."), o.refitSeconds, 1f, 120f);
            if (EditorGUI.EndChangeCheck())
            {
                SaveOptions();
                // the running stream changed at once, without a Stop and a Start (a stream started again at the same
                // GPS time makes the display let go of all it holds): the very options its producer reads each second
                if (s != null) s.Options.TakeLive(o);
            }
            if (s != null)
            {
                GUILayout.Label("Rate, Wave Every, Keep, Keep Around, Proprietary and the refit's settings apply at once to the running stream.", note);
                GUILayout.Label("Holds about " + Size(s.Bytes) + ": " + Size(s.StreamBytes) + " of streams, " + Size(s.KeptBytes) + " of them the seconds kept round "
                    + s.KeptDetections + " detection" + (s.KeptDetections == 1 ? "" : "s") + ", and " + Size(s.StringBytes) + " of each detection's own pictures.", note);
                List<string> lines = s.Log;
                for (int i = Mathf.Max(0, lines.Count - 6); i < lines.Count; i++) GUILayout.Label(lines[i], EditorStyles.miniLabel);
            }
            PicmapStyle.End();
        }

        // a size in bytes, in the unit that reads best
        static string Size(long bytes)
        {
            if (bytes < 1 << 20) return (bytes / 1024.0).ToString("0") + " KB";
            if (bytes < 1 << 30) return (bytes / 1048576.0).ToString("0.0") + " MB";
            return (bytes / 1073741824.0).ToString("0.00") + " GB";
        }

        static void Streams(PicmapLive live)
        {
            int n = live.Detectors.Count, late = 0;
            foreach (string ifo in live.Detectors)
                foreach (string k in new[] { "strain:", "cwt:" }) { float a = live.Age(k + ifo); if (a < 0f || a >= 10f) late++; }
            string holds = n == 0 ? "none yet" : live.DetectorNames(string.Join(" ", live.Detectors)) + "  ·  " + (late == 0 ? "all arriving" : late + " late or missing");
            if (!PicmapStyle.Section("live.streams", "Streams", holds, "Each detector's streams: when each last came, the detector's state, how far behind and how fast the producer works.")) return;
            if (n == 0) GUILayout.Label("Nothing has come yet.", EditorStyles.miniLabel);
            else
            {
                Rect r = GUILayoutUtility.GetRect(100f, LiveStreamTable.Height(n) + 8f, GUILayout.ExpandWidth(true));
                if (Event.current.type == EventType.Repaint)
                {
                    LiveDrawGui.Prepare(table);
                    table.Clear();
                    table.Rect(r, new Color(0.07f, 0.08f, 0.1f, 1f));
                    LiveStreamTable.Draw(live, table, r.x + 8f, r.y + 4f, r.width - 16f);
                    LiveDrawGui.Paint(table);
                }
            }
            PicmapStyle.End();
        }

        static void Map(PicmapLive live)
        {
            string stage = live.RefitStage;
            string holds = "v" + live.MapVersion + "  ·  " + live.AddedSinceFit + " / " + live.RefitAfter + " new" + (stage.Length > 0 || live.RefitAsked ? "  ·  refit under way" : "");
            if (!PicmapStyle.Section("live.map", "Map", holds, "The reference map: new triggers placed since its fit, towards the next refit; a refit under way, as the producer reports it.")) return;
            Rect bar = GUILayoutUtility.GetRect(100f, 18f, GUILayout.ExpandWidth(true));
            EditorGUI.ProgressBar(bar, Mathf.Clamp01((float)live.AddedSinceFit / Mathf.Max(1, live.RefitAfter)), live.AddedSinceFit + " / " + live.RefitAfter + " new before the next refit");
            if (stage.Length > 0 || live.RefitAsked)
            {
                Rect r2 = GUILayoutUtility.GetRect(100f, 18f, GUILayout.ExpandWidth(true));
                float p = live.RefitProgress;
                EditorGUI.ProgressBar(r2, p >= 0f ? p : 0f, stage.Length > 0 ? "Refitting  ·  " + stage + (p >= 0f ? "  ·  " + Mathf.RoundToInt(100f * p) + " %" : "") : "Refit asked: waiting for the producer");
            }
            if (live.RefitNote.Length > 0) EditorGUILayout.LabelField(live.RefitNote, EditorStyles.miniLabel);
            EditorGUI.BeginChangeCheck();
            int after = EditorGUILayout.IntField(new GUIContent("Refit After", "New glitches placed before the producer is asked to fit the map again; the producer's own number wins when it gives one (now " + live.RefitAfter + ")."), live.refitAfter);
            bool ask = EditorGUILayout.Toggle(new GUIContent("Ask By Itself", "Ask the producer for a refit once that many are placed."), live.askRefit);
            if (EditorGUI.EndChangeCheck()) { Undo.RecordObject(live, "Picmap Live refit"); live.refitAfter = Mathf.Max(1, after); live.askRefit = ask; }
            using (new EditorGUI.DisabledScope(live.RefitAsked || live.source == PicmapLive.Source.Archive || live.State != LiveRedis.State.Open))
                if (GUILayout.Button("Refit now", GUILayout.Width(100f))) live.RequestRefit();
            PicmapStyle.End();
        }
    }
}

namespace Picmap.Live
{
    using UnityEditor.Toolbars;
    using UnityEngine.UIElements;

    /// <summary>The Picmap toolbar's Live button: the Picmap window on its Live > Source page.</summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    class PicmapStreamsButton : EditorToolbarButton
    {
        public const string Id = "Picmap/30 Streams";

        public PicmapStreamsButton()
        {
            PicmapToolbar.ShownWithViewer(this);
            icon = PicmapIcons.Get("streams", px =>
            {
                float y0 = 16f;
                float lx = 3f, ly = y0;
                for (float x = 3f; x <= 29f; x += 1f)
                {
                    float y = y0 + 9f * Mathf.Sin((x - 3f) / 26f * Mathf.PI * 2f) * Mathf.Exp(-Mathf.Pow((x - 16f) / 8f, 2f));
                    PicmapIcons.Line(px, lx, ly, x, y, 2.2f);
                    lx = x; ly = y;
                }
            });
            tooltip = "Picmap Live: where the data come from, each stream's state, the map, and its settings";
            clicked += () => PicmapMainWindow.Open(PicmapLiveStreams.Page);
        }
    }

    /// <summary>The Picmap toolbar's test stream switch: the built-in test stream started or stopped; lit while it runs.</summary>
    [EditorToolbarElement(Id, typeof(SceneView))]
    class PicmapTestStreamToggle : EditorToolbarToggle
    {
        public const string Id = "Picmap/40 Test Stream";

        public PicmapTestStreamToggle()
        {
            PicmapToolbar.ShownWithViewer(this);
            icon = PicmapIcons.Get("teststream", px =>
            {
                // a mast sending: a dot on a pole, two arcs on each side
                PicmapIcons.Dot(px, 16f, 17f, 3f);
                PicmapIcons.Line(px, 16f, 3f, 16f, 15f, 2.2f);
                for (int k = 1; k <= 2; k++)
                {
                    float r = 2.5f + 4.5f * k;
                    for (float a = -0.75f; a <= 0.75f; a += 0.04f)
                    {
                        PicmapIcons.Dot(px, 16f + r * Mathf.Cos(a), 17f + r * Mathf.Sin(a), 1.1f);
                        PicmapIcons.Dot(px, 16f - r * Mathf.Cos(a), 17f + r * Mathf.Sin(a), 1.1f);
                    }
                }
            });
            Refresh();
            this.RegisterValueChangedCallback(e =>
            {
                if (e.newValue) PicmapLiveStreams.StartServer(); else PicmapLiveStreams.StopServer();
                Refresh();
            });
            EditorApplication.update += Refresh;
            RegisterCallback<DetachFromPanelEvent>(_ => EditorApplication.update -= Refresh);
        }

        void Refresh()
        {
            // Only what changed: set at every editor update, even to the same value, the button was drawn
            // again and with it the whole Scene view, at every tick (as ROOT's band did, 2026-11-04).
            LiveTestServer s = LiveTestServer.Current;
            if (value != (s != null)) SetValueWithoutNotify(s != null);
            string tip = s != null
                ? "Built-in test stream: running on port " + s.Options.port + ", " + s.Clients + " client(s), " + s.Seconds + " s, " + s.Triggers + " triggers. Click to stop."
                : "Built-in test stream: stopped. Click to start it (Picmap Live connects to it with Source Built-in).";
            if (tooltip != tip) tooltip = tip;
        }
    }
}
