// Generated from Forge Toolkit 0.5.0 (Runtime/Hud/HudHandle.cs): do not edit.
// This plugin's own copy, so it needs no toolkit. Change the toolkit's file, then decouple again.
using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Picmap.Live
{
    /// <summary>
    /// A handle between two blocks of a HUD: a short bar in the gap, brighter under the pointer, that is dragged to
    /// give one block more room and the other less. It knows nothing of the layout: while it is dragged it tells
    /// where the pointer is, in its parent's own units, and the HUD lays its blocks out again. Put it in the gap
    /// (<see cref="Place"/>); it takes the presses on the whole gap, not on the bar alone.
    /// </summary>
    public sealed class HudHandle : VisualElement
    {
        /// <summary>The handle's class; "on" is added under the pointer and while it is dragged.</summary>
        public const string HandleClass = "hud-handle";

        public static readonly Color Idle = new Color(1f, 1f, 1f, 0.28f), Lit = new Color(0.95f, 0.76f, 0.31f, 1f);

        readonly VisualElement bar;
        readonly bool upright;
        bool held, over;

        /// <summary>True while it is dragged.</summary>
        public bool Held => held;
        /// <summary>True when it stands upright (dragged sideways); false when it lies level (dragged up and down).</summary>
        public bool Upright => upright;

        /// <param name="upright">Between a block on the left and one on the right (dragged sideways); else between
        /// one above and one below.</param>
        /// <param name="dragged">Told where the pointer is while it is dragged, in the parent's own units.</param>
        /// <param name="dropped">Told when it is let go (null: nothing to do).</param>
        public HudHandle(bool upright, Action<Vector2> dragged, Action dropped = null)
        {
            this.upright = upright;
            AddToClassList(HandleClass);
            style.position = Position.Absolute;
            style.alignItems = Align.Center; style.justifyContent = Justify.Center;
            bar = new VisualElement { pickingMode = PickingMode.Ignore };
            bar.style.width = upright ? 4 : 56; bar.style.height = upright ? 56 : 4;
            bar.style.borderTopLeftRadius = bar.style.borderTopRightRadius = bar.style.borderBottomLeftRadius = bar.style.borderBottomRightRadius = 2;
            Add(bar);
            Show();
            RegisterCallback<PointerEnterEvent>(_ => { over = true; Show(); });
            RegisterCallback<PointerLeaveEvent>(_ => { over = false; Show(); });
            RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0) return;
                held = true; Show();
                this.CapturePointer(e.pointerId);
                e.StopPropagation();
            });
            RegisterCallback<PointerMoveEvent>(e =>
            {
                if (!held || parent == null) return;
                dragged?.Invoke(parent.WorldToLocal(e.position));
                e.StopPropagation();
            });
            RegisterCallback<PointerUpEvent>(e =>
            {
                if (!held) return;
                held = false; Show();
                this.ReleasePointer(e.pointerId);
                dropped?.Invoke();
                e.StopPropagation();
            });
            RegisterCallback<PointerCaptureOutEvent>(_ => { if (held) { held = false; Show(); dropped?.Invoke(); } });
        }

        void Show()
        {
            bool on = held || over;
            EnableInClassList("on", on);
            bar.style.backgroundColor = on ? Lit : Idle;
        }

        /// <summary>Put over a gap (its parent's units), or hidden: the whole gap takes the press, widened a little
        /// either side so it is easy to catch.</summary>
        public void Place(Rect gap, bool shown = true)
        {
            style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
            if (!shown) return;
            const float Reach = 3f;
            if (upright) { style.left = gap.x - Reach; style.width = gap.width + 2f * Reach; style.top = gap.y; style.height = gap.height; }
            else { style.left = gap.x; style.width = gap.width; style.top = gap.y - Reach; style.height = gap.height + 2f * Reach; }
        }
    }
}
