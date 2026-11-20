using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// A part of the viewer as an overlay: a panel of the Scene view (or of the Picmap Map window) that is
    /// shown, hidden, collapsed, moved and docked like Unity's own (the overlay menu: the key ` or the
    /// window's "..." menu). The same parts as the Picmap windows, in the view being worked in.
    /// </summary>
    public abstract class PicmapOverlay : IMGUIOverlay
    {
        protected abstract string Panel { get; }
        protected virtual float Width { get { return 240f; } }
        protected virtual bool ShowsItem { get { return false; } }
        protected virtual bool Computes { get { return false; } }
        bool counted;

        /// <summary>The icon the overlay has in the view's overlay bar and when collapsed: one of Picmap's own
        /// (without one Unity writes its name's initials, which read as noise).</summary>
        protected virtual Texture2D OverlayIcon { get { return PicmapIcons.Map; } }

        public override void OnCreated()
        {
            collapsedIcon = OverlayIcon;
            PicmapViewer.Changed += Repaint;
            displayedChanged += Count;
            Count(displayed);
        }

        public override void OnWillBeDestroyed()
        {
            PicmapViewer.Changed -= Repaint;
            displayedChanged -= Count;
            Count(false);
        }

        // while an overlay shows the item under the mouse, the map draws no card over itself
        void Count(bool shown)
        {
            if ((!ShowsItem && !Computes) || shown == counted) return;
            counted = shown;
            if (ShowsItem) PicmapViewer.ItemViews = Mathf.Max(0, PicmapViewer.ItemViews + (shown ? 1 : -1));
            else PicmapViewer.ComputeViews = Mathf.Max(0, PicmapViewer.ComputeViews + (shown ? 1 : -1));
        }

        void Repaint()
        {
            if (displayed && containerWindow != null) containerWindow.Repaint();
        }

        static GUIStyle solid;

        public override void OnGUI()
        {
            PicmapViewer viewer = PicmapWindow.Current(null);
            // a solid black panel, as the map behind it: an overlay is see-through, and the view's orientation
            // gizmo showed through it (the tabbed windows keep the editor's own colours)
            if (solid == null || solid.normal.background == null)
            {
                Texture2D t = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
                t.SetPixel(0, 0, Color.black);
                t.Apply();
                solid = new GUIStyle { normal = { background = t }, padding = new RectOffset(4, 4, 4, 4) };
            }
            GUILayout.BeginVertical(solid, GUILayout.Width(Width));
            if (viewer == null) GUILayout.Label("The open scene has no Picmap Viewer.");
            else viewer.DrawInline(Panel, Width);
            GUILayout.EndVertical();
        }
    }

    [Overlay(typeof(SceneView), "picmap-item", "Picmap Item", defaultDisplay = true)]
    public class PicmapItemSceneOverlay : PicmapOverlay
    {
        protected override string Panel { get { return "item"; } }
        protected override bool ShowsItem { get { return true; } }
        protected override Texture2D OverlayIcon { get { return PicmapIcons.Item; } }
    }

    // The settings, the legend and the selection are sections of the Picmap window (its Viewer tab): they are not
    // Scene view overlays as well - one place for each, and fewer buttons in the view's overlay bar.

    [Overlay(typeof(PicmapWindow), "picmap-map-item", "Item", defaultDisplay = true)]
    public class PicmapItemMapOverlay : PicmapOverlay
    {
        protected override string Panel { get { return "item"; } }
        protected override bool ShowsItem { get { return true; } }
        protected override Texture2D OverlayIcon { get { return PicmapIcons.Item; } }
    }

    [Overlay(typeof(PicmapWindow), "picmap-map-settings", "Settings")]
    public class PicmapSettingsMapOverlay : PicmapOverlay
    {
        protected override string Panel { get { return "settings"; } }
        protected override float Width { get { return 260f; } }
    }

    [Overlay(typeof(PicmapWindow), "picmap-map-legend", "Legend")]
    public class PicmapLegendMapOverlay : PicmapOverlay
    {
        protected override string Panel { get { return "legend"; } }
    }

    [Overlay(typeof(PicmapWindow), "picmap-map-selection", "Selection")]
    public class PicmapSelectionMapOverlay : PicmapOverlay
    {
        protected override string Panel { get { return "selection"; } }
        protected override float Width { get { return 320f; } }
    }
}
