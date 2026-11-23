using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Picmap.Live
{
    /// <summary>
    /// A Live panel on a Canvas, its size its RectTransform's: lay several out with a Grid Layout Group, in a
    /// Screen Space Canvas (the Game view, a build) or a World Space one (the Scene and Game views both). It draws
    /// itself into a texture its RawImage shows, the same drawing as the editor's window. Its options are in the
    /// Inspector; in Play mode and in a build it takes presses and drags too (an EventSystem in the scene).
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(RawImage))]
    public abstract class PicmapLiveCanvasPanel : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler, IPointerMoveHandler, IPointerExitHandler, IScrollHandler
    {
        [Tooltip("The Picmap Live shown; empty: the one in the open scenes.")]
        public PicmapLive live;
        [Tooltip("Texture pixels per screen pixel (Screen Space) or per Canvas unit (World Space): 1 is sharp; less is lighter.")]
        [Range(0.25f, 2f)] public float sharpness = 1f;
        [Tooltip("Behind the plot, where the axes are written.")]
        public Color background = new Color(0.16f, 0.16f, 0.17f, 1f);
        [Tooltip("Times a second the panel is drawn again at most while the data move.")]
        [Range(5f, 60f)] public float rate = 30f;

        protected abstract LiveView View { get; }

        readonly PicmapDraw draw = new PicmapDraw();
        PicmapDrawTexture painter;
        RawImage image;
        Vector2? pointer;
        bool due = true;
        float lastPaint = -1f;

        public PicmapLive Live { get { return live != null ? live : PicmapLive.Current; } }

        protected virtual void OnEnable()
        {
            image = GetComponent<RawImage>();
            painter = new PicmapDrawTexture();
            PicmapLive.Changed += Due;
            due = true;
#if UNITY_EDITOR
            if (!Application.isPlaying) UnityEditor.EditorApplication.update += EditorTick;
#endif
        }

        protected virtual void OnDisable()
        {
            PicmapLive.Changed -= Due;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= EditorTick;
#endif
            if (image != null) image.texture = null;
            if (painter != null) painter.Dispose();
            painter = null;
            View.Dispose();
        }

        void OnValidate() { due = true; }
        void OnRectTransformDimensionsChange() { due = true; }

        void Due() { due = true; }

        void LateUpdate() { if (Application.isPlaying) Paint(); }

#if UNITY_EDITOR
        // in edit mode: drawn from the editor's own update, and the views shown again when it was
        void EditorTick()
        {
            if (this == null || Application.isPlaying) return;
            if (Paint())
            {
                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
                UnityEditor.SceneView.RepaintAll();
            }
        }
#endif

        /// <summary>Drawn again when something changed, at most `rate` times a second: true when it was.</summary>
        public bool Paint()
        {
            PicmapLive l = Live;
            if (!due || l == null || painter == null || !isActiveAndEnabled) return false;
            float now = Time.realtimeSinceStartup;
            if (lastPaint >= 0f && now - lastPaint < 1f / rate && now >= lastPaint) return false;
            lastPaint = now;
            due = false;
            Rect r = ((RectTransform)transform).rect;
            if (r.width < 8f || r.height < 8f) return false;
            Canvas c = image.canvas;
            float pixels = sharpness * (c != null && c.renderMode != RenderMode.WorldSpace ? c.scaleFactor : 1f);
            PicmapDrawTexture.Prepare(draw);
            draw.Clear();
            View.Build(l, draw, new Rect(0f, 0f, r.width, r.height), pointer);
            painter.Paint(draw, r.width, r.height, pixels, background);
            if (image.texture != painter.Texture) image.texture = painter.Texture;
            return true;
        }

        // the pointer in the panel's units, y down from its top-left corner
        bool Local(PointerEventData e, out Vector2 p)
        {
            RectTransform rt = (RectTransform)transform;
            p = default;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, e.position, e.pressEventCamera != null ? e.pressEventCamera : e.enterEventCamera, out Vector2 local)) return false;
            Rect r = rt.rect;
            p = new Vector2(local.x - r.x, r.yMax - local.y);
            return true;
        }

        void Pass(PointerEventData e, LivePointer kind)
        {
            PicmapLive l = Live;
            if (l == null || !Local(e, out Vector2 p)) return;
            pointer = p;
            if (View.Pointer(l, kind, p, (int)e.button)) due = true;
        }

        /// <summary>A press, drag or release at p (the panel's units, y down from its top-left corner), handed in by
        /// a screen that has no event system (the Game view without Play): true when the view took it.</summary>
        public bool Press(LivePointer kind, Vector2 p, int button)
        {
            PicmapLive l = Live;
            if (l == null) return false;
            pointer = p;
            bool took = View.Pointer(l, kind, p, button);
            due = true;
            return took;
        }

        /// <summary>The wheel at p, `rows` down positive, handed in the same way.</summary>
        public bool Wheel(Vector2 p, float rows) { return Wheel(p, new Vector2(0f, rows)); }

        /// <summary>The wheel at p in both directions (x right positive, y down positive).</summary>
        public bool Wheel(Vector2 p, Vector2 rows)
        {
            PicmapLive l = Live;
            if (l == null) return false;
            pointer = p;
            bool took = View.ScrollXY(l, p, rows);
            due = true;
            return took;
        }

        /// <summary>Drawn again at the next tick (an option of its view was changed from outside).</summary>
        public void Redraw() { due = true; }

        /// <summary>The pointer over the panel at p, or gone (null), handed in the same way.</summary>
        public void Hover(Vector2? p) { if (pointer != p) { pointer = p; due = true; } }

        public void OnPointerDown(PointerEventData e) { Pass(e, LivePointer.Down); }
        public void OnDrag(PointerEventData e) { Pass(e, LivePointer.Drag); }
        public void OnPointerUp(PointerEventData e) { Pass(e, LivePointer.Up); }
        public void OnPointerMove(PointerEventData e) { if (Local(e, out Vector2 p)) { pointer = p; due = true; } }
        public void OnPointerExit(PointerEventData e) { pointer = null; due = true; }
        // the Input System gives about 6 a notch (its scrollDeltaPerTick), up positive: two rows a notch, down positive
        public void OnScroll(PointerEventData e) { PicmapLive l = Live; if (l != null && Local(e, out Vector2 p) && View.ScrollXY(l, p, new Vector2(e.scrollDelta.x, -e.scrollDelta.y) / 3f)) { due = true; e.Use(); } }
    }
}
