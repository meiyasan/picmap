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
    }
}
