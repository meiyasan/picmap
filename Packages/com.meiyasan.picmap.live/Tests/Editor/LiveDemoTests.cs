using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Picmap.Live.Tests
{
    /// <summary>The demo on the test stream: the detections kept for the whole session and gone back to, where
    /// each landed on the map scored against its true class, and a detection's place in an earlier fit.</summary>
    public class LiveDemoTests
    {
        // a second of wavelet tiles of H1 (it sets the newest time, as the stream's seconds do)
        static LiveMessage Second(double t0)
        {
            return new LiveMessage
            {
                header = new Dictionary<string, object> { { "type", "cwt" }, { "ifo", "H1" }, { "t0", t0 }, { "dt", 0.001 }, { "n", 0.0 },
                                                          { "t1", t0 + 1 }, { "rows", 8.0 }, { "cols", 4.0 }, { "history", false }, { "ms", 0.0 } },
                payload = new byte[8 * 4 * 3]
            };
        }

        static Dictionary<string, object> Trigger(string id, double gps, string truth = "", string kind = "")
        {
            return new Dictionary<string, object>
            {
                { "id", id }, { "ifo", "H1" }, { "gps", gps }, { "t", new List<object> { gps - 0.1, gps + 0.1 } }, { "f", new List<object> { 20.0, 200.0 } },
                { "class", "Blip" }, { "truth_name", truth }, { "kind", kind }, { "xyz", new List<object> { 0.0, 0.0, 0.0 } }
            };
        }

        // seconds 1000 to 1999 of H1, the newest data at 2000, and a detection at 1010 and one at 1990
        static LiveStore Session()
        {
            var store = new LiveStore();
            for (int s = 0; s < 1000; s++) store.Take(Second(1000 + s));
            store.Take(Trigger("old", 1010.5), null, 1.0);
            store.Take(Trigger("new", 1990.5), null, 1.0);
            return store;
        }

        [Test]
        public void TheWholeSessionsDetectionsAreKeptWhileTheDataIsTrimmed()
        {
            LiveStore store = Session();
            List<LiveTrigger> gone = store.Trim(60, 30, double.NaN, 0, double.PositiveInfinity);
            Assert.That(gone, Is.Empty, "no detection let go for its age");
            Assert.That(store.Trigger("old"), Is.Not.Null);
            Assert.That(store.Oldest, Is.EqualTo(1940.0), "the data's seconds trimmed to the minute kept");
            // the cursor may go back to the old one: the store's reach is the older of the oldest second and the oldest detection
            Assert.That(store.Reach, Is.EqualTo(1009.0));

            // the usual horizon: the old one goes with the data
            gone = store.Trim(60, 30);
            Assert.That(gone.Count, Is.EqualTo(1));
            Assert.That(gone[0].id, Is.EqualTo("old"));
            Assert.That(store.Reach, Is.EqualTo(store.Oldest), "nothing older kept than the data");
        }

        [Test]
        public void TheSecondsRoundTheTimeLookedAtStayWhole()
        {
            LiveStore store = Session();
            store.Trim(60, 30, 1500.0, 5.0, double.PositiveInfinity);
            for (int s = 1495; s <= 1505; s++)
            {
                LiveSecond kept = store.At("H1", s + 0.5);
                Assert.That(kept, Is.Not.Null, "second " + s + ", round the time looked at");
                Assert.That(kept.cwt, Is.Not.Null, "second " + s + ": its picture too");
            }
            Assert.That(store.At("H1", 1494.5), Is.Null, "a second further off is let go");
            Assert.That(store.At("H1", 1506.5), Is.Null);
            Assert.That(store.At("H1", 1960.5).cwt, Is.Null, "a picture older than the pictures kept is let go");
            Assert.That(store.At("H1", 1980.5).cwt, Is.Not.Null);
            // looked at nowhere (following): the seconds there go
            store.Trim(60, 30, double.NaN, 5.0, double.PositiveInfinity);
            Assert.That(store.At("H1", 1500.5), Is.Null);
        }

        [Test]
        public void TheCursorGoesToAnOldDetection()
        {
            var go = new GameObject("live");
            try
            {
                var live = go.AddComponent<PicmapLive>();
                for (int s = 0; s < 1000; s++) live.store.Take(Second(1000 + s));
                live.store.Take(Trigger("old", 1010.5), null, 1.0);
                live.store.Trim(60, 30, double.NaN, 0, double.PositiveInfinity);
                live.GlideTo(1010.5);
                Assert.That(live.Following, Is.False);
                Assert.That(live.Cursor, Is.EqualTo(1010.5), "glided to the detection, not held at the oldest second (1940)");
                Assert.That(live.Cursor, Is.GreaterThanOrEqualTo(live.store.Reach), "within reach: a cursor paused there stays");
                live.MoveTo(1010.5);
                Assert.That(live.Cursor, Is.EqualTo(1010.5));
                live.MoveTo(500.0);
                Assert.That(live.Cursor, Is.EqualTo(live.store.Reach), "no further back than the oldest detection kept");
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        // ten Blips round the origin, ten Whistles round (10, 0, 0)
        static Vector3[] TwoClusters(out int[] codes)
        {
            var p = new Vector3[20];
            codes = new int[20];
            for (int i = 0; i < 20; i++)
            {
                int k = i % 10;
                p[i] = new Vector3((i < 10 ? 0f : 10f) + 0.1f * k, 0.05f * (k % 3), 0.02f * k);
                codes[i] = i < 10 ? 0 : 1;
            }
            return p;
        }

        static readonly string[] Classes = { "Blip", "Whistle", "(none)" };

        [Test]
        public void EachLandsAmongItsOwnClassOrIsWrong()
        {
            Vector3[] p = TwoClusters(out int[] codes);
            var near = new List<int>();
            for (int i = 0; i < p.Length; i++)
            {
                PicmapViewer.Nearest(p, p[i] + new Vector3(0.01f, 0f, 0f), PicmapLive.PlacedAmongOf, near);
                Assert.That(near.Count, Is.EqualTo(10));
                string among = PicmapLive.PlacedAmong(near, codes, Classes, out int votes, out int of);
                Assert.That(among, Is.EqualTo(Classes[codes[i]]), "point " + i);
                Assert.That(votes, Is.EqualTo(10));
                Assert.That(of, Is.EqualTo(10));
                Assert.That(LiveTrigger.SameClass(among, Classes[codes[i]]), Is.True);
            }
            // a Blip that landed in the Whistles' cluster: among Whistles, wrong
            PicmapViewer.Nearest(p, new Vector3(10.3f, 0f, 0f), PicmapLive.PlacedAmongOf, near);
            string there = PicmapLive.PlacedAmong(near, codes, Classes, out int v2, out int of2);
            Assert.That(there, Is.EqualTo("Whistle"));
            Assert.That(v2, Is.EqualTo(10));
            Assert.That(LiveTrigger.SameClass(there, "Blip"), Is.False);
        }

        [Test]
        public void ATieGoesToTheNearestsClass()
        {
            TwoClusters(out int[] codes);
            // nearest first: a Blip, two Whistles, a Blip - two each, the nearest a Blip
            string among = PicmapLive.PlacedAmong(new List<int> { 0, 10, 11, 1 }, codes, Classes, out int votes, out int of);
            Assert.That(among, Is.EqualTo("Blip"));
            Assert.That(votes, Is.EqualTo(2));
            Assert.That(of, Is.EqualTo(4));
            among = PicmapLive.PlacedAmong(new List<int> { 10, 0, 1, 11 }, codes, Classes, out votes, out of);
            Assert.That(among, Is.EqualTo("Whistle"));
            // those with no class (no code, an unnamed one) do not vote
            codes[2] = -1; codes[3] = 2;
            among = PicmapLive.PlacedAmong(new List<int> { 2, 3, 12 }, codes, Classes, out votes, out of);
            Assert.That(among, Is.EqualTo("Whistle"));
            Assert.That(of, Is.EqualTo(1));
            Assert.That(PicmapLive.PlacedAmong(new List<int> { 2, 3 }, codes, Classes, out votes, out of), Is.EqualTo(""), "none with a class: not scored");
        }

        [Test]
        public void ClassNamesAreAlikeWithUnderscoresOrSpaces()
        {
            Assert.That(LiveTrigger.SameClass("Low_Frequency_Blip", "low frequency blip"), Is.True);
            Assert.That(LiveTrigger.SameClass("Scattered_Light ", "Scattered Light"), Is.True);
            Assert.That(LiveTrigger.SameClass("Blip", "Blip_Low_Frequency"), Is.False);
            Assert.That(LiveTrigger.SameClass("Blip", "Koi_Fish"), Is.False);
        }

        [Test]
        public void OnlyOrdinaryGlitchesWithATruthAreScored()
        {
            var store = new LiveStore();
            LiveTrigger glitch = store.Take(Trigger("g", 10, "Blip"), null, 1.0);
            LiveTrigger wave = store.Take(Trigger("w", 11, "Blip", "gravitational wave"), null, 1.0);
            LiveTrigger unknown = store.Take(Trigger("u", 12), null, 1.0);
            LiveTrigger injected = store.Take(Trigger("i", 14, "Chirp", "software injection"), null, 1.0);
            LiveTrigger blind = store.Take(Trigger("b", 15, "", "software injection"), null, 1.0);
            Dictionary<string, object> far = Trigger("n", 13, "Blip");
            far["novelty"] = 2.0;
            LiveTrigger novel = store.Take(far, null, 1.0);
            Assert.That(PicmapLive.Scoreable(glitch), Is.True);
            Assert.That(PicmapLive.Scoreable(wave), Is.False, "a wave is no glitch's class");
            Assert.That(PicmapLive.Scoreable(unknown), Is.False, "no truth: nothing to score against");
            Assert.That(PicmapLive.Scoreable(injected), Is.True, "a merger injected, its class said: among the Chirps or not");
            Assert.That(PicmapLive.Scoreable(blind), Is.False, "an injection whose class the source does not say");
            Assert.That(PicmapLive.Scoreable(novel), Is.False, "far from every known glitch: among none");
        }

        [Test]
        public void ADetectionIsPlacedOnTheFitItWasPlacedIn()
        {
            var t = new LiveTrigger { id = "a", mapVersion = 2 };
            Assert.That(PicmapLive.MapFor(t, "umap3_supervised", 2), Is.EqualTo("umap3_supervised"), "the fit shown: its own place");
            Assert.That(PicmapLive.MapFor(t, "umap3_supervised", 3), Is.EqualTo("umap3_supervised"), "no neighbours to go by: its own place still");
            t.neighbors.Add("ref1");
            Assert.That(PicmapLive.MapFor(t, "umap3_supervised", 3), Is.EqualTo("umap3_supervised@v2"), "an earlier fit: among its neighbours");
            Assert.That(PicmapLive.MapFor(t, "umap3_supervised", 2), Is.EqualTo("umap3_supervised"));
        }
    }
}
