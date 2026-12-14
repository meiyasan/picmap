using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UIE = UnityEngine.UIElements;

namespace Picmap.Live
{
    /// <summary>
    /// The monitoring screen of the Game view, in the editor without Play as well as in Play and in a build, with
    /// the least on it. On the left, down the whole height, every detector on one time axis: its time series, its
    /// wavelet picture or the source's reference picture (tabs), with switches for the detectors and the channels.
    /// On the right, from the top: the detection shown (its class, how sure, where), the detections (counted by
    /// what they are, listed, by class; a press filters), and the map, where each detection lands when the cursor
    /// reaches it. A line of status and the bar of the HUD kit at the top right: back to the previous
    /// detection, pause or run, on to the next, and the panels shown or the map alone. The gaps between the
    /// blocks are handles.
    /// The time panels, the list and the map are the ordinary panels (Live Traces, Live Reference, Live Summary,
    /// Map) on a Canvas of their own; the rest is a UI Toolkit panel over it. Without Play nothing hands either
    /// the mouse, so the Game view's own events are passed to them. Nothing of it is saved with the scene. While
    /// it is on, the viewer's own interface stays out of the Game view.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("Picmap/Live HUD")]
    public class PicmapLiveHud : MonoBehaviour
    {
        [Header("Layout")]
        [Tooltip("The share of the screen's width the right side takes (the detection, the detections, the map); the time series or the glitch picture the rest.")]
        [Range(0.15f, 1f)] public float rightShare = 0.5f;
        [Tooltip("The share of the right side's height the map takes, at the bottom.")]
        [Range(0.15f, 1f)] public float mapShare = 0.5f;
        [Tooltip("The map alone, over everything under the top line.")]
        public bool mapOnly;
        [Tooltip("The bar's last button, the map alone or with the panels. Off: not shown (the handles between the blocks hide them, taken to an edge).")]
        public bool panelsButton = false;
        [Tooltip("An OUTREACH button at the top right, left of the live button: the map turns slowly by itself (the viewer's attract mode, at its Attract Speed), pausing while it is touched.")]
        public bool outreachButton = false;
        [Tooltip("The left side shows every detector's running time series (0), the source's Q-transform of the detector shown (1), or every detector's wavelet picture in place of its series (2).")]
        [Range(0, 2)] public int pane;
        [Tooltip("How large the interface is drawn; 0: by the screen's height (1 at 1080 lines, 2 at 2160).")]
        [Range(0f, 4f)] public float scale = 0f;

        // the interface's units are screen pixels divided by this
        // (by the screen's height, a third larger than one unit a 1080th: read from across a room)
        float Scale { get { return scale > 0.01f ? scale : Mathf.Clamp(Mathf.Round(Screen.height / 1080f * 1.3f * 4f) / 4f, 1f, 4f); } }

        const float Margin = 14f, Gap = 8f, Pad = 12f, BarH = 34f;      // the bar's own height: the top line's
        static readonly Color Ground = new Color(0.063f, 0.071f, 0.094f, 1f);

        GameObject canvasObject;
        RectTransform mapPanel, seriesPanel, picturePanel;
        RawImage mapImage;
        double settleUntil, settleNext;
        PicmapLiveTracesPanel tracesPanel;
        RectTransform spectrumPanel;
        PicmapLiveSpectrumPanel spectrumPart;
        [Tooltip("The source's spectra (its PSD) shown in the map's place.")]
        public bool spectrum;
        [Tooltip("The live detections coloured by where they landed on the map: green among reference glitches of their own class, red-orange among another's, grey when not scored (no true class known, a wave, a novel one). For a source that says what each really is (a replay of labelled data): its switch shows once one is scored.")]
        public bool rightWrong;
        PicmapLiveReferencePanel referencePanel;     // the source's reference picture: its Q-transform
        UIE.Button qTab;                               // its tab: shown only when the source has such pictures
        string facedFor = "";
        bool closed = true;
        string fittedFor = "";
        float faceUntil, faceNext;
        PicmapViewer stilled;              // the viewer whose Attract Mode this switched off, to switch it back on
        readonly List<MonoBehaviour> quieted = new List<MonoBehaviour>();
        // the map under the pointer: a drag begun on it

        // the UI Toolkit panel
        GameObject docObject;
        UIE.UIDocument doc;
        UIE.PanelSettings panelSettings;
        UIE.VisualElement screen, mainFrame, listFrame, mapFrame, timeFrame, card, cardRows;
        // the HUD kit: rows of switches, and the handles between the blocks
        HudSwitches paneTabs, ifoTabs, mapTools;
        HudHandle handleUpright, handleLevel;
        readonly Dictionary<string, UIE.Button> ifoButtons = new Dictionary<string, UIE.Button>();
        readonly List<UIE.Button> channelButtons = new List<UIE.Button>();
        string mapHiddenFor;                // the detectors left out when the map was last told
        System.Predicate<string> mapShown;  // what the map is told to leave out (given to the viewer, in Picmap Live's place)
        string ifoTabsFor = "";
        readonly List<string> hiddenIfos = new List<string>();
        readonly List<int> hiddenChannels = new List<int>();        // channels left out, by their place
        RectTransform listPanel;
        PicmapLiveSummaryPanel listPart;
        RectTransform timelinePanel;
        PicmapLiveTimelinePanel timelinePart;
        PicmapMapPanel mapPart;
        UIE.Label cardBrand, cardClass, cardSub, cardNote, mainNote;
        UIE.VisualElement cardSwatch;
        string cardFor = "-";
        bool cardShown;                    // a detection is in view: its card is there (none: no block at all)
        HudBar bar;
        bool held;                         // a press passed to the panel, until it is let go
        float nextStatus;

        /// <summary>How many of the Game view's mouse events were passed to the panel (for tests).</summary>
        public int Passed { get; private set; }

        void OnEnable()
        {
            PicmapViewer.TakeGameView(this);
            PicmapViewer.Changed += Again;
            PicmapLive.Changed += LiveChanged;
            Build();
            Again();
#if UNITY_EDITOR
            // without Play nothing draws the Game view again by itself: for a few seconds after this is made (a
            // recompile, a scene opened) it is asked for, until the map has been drawn into its panel
            settleUntil = UnityEditor.EditorApplication.timeSinceStartup + 6.0;
            UnityEditor.EditorApplication.update += Settle;
            HudWheel.Take(this, GameWheel);
#endif
        }

#if UNITY_EDITOR
        // Without Play the Game view takes the wheel for its own Scale before the game sees it: the toolkit's
        // HudWheel hands it here first. Anywhere over the game it is used (handed to the part under the pointer),
        // so the page is never scaled by it.
        bool GameWheel(Vector2 at, Vector2 delta)
        {
            if (this == null || !isActiveAndEnabled || guiScale <= 0f) return false;
            Vector2 p = at / guiScale;
            if (p.x < 0 || p.y < 0 || p.x > guiSize.x || p.y > guiSize.y) return false;
            Feed(new Event { type = EventType.ScrollWheel, mousePosition = p, delta = delta });
            return true;
        }

        float guiScale; Vector2 guiSize;

        void Settle()
        {
            if (this == null) { UnityEditor.EditorApplication.update -= Settle; return; }
            if (Application.isPlaying) return;
            double now = UnityEditor.EditorApplication.timeSinceStartup;
            bool waiting = mapImage != null && mapImage.texture == null;
            if ((now > settleUntil && !waiting) || now < settleNext) return;
            settleNext = now + 0.25;
            lastAgain = 0;
            Again();
        }
#endif

        void OnDisable()
        {
            PicmapViewer.GiveGameView(this);
            PicmapViewer.Changed -= Again;
            PicmapLive.Changed -= LiveChanged;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= Settle;
            HudWheel.Release(this);
#endif
            if (stilled != null) stilled.attractMode = true;
            stilled = null;
            // the map left to Picmap Live's own choice again (the detectors its table leaves out)
            PicmapViewer map = PicmapViewer.Showing;
            if (map != null && mapShown != null && ReferenceEquals(map.liveItemShown, mapShown)) { map.liveItemShown = null; map.RefilterLive(); }
            if (map != null && tint != null && ReferenceEquals(map.liveTint, tint)) { map.liveTint = null; map.RedrawLive(); }      // (their own colours again)
            mapHiddenFor = null;
            foreach (MonoBehaviour m in quieted) if (m != null) m.enabled = true;
            quieted.Clear();
            Kill(docObject);
            Kill(panelSettings);
            Kill(canvasObject);
            canvasObject = docObject = null;
            panelSettings = null;
            doc = null; screen = null; bar = null;
            held = false;
        }

        static void Kill(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
        }

        void Build()
        {
            // made in Play: an ordinary object, gone with Play; made in the editor: hidden and never saved
            HideFlags flags = Application.isPlaying ? HideFlags.DontSave : HideFlags.HideAndDontSave;
            canvasObject = new GameObject("Picmap HUD panels") { hideFlags = flags };
            Canvas canvas = canvasObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = -10;                       // under the UI Toolkit panel
            canvasObject.AddComponent<GraphicRaycaster>();
            // the Game view needs a camera of its own while the viewer's draws into the Map panel: it clears the screen
            Camera clear = canvasObject.AddComponent<Camera>();
            clear.clearFlags = CameraClearFlags.SolidColor;
            clear.backgroundColor = new Color(0.03f, 0.035f, 0.045f, 1f);
            clear.cullingMask = 0;
            clear.depth = -100f;
            mapPanel = Panel("Map", out mapPart);
            mapPart.controls = false;                        // the mapping is chosen in the panel's Settings
            mapImage = mapPart.GetComponent<RawImage>();
            mapImage.raycastTarget = false;      // the map is pressed through this screen (OnGUI), in the editor too
            spectrumPanel = Panel("Spectrum", out spectrumPart);
            spectrumPart.background = Ground;
            spectrumPart.view.hide = hiddenIfos;
            seriesPanel = Panel("Time series", out tracesPanel);
            picturePanel = Panel("Q-transform", out referencePanel);
            referencePanel.view.everyDetector = true;
            tracesPanel.view.showCwt = false;                // the picture has its own panel here
            tracesPanel.view.everyDetector = true;           // one lane per detector, what they found in common across them
            listPanel = Panel("Detections", out listPart);
            timelinePanel = Panel("Timeline", out timelinePart);
            timelinePart.background = Ground;
            timelinePart.view.hide = hiddenIfos;
            timelinePart.view.passes = t => listPart.view.Passes(t);
            tracesPanel.background = referencePanel.background = listPart.background = Ground;
            tracesPanel.view.hide = referencePanel.view.hide = listPart.view.hide = hiddenIfos;
            listPart.view.compact = true;                    // the essentials alone
            listPart.view.GroupsChanged = Redrawn;
            listPart.view.FilterChanged = () => { FilterMap(); if (timelinePart != null) timelinePart.Redraw(); };         // the classes chosen there are the ones the map shows
            tracesPanel.view.hideChannels = hiddenChannels;
            tracesPanel.view.noSwitch = true;                // superimposed always: the channels' switches choose what is in it
            BuildPanel(flags);
            if (!Application.isPlaying) return;
            Quiet();
            // presses reach the time panels through an EventSystem (in Play and in a build)
            if (FindFirstObjectByType<EventSystem>() == null)
            {
                GameObject es = new GameObject("EventSystem", typeof(EventSystem));
                es.transform.SetParent(canvasObject.transform, false);
                Type module = Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem") ?? typeof(StandaloneInputModule);
                es.AddComponent(module);
            }
        }

        // Other packages' own play-mode displays (a detector viewer's, when its package is in the project but the
        // scene shows none of it) are switched off while this screen is on: found by name, nothing is referenced.
        void Quiet()
        {
            foreach (MonoBehaviour m in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (m == null || m == this) continue;
                string n = m.GetType().FullName ?? "";
                if (n == "RootView.Player.PlayPanel" || n == "RootView.Player.PlayDirector") { m.enabled = false; quieted.Add(m); }
            }
        }

        RectTransform Panel<T>(string name, out T part) where T : Component
        {
            GameObject g = new GameObject(name, typeof(RectTransform), typeof(RawImage));
            g.hideFlags = canvasObject.hideFlags;
            g.transform.SetParent(canvasObject.transform, false);
            RectTransform rt = (RectTransform)g.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            part = g.AddComponent<T>();
            return rt;
        }

        // a panel put at r (the interface's units, y down), or hidden
        static void Place(RectTransform rt, Rect r, bool shown)
        {
            if (rt == null) return;
            shown &= r.width > 16f && r.height > 16f;
            if (rt.gameObject.activeSelf != shown) rt.gameObject.SetActive(shown);
            if (!shown) return;
            rt.anchoredPosition = new Vector2(r.x, -r.y);
            rt.sizeDelta = new Vector2(r.width, r.height);
        }

        // -- the UI Toolkit panel: the bar, the status, the right panel, and the frames of the time panels ----------
        void BuildPanel(HideFlags flags)
        {
            panelSettings = ScriptableObject.CreateInstance<UIE.PanelSettings>();
            panelSettings.hideFlags = HideFlags.HideAndDontSave;
            panelSettings.name = "Picmap HUD";
            panelSettings.themeStyleSheet = Resources.Load<UIE.ThemeStyleSheet>("PicmapLiveHudTheme");
            panelSettings.scaleMode = UIE.PanelScaleMode.ConstantPixelSize;
            panelSettings.scale = Scale;
            panelSettings.sortingOrder = 10;                 // over the map's Canvas
            panelSettings.clearColor = false;
            docObject = new GameObject("Picmap HUD") { hideFlags = flags };
            docObject.SetActive(false);
            doc = docObject.AddComponent<UIE.UIDocument>();
            doc.panelSettings = panelSettings;
            docObject.SetActive(true);

            var root = doc.rootVisualElement;
            // (not made yet, on the way into Play: tried again from LateUpdate)
            if (root == null)
            {
                if (Application.isPlaying) Destroy(docObject); else DestroyImmediate(docObject);
                docObject = null; doc = null; screen = null;
                return;
            }
            root.Clear();
            var sheet = Resources.Load<UIE.StyleSheet>("PicmapLiveHud");
            if (sheet != null) root.styleSheets.Add(sheet);
            screen = new UIE.VisualElement { pickingMode = UIE.PickingMode.Ignore };
            screen.AddToClassList("hud");
            root.Add(screen);

            // the three parts' frames: lines alone, the panels under them stay pressable; a word in each while it
            // has nothing to show
            mainFrame = Frame(); listFrame = Frame(); mapFrame = Frame(); timeFrame = Frame();
            mainNote = Note(mainFrame);

            // what the left side shows: the running time series, or the glitch picture
            paneTabs = new HudSwitches();
            paneTabs.AddToClassList("pane-tabs");
            paneTabs.Add("Time series", () => pane == 0, () => { pane = 0; Again(); });
            paneTabs.Add("CWT", () => pane == 2, () => { pane = 2; Again(); });
            qTab = paneTabs.Add("Q-transform", () => pane == 1, () => { pane = 1; Again(); });
            screen.Add(paneTabs);
            // one switch per detector, then one per channel: shown or not, in every tab
            ifoTabs = new HudSwitches();
            ifoTabs.AddToClassList("pane-tabs");
            screen.Add(ifoTabs);
            // on the map's corner: flat or in space, its tags shown or not, and the map alone
            mapTools = new HudSwitches();
            mapTools.AddToClassList("pane-tabs");
            mapTools.Add("2D", () => !spectrum && PicmapViewer.Showing != null && PicmapViewer.Showing.dimensions == 2,
                () => { spectrum = false; var v = PicmapViewer.Showing; if (v != null) { v.ShowDimensions(2); facedFor = ""; } MapChanged(); }, "The map flat");
            mapTools.Add("3D", () => !spectrum && PicmapViewer.Showing != null && PicmapViewer.Showing.dimensions == 3,
                () => { spectrum = false; var v = PicmapViewer.Showing; if (v != null) v.ShowDimensions(3); MapChanged(); }, "The map in space: drag to turn it");
            mapTools.Add("PSD", () => spectrum,
                () => { spectrum = !spectrum; if (spectrumPart != null) spectrumPart.Redraw(); MapChanged(); }, "The detectors' noise spectra at the cursor, in the map's place");
            glyphs.Clear();
            Glyph(mapTools.Add("Tags", () => mapPart != null && mapPart.names,
                () => { if (mapPart != null) mapPart.names = !mapPart.names; MapChanged(); }, "Names: the groups' names on the map, shown or not", null, 10f), HudGlyphs.Tag);
            Glyph(mapTools.Add("Reset", () => false, ResetMap, "Reset the view: the map's turn, place and zoom as they first were"), HudGlyphs.Home);
            Glyph(mapTools.Add("Reference", ReferenceShown, ToggleReference, "The reference glitches: the dataset's own points, shown or hidden. The live detections stay on the map either way, and the map keeps its fit, frame and zoom"), HudGlyphs.Cloud);
            rightWrongButton = mapTools.Add("Right / wrong", () => rightWrong, ToggleRightWrong, "Right / wrong: the live detections coloured by where they landed, green among reference glitches of their own class, red-orange among another's, grey when not scored");
            Glyph(rightWrongButton, RightWrongGlyph);
            deleteButton = mapTools.Add("Delete", () => asking, AskDelete, "Delete the live detections and their traces (asked first): the map keeps its reference glitches, and what comes next is shown as it comes");
            Glyph(deleteButton, HudGlyphs.Bin);
            // what a plain drag on the map does: turn or slide it, or select with a lasso or a rectangle
            Glyph(mapTools.Add("Move", () => PicmapViewer.Showing != null && PicmapViewer.Showing.MapTool == 0, () => { var v = PicmapViewer.Showing; if (v != null) v.MapTool = 0; MapChanged(); }, "Move: a drag turns the map (Option: slides it); Shift + drag selects a rectangle", null, 10f), HudGlyphs.Move);
            Glyph(mapTools.Add("Lasso", () => PicmapViewer.Showing != null && PicmapViewer.Showing.MapTool == 1, () => { var v = PicmapViewer.Showing; if (v != null) v.MapTool = 1; MapChanged(); }, "Lasso: a drag draws round the points to select"), HudGlyphs.Lasso);
            Glyph(mapTools.Add("Box", () => PicmapViewer.Showing != null && PicmapViewer.Showing.MapTool == 2, () => { var v = PicmapViewer.Showing; if (v != null) v.MapTool = 2; MapChanged(); }, "Box: a drag draws a rectangle round the points to select"), HudGlyphs.Box);
            screen.Add(mapTools);
            // the bin's question: the detections and their traces deleted only once it is answered
            question = new UIE.VisualElement();
            question.AddToClassList("card");
            question.AddToClassList("question");
            var asked = new UIE.Label("Delete the live detections and their traces?");
            asked.AddToClassList("card-class");
            var what = new UIE.Label("The map keeps its reference glitches; what comes next is shown as it comes.");
            what.AddToClassList("card-value");
            var answers = new HudSwitches();
            answers.style.marginTop = 10;
            answers.Add("Delete", null, () => { asking = false; DeleteLive(); }, "Delete them now", new Color(1f, 0.45f, 0.35f));
            answers.Add("Keep", null, () => { asking = false; MapChanged(); }, "Keep everything");
            question.Add(asked); question.Add(what); question.Add(answers);
            question.style.display = UIE.DisplayStyle.None;
            screen.Add(question);
            // the handles in the gaps between the blocks: dragged, one block gets more room and the other less
            handleUpright = new HudHandle(true, at =>
            {
                float W = Screen.width / Scale;
                rightShare = Mathf.Clamp((W - Margin - at.x - Gap * 0.5f) / (W - 2f * Margin - Gap), 0.15f, 1f);
                Redrawn();
            });
            handleLevel = new HudHandle(false, at =>
            {
                float H = Screen.height / Scale, top = Margin + BarH + Gap;
                mapShare = Mathf.Clamp((H - Margin - at.y - Gap * 0.5f) / (H - top - Margin), 0.15f, 1f);
                Redrawn();
            });
            screen.Add(handleUpright); screen.Add(handleLevel);
            ifoTabsFor = "";

            // the classification of the detection shown, at the right of the CWT
            card = new UIE.VisualElement { pickingMode = UIE.PickingMode.Ignore };
            card.AddToClassList("card");
            var head = new UIE.VisualElement { pickingMode = UIE.PickingMode.Ignore };
            head.AddToClassList("card-head");
            cardSwatch = new UIE.VisualElement { pickingMode = UIE.PickingMode.Ignore };
            cardSwatch.AddToClassList("card-swatch");
            cardClass = new UIE.Label { pickingMode = UIE.PickingMode.Ignore };
            cardClass.AddToClassList("card-class");
            cardSub = new UIE.Label { pickingMode = UIE.PickingMode.Ignore };
            cardSub.AddToClassList("card-sub");
            // the screen's name, large; after it the detection chosen (else the newest), smaller
            cardBrand = new UIE.Label("Picmap Live") { pickingMode = UIE.PickingMode.Ignore };
            cardBrand.AddToClassList("card-brand");
            head.Add(cardBrand); head.Add(cardSwatch); head.Add(cardClass); head.Add(cardSub);
            card.AddToClassList("title-strip");
            card.Add(head);
            cardRows = new UIE.VisualElement { pickingMode = UIE.PickingMode.Ignore };
            card.Add(cardRows);
            cardNote = new UIE.Label { pickingMode = UIE.PickingMode.Ignore };
            cardNote.AddToClassList("card-note");
            card.Add(cardNote);
            screen.Add(card);
            cardFor = "-";


            bar = new HudBar(
                () => { if (PicmapLive.Current != null) PicmapLive.Current.StepTrigger(-1); Again(); },
                () => PicmapLive.Current != null && PicmapLive.Current.Following,
                () => { PicmapLive l = PicmapLive.Current; if (l != null) { if (l.Following) l.TogglePause(); else l.Follow(); } Again(); },
                () => { if (PicmapLive.Current != null) PicmapLive.Current.StepTrigger(1); Again(); },
                () => !mapOnly,
                () => { mapOnly = !mapOnly; MapChanged(); },
                () => PicmapLive.Current != null).Bare();      // (no frame: like the tabs and switches on its line)
            screen.Add(bar);
            // live or not, said in colour beside the player; pressed: back to the newest data, following it
            liveButton = new UIE.Button(() => { PicmapLive l = PicmapLive.Current; if (l != null && !l.Following) l.Follow(); Again(); }) { tooltip = "Green: following the live stream. Orange: following a replay. Red: held at an earlier time; press to go back to the newest data" };
            liveButton.AddToClassList("live-btn");
            liveFor = null; clockFor = null;          // (made anew: said again)
            screen.Add(liveButton);
            // outreach: the map turning by itself, for a screen people walk past
            outreach = new UIE.Button(() =>
            {
                turning = !turning;
                PicmapViewer v = PicmapViewer.Showing;
                if (v != null) { if (turning) v.StartAttract(); else v.attractMode = false; }
                Again();
            }) { text = "OUTREACH", tooltip = "The map turns slowly by itself; a touch on it pauses the turn for a few seconds. Press again: still" };
            outreach.AddToClassList("live-btn");
            screen.Add(outreach);
            // the time at the cursor, at the top right: pressed, the next zone (or GPS)
            clock = new UIE.Button(() => { clockShows++; clockFor = null; Again(); }) { tooltip = "The time at the cursor. Press: the next time zone, then GPS" };
            clock.AddToClassList("clock");
            screen.Add(clock);

        }

        // A block is one rounded shape: its panel fills it to the line, and the frame, over it, is a ring of the
        // page's colour that cuts the panel's square corners round, with the line inside it.
        const float FrameIn = 1f, FrameRing = 6f;

        UIE.VisualElement Frame()
        {
            var f = new UIE.VisualElement { pickingMode = UIE.PickingMode.Ignore };
            f.AddToClassList("frame");
            var line = new UIE.VisualElement { pickingMode = UIE.PickingMode.Ignore };
            line.AddToClassList("frame-line");
            f.Add(line);
            screen.Add(f);
            return f;
        }

        // One switch per detector, beside the tabs: pressed, its lane is shown or left out, in every tab (the last
        // one shown stays). The detectors and the channels are Picmap Live's Detectors and Betas tables: their
        // names, order and colours, those they leave out having no switch.
        void IfoSwitches()
        {
            PicmapLive live = PicmapLive.Current;
            string first = live != null && live.Detectors.Count > 0 ? live.Detectors[0] : null;
            int planes = first != null ? live.ChannelCount : 0;
            string key = live != null ? live.TablesKey + "/" + planes : "";
            if (key != ifoTabsFor)
            {
                ifoTabsFor = key;
                ifoTabs.Empty();
                ifoButtons.Clear();
                channelButtons.Clear();
                hiddenChannels.RemoveAll(k => k >= planes);
                // (a detector the table no longer shows: no longer counted among those left out)
                if (live != null && live.Detectors.Count > 0) hiddenIfos.RemoveAll(g => { foreach (string d in live.Detectors) if (d == g) return false; return true; });
                // (the last one shown stays, whatever the table has left out since: the ones switched off last shown again)
                if (live != null && live.Detectors.Count > 0) while (hiddenIfos.Count >= live.Detectors.Count) hiddenIfos.RemoveAt(hiddenIfos.Count - 1);
                if (live != null)
                {
                    foreach (string each in live.Detectors)
                    {
                        string ifo = each, name = live.DetectorName(each);
                        ifoButtons[ifo] = ifoTabs.Add(name, () => !hiddenIfos.Contains(ifo), () =>
                        {
                            PicmapLive l = PicmapLive.Current;
                            if (hiddenIfos.Contains(ifo)) hiddenIfos.Remove(ifo);
                            else if (l != null && hiddenIfos.Count < l.Detectors.Count - 1) hiddenIfos.Add(ifo);
                            Redrawn();
                        }, "Show or leave out " + name);
                    }
                    // the channels, after a gap: each with a line of its own colour, shown or left out of the series and the pictures
                    IReadOnlyList<LiveChannelEntry> channels = first != null ? live.ChannelEntries : new List<LiveChannelEntry>();
                    for (int i = 0; i < channels.Count; i++)
                    {
                        int at = channels[i].channel;
                        string name = channels[i].name;
                        channelButtons.Add(ifoTabs.Add(name, () => !hiddenChannels.Contains(at), () =>
                        {
                            if (hiddenChannels.Contains(at)) hiddenChannels.Remove(at);
                            else hiddenChannels.Add(at);          // (all may be off: the strain stays)
                            Redrawn();
                        }, "Show or leave out " + name, channels[i].colour, i == 0 ? 12f : 0f));
                    }
                }
            }
            ifoTabs.Refresh();
            // a detector that is not observing says so
            if (live != null)
                foreach (var kv in ifoButtons)
                    if (live.StateKnown(kv.Key) && !live.Observing(kv.Key)) kv.Value.style.color = new Color(1f, 0.61f, 0.45f);
        }

        // the map's points brought to fill its room (room left for their names)
        void FitMap()
        {
            PicmapViewer v = PicmapViewer.Showing;
            Rect room = MapRoom;
            // (room left all round for the groups' names; little when no name is drawn)
            if (v != null && room.height > 1f) v.FitItems(room.width / room.height, v.itemsHidden || (mapPart != null && !mapPart.names) ? 0.05f : 0.12f);
            MapChanged();
        }

        /// <summary>How many times the map's view was reset (for tests).</summary>
        public int MapResets { get; private set; }

        // The map's view as it first was: its turn (a flat map facing the screen, a map in space at its first turn),
        // its slide and its zoom undone, then its points brought to fill the room.
        public void ResetMap()
        {
            PicmapViewer v = PicmapViewer.Showing;
            if (v == null) return;
            if (spectrum) { spectrum = false; }
            v.HomeView();                 // the turn, the slide and the zoom as they first are, at once
            faceUntil = 0f;               // (nothing left turning it afterwards)
            FitMap();                     // then its points brought to fill the room, on the view as turned
            MapResets++;
            MapChanged();
        }

        /// <summary>How many times the live detections and their traces were deleted (for tests).</summary>
        public int Deletes { get; private set; }

        UIE.Button deleteButton;
        UIE.VisualElement question;
        bool asking;                         // the bin's question shown
        const float QuestionH = 118f;

        static bool ReferenceShown() { return PicmapViewer.Showing != null && !PicmapViewer.Showing.itemsHidden; }

        /// <summary>The reference glitches (the dataset's own points) hidden, or shown again. The live detections
        /// stay on the map either way, and the map keeps its fit, so what comes next is placed on it as before.</summary>
        public void ToggleReference()
        {
            PicmapViewer v = PicmapViewer.Showing;
            if (v != null) v.HideItems(!v.itemsHidden);
            hiddenByFilter = false;              // (the switch decides now)
            MapChanged();
        }

        // the bin: its question shown (pressed again, taken away)
        void AskDelete() { asking = !asking; MapChanged(); }

        UIE.Button rightWrongButton;
        Func<PicmapViewer.LiveItem, Color32?> tint;          // the colour asked of each detection while rightWrong is on
        PicmapLive tintFrom;                                  // whose scores it reads (found once a layout, not once a point)
        float binWidth;                                       // the Delete bin's, margins with it, as last laid out (it gives way on a narrow map)
        int placementsSeen = -1;                              // the placement scores the map was last sorted by (PicmapLive.PlacementsVersion)
        static readonly Color32 RightInk = new Color(0.42f, 0.86f, 0.52f), WrongInk = new Color(0.98f, 0.5f, 0.38f), UnscoredInk = new Color32(120, 125, 135, 255);

        /// <summary>The live detections coloured right or wrong (where they landed on the map), or by their class again.</summary>
        public void ToggleRightWrong()
        {
            rightWrong = !rightWrong;
            MapDetectors();
            MapChanged();
        }

        // a detection's colour, right or wrong: its score, looked up by its id (asked for every point drawn)
        Color32? RightOrWrong(PicmapViewer.LiveItem item)
        {
            PicmapLive l = tintFrom;
            LiveTrigger t = l != null && item.id != null ? l.store.Trigger(item.id) : null;
            if (t == null || !t.placedRight.HasValue) return UnscoredInk;
            return t.placedRight.Value ? RightInk : WrongInk;
        }

        // a tick and a cross side by side: right or wrong
        static void RightWrongGlyph(UIE.Painter2D p, Rect r)
        {
            Vector2 At(float x, float y) { return new Vector2(r.x + r.width * x, r.y + r.height * y); }
            p.BeginPath(); p.MoveTo(At(0.04f, 0.52f)); p.LineTo(At(0.18f, 0.7f)); p.LineTo(At(0.44f, 0.28f)); p.Stroke();
            p.BeginPath(); p.MoveTo(At(0.6f, 0.32f)); p.LineTo(At(0.94f, 0.68f)); p.Stroke();
            p.BeginPath(); p.MoveTo(At(0.94f, 0.32f)); p.LineTo(At(0.6f, 0.68f)); p.Stroke();
        }

        /// <summary>The live detections and their traces deleted (PicmapLive.ClearData): the map keeps its
        /// reference glitches, and what comes next is shown as it comes.</summary>
        public void DeleteLive()
        {
            asking = false;
            PicmapLive l = PicmapLive.Current;
            if (l != null) l.ClearData();
            Deletes++;
            MapChanged();
            Redrawn();
        }

        void MapChanged() { if (mapPart != null) mapPart.Redraw(); lastAgain = 0; Again(); }

        void Redrawn()
        {
            if (tracesPanel != null) tracesPanel.Redraw();
            if (referencePanel != null) referencePanel.Redraw();
            if (listPart != null) listPart.Redraw();
            if (timelinePart != null) timelinePart.Redraw();
            if (spectrumPart != null) spectrumPart.Redraw();
            lastAgain = 0; Again();
        }

        // The classes chosen in the detections' block are the ones the map shows: the others are filtered out of
        // it (none chosen: all shown).
        void FilterMap()
        {
            PicmapViewer v = PicmapViewer.Showing;
            PicmapLive live = PicmapLive.Current;
            if (v == null || v.Dataset == null || live == null || listPart == null) return;
            ICollection<string> only = listPart.view.OnlyClasses;
            string field = live.classField;
            v.RemoveFilter(field);
            // (a class is the same under either spelling: the dataset writes Low_Frequency_Blip, the list Low Frequency Blip)
            var named = new HashSet<string>();
            if (only != null) foreach (string c in only) named.Add(SameName(c));
            if (named.Count > 0 && v.Dataset.fields != null)
                foreach (PicField f in v.Dataset.fields)
                {
                    if (f == null || f.name != field || f.categories == null) continue;
                    foreach (string c in f.categories) if (!named.Contains(SameName(c))) v.FilterClass(field, c, false);
                }
            // the detections follow the list's own choice (its words for a class are not all the dataset's)
            v.liveFilterExempt = field;
            v.RefilterLive();
            // a count or a class pressed: the map shows those detections alone, the reference glitches hidden; put
            // back when the choice is cleared (unless the map had been cleared before: then it stays so)
            // (those that landed among another class alone: the reference glitches stay, they show what that is)
            bool filtered = listPart.view.Filtered, hide = filtered && !listPart.view.KeepsReference;
            v.liveMarkerHidden = filtered;       // no circle round the newest one while a part is shown: it is not what is looked at
            if (hide && !v.itemsHidden) { v.HideItems(true); hiddenByFilter = true; }
            else if (!hide && hiddenByFilter) { v.HideItems(false); hiddenByFilter = false; }    // (even before its hiding took effect: it comes a frame later)
            lastAgain = 0; Again();
        }

        bool hiddenByFilter;                 // the reference glitches hidden by a choice in the list, not by Clear

        static string SameName(string c) { return (c ?? "").Replace('_', ' ').Trim().ToLowerInvariant(); }

        static UIE.Label Note(UIE.VisualElement into)
        {
            var l = new UIE.Label { pickingMode = UIE.PickingMode.Ignore };
            l.AddToClassList("frame-note");
            into.Add(l);
            return l;
        }

        // -- where everything is: the time series over the top, under it the CWT with its classification at the left
        // and the map at the right; the bar at the top right -----------------------------------------------
        Rect timelineRect;
        Rect mainRect, tabsRect, cardRect, listRect, mapRect, barRect;
        bool mainIn = true, listIn = true, cardIn = true;      // the blocks there is room for (a block squeezed out is not drawn)

        float BarWidth { get { float w = bar != null ? bar.layout.width : float.NaN; return float.IsNaN(w) || w < 20f ? 212f : w; } }

        const float TitleH = 62f;        // the title line, with air above and under it
        const float LeftLeast = 240f;     // the time panes need this much width, or are left out
        // the strip grows with the instruments shown: a lane each, never thinner than its name
        float TimelineH { get { PicmapLive l = PicmapLive.Current; int n = l != null ? Mathf.Max(1, l.Detectors.Count - hiddenIfos.Count) : 2; return 34f + 16f * Mathf.Max(2, n); } }

        // The left: the tabs, then the time series (or the glitch picture) down the whole height. The right, from
        // the top: the status and the bar in the corner, the detection shown, the detections, the map.
        void Arrange(float W, float H)
        {
            float rightW = Mathf.Round((W - 2f * Margin - Gap) * rightShare);
            // the handle taken far left: the time panes left out whole, the right side across the page (as the
            // detections are left out when the map's handle is taken to the top); taken back, they come back
            bool leftIn = W - 2f * Margin - Gap - rightW >= LeftLeast;
            if (!leftIn) rightW = W - 2f * Margin;
            float rx = W - Margin - rightW;
            float barW = BarWidth;
            barRect = new Rect(W - Margin - barW, Margin, barW, BarH);
            float top = Margin + BarH + Gap;
            tabsRect = new Rect(Margin, Margin + (BarH - 34f) * 0.5f, 310f, 34f);
            // the left side: the lanes, and under them the time kept in one strip
            timelineRect = new Rect(Margin, H - Margin - TimelineH, rx - Gap - Margin, TimelineH);
            mainRect = new Rect(Margin, top, rx - Gap - Margin, timelineRect.y - Gap - top);
            // the right side, from the top: the detection shown, the detections, the map. A block with no room left
            // for it is left out whole, and the map takes its place: nothing is ever drawn squeezed or over another.
            float room = H - top - Margin;
            float mapH = Mathf.Round(room * mapShare);
            // the detections first, then the one shown (when there is one, and room), then the map
            // (the detection chosen has no block of its own: its row in the list says it all - Marco, 2026-11-20)
            // ... but its name is a large title under the detections, over the map (Marco, 2026-11-20)
            cardIn = true;
            float listH = room - mapH - Gap - TitleH;
            listIn = listH >= 110f;
            if (!listIn) { cardIn = false; mapH = room; }
            mapRect = new Rect(rx, H - Margin - mapH, rightW, mapH);
            listRect = new Rect(rx, top, rightW, Mathf.Max(0f, listH));
            cardRect = new Rect(rx + 10f, listRect.yMax + 10f, rightW - 20f, TitleH - 18f);
            mainIn = leftIn;
            if (mapOnly)
            {
                // the map alone, under the top line
                mainIn = listIn = cardIn = false;
                mapRect = new Rect(Margin, top, W - 2f * Margin, room);
            }
        }

        // where the map itself is drawn: under its row of switches (on the top line when the map stands alone), so
        // no name of the map is ever under a button
        Rect MapRoom { get { Rect r = Inset(mapRect, 1f); r.yMax -= 50f; return r; } }

        static bool HasReferencePictures(LiveManifest m)
        {
            if (m == null || m.Empty) return true;
            foreach (string n in m.Names) if (m.Kind(n) == "reference") return true;
            return false;
        }

        // inside a frame's line, rounded corners left clear
        static Rect Inset(Rect r, float by) { return new Rect(r.x + by, r.y + by, r.width - 2f * by, r.height - 2f * by); }

        void PlacePanels(float W, float H)
        {
            if (canvasObject == null) return;
            float S = Scale;
            Canvas canvas = canvasObject.GetComponent<Canvas>();
            if (!Mathf.Approximately(canvas.scaleFactor, S)) canvas.scaleFactor = S;
            bool live = PicmapLive.Current != null;
            // a source whose manifest declares streams but no reference pictures
            // gets no Q-transform tab; with no manifest, the tab stays as it always was
            bool pictures = !live || HasReferencePictures(PicmapLive.Current.Manifest);
            if (qTab != null) qTab.style.display = pictures ? UIE.DisplayStyle.Flex : UIE.DisplayStyle.None;
            if (!pictures && pane == 1) pane = 0;
            Place(mapPanel, MapRoom, !spectrum);
            Place(spectrumPanel, MapRoom, live && spectrum);
            // until the map is drawn into it the panel is dark, not the white of a picture with nothing in it
            if (mapImage != null) mapImage.color = mapImage.texture != null ? Color.white : new Color(0.03f, 0.035f, 0.045f, 1f);
            Place(seriesPanel, Inset(mainRect, FrameIn), live && mainIn && pane != 1);
            if (tracesPanel != null && tracesPanel.view.pictures != (pane == 2)) { tracesPanel.view.pictures = pane == 2; tracesPanel.Redraw(); }
            Place(picturePanel, Inset(mainRect, FrameIn), live && mainIn && pane == 1);
            Place(listPanel, Inset(listRect, FrameIn), live && listIn);
            Place(timelinePanel, Inset(timelineRect, FrameIn), live && mainIn);
        }

        static void Put(UIE.VisualElement e, Rect r, bool shown)
        {
            if (e == null) return;
            var display = shown ? UIE.DisplayStyle.Flex : UIE.DisplayStyle.None;
            if (e.style.display.value != display) e.style.display = display;
            if (!shown) return;
            e.style.left = r.x; e.style.top = r.y; e.style.width = r.width; e.style.height = r.height;
        }

        // everything where Arrange put it: the Canvas's panels and the UI Toolkit panel's parts
        void Lay()
        {
            float S = Scale;
            float W = Screen.width / S, H = Screen.height / S;
            Arrange(W, H);
            PlacePanels(W, H);
            if (screen == null) return;
            if (panelSettings != null && !Mathf.Approximately(panelSettings.scale, S)) panelSettings.scale = S;
            // (a frame is a ring of the page's colour round its line: placed that much wider than its block)
            Put(mainFrame, Inset(mainRect, -FrameRing), mainIn);
            Put(listFrame, Inset(listRect, -FrameRing), listIn);
            Put(timeFrame, Inset(timelineRect, -FrameRing), mainIn);
            Put(mapFrame, mapRect, false);          // the map stands free: no line round it
            Put(paneTabs, tabsRect, mainIn);
            // the detectors' switches stay without the time panes (they choose the detections on the map too); the
            // channels' only go with the panes they change
            ifoTabs.style.display = UIE.DisplayStyle.Flex;
            foreach (UIE.Button b in channelButtons) b.style.display = mainIn ? UIE.DisplayStyle.Flex : UIE.DisplayStyle.None;
            // the map's switches: on its corner; the map alone, on the top line where the tabs were, level with the bar
            // (under the map, along its foot: its switches at the left, the player at the right, the clock between)
            Rect toolsRect = new Rect(mapRect.x + 8f, mapRect.yMax - 8f - 34f, 520f, 34f);
            Put(mapTools, toolsRect, true);
            bool deletable = PicmapLive.Current != null;
            if (!deletable) asking = false;
            // (right or wrong only means something for a source that says what each detection really is)
            bool scored = rightWrong || (PicmapLive.Current != null && PicmapLive.Current.PlacementsScored > 0);
            rightWrongButton.style.display = scored ? UIE.DisplayStyle.Flex : UIE.DisplayStyle.None;
            Put(question, new Rect(toolsRect.x, toolsRect.y - 8f - QuestionH, 440f, QuestionH), asking);
            paneTabs.Refresh(); mapTools.Refresh();
            // (the time panes left out: the handle stays at the page's left edge, to bring them back)
            handleUpright.Place(mainIn ? new Rect(mainRect.xMax, mainRect.y, Gap, mainRect.height) : new Rect(Mathf.Max(0f, Margin - Gap), mainRect.y, Gap, mainRect.height), !mapOnly);
            handleLevel.Place(new Rect(mapRect.x, mapRect.y - Gap, mapRect.width, Gap), !mapOnly);
            IfoSwitches();
            // after the pane tabs; the panes left out, after the map's switches when they are on the top line, else first
            float ifoX = mainIn ? tabsRect.x + 330f : Margin;
            ifoTabs.style.left = ifoX; ifoTabs.style.top = tabsRect.y; ifoTabs.style.height = tabsRect.height;
            // the player beside the map's switches, at the right end of their line
            barRect = new Rect(mapRect.xMax - 8f - barRect.width, toolsRect.y + (34f - BarH) * 0.5f, barRect.width, BarH);
            // the live button just left of the player
            Rect liveRect = new Rect(barRect.x - 8f - LiveW, toolsRect.y + (34f - BarH) * 0.5f, LiveW, BarH);
            Put(liveButton, liveRect, PicmapLive.Current != null);
            // the outreach button left of it
            bool outreachShown = outreachButton && PicmapViewer.Showing != null;
            Put(outreach, new Rect(liveRect.x - 8f - OutreachW, liveRect.y, OutreachW, BarH), outreachShown);
            // (a narrow map, the row running under the buttons at its right: the bin, the least needed while showing,
            // gives way - judged by the row as last laid out, with the bin's own width whether it is shown or not)
            float rowRoom = (outreachShown ? liveRect.x - 8f - OutreachW : PicmapLive.Current != null ? liveRect.x : barRect.x) - 8f - toolsRect.x;
            bool binShown = deleteButton.resolvedStyle.display != UIE.DisplayStyle.None;
            if (binShown && deleteButton.layout.width > 0f) binWidth = deleteButton.layout.width + deleteButton.resolvedStyle.marginLeft + deleteButton.resolvedStyle.marginRight;
            float rowEnd = mapTools.ShownEnd;
            bool binFits = rowEnd <= 0f || rowEnd + (binShown ? 0f : binWidth) <= rowRoom;
            if (!binFits) asking = false;
            deleteButton.style.display = deletable && binFits ? UIE.DisplayStyle.Flex : UIE.DisplayStyle.None;
            outreach.EnableInClassList("turning", turning);
            // the clock at the top right, on the tabs' line (by its right edge: its width is its text's)
            clock.style.display = UIE.DisplayStyle.Flex;
            clock.style.left = UIE.StyleKeyword.Auto; clock.style.right = Margin; clock.style.top = tabsRect.y; clock.style.height = tabsRect.height;
            MapDetectors();
            Put(card, cardRect, cardIn);
            // (placed by its right edge: its own width is known only once it is laid out)
            bar.style.left = UIE.StyleKeyword.Auto; bar.style.right = W - barRect.xMax; bar.style.top = barRect.y;
            // the panels' button and the line before it: shown only when asked for in the Inspector
            var panelsOne = UIE.UQueryExtensions.Q<UIE.Button>(bar, "hud");
            if (panelsOne != null)
            {
                var show = panelsButton ? UIE.DisplayStyle.Flex : UIE.DisplayStyle.None;
                panelsOne.style.display = show;
                int at = bar.IndexOf(panelsOne);
                if (at > 0 && !(bar[at - 1] is UIE.Button)) bar[at - 1].style.display = show;
            }
        }

        // the detections of the detectors left out are left off the map too
        void MapDetectors()
        {
            PicmapViewer v = PicmapViewer.Showing;
            PicmapLive live = PicmapLive.Current;
            if (v == null || live == null) return;
            // (in the place of Picmap Live's own, which leaves out only the detectors its table does)
            if (v.liveItemShown == null || ReferenceEquals(v.liveItemShown, live.MapShown))
            {
                if (mapShown == null)
                    mapShown = id =>
                    {
                        // (its detector shown, and its class and kind among those chosen in the list)
                        PicmapLive l = PicmapLive.Current; LiveTrigger t = l != null ? l.store.Trigger(id) : null;
                        if (t == null) return true;
                        if (!l.InTraces(t)) return false;                 // (Map Traces Only: the traces' span)
                        return listPart != null ? listPart.view.Passes(t) : !l.Hides(t.ifo, hiddenIfos);
                    };
                v.liveItemShown = mapShown;
                mapHiddenFor = null;
            }
            // (the misplaced tile pressed: a detection scored, or scored again on another map, moves in or out of the map)
            if (placementsSeen != live.PlacementsVersion)
            {
                placementsSeen = live.PlacementsVersion;
                if (listPart != null && listPart.view.ByPlacement && ReferenceEquals(v.liveItemShown, mapShown)) v.RefilterLive();
            }
            // right or wrong: each detection's colour asked of its score (set once, taken back when switched off)
            if (tint == null) tint = RightOrWrong;
            if (!ReferenceEquals(tintFrom, live)) { tintFrom = live; if (ReferenceEquals(v.liveTint, tint)) v.RedrawLive(); }
            if (rightWrong != ReferenceEquals(v.liveTint, tint))
            {
                v.liveTint = rightWrong ? tint : null;
                v.RedrawLive();
            }
            // (told again when the switches or the Detectors table leave out others)
            string key = string.Join(",", hiddenIfos) + "/" + live.TablesVersion;
            if (key == mapHiddenFor) return;
            mapHiddenFor = key;
            v.RefilterLive();
        }

        void LateUpdate()
        {
            if (canvasObject == null) return;
            if (screen == null) { BuildPanel(canvasObject.hideFlags); if (screen == null) return; }       // (its panel could not be made at first)
            if (Application.isPlaying && quieted.Count == 0 && Time.frameCount < 30) Quiet();       // made after the scene loaded
            // a monitoring screen: the map does not turn by itself, unless OUTREACH is on
            PicmapViewer showing = PicmapViewer.Showing;
            if (showing != null && showing.attractMode && !turning) { showing.attractMode = false; stilled = showing; }
            else if (showing != null && turning && !showing.attractMode) showing.StartAttract();
            // a flat map faces the screen: brought there each time a flat mapping is shown (asked again for a
            // moment: the viewer puts back the view it kept from the last time just after it opens)
            string mapping = showing != null && showing.Dataset != null ? showing.Dataset.folder + "/" + showing.CurrentMapping + "/" + showing.MapIsFlat : "";
            float now = Time.realtimeSinceStartup;
            if (mapping != facedFor) { facedFor = mapping; faceUntil = now + 1.5f; faceNext = 0f; }
            if (showing != null && showing.MapIsFlat && now < faceUntil && now >= faceNext) { faceNext = now + 0.3f; showing.FaceFront(); }
            if (mapping != fittedFor && showing != null && showing.Dataset != null) { fittedFor = mapping; closed = false; }
            // once it faces the screen: drawn closer than the viewer's fit, which leaves room all round for labels
            if (showing != null && !closed && now >= faceUntil + 0.4f) { closed = true; FitMap(); }
            ZoomOnSelected();
            Lay();
            Refresh(now);
        }

        // A detection pressed (on the traces, on the CWT, or stepped to with the bar) is looked at closely: the span
        // of time shown is drawn in round it, and put back when the screen follows the newest data again.
        [SerializeField, HideInInspector] string zoomedOn;          // kept through a recompile: the span to go back to is not lost
        [SerializeField, HideInInspector] float spanWas = -1f;      // the span of time shown while following the newest data
        [SerializeField, HideInInspector] bool wasFollowing = true;
        [Tooltip("A detection pressed fills this share of the span shown.")]
        [Range(0.05f, 0.8f)] public float zoomFill = 0.25f;

        // (the live component says so on its own tick, in the editor without Play too)
        void LiveChanged() { ZoomOnSelected(); Again(); }

        // A detection selected anywhere (its box on the picture, its mark on the series, its row in the list, its
        // point on the map, or stepped to with the bar) opens its view: its detector shown, paused at its time, the
        // span drawn in round it (in whichever tab is open).
        void ZoomOnSelected()
        {
            PicmapLive live = PicmapLive.Current;
            if (live == null) return;
            if (!string.IsNullOrEmpty(live.Selected) && live.Selected != zoomedOn)
            {
                LiveTrigger t = live.store != null ? live.store.Trigger(live.Selected) : null;
                if (t != null)
                {
                    zoomedOn = live.Selected;
                    if (wasFollowing || spanWas < 0f) spanWas = live.window;
                    wasFollowing = false;
                    live.detector = t.ifo;
                    float length = (float)Math.Max(0.02, t.t1 - t.t0);
                    live.WindowTo(Mathf.Clamp(length / zoomFill, 0.25f, Mathf.Max(0.25f, live.window)));
                    live.GlideTo(t.gps);
                    return;
                }
            }
            if (live.Following)
            {
                // back on the newest data: the span it had before anything was looked at closely
                if (!wasFollowing && spanWas > 0f) live.WindowTo(spanWas);
                else if (!live.WindowMoving) spanWas = live.window;
                wasFollowing = true;
                zoomedOn = live.Selected;            // only one pressed from now on opens its view
                return;
            }
            if (wasFollowing && spanWas < 0f) spanWas = live.window;
            wasFollowing = false;
        }

        // what the panel shows, as things are now
        void Refresh(float now)
        {
            if (screen == null) return;
            bar.Refresh();
            if (now < nextStatus) return;
            nextStatus = now + 0.25f;
            PicmapLive live = PicmapLive.Current;
            string waiting = live == null ? "no live source" : double.IsNaN(live.store != null ? live.store.Newest : double.NaN) ? "waiting for data" : "";
            mainNote.text = waiting;
            FillCard(live);
            GlyphsAgain();
            if (liveButton != null && live != null)
            {
                string state = LiveState(live);
                string wanted = state == "off" ? "OFF" : state == "behind" ? "GO LIVE" : state == "replay" ? "REPLAY" : state == "silent" ? "NO DATA" : "LIVE";
                if (state != liveFor || liveButton.text != wanted)
                {
                    liveFor = state;
                    liveButton.text = wanted;
                    liveButton.EnableInClassList("behind", state == "behind");
                    liveButton.EnableInClassList("replay", state == "replay");
                    liveButton.EnableInClassList("live", state == "live");
                    liveButton.EnableInClassList("silent", state == "silent");
                }
            }
            if (clock != null)
            {
                string text = ClockText(live);
                if (text != clockFor) { clockFor = text; clock.text = text; }
            }
        }

        const float LiveW = 84f;
        UIE.Button liveButton, outreach;
        bool turning;                                // OUTREACH on: the map turns by itself
        const float OutreachW = 96f;
        string liveFor;

        /// <summary>What the live button says: "live" (following a live stream), "replay" (following a replayed
        /// one), "behind" (held at an earlier time, or playing through it), "silent" (following, but nothing has come for
        /// PicmapLive.SilentAfter seconds: the source stopped), "off" (not connected, or not running without Play).</summary>
        public static string LiveState(PicmapLive live)
        {
            if (!live.Running || live.State != LiveRedis.State.Open) return "off";
            if (!live.Following) return "behind";
            if (live.Silent) return "silent";
            return live.Mode == "replay" || live.Mode == "archive" ? "replay" : "live";
        }

        // A switch shown by a drawing in place of its name (the name stays in its hint): drawn in the switch's own
        // ink, so it dims and lights with it.
        readonly List<(UIE.Button button, UIE.VisualElement glyph, Color drawn)> glyphs = new List<(UIE.Button, UIE.VisualElement, Color)>();

        void Glyph(UIE.Button b, Action<UIE.Painter2D, Rect> draw)
        {
            b.text = "";
            b.style.paddingLeft = b.style.paddingRight = 10;
            b.style.justifyContent = UIE.Justify.Center; b.style.alignItems = UIE.Align.Center;      // (the drawing in the switch's middle)
            var g = new UIE.VisualElement { pickingMode = UIE.PickingMode.Ignore };
            g.style.width = 20; g.style.height = 20; g.style.alignSelf = UIE.Align.Center;
            g.generateVisualContent += ctx =>
            {
                var p = ctx.painter2D;
                Color ink = b.resolvedStyle.color;
                p.strokeColor = ink; p.fillColor = ink; p.lineWidth = 1.6f; p.lineCap = UIE.LineCap.Round; p.lineJoin = UIE.LineJoin.Round;
                draw(p, g.contentRect);
            };
            b.Add(g);
            glyphs.Add((b, g, default));
        }

        // (a switch turned on or off changes its ink: its drawing is made again)
        void GlyphsAgain()
        {
            for (int i = 0; i < glyphs.Count; i++)
            {
                Color now = glyphs[i].button.resolvedStyle.color;
                if (now == glyphs[i].drawn) continue;
                glyphs[i] = (glyphs[i].button, glyphs[i].glyph, now);
                glyphs[i].glyph.MarkDirtyRepaint();
            }
        }

        UIE.Button clock;
        string clockFor;
        [Header("Clock")]
        [Tooltip("The time zones the clock shows beside UTC, one at a time (IANA names: Asia/Tokyo, America/Los_Angeles, Europe/Rome). Pressing the clock goes to the next, then to GPS. Empty: the computer's own zone.")]
        public List<string> timeZones = new List<string>();
        [Tooltip("Which of them the clock shows now (after the last: GPS seconds).")]
        [Min(0)] public int clockShows;

        const double GpsToUnix = 315964800.0, LeapSeconds = 18.0;      // GPS began 1980-01-06; 18 leap seconds since (2017 on)

        /// <summary>The clock's text for the time at the cursor: UTC and one zone, or GPS seconds.</summary>
        public string ClockText(PicmapLive live)
        {
            if (live == null || live.store == null) return "";
            double gps = double.IsNaN(live.Cursor) ? live.store.Newest : live.Cursor;
            if (double.IsNaN(gps)) return "";
            int zones = Mathf.Max(1, timeZones != null ? timeZones.Count : 0);
            int shows = ((clockShows % (zones + 1)) + (zones + 1)) % (zones + 1);
            if (shows == zones) return "GPS " + gps.ToString("0", Inv);
            DateTime utc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(gps + GpsToUnix - LeapSeconds);
            string id = timeZones != null && shows < timeZones.Count ? (timeZones[shows] ?? "").Trim() : "";
            TimeZoneInfo zone = TimeZoneInfo.Local;
            string name = "local";
            if (id.Length > 0)
            {
                try { zone = TimeZoneInfo.FindSystemTimeZoneById(id); name = id.Substring(id.LastIndexOf('/') + 1).Replace('_', ' '); }
                catch (Exception) { name = id + "?"; }
            }
            DateTime there = TimeZoneInfo.ConvertTimeFromUtc(utc, zone);
            TimeSpan off = zone.GetUtcOffset(utc);
            string offset = "UTC" + (off < TimeSpan.Zero ? "-" : "+") + Math.Abs(off.Hours) + (off.Minutes != 0 ? ":" + Math.Abs(off.Minutes).ToString("00") : "");
            string day = there.Date != utc.Date ? there.ToString("MMM d ", Inv) : "";
            return utc.ToString("yyyy-MM-dd  HH:mm:ss", Inv) + " UTC   ·   " + day + there.ToString("HH:mm:ss", Inv) + " " + name + " (" + offset + ")";
        }

        static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        // the detection held (else the newest): its class, how sure, and the few things that say why
        void FillCard(PicmapLive live)
        {
            LiveTrigger t = null;
            if (live != null && live.store != null)
            {
                if (!string.IsNullOrEmpty(live.Selected)) t = live.store.Trigger(live.Selected);
                if (t != null && live.Hides(t.ifo, hiddenIfos)) t = null;          // held, but its detector left out since
                if (t == null && !double.IsNaN(live.Cursor))
                {
                    // none held: the one of the detector shown nearest the cursor, within the span shown
                    double best = live.window;
                    foreach (LiveTrigger c in live.store.Triggers)
                    {
                        double d = Math.Abs(c.gps - live.Cursor);
                        if (c.Seen(live.detector) && d < best && !live.Hides(c.ifo, hiddenIfos)) { best = d; t = c; }
                    }
                }
            }
            string key = t == null ? "" : t.id + "/" + t.cls + "/" + t.p.ToString("0.00", Inv) + "/" + t.userLabel + "/" + t.coinc.Count + "/" + live.TablesVersion      // (a detector renamed in the table)
                                          + "/" + t.placedAmong + "/" + t.placedVotes + "/" + t.placedOf + "/" + t.placedRight;                                         // (scored again: another map, a refit)
            if (key == cardFor) return;
            cardFor = key;
            cardRows.Clear();
            cardRows.style.display = UIE.DisplayStyle.None;
            cardShown = true;
            if (t == null)
            {
                cardClass.text = "";
                cardSub.text = "";
                cardSwatch.style.display = UIE.DisplayStyle.None;
                return;
            }
            // the chosen detection's name, large; beside it where it was seen and how sure
            cardClass.text = t.Label;
            cardSwatch.style.display = UIE.DisplayStyle.Flex;
            cardSwatch.style.backgroundColor = live.ColourOf(t);
            string also = live.store.Also(t);
            // in the order it gives way to a narrow card (the line ends in an ellipsis): where it was seen and how sure,
            // where it landed on the map (the class most of its nearest reference glitches have, named when it is not the
            // title's, and whether that is its own), its place in a train of blips, the truth when it is not the title,
            // and last the GravitySpy id
            string among = t.placedRight.HasValue && !LiveTrigger.SameClass(t.placedAmong, t.Label) ? ": among " + t.placedAmong.Replace('_', ' ') : "";
            cardSub.text = live.DetectorNames(t.ifo) + (also.Length > 0 ? " + " + live.DetectorNames(also) : "") + "  ·  " + Mathf.RoundToInt((float)t.p * 100f) + " %"
                         + (t.placedRight.HasValue ? "  ·  placed " + (t.placedRight.Value ? "right" : "wrong") + among + " " + t.placedVotes + "/" + t.placedOf : "")
                         + (t.train != null ? "  ·  blip " + (t.train.blips.IndexOf(t) + 1) + " of " + t.train.Words : "")
                         + (!string.IsNullOrEmpty(t.truth) && !LiveTrigger.SameClass(t.truth, t.Label) ? "  ·  truth: " + t.truth.Replace('_', ' ') + " (labelled otherwise)" : "")
                         + "  ·  " + t.GravitySpyId;
            cardNote.text = "";
        }

        void CardRow(string name, string value)
        {
            var row = new UIE.VisualElement { pickingMode = UIE.PickingMode.Ignore };
            row.AddToClassList("card-row");
            var n = new UIE.Label(name) { pickingMode = UIE.PickingMode.Ignore };
            n.AddToClassList("card-name");
            var v = new UIE.Label(value) { pickingMode = UIE.PickingMode.Ignore };
            v.AddToClassList("card-value");
            row.Add(n); row.Add(v);
            cardRows.Add(row);
        }

        // -- the mouse ---------------------------------------------------------------------------------------------
        void OnGUI()
        {
            if (canvasObject == null) return;
            Event e = Event.current;
            if (e.type == EventType.Layout && !Application.isPlaying) Lay();
#if UNITY_EDITOR
            guiScale = Scale; guiSize = new Vector2(Screen.width / guiScale, Screen.height / guiScale);
#endif
            float S = Scale;
            PicmapViewer v = PicmapViewer.Showing;
            Matrix4x4 matrixWas = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(S, S, 1f));
            try
            {
                // without Play the panel is handed the Game view's mouse here (in Play its own event system does it)
                if (fed.Count > 0 && v != null && e.type == EventType.Repaint)
                {
                    // events fed for a test: each one handled as the Game view's own would be
                    while (fed.Count > 0) { Event f = fed.Dequeue(); Event.current = f; if (!TimeMouse(f)) MapMouse(v); }
                    Event.current = e;
                }
                if (Dividers(e, Screen.width / S, Screen.height / S)) return;
                if (!Application.isPlaying && Pass(e, S)) return;
                if (!Application.isPlaying && TimeMouse(e)) return;
                MapMouse(v);
            }
            finally { GUI.matrix = matrixWas; }
        }

        bool Dividers(Event e, float W, float H)
        {
#if UNITY_EDITOR
            // over a handle the pointer says what a drag there does (the handles themselves are the kit's)
            if (!mapOnly)
            {
                UnityEditor.EditorGUIUtility.AddCursorRect(new Rect((mainIn ? mainRect.xMax : Mathf.Max(0f, Margin - Gap)) - 3f, mainRect.y, Gap + 6f, mainRect.height), UnityEditor.MouseCursor.ResizeHorizontal);
                UnityEditor.EditorGUIUtility.AddCursorRect(new Rect(mapRect.x, mapRect.y - Gap - 3f, mapRect.width, Gap + 6f), UnityEditor.MouseCursor.ResizeVertical);
            }
#endif
            return false;
        }

        // Without Play no event system hands the time panels the mouse: it is handed to them here (a press, a drag,
        // a release, the wheel, the pointer over them), in each one's own units.
        PicmapLiveCanvasPanel pressedPanel;
        Rect pressedRect;

        bool TimeMouse(Event e)
        {
            EventType t = e.type;
            if (t != EventType.MouseDown && t != EventType.MouseUp && t != EventType.MouseDrag && t != EventType.MouseMove && t != EventType.ScrollWheel) return false;
            if (PicmapLive.Current == null) return false;
            Rect main = Inset(mainRect, FrameIn), lr = Inset(listRect, FrameIn), tl = Inset(timelineRect, FrameIn);
            if (pressedPanel != null && (t == EventType.MouseDrag || t == EventType.MouseUp))
            {
                pressedPanel.Press(t == EventType.MouseUp ? LivePointer.Up : LivePointer.Drag, e.mousePosition - pressedRect.position, e.button);
                if (t == EventType.MouseUp) pressedPanel = null;
                e.Use(); lastAgain = 0; Again();
                return true;
            }
            PicmapLiveCanvasPanel panel = null; Rect r = default;
            if (!OverPanel(e.mousePosition))
            {
                if (mainIn && main.Contains(e.mousePosition)) { panel = pane != 1 ? (PicmapLiveCanvasPanel)tracesPanel : referencePanel; r = main; }
                else if (listIn && lr.Contains(e.mousePosition)) { panel = listPart; r = lr; }
                else if (mainIn && tl.Contains(e.mousePosition)) { panel = timelinePart; r = tl; }
                else if (spectrum && MapRoom.Contains(e.mousePosition)) { panel = spectrumPart; r = MapRoom; }
            }
            if (tracesPanel != null && panel != tracesPanel) tracesPanel.Hover(null);
            if (referencePanel != null && panel != referencePanel) referencePanel.Hover(null);
            if (listPart != null && panel != listPart) listPart.Hover(null);
            if (timelinePart != null && panel != timelinePart) timelinePart.Hover(null);
            if (spectrumPart != null && panel != spectrumPart) spectrumPart.Hover(null);
            if (panel == null) return false;
            Vector2 p = e.mousePosition - r.position;
            if (t == EventType.MouseDown) { pressedPanel = panel; pressedRect = r; panel.Press(LivePointer.Down, p, e.button); }
            else if (t == EventType.ScrollWheel) panel.Wheel(p, e.delta);
            else panel.Hover(p);
            if (t != EventType.MouseMove) e.Use();
            lastAgain = 0; Again();
            return true;
        }

        // the panel's part under a point (the interface's units), none: the map or a time panel is there
        bool OverPanel(Vector2 at)
        {
            var root = doc != null ? doc.rootVisualElement : null;
            if (root == null || root.panel == null) return false;
            var picked = root.panel.Pick(at);
            return picked != null && picked != root && picked != screen;
        }

        bool Pass(Event e, float S)
        {
            EventType t = e.type;
            if (t != EventType.MouseDown && t != EventType.MouseUp && t != EventType.MouseDrag && t != EventType.MouseMove && t != EventType.ScrollWheel) return false;
            var root = doc != null ? doc.rootVisualElement : null;
            if (root == null || root.panel == null) return false;
            Vector2 at = e.mousePosition;      // (the interface's units: GUI.matrix is scaled)
            bool over = OverPanel(at);
            if (!held && !over) return false;
            var copy = new Event(e) { mousePosition = at };
            UIE.EventBase evt;
            switch (t)
            {
                case EventType.MouseDown: evt = UIE.PointerDownEvent.GetPooled(copy); break;
                case EventType.MouseUp: evt = UIE.PointerUpEvent.GetPooled(copy); break;
                case EventType.ScrollWheel: evt = UIE.WheelEvent.GetPooled(copy); break;
                default: evt = UIE.PointerMoveEvent.GetPooled(copy); break;
            }
            using (evt) root.panel.visualTree.SendEvent(evt);
            if (t == EventType.MouseDown) held = true;
            else if (t == EventType.MouseUp) held = false;
            Passed++;
            e.Use();
            lastAgain = 0;
            Again();
            return true;
        }

        // the map under everything: the wheel zooms about the pointer, a drag moves a flat map and turns a 3-D one
        // (the right button, or Option: moves), a press let go where it began holds the item there
        // The map under the pointer is the viewer's own: the same mouse as in its own view (the wheel zooms about
        // the pointer; a drag turns it, Option or another button slides it, a flat map slides; a click holds an
        // item, a double click goes to it; Shift + drag selects a rectangle; the lasso and rectangle tools select).
        void MapMouse(PicmapViewer v)
        {
            if (v == null || spectrum) return;          // (the spectra stand in the map's place: nothing of the map is pressed)
            Event e = Event.current;
            // a press over the panel's own parts (the map's buttons) is not the map's
            if ((e.type == EventType.MouseDown || e.type == EventType.ScrollWheel) && OverPanel(e.mousePosition)) return;
            bool mouse = e.isMouse || e.type == EventType.ScrollWheel;
            v.MapEventsIn(MapRoom, true, Line);
            if (mouse && e.type == EventType.Used) { MapMoves++; lastAgain = 0; Again(); }
        }

        // A line of the outline being drawn on the map (the lasso, the rectangle), drawn straight in screen pixels:
        // a thin quad from a to b (the interface's units), whatever the interface's size.
        static Material lineMaterial;

        void Line(Vector2 a, Vector2 b, Color colour)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (lineMaterial == null)
            {
                Shader plain = Shader.Find("Hidden/Internal-Colored");
                if (plain == null) return;
                lineMaterial = new Material(plain) { hideFlags = HideFlags.HideAndDontSave };
                lineMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                lineMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                lineMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                lineMaterial.SetInt("_ZWrite", 0);
                lineMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
            }
            float S = Scale;
            Vector2 p = a * S, q = b * S, d = q - p;
            if (d.sqrMagnitude < 0.01f) return;
            Vector2 side = new Vector2(-d.y, d.x).normalized * Mathf.Max(1f, S);       // two units wide
            lineMaterial.SetPass(0);
            GL.PushMatrix();
            GL.LoadPixelMatrix(0f, Screen.width, Screen.height, 0f);
            GL.Begin(GL.QUADS);
            GL.Color(colour);
            GL.Vertex3(p.x - side.x, p.y - side.y, 0f); GL.Vertex3(p.x + side.x, p.y + side.y, 0f);
            GL.Vertex3(q.x + side.x, q.y + side.y, 0f); GL.Vertex3(q.x - side.x, q.y - side.y, 0f);
            GL.End();
            GL.PopMatrix();
        }

        readonly Queue<Event> fed = new Queue<Event>();

        /// <summary>Mouse events given to the map as if the Game view had sent them, at the next drawing pass (for
        /// tests: positions in the interface's units).</summary>
        public void Feed(Event e) { fed.Enqueue(e); lastAgain = 0; Again(); }

        /// <summary>Where the map is drawn, in the interface's units (for tests).</summary>
        public Rect MapArea { get { return MapRoom; } }

        /// <summary>How many of the mouse's events the map took (for tests).</summary>
        public int MapMoves { get; private set; }

        double lastAgain;

        // something changed: the Game view is drawn again (in the editor, without Play, nothing else asks for it)
        void Again()
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                // at most thirty times a second: the viewer says "changed" every frame while something moves
                double now = UnityEditor.EditorApplication.timeSinceStartup;
                if (now - lastAgain < 0.033) return;
                lastAgain = now;
                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            }
#endif
        }

        /// <summary>The UI Toolkit panel's root (for tests).</summary>
        public UIE.VisualElement Root { get { return doc != null ? doc.rootVisualElement : null; } }
    }
}
