using System;
using UnityEngine;

namespace Picmap.Live
{
    /// <summary>What a pointer does over a panel; the same from a mouse in an editor window and from a Canvas.</summary>
    public enum LivePointer { Down, Drag, Up }

    /// <summary>A Live panel described once: it fills a PicmapDraw for an area, and answers the pointer in it.</summary>
    public abstract class LiveView : IDisposable
    {
        /// <summary>The panel's drawing for `area` (the panel's pixels, y down); `mouse`: the pointer when it is
        /// over the panel, for the readout under it.</summary>
        public abstract void Build(PicmapLive live, PicmapDraw d, Rect area, Vector2? mouse);

        /// <summary>A press, drag or release at `p`; true when the panel used it.</summary>
        public virtual bool Pointer(PicmapLive live, LivePointer kind, Vector2 p, int button) { return false; }

        /// <summary>The wheel at `p`: `rows` to scroll (positive: further down the list); true when used.</summary>
        public virtual bool Scroll(PicmapLive live, Vector2 p, float rows) { return false; }

        /// <summary>The wheel at `p` in both directions (`rows.x` sideways, right positive; `rows.y` down positive):
        /// a trackpad's two fingers, or Shift + wheel. By default only the vertical part is used.</summary>
        public virtual bool ScrollXY(PicmapLive live, Vector2 p, Vector2 rows) { return rows.y != 0f && Scroll(live, p, rows.y); }

        public virtual void Dispose() { }
    }
}
