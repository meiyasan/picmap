using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Picmap.Live.Tests
{
    /// <summary>What broke on 2026-11-20, kept from breaking again: the store's channels, empty JSON, the orbit.</summary>
    public class LiveStoreTests
    {
        static LiveMessage Message(string type, double t0, byte[] payload, int n = 0, int rows = 0, int cols = 0)
        {
            return new LiveMessage
            {
                header = new Dictionary<string, object> { { "type", type }, { "ifo", "H1" }, { "t0", t0 }, { "dt", 0.001 }, { "n", (double)n },
                                                          { "t1", t0 + 1 }, { "rows", (double)rows }, { "cols", (double)cols }, { "history", false }, { "ms", 0.0 } },
                payload = payload
            };
        }

        [Test]
        public void AWaveletPictureFollowsAZoomIn()
        {
            // a zoom in about a time moves the span's end back a second at times, with no second to draw: the
            // columns moved along in the picture must reach the texture too (they did not, and the pictures were
            // shown a second off, then not at all, until a zoom out drew a second again)
            var go = new GameObject("live");
            try
            {
                var live = go.AddComponent<PicmapLive>();
                for (int s = 0; s < 20; s++)
                {
                    byte[] tile = new byte[8 * 4 * 3];
                    for (int k = 0; k < tile.Length; k++) tile[k] = (byte)(10 + 12 * s);          // each second its own brightness
                    live.store.Take(Message("cwt", 100 + s, tile, rows: 8, cols: 4));
                }
                var kept = new LiveCwtPicture();
                double about = 113.3, w = 14;
                for (int f = 0; f < 30; f++, w *= 0.9)
                {
                    double a = about - 0.7 * w, b = a + w;
                    Texture2D p = kept.Build(live, "H1", a, b, null, null, out Rect uv);
                    var fresh = new LiveCwtPicture();
                    Texture2D q = fresh.Build(live, "H1", a, b, null, null, out Rect uv2);
                    Assert.That(uv, Is.EqualTo(uv2));
                    Color32[] pp = p.GetPixels32(), qq = q.GetPixels32();
                    int x0 = Mathf.CeilToInt(uv.x * p.width), x1 = Mathf.FloorToInt((uv.x + uv.width) * p.width);
                    for (int x = x0; x < x1; x++) Assert.That(pp[x].r, Is.EqualTo(qq[x].r), "frame " + f + ", column " + x);
                    fresh.Dispose();
                }
                kept.Dispose();
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void TilesHoldAsManyPlanesAsTheirPayload()
        {
            var store = new LiveStore();
            store.Take(Message("cwt", 100, new byte[8 * 4 * 6], rows: 8, cols: 4));
            Assert.That(store.Planes("H1"), Is.EqualTo(6));
            store.Take(Message("cwt", 101, new byte[8 * 4 * 3], rows: 8, cols: 4));
            Assert.That(store.Planes("H1"), Is.EqualTo(3), "the newest second says how many");
            Assert.That(store.Planes("L1"), Is.EqualTo(3), "a detector with no tile yet: three");
        }

        [Test]
        public void BandsHoldAsManyChannelsAsTheirPayload()
        {
            var store = new LiveStore();
            const int n = 10, channels = 6;
            float[] values = new float[n * channels * 2];
            // channel k's (min, max) at every step: (-k, k)
            for (int i = 0; i < n; i++) for (int k = 0; k < channels; k++) { values[(i * channels + k) * 2] = -(k + 1); values[(i * channels + k) * 2 + 1] = k + 1; }
            byte[] payload = new byte[values.Length * 4];
            Buffer.BlockCopy(values, 0, payload, 0, payload.Length);
            store.Take(Message("bands", 100, payload, n: n));
            Assert.That(store.Channels("H1"), Is.EqualTo(channels));
            float[] lo = new float[4], hi = new float[4]; bool[] has = new bool[4];
            // lane 0 is the strain; lane k is channel k
            store.Envelope("H1", 6, 100, 100.01, lo, hi, has);
            Assert.That(has[0], Is.True);
            Assert.That(hi[0], Is.EqualTo(6f)); Assert.That(lo[0], Is.EqualTo(-6f));
            store.Envelope("H1", 7, 100, 100.01, lo, hi, has);
            Assert.That(has[0], Is.False, "a channel the payload does not hold: nothing, not another channel's values");
        }

        [Test]
        public void EmptyJsonIsNothing()
        {
            Assert.That(LiveJson.Parse(""), Is.Null);
            Assert.That(LiveJson.Parse("   "), Is.Null);
            Assert.That(LiveJson.Parse(null), Is.Null);
            Assert.That(LiveJson.Parse("{\"a\": 1}"), Is.InstanceOf<Dictionary<string, object>>());
        }

        [Test]
        public void ATiltIsAboutTheScreensHorizontalAtAnyYaw()
        {
            foreach (float yaw in new[] { 0f, 45f, 90f, 200f })
            {
                Quaternion a = OrbitView.ModelRotation(yaw, 10f), b = OrbitView.ModelRotation(yaw, 40f);
                (b * Quaternion.Inverse(a)).ToAngleAxis(out float angle, out Vector3 axis);
                Assert.That(angle, Is.EqualTo(30f).Within(0.01f), "yaw " + yaw);
                Assert.That(Mathf.Abs(axis.x), Is.EqualTo(1f).Within(1e-3f), "yaw " + yaw + ": the map must tilt toward the eye, not roll");
            }
        }

        [Test]
        public void TheWheelZoomsByAShareOfTheDistance()
        {
            Assert.That(OrbitView.Zoom(10f, 1f), Is.EqualTo(9f).Within(1e-4f));
            Assert.That(OrbitView.Zoom(10f, -1f), Is.EqualTo(10f / 0.9f).Within(1e-3f));
            Assert.That(OrbitView.Zoom(10f, 100f, 2f, 50f), Is.EqualTo(2f), "held at its nearest");
        }

        [Test]
        public void FlagsAreWordsOfTheirWidthAndBadByTheirBits()
        {
            var store = new LiveStore();
            // one byte a sample when nothing is said
            store.Take(Message("flags", 100, new byte[] { 1, 3 }));
            LiveSecond one = store.At("H1", 100.5);
            Assert.That(one.FlagCount, Is.EqualTo(2));
            Assert.That(one.Flag(1), Is.EqualTo(3u));
            // four bytes a sample, low byte first: bit 17 of the second word
            LiveMessage wide = Message("flags", 101, new byte[] { 1, 0, 0, 0, 1, 0, 2, 0 });
            wide.header["bytes"] = 4.0;
            store.Take(wide);
            LiveSecond four = store.At("H1", 101.5);
            Assert.That(four.FlagCount, Is.EqualTo(2));
            Assert.That(four.Flag(1), Is.EqualTo(1u | (1u << 17)));
            var bits = new List<LiveBit>
            {
                new LiveBit { bit = 0, name = "observing", good = true },
                new LiveBit { bit = 17, name = "injection", good = false }
            };
            Assert.That(LiveManifest.Bad(four.Flag(0), bits), Is.EqualTo(""));
            Assert.That(LiveManifest.Bad(four.Flag(1), bits), Is.EqualTo("injection"));
            Assert.That(LiveManifest.Bad(0u, bits), Is.EqualTo("not observing"));
        }

        static LiveTrigger Glitch(LiveStore store, string ifo, double gps, string cls)
        {
            return store.Take(new Dictionary<string, object> { { "id", ifo + "-" + gps }, { "ifo", ifo }, { "gps", gps }, { "class", cls } }, null, 2.0);
        }

        [Test]
        public void BlipsInARowAreOneRepeatingBlips()
        {
            // the rule is a setting of the scene's Picmap Live (another source may have none): Gravity Spy's, here
            LiveTrain.Configure("Blip,Repeating_Blips", "Repeating_Blips", "Blip");
            var store = new LiveStore();
            // H1: three blip-like ones 0.4 s apart (a Scattered Light between them does not break the train), then
            // one 5 s later on its own; L1: one at the same time as the train, alone in its detector
            LiveTrigger a = Glitch(store, "H1", 100.0, "Blip"), b = Glitch(store, "H1", 100.4, "Repeating_Blips");
            Glitch(store, "H1", 100.6, "Scattered_Light");
            LiveTrigger c = Glitch(store, "H1", 100.8, "Blip"), alone = Glitch(store, "H1", 105.8, "Blip"), other = Glitch(store, "L1", 100.2, "Blip");
            store.Regroup(2.0);
            Assert.That(store.Trains.Count, Is.EqualTo(1));
            LiveTrain train = store.Trains[0];
            Assert.That(train.blips, Is.EqualTo(new[] { a, b, c }));
            Assert.That(train.Spacing, Is.EqualTo(0.4).Within(1e-9));
            Assert.That(a.Label, Is.EqualTo("Repeating Blips"));
            Assert.That(a.OwnLabel, Is.EqualTo("Blip"));
            Assert.That(alone.train, Is.Null, "5 s after the last: a blip of its own");
            Assert.That(alone.Label, Is.EqualTo("Blip"));
            Assert.That(other.train, Is.Null, "another detector's blip is not part of H1's train");
            // a lone Repeating Blips (the encoder's guess) is a blip like any other: a Blip
            LiveTrigger lone = Glitch(store, "V1", 50, "Repeating_Blips");
            store.Regroup(2.0);
            Assert.That(lone.train, Is.Null);
            Assert.That(lone.Label, Is.EqualTo("Blip"));
            store.Regroup(0.3);
            Assert.That(store.Trains.Count, Is.EqualTo(0), "a shorter gap than theirs: no train");
            Assert.That(a.Label, Is.EqualTo("Blip"));
        }

        [Test]
        public void AFamilyFoundLiveReadsNewFamilyUntilNamed()
        {
            // far from every known glitch, in no cluster: unrecognized, with the known class it is nearest to
            var t = new LiveTrigger { id = "H1-1", cluster = -1, cls = "no cluster", novel = true };
            Assert.That(t.Label, Is.EqualTo("Unrecognized"));
            t.nearest = "Koi_Fish";
            Assert.That(t.Label, Is.EqualTo("Unrecognized · Koi Fish?"));
            t.probs.Add(new System.Collections.Generic.KeyValuePair<string, double>("Blip", 0.4));
            Assert.That(t.Label, Is.EqualTo("Unrecognized · Blip?"), "the source's most likely class wins");
            Assert.That(t.Unrecognized, Is.True);
            Assert.That(t.NewFamily, Is.False);
            // a refit put it in a family with no name: a suggested new class, though still far from the reference
            t.cluster = 1000; t.cls = "(unnamed)";
            Assert.That(t.NewFamily, Is.True);
            Assert.That(t.Label, Is.EqualTo("New family"));
            // named: that class
            t.cls = "Tilted Arch";
            Assert.That(t.NewFamily, Is.False);
            Assert.That(t.Label, Is.EqualTo("Tilted Arch"));
        }
    
        [Test]
        public void ADetectionOfSeveralGroupsIsTrainedWhenAllOfThemAre()
        {
            var store = new LiveStore();
            var trained = new HashSet<string> { "left", "right" };
            var h = new Dictionary<string, object> { { "id", "w1" }, { "ifo", "left,right" }, { "gps", 1e9 } };
            Assert.That(store.Take(h, trained, 2).untrained, Is.False, "both its groups trained");
            h = new Dictionary<string, object> { { "id", "w2" }, { "ifo", "left,wheel" }, { "gps", 1e9 + 3 } };
            Assert.That(store.Take(h, trained, 2).untrained, Is.True, "one of its groups not trained");
            h = new Dictionary<string, object> { { "id", "w3" }, { "ifo", "wheel" }, { "gps", 1e9 + 6 } };
            Assert.That(store.Take(h, new HashSet<string>(), 2).untrained, Is.False, "none listed: all trusted");
        }
}

    /// <summary>Picmap Live's Detectors and Betas tables: with no row kept the switches are the source's own, as they
    /// always were; a row binds an entry (a switch, its name) to a stream or a channel; what a row does not change
    /// stays the source's; a detector left out is left out everywhere; the tables are built again only when they
    /// change.</summary>
    public class LiveEntriesTests
    {
        static readonly string[] Announced = { "L1", "H1", "V1", "K1" };

        [Test]
        public void NoRowKeptShowsTheDetectorsAsTheSourceAnnouncesThem()
        {
            var shown = new List<string>(); var names = new Dictionary<string, string>(); var hidden = new HashSet<string>(); var notes = new List<string>();
            List<LiveDetectorEntry> rows = LiveEntries.Detectors(new List<LiveDetectorEntry>(), Announced, new HashSet<string>(Announced), shown, names, hidden, notes);
            Assert.That(shown, Is.EqualTo(Announced), "every detector announced, in the source's order");
            foreach (string g in Announced) Assert.That(names[g], Is.EqualTo(g), "under its own name");
            Assert.That(hidden, Is.Empty);
            Assert.That(notes, Has.All.EqualTo(""), "nothing to say of any row");
            Assert.That(rows.Count, Is.EqualTo(Announced.Length));
            for (int i = 0; i < rows.Count; i++) { Assert.That(rows[i].group, Is.EqualTo(Announced[i])); Assert.That(rows[i].shown, Is.True); }
        }

        [Test]
        public void ARowBindsAnEntryToAStream()
        {
            // "Hanford" shows H1's streams, first; V1 is left out; K1 is no longer sent; a second row on H1 shows
            // nothing; G1, announced now, gets a row of its own at the end
            var kept = new List<LiveDetectorEntry>
            {
                new LiveDetectorEntry { name = "Hanford", group = "H1" },
                new LiveDetectorEntry { name = "L1", group = "L1" },
                new LiveDetectorEntry { name = "V1", group = "V1", shown = false },
                new LiveDetectorEntry { name = "K1", group = "K1" },
                new LiveDetectorEntry { name = "again", group = "H1" },
            };
            string[] now = { "L1", "H1", "V1", "G1" };
            var shown = new List<string>(); var names = new Dictionary<string, string>(); var hidden = new HashSet<string>(); var notes = new List<string>();
            List<LiveDetectorEntry> rows = LiveEntries.Detectors(kept, now, new HashSet<string>(now), shown, names, hidden, notes);
            Assert.That(shown, Is.EqualTo(new[] { "H1", "L1", "G1" }), "in the table's order, the new one last");
            Assert.That(names["H1"], Is.EqualTo("Hanford"));
            Assert.That(names["G1"], Is.EqualTo("G1"));
            Assert.That(hidden, Is.EquivalentTo(new[] { "V1" }));
            Assert.That(rows.Count, Is.EqualTo(6));
            Assert.That(notes[0], Is.EqualTo(""));
            Assert.That(notes[3], Is.EqualTo("K1 is not sent now"));
            Assert.That(notes[4], Is.EqualTo("H1 is shown by row 1 already"));
            Assert.That(rows[5].group, Is.EqualTo("G1"));
            Assert.That(notes[5], Is.EqualTo("new from the source"));
            Assert.That(kept.Count, Is.EqualTo(5), "the rows kept are left as they are");
        }

        [Test]
        public void ChannelsAreNamedByTheManifestElseTheBetas()
        {
            var betas = new List<double> { 3, 30, 300 };
            Assert.That(LiveEntries.ChannelNames(null, betas, 3, false), Is.EqualTo(new[] { "β=3", "β=30", "β=300" }));
            Assert.That(LiveEntries.ChannelNames(null, betas, 3, true), Is.EqualTo(LiveManifest.DefaultChannels(3, true)), "the series as they always were");
            Assert.That(LiveEntries.ChannelNames(null, null, 3, false), Is.EqualTo(LiveManifest.DefaultChannels(3, false)));
            Assert.That(LiveEntries.ChannelNames(null, new List<double> { 4, 40, 400 }, 3, false), Is.EqualTo(new[] { "β=4", "β=40", "β=400" }), "the source's own betas");
            Assert.That(LiveEntries.ChannelNames(new List<string> { "a", "", "c" }, new List<double> { 4, 40, 400 }, 3, false), Is.EqualTo(new[] { "a", "β=40", "c" }), "the manifest's names first");
            Assert.That(LiveEntries.ChannelNames(null, betas, 6, false), Is.EqualTo(LiveManifest.DefaultChannels(6, false)), "betas that are not one per channel: not used");
        }

        [Test]
        public void NoRowKeptShowsTheChannelsAsTheSourceSendsThem()
        {
            List<string> names = LiveEntries.ChannelNames(null, new List<double> { 3, 30, 300 }, 3, false);
            var shown = new List<LiveChannelEntry>(); var notes = new List<string>();
            List<LiveChannelEntry> rows = LiveEntries.Channels(new List<LiveChannelEntry>(), names, shown, notes);
            Assert.That(rows.Count, Is.EqualTo(3));
            Assert.That(shown.Count, Is.EqualTo(3));
            for (int k = 0; k < 3; k++)
            {
                Assert.That(shown[k].channel, Is.EqualTo(k));
                Assert.That(shown[k].name, Is.EqualTo(names[k]));
                Assert.That(shown[k].colour, Is.EqualTo(LiveCwtPicture.Hue(k, 3)), "red, green, blue");
            }
            Assert.That(notes, Has.All.EqualTo(""));
        }

        [Test]
        public void ARowBindsASwitchToAChannel()
        {
            // "β=300" first, standing for the third channel; the first channel left out (its name, empty, the
            // source's); a row for a ninth channel the source does not send; the second channel, which no row
            // stands for, gets a row of its own at the end
            var kept = new List<LiveChannelEntry>
            {
                new LiveChannelEntry { name = "β=300", channel = 2, colour = Color.blue },
                new LiveChannelEntry { name = "", channel = 0, colour = Color.red, shown = false },
                new LiveChannelEntry { name = "Q 9", channel = 8, colour = Color.white },
            };
            List<string> names = LiveEntries.ChannelNames(null, new List<double> { 3, 30, 300 }, 3, false);
            var shown = new List<LiveChannelEntry>(); var notes = new List<string>();
            List<LiveChannelEntry> rows = LiveEntries.Channels(kept, names, shown, notes);
            Assert.That(rows.Count, Is.EqualTo(4));
            Assert.That(shown.ConvertAll(e => e.channel), Is.EqualTo(new[] { 2, 1 }), "in the table's order, the new one last");
            Assert.That(shown[0].name, Is.EqualTo("β=300"));
            Assert.That(shown[0].colour, Is.EqualTo(Color.blue));
            Assert.That(rows[1].name, Is.EqualTo("β=3"), "an empty name is the source's");
            Assert.That(notes[2], Is.EqualTo("the source sends 3 channels: no channel 9"));
            Assert.That(rows[3].channel, Is.EqualTo(1));
            Assert.That(notes[3], Is.EqualTo("new from the source"));
        }

        [Test]
        public void WithNoBetasOrNotOneAPlaneTheNamesAreAsBefore()
        {
            // as the names were made before live:meta's betas were read: the manifest's, else the usual ones
            LiveManifest m = LiveManifest.From(new Dictionary<string, string>
            {
                { "cwt:H1", "{\"kind\": \"tiles\", \"channels\": [\"x\", \"\", \"z\"]}" },
                { "cwt:L1", "{\"kind\": \"tiles\"}" },
            });
            foreach (bool series in new[] { false, true })
            {
                foreach (int n in new[] { 3, 6 })
                {
                    List<string> before = LiveManifest.DefaultChannels(n, series);
                    Assert.That(LiveEntries.ChannelNames(null, null, n, series), Is.EqualTo(before), "no betas");
                    Assert.That(LiveEntries.ChannelNames(null, new List<double>(), n, series), Is.EqualTo(before), "none in the list");
                    Assert.That(LiveEntries.ChannelNames(new List<string>(), new List<double> { 4, 40 }, n, series), Is.EqualTo(before), "not one a plane");
                    Assert.That(LiveEntries.ChannelNames(null, new List<double> { 4, 40, 400, 4000 }, n, series), Is.EqualTo(before), "not one a plane");
                }
                foreach (string stream in new[] { "cwt:H1", "cwt:L1" })
                {
                    Assert.That(LiveEntries.ChannelNames(m.Channels(stream), null, 3, series), Is.EqualTo(m.Channels(stream, 3, series)), stream);
                    Assert.That(LiveEntries.ChannelNames(m.Channels(stream), new List<double> { 4, 40 }, 3, series), Is.EqualTo(m.Channels(stream, 3, series)), stream);
                }
            }
            // betas announced, one a plane: their names (where they read β=3, β=30, β=300 before)
            Assert.That(LiveEntries.ChannelNames(null, new List<double> { 4, 40, 400 }, 3, true), Is.EqualTo(new[] { "R β=4", "G β=40", "B β=400" }));
        }

        // the manifest as the source sends it: a new object each time it is read, the same content
        static LiveManifest SameManifest()
        {
            return LiveManifest.From(new Dictionary<string, string>
            {
                { "strain:H1", "{\"kind\": \"series\"}" },
                { "cwt:H1", "{\"kind\": \"tiles\"}" },
                { "strain:L1", "{\"kind\": \"series\"}" },
            });
        }

        // the source's names of a group's three planes, from live:meta's betas read again (a new list each time)
        static Func<string, List<string>> PlaneNames(params double[] betas)
        {
            return group => LiveEntries.ChannelNames(null, new List<double>(betas), 3, false);
        }

        [Test]
        public void TheTablesVersionGoesUpOnlyWhenWhatTheyResolveToChanges()
        {
            var tables = new LiveTables();
            Assert.That(tables.Resolve(null, new List<string> { "H1", "L1" }, SameManifest(), null, PlaneNames(3, 30, 300)), Is.True, "the first time");
            int version = tables.Version;
            string key = tables.Key;
            // live:meta and the manifest read again every few seconds: new objects, the same content
            for (int i = 0; i < 3; i++)
                Assert.That(tables.Resolve(new List<LiveDetectorEntry>(), new List<string> { "H1", "L1" }, SameManifest(), new List<LiveChannelEntry>(), PlaneNames(3, 30, 300)), Is.False, "read again, alike");
            Assert.That(tables.Version, Is.EqualTo(version), "nothing is built again");
            Assert.That(tables.Key, Is.EqualTo(key));

            // a real change each time: another group announced, a row leaving one out, a channel renamed, other betas
            var announced = new List<string> { "H1", "L1", "V1" };
            Assert.That(tables.Resolve(null, announced, SameManifest(), null, PlaneNames(3, 30, 300)), Is.True);
            Assert.That(tables.Version, Is.EqualTo(version + 1));
            Assert.That(tables.Shown, Is.EqualTo(new[] { "H1", "L1", "V1" }));
            var rows = new List<LiveDetectorEntry> { new LiveDetectorEntry { group = "L1", shown = false } };
            Assert.That(tables.Resolve(rows, announced, SameManifest(), null, PlaneNames(3, 30, 300)), Is.True);
            Assert.That(tables.Version, Is.EqualTo(version + 2));
            Assert.That(tables.Shown, Is.EqualTo(new[] { "H1", "V1" }));
            var channels = new List<LiveChannelEntry> { new LiveChannelEntry { name = "fast", channel = 0 } };
            Assert.That(tables.Resolve(rows, announced, SameManifest(), channels, PlaneNames(3, 30, 300)), Is.True);
            Assert.That(tables.Version, Is.EqualTo(version + 3));
            Assert.That(tables.ChannelName(0), Is.EqualTo("fast"));
            Assert.That(tables.Resolve(rows, announced, SameManifest(), channels, PlaneNames(4, 40, 400)), Is.True);
            Assert.That(tables.Version, Is.EqualTo(version + 4));
            Assert.That(tables.ChannelDefaults, Is.EqualTo(new[] { "β=4", "β=40", "β=400" }));
            // and read again alike: as it was
            Assert.That(tables.Resolve(new List<LiveDetectorEntry>(rows), new List<string>(announced), SameManifest(), new List<LiveChannelEntry>(channels), PlaneNames(4, 40, 400)), Is.False);
            Assert.That(tables.Version, Is.EqualTo(version + 4));
        }

        [Test]
        public void ANameOrColourLeftToTheSourceFollowsIt()
        {
            // a row left to the source (an empty name, a colour not set), one holding the source's own as it was when
            // it was kept, one the user named and coloured
            var kept = new List<LiveChannelEntry>
            {
                new LiveChannelEntry { name = "", channel = 0, colour = LiveChannelEntry.Own },
                new LiveChannelEntry { name = "β=30", channel = 1, colour = LiveCwtPicture.Hue(1, 3) },
                new LiveChannelEntry { name = "fast", channel = 2, colour = Color.magenta },
            };
            Assert.That(new LiveChannelEntry().OwnColour, Is.True, "a new row: the channel's own colour");
            var tables = new LiveTables();
            tables.Resolve(null, new[] { "H1" }, LiveManifest.None, kept, PlaneNames(3, 30, 300));
            Assert.That(tables.ChannelName(0), Is.Null, "the source's own name: not changed");
            Assert.That(tables.ChannelName(1), Is.Null, "a name kept as the source gave it: the source's own still");
            Assert.That(tables.ChannelName(2), Is.EqualTo("fast"));
            Assert.That(tables.ChannelColour(0, Color.black), Is.EqualTo(Color.black), "its own colour: as each place draws it");
            Assert.That(tables.ChannelColour(1, Color.black), Is.EqualTo(Color.black));
            Assert.That(tables.ChannelColour(2, Color.black), Is.EqualTo(Color.magenta));
            Assert.That(tables.ShownChannels[0].name, Is.EqualTo("β=3"), "filled in for its switch");
            Assert.That(tables.ShownChannels[0].colour, Is.EqualTo(LiveCwtPicture.Hue(0, 3)));

            // the source sends six Q planes now: the rows left to it follow it, the user's stays
            tables.Resolve(null, new[] { "H1" }, LiveManifest.None, kept, group => LiveEntries.ChannelNames(null, null, 6, false));
            List<string> six = LiveManifest.DefaultChannels(6, false);
            Assert.That(tables.ShownChannels.Count, Is.EqualTo(6));
            Assert.That(tables.ShownChannels[0].name, Is.EqualTo(six[0]));
            Assert.That(tables.ShownChannels[0].colour, Is.EqualTo(LiveCwtPicture.Hue(0, 6)));
            Assert.That(tables.ChannelName(0), Is.Null);
            Assert.That(tables.ChannelColour(0, Color.black), Is.EqualTo(Color.black));
            Assert.That(tables.ShownChannels[2].name, Is.EqualTo("fast"));
            Assert.That(tables.ShownChannels[2].colour, Is.EqualTo(Color.magenta));
        }

        [Test]
        public void ARowBoundElsewhereTakesTheNewOwnNamesUnlessTheUserGaveOthers()
        {
            // Detectors: a row on H1 under H1's own name (kept empty, or as the name itself) bound to V1: V1's name
            foreach (string own in new[] { "", "H1" })
            {
                var row = new LiveDetectorEntry { name = own, group = "H1" };
                Assert.That(LiveEntries.ShownName(row), Is.EqualTo("H1"));
                LiveDetectorEntry moved = LiveEntries.Edited(row, LiveEntries.ShownName(row), "V1", true);
                Assert.That(moved.group, Is.EqualTo("V1"));
                Assert.That(moved.name, Is.EqualTo(""), "the group's own: V1's now");
            }
            var named = new LiveDetectorEntry { name = "Hanford", group = "H1" };
            Assert.That(LiveEntries.Edited(named, "Hanford", "V1", true).name, Is.EqualTo("Hanford"), "a name the user gave stays with the row");
            Assert.That(LiveEntries.Edited(named, "  ", "H1", true).name, Is.EqualTo(""), "emptied: the group's own");
            Assert.That(LiveEntries.Edited(named, "H1", "H1", true).name, Is.EqualTo(""), "typed as the group's own: the group's own");
            LiveDetectorEntry keptRow = LiveEntries.Kept(new LiveDetectorEntry { name = "L1", group = "L1", shown = false });
            Assert.That(keptRow.name, Is.EqualTo(""), "kept: the group's own, empty");
            Assert.That(keptRow.shown, Is.False);

            // Betas: the rows as the table shows them (the source's names and colours filled in); the first bound to
            // the third channel takes the third's name and colour
            List<string> names = LiveEntries.ChannelNames(null, new List<double> { 3, 30, 300 }, 3, false);
            List<LiveChannelEntry> rows = LiveEntries.Channels(new List<LiveChannelEntry>(), names);
            LiveChannelEntry first = rows[0];
            LiveChannelEntry rebound = LiveEntries.Edited(first, LiveEntries.ShownName(first, names), 2, LiveEntries.ShownColour(first, names), true, names);
            Assert.That(rebound.channel, Is.EqualTo(2));
            Assert.That(rebound.name, Is.EqualTo(""), "β=3 was the source's: it does not go with the row");
            Assert.That(rebound.OwnColour, Is.True, "nor its colour");
            var shown = new List<LiveChannelEntry>();
            LiveEntries.Channels(new List<LiveChannelEntry> { rebound }, names, shown);
            Assert.That(shown[0].channel, Is.EqualTo(2));
            Assert.That(shown[0].name, Is.EqualTo("β=300"));
            Assert.That(shown[0].colour, Is.EqualTo(LiveCwtPicture.Hue(2, 3)), "blue, not red");
            // one the user named and coloured keeps both
            var mine = new LiveChannelEntry { name = "fast", channel = 0, colour = Color.magenta };
            LiveChannelEntry moved2 = LiveEntries.Edited(mine, "fast", 2, Color.magenta, true, names);
            Assert.That(moved2.name, Is.EqualTo("fast"));
            Assert.That(moved2.colour, Is.EqualTo(Color.magenta));
            // a colour chosen on a row left to the source: that colour, its name still the source's
            LiveChannelEntry coloured = LiveEntries.Edited(first, "β=3", 0, Color.magenta, true, names);
            Assert.That(coloured.name, Is.EqualTo(""));
            Assert.That(coloured.colour, Is.EqualTo(Color.magenta));
            // a name emptied: the source's own again
            Assert.That(LiveEntries.Edited(mine, "", 0, Color.magenta, true, names).name, Is.EqualTo(""));
            // the first edit keeps every row as it stands: those not changed stay the source's own
            foreach (LiveChannelEntry e in rows)
            {
                LiveChannelEntry k = LiveEntries.Kept(e, names);
                Assert.That(k.name, Is.EqualTo(""), "channel " + e.channel);
                Assert.That(k.OwnColour, Is.True, "channel " + e.channel);
            }
        }

        [Test]
        public void ADetectionOfSeveralGroupsIsLeftOutOnlyWhenEachOfThemIs()
        {
            var hidden = new HashSet<string> { "left" };
            Assert.That(LiveEntries.LeftOut("left", hidden), Is.True);
            Assert.That(LiveEntries.LeftOut("right", hidden), Is.False);
            Assert.That(LiveEntries.LeftOut("left,right", hidden), Is.False, "seen in right too, which is shown");
            hidden.Add("right");
            Assert.That(LiveEntries.LeftOut("left,right", hidden), Is.True);
            Assert.That(LiveEntries.LeftOut("left, right", hidden), Is.True, "spaces after the commas");
            Assert.That(LiveEntries.LeftOut("left,right,centre", hidden), Is.False);
            Assert.That(LiveEntries.LeftOut("left,centre", new HashSet<string> { "left" }, new List<string> { "centre" }), Is.True, "the table's and a screen's switches together");
            Assert.That(LiveEntries.LeftOut("left,right", new HashSet<string> { "left,right" }), Is.True, "a group named so (an archive's records) hidden itself");
            Assert.That(LiveEntries.LeftOut("left,right", null, new List<string> { "left,right" }), Is.True);
            var groups = new HashSet<string> { "left", "right", "left,right" };
            Assert.That(LiveEntries.LeftOut("left,right", hidden, null, groups), Is.False, "a group of its own, shown: its own switch alone decides");
            Assert.That(LiveEntries.LeftOut("left,right", new HashSet<string> { "left,right" }, null, groups), Is.True);
            Assert.That(LiveEntries.LeftOut("", hidden), Is.False);
            Assert.That(LiveEntries.LeftOut(null, hidden), Is.False);
            Assert.That(LiveEntries.LeftOut("left", null), Is.False);

            // through the Detectors table: its rows leave left and right out
            var tables = new LiveTables();
            var rows = new List<LiveDetectorEntry> { new LiveDetectorEntry { group = "left", shown = false }, new LiveDetectorEntry { group = "right", shown = false } };
            tables.Resolve(rows, new[] { "left", "right", "centre" }, LiveManifest.None, null, null);
            Assert.That(tables.Shown, Is.EqualTo(new[] { "centre" }));
            Assert.That(tables.HidesAny, Is.True);
            Assert.That(tables.Hides("left,right"), Is.True);
            Assert.That(tables.Hides("left,centre"), Is.False);
            Assert.That(tables.Hides("centre"), Is.False);
            Assert.That(tables.Hides("left,centre", new List<string> { "centre" }), Is.True, "centre left out by a screen's switch");
        }

        [Test]
        public void TheSummaryCountsTheDetectorsShownAlone()
        {
            var tables = new LiveTables();
            tables.Resolve(new List<LiveDetectorEntry> { new LiveDetectorEntry { group = "V1", shown = false } }, new[] { "H1", "L1", "V1" }, LiveManifest.None, null, null);
            var triggers = new List<LiveTrigger>
            {
                new LiveTrigger { id = "a", ifo = "H1", cls = "Koi_Fish", cluster = 1, p = 0.9 },
                new LiveTrigger { id = "b", ifo = "V1", cls = "Koi_Fish", cluster = 1, p = 0.9, novel = true },
                new LiveTrigger { id = "c", ifo = "V1", cls = "Whistle", cluster = 2, p = 0.2 },
                new LiveTrigger { id = "d", ifo = "H1,V1", cls = "Whistle", cluster = 2, p = 0.8 },
            };
            triggers[3].coinc.Add("e");
            var byClass = new Dictionary<string, int>();
            LiveSummaryView.Headline(triggers, t => tables.Hides(t.ifo), byClass, out int found, out int novel, out int coinc, out int confident);
            Assert.That(found, Is.EqualTo(2), "H1's, and the one H1 found with V1");
            Assert.That(novel, Is.EqualTo(0), "V1's novel one left out");
            Assert.That(coinc, Is.EqualTo(1));
            Assert.That(confident, Is.EqualTo(2));
            Assert.That(byClass["Koi Fish"], Is.EqualTo(1));
            Assert.That(byClass["Whistle"], Is.EqualTo(1));
            // none left out: every one
            byClass.Clear();
            LiveSummaryView.Headline(triggers, null, byClass, out found, out novel, out coinc, out confident);
            Assert.That(found, Is.EqualTo(4));
            Assert.That(novel, Is.EqualTo(1));
            Assert.That(coinc, Is.EqualTo(1));
            Assert.That(confident, Is.EqualTo(3));
            Assert.That(byClass["Koi Fish"], Is.EqualTo(2));
            Assert.That(byClass["Whistle"], Is.EqualTo(2));
        }
    }
}
