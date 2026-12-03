using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEditor.Toolbars;
using UnityEngine;
using UnityEngine.UIElements;

namespace RootView.EditorTools
{
    /// <summary>
    /// RootView's one gizmo in the Scene view: a band of buttons, one for each of the ROOT Viewer's
    /// sections — Player, Camera, Display, Physics, Detector — each with an icon of its own, and one
    /// for Settings: the files the scene's experiment is made of. A button
    /// opens that section's panel by the band, or closes it; several can be open at once, one under
    /// another in the band's order, and stay open while the view is worked in.
    /// The panels are the ones the sections' overlays drew (<see cref="EventPlayerOverlay"/>,
    /// <see cref="DetectorViewOverlay"/>, <see cref="DisplayOverlay"/>, <see cref="PhysicsOverlay"/>,
    /// <see cref="DetectorOverlay"/>); those are no longer overlays of their own, so the Scene view
    /// shows one ROOT gizmo, not six. Everything else is in the ROOT window's sidebar.
    ///
    /// Camera and Detector are two things: Camera is how the detector is looked at (orbit, views,
    /// the detector's cameras, section and camera cuts, exploded view, grids); Detector is what is
    /// looked at (the geometry, its parts and systems).
    ///
    /// The band is always there: it is not in Unity's Overlay Menu, where it showed as a duplicate of
    /// the Detector button's icon. It sits inside the view, as the Overlay Menu does (a dark frame,
    /// buttons lit while what they open is open), not in the toolbar strip along the view's edge.
    /// </summary>
    [Overlay(typeof(SceneView), Id, "ROOT", defaultDisplay = true, defaultDockZone = DockZone.LeftColumn, defaultDockPosition = DockPosition.Bottom, defaultLayout = Layout.HorizontalToolbar)]
    [Icon(IconFolder + "d_DetectorView.png")]
    internal sealed class RootBand : ToolbarOverlay, ITransientOverlay
    {
        // A new id: Unity keeps where an overlay was docked under its id, and "RootView/Band" was kept
        // in the toolbar strip at the bottom of the view.
        public const string Id = "RootView/ROOT";
        public const string IconFolder = "Packages/com.meiyasan.root/Editor/Icons/";

        public RootBand() : base(PlayerButton.Id, CameraButton.Id, DisplayButton.Id, PhysicsButton.Id, DetectorButton.Id, SettingsButton.Id) { }

        public override void OnCreated() => collapsedIcon = Icon("DetectorView");

        // Always shown, and so not listed in Unity's Overlay Menu: listed there it was a second rings
        // icon beside the band's own Detector button (a transient overlay has no menu entry).
        public bool visible => true;

        /// <summary>A RootView icon for the editor's skin.</summary>
        public static Texture2D Icon(string name) =>
            AssetDatabase.LoadAssetAtPath<Texture2D>(IconFolder + (EditorGUIUtility.isProSkin ? "d_" : "") + name + ".png");
    }

    /// <summary>A button of the band: its section's icon, lit while its panel is open, which it opens or closes.</summary>
    internal abstract class SectionButton : EditorToolbarToggle
    {
        private readonly string title;

        protected SectionButton(string iconName, string tip)
        {
            title = tip.Substring(0, tip.IndexOf(':'));
            if (iconName != null) icon = RootBand.Icon(iconName);
            tooltip = tip;
            this.RegisterValueChangedCallback(_ => Press());
            // Only when it changed: set, even to the same value, the button is drawn again, and with it
            // the whole Scene view, detector and all — ten times a second, as fast as the GPU went with focus.
            schedule.Execute(() =>
            {
                bool open = SectionPopup.IsOpen(GetType());
                if (value != open) SetValueWithoutNotify(open);
            }).Every(100);
        }

        /// <summary>As a click on the button does: its panel opened by the band, or closed (also for checking over MCP).</summary>
        public void Press() => SectionPopup.Toggle(GetType(), title, this, MakePanel, Widest);

        protected abstract float Widest { get; }
        protected abstract VisualElement MakePanel();
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    internal sealed class PlayerButton : SectionButton
    {
        public const string Id = "RootView/Band/Player";
        public PlayerButton() : base("EventPlayer", "Player: the event shown — back, step, play, the clock, how fast, the trail kept behind each particle.") { }
        protected override float Widest => EventPlayerOverlay.WidestPx;
        protected override VisualElement MakePanel() => new EventPlayerOverlay().CreatePanelContent();
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    internal sealed class CameraButton : SectionButton
    {
        public const string Id = "RootView/Band/Camera";
        public CameraButton() : base("CameraSection", "Camera: how the detector is looked at — the orbit, standard views and the detector's cameras; the section, camera cut and cut objects; the exploded view; the grids.") { }
        protected override float Widest => DetectorViewOverlay.WidestPx;
        protected override VisualElement MakePanel() => new DetectorViewOverlay().CreatePanelContent();
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    internal sealed class DisplayButton : SectionButton
    {
        public const string Id = "RootView/Band/Display";
        public DisplayButton() : base("DisplaySection", "Display: what is drawn — the event's stages, tracks and hits, the magnetic field, the outreach look and attract mode.") { }
        protected override float Widest => DisplayOverlay.WidestPx;
        protected override VisualElement MakePanel() => new DisplayOverlay().CreatePanelContent();
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    internal sealed class PhysicsButton : SectionButton
    {
        public const string Id = "RootView/Band/Physics";
        public PhysicsButton() : base("PhysicsSection", "Physics: making events (Fire), what the filter leaves out, the plots.") { }
        protected override float Widest => PhysicsOverlay.WidestPx;
        protected override VisualElement MakePanel() => new PhysicsOverlay().CreatePanelContent();
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    internal sealed class DetectorButton : SectionButton
    {
        public const string Id = "RootView/Band/Detector";
        public DetectorButton() : base("DetectorView", "Detector: what is looked at — the geometry shown, its parts and its systems.") { }
        protected override float Widest => DetectorOverlay.WidestPx;
        protected override VisualElement MakePanel() => new DetectorOverlay().CreatePanelContent();
    }

    [EditorToolbarElement(Id, typeof(SceneView))]
    internal sealed class SettingsButton : SectionButton
    {
        public const string Id = "RootView/Band/Settings";
        public const float WidestPx = 460f;

        public SettingsButton() : base(null, "Settings: the files the scene's experiment is made of — geometry, field map, magnets, events — which are on this computer and which are not, each to choose.")
        {
            icon = EditorGUIUtility.IconContent(EditorGUIUtility.isProSkin ? "d_Settings" : "Settings").image as Texture2D; // the editor's own gear
        }

        protected override float Widest => WidestPx;

        protected override VisualElement MakePanel()
        {
            var panel = new IMGUIContainer(FileDrop.FilesGUI);
            panel.style.width = WidestPx - 40f;
            panel.style.paddingLeft = panel.style.paddingRight = 6;
            panel.style.paddingTop = panel.style.paddingBottom = 4;
            // Whether a file is there is looked at again twice a second (one arrives without the panel being
            // told), and the panel drawn again only when that changed: drawn again, it takes the Scene view
            // and the whole detector with it.
            int missing = FileDrop.Missing().Count;
            panel.schedule.Execute(() =>
            {
                int now = FileDrop.Missing().Count;
                if (now == missing) return;
                missing = now;
                panel.MarkDirtyRepaint();
            }).Every(500);
            return panel;
        }
    }

    /// <summary>
    /// The sections' panels, opened inside the Scene view itself — as Unity's own overlay panels open —
    /// in one frame by the band, below it or above it, on the side with more room, and scrolled past
    /// it. Several at once, one under another in the band's order, each under its section's name, so
    /// that the camera, what is drawn and the player can be set together. Not a window of its own:
    /// one placed on screen from the button sat over the band it came from, and went whenever the
    /// editor lost focus. A panel stays while the view is clicked and orbited (it went at the first
    /// click elsewhere, so only one could be set at a time); it goes when its button is pressed
    /// again, and all of them at Escape. A panel's name is its handle: dragged, it moves the panels
    /// where they are wanted, kept there for the session; dropped against the view's left or right
    /// edge, they dock there, the view's height, and follow it as the view is resized; dragged away,
    /// they float again. A double click on a name puts them back by the band.
    /// </summary>
    internal static class SectionPopup
    {
        private static VisualElement frame, column;
        private static readonly List<System.Type> openFor = new List<System.Type>();
        private static readonly Dictionary<System.Type, VisualElement> blocks = new Dictionary<System.Type, VisualElement>();
        private static readonly Dictionary<System.Type, float> widths = new Dictionary<System.Type, float>();
        private static EventCallback<KeyDownEvent> escape;
        private static float tallest, room, roomHeight, bandLeft;
        private static Rect bandAt; // the band, in the view's frame
        private static Rect inside; // the view below its top toolbar and above its bottom one, in the same frame
        private static bool scrolling; // the panels taller than the room: the frame shows a scroll bar
        private const float ScrollBarWidth = 14f;
        private const string PlacedKey = "RootView.Band.PanelsAt"; // where the panels were dragged to, "x,y" in the view; empty: by the band
        private const string DockKey = "RootView.Band.PanelsDock"; // "left" or "right": docked against that edge of the view; empty: not docked
        private const float SnapPx = 24f; // dropped this near an edge, the panels dock to it
        private const float Gap = 4f, Margin = 8f;
        private const string PanelName = "rootview-section-panel";

        // The band's order, which the panels keep whatever order they were opened in.
        private static readonly System.Type[] Order = { typeof(PlayerButton), typeof(CameraButton), typeof(DisplayButton), typeof(PhysicsButton), typeof(DetectorButton), typeof(SettingsButton) };

        /// <summary>True while the panel of that section is open.</summary>
        public static bool IsOpen(System.Type section) => frame != null && frame.panel != null && openFor.Contains(section);

        /// <summary>The section's panel opened by the band, or closed if it was open.</summary>
        public static void Toggle(System.Type section, string title, VisualElement from, System.Func<VisualElement> make, float widest)
        {
            if (frame != null && frame.panel == null) Close(); // the view was rebuilt under it
            if (IsOpen(section))
            {
                blocks[section].RemoveFromHierarchy();
                blocks.Remove(section);
                widths.Remove(section);
                openFor.Remove(section);
                if (openFor.Count == 0) Close();
                else Fit();
                return;
            }
            if (from.panel == null) return;
            if (frame == null) Open(from);

            var block = new VisualElement();
            block.style.flexShrink = 0;
            var heading = new Label(title);
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            heading.style.paddingLeft = 8;
            heading.style.paddingTop = heading.style.paddingBottom = 2;
            heading.style.backgroundColor = EditorGUIUtility.isProSkin ? new Color(0.16f, 0.16f, 0.16f) : new Color(0.72f, 0.72f, 0.72f);
            heading.tooltip = "Drag to move the panels; against the view's left or right edge, they dock there. Double click: back by the band.";
            DragsTheFrame(heading);
            block.Add(heading);
            VisualElement content = make();
            content.style.flexShrink = 0;
            block.Add(content);

            int at = 0;
            foreach (System.Type other in openFor)
                if (System.Array.IndexOf(Order, other) < System.Array.IndexOf(Order, section)) at++;
            openFor.Insert(at, section);
            column.Insert(at, block);
            blocks[section] = block;
            widths[section] = widest;
            Fit();
        }

        // The frame, by the band: below it or above it, on the side with more room.
        private static void Open(VisualElement from)
        {
            // Last in the view's overlay canvas, so over every overlay (in the view's root it was under
            // the floating Tools strip), and within the editor's styles (at the top of the window's
            // tree its words had no size and the rows folded to nothing); placed in that canvas's frame.
            VisualElement top = HostRoot(from);
            // one left from before a script reload, which no longer knows it
            top.Query<VisualElement>(PanelName).ToList().ForEach(stale => stale.RemoveFromHierarchy());
            VisualElement bandElement = from.parent ?? from;
            Rect band = bandElement.worldBound;
            band = new Rect(top.WorldToLocal(band.position), band.size);
            float height = top.layout.height;
            room = top.layout.width;
            roomHeight = height;
            bandAt = band;
            // Unity's docked toolbars (the strip with Pivot, Global, … at the top) are not covered by a docked frame.
            VisualElement scene = top.Q("overlay-scene-containers");
            inside = scene != null && scene.worldBound.height > 0f
                ? new Rect(top.WorldToLocal(scene.worldBound.position), scene.worldBound.size)
                : new Rect(0f, 0f, room, height);
            bool placed = Placed(out Vector2 at);

            frame = new VisualElement { name = PanelName };
            frame.style.position = Position.Absolute;
            bandLeft = band.x;
            frame.style.backgroundColor = EditorGUIUtility.isProSkin ? new Color(0.20f, 0.20f, 0.20f, 0.98f) : new Color(0.80f, 0.80f, 0.80f, 0.98f);
            Color edge = EditorGUIUtility.isProSkin ? new Color(0.09f, 0.09f, 0.09f) : new Color(0.55f, 0.55f, 0.55f);
            frame.style.borderTopColor = frame.style.borderBottomColor = frame.style.borderLeftColor = frame.style.borderRightColor = edge;
            frame.style.borderTopWidth = frame.style.borderBottomWidth = frame.style.borderLeftWidth = frame.style.borderRightWidth = 1;
            frame.style.borderTopLeftRadius = frame.style.borderTopRightRadius = frame.style.borderBottomLeftRadius = frame.style.borderBottomRightRadius = 6;
            frame.style.overflow = Overflow.Hidden;
            var scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            scroll.style.flexGrow = 1;
            // The panels at their own height, never squeezed: a scroll view sizes its content to
            // itself, and the rows were pressed into 20 points. The frame is made as tall as the
            // panels, up to the room there is, and scrolls beyond.
            column = new VisualElement();
            column.style.flexShrink = 0;
            scroll.Add(column);
            frame.Add(scroll);
            frame.style.height = 40f;
            column.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                if (frame == null) return;
                float wanted = Mathf.Min(tallest, column.layout.height + 4f); // its border, and a point of room: at exactly the content's height the scroll bar came
                if (Mathf.Abs(frame.resolvedStyle.height - wanted) > 0.5f) frame.style.height = wanted;
                bool scrolls = column.layout.height + 4f > tallest;
                if (scrolls != scrolling)
                {
                    scrolling = scrolls;
                    Fit();
                }
            });
            top.Add(frame);
            if (Docked != null) Dock(Docked);
            else if (placed) PlaceAt(at);
            else PlaceByBand();

            escape = e => { if (e.keyCode == KeyCode.Escape) Close(); };
            from.panel.visualTree.RegisterCallback(escape, TrickleDown.TrickleDown);
        }

        // As wide as the widest panel open, within the view.
        private static void Fit()
        {
            float widest = 280f;
            foreach (float one in widths.Values) widest = Mathf.Max(widest, one);
            // and the scroll bar's width when the panels are taller than the room: it took that from them,
            // and the Camera panel's Section line put its last button (Z) on a line of its own
            if (scrolling) widest += ScrollBarWidth;
            float width = Mathf.Clamp(widest, 280f, Mathf.Max(280f, room - 2f * Margin));
            frame.style.width = width;
            if (Docked == "right") return; // held by its right edge
            if (Docked == "left") { frame.style.left = Margin; return; }
            // at the band's left edge, or where it was dragged, moved left as far as it must to stay within the view
            float left = Placed(out Vector2 at) ? at.x : bandLeft;
            frame.style.left = Mathf.Clamp(left, Margin, Mathf.Max(Margin, room - width - Margin));
        }

        private static bool Placed(out Vector2 at)
        {
            at = Vector2.zero;
            string[] xy = SessionState.GetString(PlacedKey, string.Empty).Split(',');
            return xy.Length == 2 && float.TryParse(xy[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out at.x)
                && float.TryParse(xy[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out at.y);
        }

        /// <summary>The edge the panels are docked against, "left" or "right"; null while they float.</summary>
        public static string Docked
        {
            get { string side = SessionState.GetString(DockKey, string.Empty); return side == "left" || side == "right" ? side : null; }
        }

        // Against the view's left or right edge, below its top toolbar, as tall as its panels up to the
        // view's height (it stretched to the bottom with nothing in it): held by the edge, so that it
        // stays there as the view is resized.
        private static void Dock(string side)
        {
            SessionState.SetString(DockKey, side);
            // Never over the band, whose buttons open and close these panels: below it when it is in
            // the view's upper half, else ending above it (docked at the top, it hid the band).
            float topAt = inside.yMin + Margin, bottomAt = inside.yMax - Margin;
            if (bandAt.center.y < inside.center.y) topAt = Mathf.Max(topAt, bandAt.yMax + Gap);
            else bottomAt = Mathf.Min(bottomAt, bandAt.yMin - Gap);
            frame.style.top = topAt;
            frame.style.bottom = StyleKeyword.Null;
            tallest = Mathf.Max(80f, bottomAt - topAt);
            if (column != null) frame.style.height = Mathf.Min(tallest, column.layout.height + 4f);
            if (side == "left") { frame.style.left = Margin; frame.style.right = StyleKeyword.Null; }
            else { frame.style.right = Margin; frame.style.left = StyleKeyword.Null; }
            Fit();
        }

        // Floating again: held by its top left corner, as tall as its panels.
        private static void Undock()
        {
            if (Docked == null) return;
            SessionState.EraseString(DockKey);
            frame.style.right = StyleKeyword.Null;
        }

        // Below the band or above it, on the side with more room.
        private static void PlaceByBand()
        {
            // the room between the band and the view's toolbars: measured from the canvas's edges, a tall
            // stack opened above the band grew over the toolbar with Pivot, Global, …
            float below = inside.yMax - bandAt.yMax - Gap - Margin, above = bandAt.yMin - inside.yMin - Gap - Margin;
            bool down = below >= above;
            tallest = Mathf.Max(80f, down ? below : above);
            if (down)
            {
                frame.style.top = bandAt.yMax + Gap;
                frame.style.bottom = StyleKeyword.Null;
            }
            else
            {
                frame.style.top = StyleKeyword.Null;
                frame.style.bottom = roomHeight - bandAt.yMin + Gap;
            }
            if (column != null) frame.style.height = Mathf.Min(tallest, column.layout.height + 4f);
        }

        // The frame's top left corner at a point of the view, kept within it; as tall as there is room below.
        private static void PlaceAt(Vector2 at)
        {
            float width = frame.resolvedStyle.width > 0f ? frame.resolvedStyle.width : 280f;
            at.x = Mathf.Clamp(at.x, Margin, Mathf.Max(Margin, room - width - Margin));
            at.y = Mathf.Clamp(at.y, inside.yMin + Margin, Mathf.Max(inside.yMin + Margin, inside.yMax - 80f - Margin)); // not over the view's toolbars
            frame.style.left = at.x;
            frame.style.top = at.y;
            frame.style.bottom = StyleKeyword.Null;
            tallest = Mathf.Max(80f, inside.yMax - at.y - Margin);
            if (column != null) frame.style.height = Mathf.Min(tallest, column.layout.height + 4f);
        }

        // A panel's name dragged moves the whole frame; a double click on it puts the frame back by the band.
        private static void DragsTheFrame(VisualElement handle)
        {
            Vector2 grabbed = Vector2.zero, from = Vector2.zero;
            handle.RegisterCallback<PointerDownEvent>(e =>
            {
                if (frame == null || e.button != 0) return;
                if (e.clickCount == 2)
                {
                    SessionState.EraseString(PlacedKey);
                    Undock();
                    PlaceByBand();
                    Fit();
                    e.StopPropagation();
                    return;
                }
                grabbed = e.position;
                from = new Vector2(frame.layout.x, frame.layout.y);
                handle.CapturePointer(e.pointerId);
                e.StopPropagation();
            });
            handle.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (frame == null || !handle.HasPointerCapture(e.pointerId)) return;
                Vector2 to = from + (Vector2)e.position - grabbed;
                if (Docked != null)
                {
                    // pulled off the edge it is docked to: floating from here, as tall as its panels
                    if (Mathf.Abs(((Vector2)e.position - grabbed).x) < SnapPx) { e.StopPropagation(); return; }
                    Undock();
                }
                PlaceAt(to);
                SessionState.SetString(PlacedKey, string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0},{1}", frame.style.left.value.value, frame.style.top.value.value));
                ShowSnap(EdgeNear(to));
                e.StopPropagation();
            });
            handle.RegisterCallback<PointerUpEvent>(e =>
            {
                if (!handle.HasPointerCapture(e.pointerId)) return;
                handle.ReleasePointer(e.pointerId);
                ShowSnap(null);
                if (frame != null && Docked == null)
                {
                    string side = EdgeNear(new Vector2(frame.layout.x, frame.layout.y));
                    if (side != null) Dock(side);
                }
                e.StopPropagation();
            });
        }

        // The edge a frame with its top left corner there would dock to: within a few points of it.
        private static string EdgeNear(Vector2 corner)
        {
            float width = frame.layout.width;
            if (corner.x <= Margin + SnapPx) return "left";
            if (corner.x + width >= room - Margin - SnapPx) return "right";
            return null;
        }

        // While dragged near an edge: that side of the frame lit, as where it will dock.
        private static void ShowSnap(string side)
        {
            Color edge = EditorGUIUtility.isProSkin ? new Color(0.09f, 0.09f, 0.09f) : new Color(0.55f, 0.55f, 0.55f);
            Color lit = new Color(0.24f, 0.49f, 0.91f);
            frame.style.borderLeftColor = side == "left" ? lit : edge;
            frame.style.borderRightColor = side == "right" ? lit : edge;
            frame.style.borderLeftWidth = side == "left" ? 3 : 1;
            frame.style.borderRightWidth = side == "right" ? 3 : 1;
        }

        private static VisualElement HostRoot(VisualElement from)
        {
            for (VisualElement up = from; up != null; up = up.hierarchy.parent)
                if (up.ClassListContains("unity-overlay-canvas")) return up;
            foreach (SceneView view in SceneView.sceneViews)
                if (view != null && view.rootVisualElement != null && view.rootVisualElement.panel == from.panel) return view.rootVisualElement;
            return from.panel.visualTree;
        }

        /// <summary>Closes every panel that is open.</summary>
        public static void Close()
        {
            if (frame != null)
            {
                VisualElement top = frame.panel?.visualTree;
                if (top != null && escape != null) top.UnregisterCallback(escape, TrickleDown.TrickleDown);
                frame.RemoveFromHierarchy();
            }
            frame = column = null;
            scrolling = false;
            openFor.Clear();
            blocks.Clear();
            widths.Clear();
            escape = null;
        }
    }
}
