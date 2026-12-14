using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>What the built-in test stream serves, and where.</summary>
    [Serializable]
    public class LiveTestOptions
    {
        [Tooltip("The port it listens on (Picmap Live's Port).")]
        public int port = 6380;
        [Tooltip("The address listened on: 127.0.0.1 for this machine only.")]
        public string bind = "127.0.0.1";
        [Tooltip("A password clients must give; empty: none.")]
        public string password = "";
        [Tooltip("Detectors, comma separated.")]
        public string ifos = "H1,L1,V1,K1,G1";
        [Tooltip("Channels of the bands and the wavelet tiles: 6, six Q planes named as gravityspy_mj6's (Q 1 to Q 316); 3, the three Morse betas (3, 30, 300); any other count, Q planes from 1 to 316.")]
        public int channels = 6;
        [Tooltip("Glitches a minute, per detector: a Poisson count each second, each glitch at its own time. None comes within 1 s of another detector's, so with several detectors fewer come than asked.")]
        public float rate = 6f;
        [Tooltip("Seconds between injected gravitational waves, on average, seen by every detector at once (0: none). A glitch belongs to one detector.")]
        public float waveEvery = 60f;
        [Tooltip("GPS time of the first second.")]
        public double gps = 1437300084.0;
        [Tooltip("Seconds of each stream kept, rolling (the oldest dropped); the seconds round a detection are kept longer (keepAround).")]
        public int keepSeconds = 600;
        [Tooltip("Seconds kept on each side of a detection's second, in every stream of its detector (an injected wave's: every detector), after the rolling keepSeconds have passed: its CWT and Q-transform stay at the source while the display shows it (0: none).")]
        public int keepAround = 4;
        [Tooltip("Minutes the seconds round a detection are kept at most, from its time: older ones are let go, so what they take stays bounded (0: none kept past keepSeconds).")]
        public float keepAroundMinutes = 120f;
        [Tooltip("Megabytes the seconds round the detections may take at most: past it the oldest detections' are let go first, whatever the rate and the detectors (0: no such bound, the minutes alone).")]
        public float keepAroundMegabytes = 1024f;
        [Tooltip("The Picmap data folder of the reference collection; empty: StreamingAssets/Picmap.")]
        public string dataFolder = "";
        public string dataset = "glitches_ssl";
        public string map = "umap3";
        [Tooltip("The category field the clusters' names come from.")]
        public string field = "cluster_name";
        [Tooltip("A folder of real glitch strips (index.json and PNGs, see Mock~/fetch_strips.py); empty: <project>/MockData/strips_128. Without them glitches are drawn stand-ins.")]
        public string strips = "";
        [Tooltip("Say the data are proprietary (the display shows its banner).")]
        public bool proprietary;
        [Tooltip("New glitches after which a refit is due.")]
        public int refitAfter = 1024;
        [Tooltip("Refit by itself when that many have come (else only when asked).")]
        public bool autoRefit;
        [Tooltip("How long a refit takes, its progress sent as refit events.")]
        public float refitSeconds = 12f;
        [Tooltip("Stop producing after this many seconds of data (0: never).")]
        public int seconds;
        [Tooltip("The same glitches at the same times every run (-1: different each time).")]
        public int seed = -1;

        /// <summary>The settings the producer reads as it goes, taken from another: the rate, the waves, what is
        /// kept (keepSeconds, keepAround, keepAroundMinutes, keepAroundMegabytes), the refit's, the proprietary banner, when to stop.
        /// Set on a running stream's own options (LiveTestServer.Options), they apply at once; the others (port,
        /// address, password, detectors, channels, strips, the reference collection, the GPS start, the seed) wait
        /// for the next Start.</summary>
        public void TakeLive(LiveTestOptions from)
        {
            if (from == null || from == this) return;
            rate = from.rate;
            waveEvery = from.waveEvery;
            keepSeconds = from.keepSeconds;
            keepAround = from.keepAround;
            keepAroundMinutes = from.keepAroundMinutes;
            keepAroundMegabytes = from.keepAroundMegabytes;
            proprietary = from.proprietary;
            refitAfter = from.refitAfter;
            autoRefit = from.autoRefit;
            refitSeconds = from.refitSeconds;
            seconds = from.seconds;
        }
    }

    /// <summary>
    /// The built-in test stream: a small Redis and a producer of made-up detector data inside Unity, the mock's
    /// (Mock~/mock_server.py) without Python or anything to install. Picmap Live (or redis-cli) connects to it as to
    /// the real producer. One runs at a time (Current); it stops with Stop or when scripts reload.
    /// </summary>
    public sealed class LiveTestServer : IDisposable
    {
        public static LiveTestServer Current { get; private set; }

        readonly LiveTestRedis redis;
        readonly LiveTestProducer producer;
        readonly List<string> log = new List<string>();

        /// <summary>The options it runs with: the very object the producer reads every second, so that what it reads
        /// as it goes (LiveTestOptions.TakeLive) changes the running stream when set here.</summary>
        public LiveTestOptions Options { get; }
        public string Collection { get; }
        public int Clients { get { return redis.ClientCount; } }
        public long Commands { get { return redis.Commands; } }
        public long Seconds { get { return producer.Seconds; } }
        public long Triggers { get { return producer.Triggers; } }
        public bool Refitting { get { return producer.Refitting; } }
        public int MapVersion { get { return producer.MapVersion; } }
        public int Strips { get { return producer.Strips; } }
        public bool Running { get { return redis.Running; } }

        /// <summary>About how many bytes it holds: its streams' entries and its strings (each detection's strip
        /// and views, the refits' reference places); its hashes and sorted sets, small beside them, left out.</summary>
        public long Bytes { get { return redis.StreamBytes + redis.StringBytes; } }

        /// <summary>About how many bytes its streams' entries hold, those kept round detections included.</summary>
        public long StreamBytes { get { return redis.StreamBytes; } }

        /// <summary>About how many bytes of its streams are the seconds kept round detections (keepAround), those
        /// still within the rolling keepSeconds and those past it.</summary>
        public long KeptBytes { get { return redis.KeptBytes; } }

        /// <summary>How many bytes its strings hold: mostly each detection's own pictures.</summary>
        public long StringBytes { get { return redis.StringBytes; } }

        /// <summary>How many detections have their seconds kept (keepAround), for at most keepAroundMinutes.</summary>
        public int KeptDetections { get { return producer.Kept; } }

        /// <summary>The newest lines of what it did (requests answered, refits), oldest first.</summary>
        public List<string> Log { get { lock (log) return new List<string>(log); } }

        LiveTestServer(LiveTestOptions o, LiveTestReference reference)
        {
            Options = o;
            Collection = reference.Collection + " / " + reference.Map;
            redis = new LiveTestRedis { Password = o.password ?? "" };
            producer = new LiveTestProducer(redis, o, reference, Note);
        }

        void Note(string line)
        {
            lock (log)
            {
                log.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + line);
                if (log.Count > 200) log.RemoveAt(0);
            }
        }

        /// <summary>The one test stream started with these options (the one running first stopped). Throws when
        /// its reference collection cannot be read or its port is taken; call it on Unity's main thread.</summary>
        public static LiveTestServer Start(LiveTestOptions o)
        {
            StopCurrent();
            string data = string.IsNullOrEmpty(o.dataFolder) ? Path.Combine(Application.streamingAssetsPath, "Picmap") : o.dataFolder;
            if (string.IsNullOrEmpty(o.strips)) o.strips = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "MockData", "strips_128"));
            LiveTestReference reference = LiveTestReference.Load(data, o.dataset, o.map, o.field);
            var s = new LiveTestServer(o, reference);
            s.redis.Start(o.bind, o.port);
            s.producer.Start();
            s.Note("serving " + s.Collection + " on " + o.bind + ":" + o.port + ", " + o.ifos + (s.Strips > 0 ? ", " + s.Strips + " real glitch strips" : ", drawn stand-in glitches"));
            Current = s;
            return s;
        }

        public static void StopCurrent()
        {
            if (Current == null) return;
            Current.Dispose();
            Current = null;
        }

        public void Dispose()
        {
            producer.Stop();
            redis.Dispose();
            if (Current == this) Current = null;
        }
    }
}
