using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Picmap
{
    /// <summary>
    /// The map on a Canvas: the viewer's camera drawn into a texture its RawImage shows, the panel's size its
    /// RectTransform's - beside the Live traces in a grid, or small over them like a gizmo. The viewer's own
    /// drawing (the Game view's whole screen) goes on as before; this is one more view of the same map, with its
    /// names beside their groups. The rest of the interface drawn over the map is not in it. In Play mode and in a
    /// build (an EventSystem in the scene) a drag turns the map, a right or middle drag moves it, the wheel zooms;
    /// a row in its corner chooses the mapping (PCA, UMAP...) and 2-D or 3-D.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(RawImage))]
    [AddComponentMenu("Picmap/Map Panel")]
    public class PicmapMapPanel : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler, IScrollHandler
    {
        [Tooltip("The viewer shown; empty: the one showing in the open scenes.")]
        public PicmapViewer viewer;
        [Tooltip("Texture pixels per screen pixel (Screen Space) or per Canvas unit (World Space): 1 is sharp; less is lighter.")]
        [Range(0.25f, 2f)] public float sharpness = 1f;
        [Tooltip("Times a second the map is drawn again at most while it moves.")]
        [Range(5f, 60f)] public float rate = 30f;
        [Tooltip("Times a second it is drawn again while nothing seems to move (for what changes without saying so).")]
        [Range(0.5f, 10f)] public float idleRate = 4f;
        [Tooltip("The groups' names beside them, as in the Game view.")]
        public bool names = true;
        [Tooltip("The row choosing the mapping and 2-D or 3-D, in the panel's top-left corner.")]
        public bool controls = true;

        /// <summary>Drawn again at the next tick (an option here was changed from outside).</summary>
        public void Redraw() { due = true; }

        RawImage image;
        RenderTexture rt;
        readonly PicmapDraw draw = new PicmapDraw();
        bool due = true;
        float lastPaint = -1f;
        Matrix4x4 lastView;                     // the camera's view when last drawn: drawn again when it moves
        // the corner's row: the mappings offered and where each choice was drawn
        readonly List<string> offered = new List<string>();
        Rect mappingRow, dimsRow;
        int[] dimsOffered = new int[0];
        Vector2 dragFrom;
        bool dragMoves, dragTurns;

        public PicmapViewer Viewer { get { return viewer != null ? viewer : PicmapViewer.Showing; } }

        void OnEnable()
        {
            image = GetComponent<RawImage>();
            PicmapViewer.Changed += Due;
            due = true;
#if UNITY_EDITOR
            if (!Application.isPlaying) UnityEditor.EditorApplication.update += EditorTick;
#endif
        }

        void OnDisable()
        {
            PicmapViewer.Changed -= Due;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= EditorTick;
#endif
            if (image != null) image.texture = null;
            if (rt != null)
            {
                rt.Release();
                if (Application.isPlaying) Destroy(rt); else DestroyImmediate(rt);
            }
            rt = null;
        }

        void Due() { due = true; }
        void OnRectTransformDimensionsChange() { due = true; }

        // in Play: drawn again when the camera moved (turning, a drag, a zoom), when the viewer said something
        // changed, while work or arrivals are shown, and otherwise only now and then - not at every frame
        void LateUpdate()
        {
            if (!Application.isPlaying) return;
            PicmapViewer v = Viewer;
            Camera cam = v != null ? v.ViewCamera : null;
            if (cam != null)
            {
                Matrix4x4 view = cam.projectionMatrix * cam.worldToCameraMatrix;
                if (view != lastView || v.LiveArriving || v.Busy(out _, out _)) due = true;
                else if (Time.realtimeSinceStartup - lastPaint >= 1f / idleRate) due = true;
            }
            Paint();
        }

#if UNITY_EDITOR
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

        /// <summary>The map drawn again when it changed, at most `rate` times a second: true when it was.</summary>
        public bool Paint()
        {
            PicmapViewer v = Viewer;
            Camera cam = v != null ? v.ViewCamera : null;
            if (!due || cam == null || !isActiveAndEnabled) return false;
            float now = Time.realtimeSinceStartup;
            if (lastPaint >= 0f && now - lastPaint < 1f / rate && now >= lastPaint) return false;
            lastPaint = now;
            due = false;
            lastView = cam.projectionMatrix * cam.worldToCameraMatrix;
            Rect r = ((RectTransform)transform).rect;
            Canvas c = image.canvas;
            float pixels = sharpness * (c != null && c.renderMode != RenderMode.WorldSpace ? c.scaleFactor : 1f);
            int w = Mathf.Clamp(Mathf.RoundToInt(r.width * pixels), 8, 4096), h = Mathf.Clamp(Mathf.RoundToInt(r.height * pixels), 8, 4096);
            if (rt == null || rt.width != w || rt.height != h)
            {
                if (rt != null) { rt.Release(); if (Application.isPlaying) Destroy(rt); else DestroyImmediate(rt); }
                rt = new RenderTexture(w, h, 24) { hideFlags = HideFlags.HideAndDontSave, name = "Picmap map panel" };
                rt.Create();
            }
            // the viewer's camera, whole, into the texture; its own view (the Game view's) as it was
            Rect was = cam.rect;
            RenderTexture target = cam.targetTexture;
            cam.rect = new Rect(0f, 0f, 1f, 1f);
            cam.targetTexture = rt;
            cam.Render();
            // the names placed for this view, while the camera still draws into it, and the work under way on the
            // map (a refit, a map being computed) as a bar along its bottom: written over the map
            bool busy = v.Busy(out string what, out float progress);
            bool arriving = v.LiveArriving;
            if (names || busy || controls || arriving)
            {
                PicmapDrawTexture.Prepare(draw);
                draw.Clear();
                if (names) v.NamesInto(draw, cam, pixels, r.width, r.height);
                if (arriving) v.ArrivalsInto(draw, cam, pixels, r.width, r.height);
                if (busy) draw.Progress(new Rect(12f, r.height - 28f, Mathf.Min(250f, r.width - 24f), 16f), what + (progress >= 0f ? "  ·  " + Mathf.RoundToInt(100f * progress) + " %" : ""), progress, now);
                if (controls) Controls(v, r.width);
                PicmapDrawTexture.Draw(draw, rt, r.width, r.height, false, Color.clear);
            }
            if (busy || arriving) due = true;   // the bar moves, a ring bounces: drawn again at the next tick
            cam.targetTexture = target;
            cam.rect = was;
            cam.ResetAspect();
            if (image.texture != rt) image.texture = rt;
            return true;
        }

        // the mappings (up to five) and the dimensions the one shown has, as two rows of choices
        void Controls(PicmapViewer v, float width)
        {
            offered.Clear();
            foreach (string key in v.Mappings()) if (offered.Count < 5) offered.Add(key);
            mappingRow = dimsRow = Rect.zero;
            if (offered.Count == 0) return;
            string shown = v.CurrentMapping;
            var titles = new string[offered.Count];
            for (int k = 0; k < offered.Count; k++) titles[k] = v.MappingShortTitle(offered[k]);
            mappingRow = new Rect(10f, 10f, Mathf.Min(width - 20f, 110f * offered.Count), 20f);
            draw.Choice(mappingRow, titles, offered.IndexOf(shown));
            List<int> dims = v.MappingIsPlanes(shown) ? new List<int> { 2, 3 } : v.MappingDims(shown);
            dims.Sort();
            dimsOffered = dims.ToArray();
            if (dimsOffered.Length < 2) return;
            var names2 = new string[dimsOffered.Length];
            for (int k = 0; k < dimsOffered.Length; k++) names2[k] = dimsOffered[k] + "-D";
            dimsRow = new Rect(10f, 34f, 50f * dimsOffered.Length, 20f);
            draw.Choice(dimsRow, names2, System.Array.IndexOf(dimsOffered, v.dimensions));
        }

        // the pointer in the panel's units, y down from its top-left corner
        bool Local(PointerEventData e, out Vector2 p)
        {
            RectTransform t = (RectTransform)transform;
            p = default;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(t, e.position, e.pressEventCamera != null ? e.pressEventCamera : e.enterEventCamera, out Vector2 local)) return false;
            Rect r = t.rect;
            p = new Vector2(local.x - r.x, r.yMax - local.y);
            return true;
        }

        public void OnPointerDown(PointerEventData e)
        {
            PicmapViewer v = Viewer;
            if (v == null || !Local(e, out Vector2 p)) return;
            dragTurns = dragMoves = false;
            int k = PicmapDraw.ChoiceAt(mappingRow, offered.Count, p);
            if (k >= 0) { v.ShowMapping(offered[k]); due = true; return; }
            k = PicmapDraw.ChoiceAt(dimsRow, dimsOffered.Length, p);
            if (k >= 0) { v.ShowDimensions(dimsOffered[k]); due = true; return; }
            dragFrom = p;
            pressAt = p;
            pressMoved = 0f;
            // a flat map has nothing to be turned about: any drag moves it; a 3-D one turns with the left button
            dragMoves = e.button != PointerEventData.InputButton.Left || v.MapIsFlat;
            dragTurns = !dragMoves;
            pressLeft = e.button == PointerEventData.InputButton.Left;
        }

        Vector2 pressAt;
        float pressMoved;
        bool pressLeft;

        public void OnDrag(PointerEventData e)
        {
            PicmapViewer v = Viewer;
            if (v == null || !(dragTurns || dragMoves) || !Local(e, out Vector2 p)) return;
            Vector2 d = p - dragFrom;
            dragFrom = p;
            pressMoved += d.magnitude;
            float h = Mathf.Max(1f, ((RectTransform)transform).rect.height);
            if (dragTurns) v.Turn(d.x * 0.4f, d.y * 0.4f);
            else v.MoveBy(new Vector2(d.x / h, -d.y / h));
            due = true;
        }

        public void OnPointerUp(PointerEventData e)
        {
            // a press let go where it began: the item there is held (a press on nothing lets go)
            PicmapViewer v = Viewer;
            if (v != null && pressLeft && pressMoved < 5f && e.button == PointerEventData.InputButton.Left)
            {
                Rect r = ((RectTransform)transform).rect;
                v.PressOnPicture(new Vector2(pressAt.x / Mathf.Max(1f, r.width), 1f - pressAt.y / Mathf.Max(1f, r.height)), r.width, r.height);
                due = true;
            }
            dragTurns = dragMoves = false;
        }

        // the Input System gives about 6 a notch, up positive: up zooms in
        public void OnScroll(PointerEventData e)
        {
            PicmapViewer v = Viewer;
            if (v == null) return;
            // about what is under the pointer: it stays under the pointer
            float f = Mathf.Exp(-e.scrollDelta.y * 0.04f);
            if (Local(e, out Vector2 p))
            {
                Rect r = ((RectTransform)transform).rect;
                float h = Mathf.Max(1f, r.height);
                v.ZoomBy(f, new Vector2((p.x - 0.5f * r.width) / h, (0.5f * r.height - p.y) / h));
            }
            else v.ZoomBy(f);
            due = true;
        }
    }
}
