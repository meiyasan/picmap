using System.Collections.Generic;
using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;
using UnityEngine.UIElements;

namespace RootView.EditorTools
{
    /// <summary>
    /// The event player, in the Scene view: what a film player's bar is to a film. Back to the event
    /// before, a step back, play or pause, a step on, on to the next event; the clock to drag, with
    /// the time in nanoseconds; how fast; whether it goes round again or on to the next event; and
    /// how much of each track is kept behind its particle.
    ///
    /// It plays what the Events window made (or, later, what a file holds): tracks grow as their
    /// particles travel, hits flare as they happen, plots fill. Everything here is the one
    /// <see cref="EventPlayer"/>, so the Events window, the Detector view's Event line and this bar
    /// always agree.
    /// </summary>
    // Opened from the ROOT band (RootBand): no longer an overlay of its own.
    public sealed class EventPlayerOverlay : Overlay
    {
        /// <summary>The bar's widest, in points: the clock row fills it, the other rows wrap within it.</summary>
        public const float WidestPx = 520f;

        public override VisualElement CreatePanelContent()
        {
            var root = new VisualElement();
            // Narrow enough for a Scene view of ordinary size; the rows below wrap rather than run off its edge.
            // (680 took a third of a 2,000-pixel view, opened from the toolbar: "why so large".)
            root.style.minWidth = 300;
            root.style.maxWidth = WidestPx;
            // Never wider than the view it is in: collapsed into the toolbar, the bar opens as a popup
            // anchored at its icon, and one wider than the room beside the icon ran off the view's edge
            // where nothing of it could be grabbed. The rows wrap to the width they get.
            root.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                if (containerWindow == null) return;
                float fit = Mathf.Clamp(containerWindow.position.width - 60f, 320f, WidestPx);
                if (Mathf.Abs(root.resolvedStyle.maxWidth.value - fit) > 0.5f) root.style.maxWidth = fit;
            });
            root.style.paddingLeft = root.style.paddingRight = 6;
            root.style.paddingTop = root.style.paddingBottom = 4;

            var nothing = new Label("No event yet: read an event file or fire the particle gun (Window > ROOT > Viewer, Physics).") { style = { opacity = 0.7f, whiteSpace = WhiteSpace.Normal } };
            root.Add(nothing);
            var controls = new VisualElement();
            root.Add(controls);

            // ---- the buttons, the clock, the time ----
            var top = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            Button Small(string text, string tooltip, System.Action clicked, float width = 26)
            {
                var button = new Button(() =>
                {
                    clicked();
                    SceneView.RepaintAll();
                }) { text = text, tooltip = tooltip };
                button.style.width = width;
                button.style.marginLeft = button.style.marginRight = 1;
                button.style.paddingLeft = button.style.paddingRight = 0;
                return button;
            }
            Button previous = Small("|◀", "The event before", () => EventPlayer.Previous(), 30);
            Button back = Small("◀", "A step back: a fiftieth of the event", () => EventPlayer.Step(-0.02));
            Button play = Small("Play", "Play, or pause", () =>
            {
                if (EventPlayer.Playing) EventTools.Pause();
                else EventTools.Play();
            }, 52);
            Button forward = Small("▶", "A step on: a fiftieth of the event", () => EventPlayer.Step(0.02));
            Button next = Small("▶|", "The event after", () => EventPlayer.Next(), 30);
            foreach (Button button in new[] { previous, back, play, forward, next }) top.Add(button);

            var clock = new Slider(0f, 1f) { tooltip = "Where the clock is in the event. Drag to scrub: tracks, hits and plots follow, forwards and back." };
            clock.style.flexGrow = 1;
            clock.style.minWidth = 120;
            clock.style.marginLeft = 8;
            clock.RegisterValueChangedCallback(e =>
            {
                EventPlayer.Pause();
                EventPlayer.SeekProgress(e.newValue); // even along the slider at the pace set
                SceneView.RepaintAll();
            });
            top.Add(clock);
            var time = new Label { style = { minWidth = 96, unityTextAlign = TextAnchor.MiddleRight } };
            top.Add(time);
            controls.Add(top);

            // ---- which event, how fast, what happens at the end, the tail ----
            // Which event, on a line of its own: what it is, and where it came from.
            var which = new Label { style = { opacity = 0.8f, overflow = Overflow.Hidden, whiteSpace = WhiteSpace.Normal, marginTop = 2 } };
            controls.Add(which);
            // A row beginning with its word, as in the other overlays (Camera, Display, Physics, Detector).
            // The word in a column of its own; what follows wraps within the room to its right, so a
            // second line starts under the first control, not under the word.
            var rowContents = new List<VisualElement>();
            VisualElement Row(string word, string tip)
            {
                var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.FlexStart, marginTop = 2 } };
                row.Add(new Label(word) { tooltip = tip, style = { opacity = 0.75f, width = 64, flexShrink = 0, minHeight = 22, unityTextAlign = TextAnchor.MiddleLeft } });
                var content = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, alignItems = Align.Center, flexGrow = 1, flexShrink = 1 } };
                row.Add(content);
                controls.Add(row);
                rowContents.Add(content);
                return content;
            }
            // Spacing on the right of every control, none on its left: whichever starts a wrapped line
            // lines up with the first of the line above. (Applied once the rows are built.)
            void EvenSpacing()
            {
                foreach (VisualElement content in rowContents)
                    foreach (VisualElement child in content.Children())
                    {
                        child.style.marginLeft = 0;
                        child.style.marginRight = 8;
                        child.style.marginTop = 1;
                        child.style.marginBottom = 1;
                    }
            }

            // ---- how it plays ----
            VisualElement playRow = Row("Play", "How the event plays: how fast, what happens at its end, how the clock paces it.");
            // at the end: stop, play it again, or the next — one choice
            var atEnd = new DropdownField(new System.Collections.Generic.List<string>(EventPlayer.EndActionNames), (int)EventPlayer.AtTheEnd)
            {
                tooltip = "At the end of the event: stop there, play it again, or go on to the next (after the last, the first).",
                style = { marginLeft = 6 },
            };
            atEnd.RegisterValueChangedCallback(e =>
            {
                int at = System.Array.IndexOf(EventPlayer.EndActionNames, e.newValue);
                if (at >= 0) EventPlayer.AtTheEnd = (EventPlayer.EndAction)at;
            });
            playRow.Add(new Label("At the end") { style = { marginLeft = 6, unityTextAlign = TextAnchor.MiddleLeft } });
            playRow.Add(atEnd);
            var keepTime = new Toggle { text = "Keep time", tooltip = "Going to the event before or after keeps the time the clock is at, so that events are compared at the same moment. Off: each starts at its beginning. (Playing one after another always starts each at its beginning.)", style = { marginLeft = 6 } };
            keepTime.RegisterValueChangedCallback(e => EventPlayer.KeepTime = e.newValue);
            playRow.Add(keepTime);
            // The slow-down, in steps of ten: the coarse factor; the slider is the fine one.
            const string slowTip = "Slow-down: how long one nanosecond of the event takes to play at 1×, in steps of ten. Every event plays in proportion to its own length; the speed slider is the fine adjustment.";
            var slowDowns = new List<string>();
            foreach (double perNs in EventPlayer.SlowDownsPerNs) slowDowns.Add(EventPlayer.SlowDownText(perNs));
            var slow = new DropdownField(slowDowns, EventPlayer.SlowDownIndex) { tooltip = slowTip };
            slow.style.width = 104;
            slow.style.marginLeft = 8;
            slow.RegisterValueChangedCallback(e =>
            {
                int at = slowDowns.IndexOf(e.newValue);
                if (at >= 0) EventPlayer.SecondsPerNanosecond = EventPlayer.SlowDownsPerNs[at];
            });
            playRow.Add(slow);
            // The whole event: the clock at its end, paused. (A "Whole" switch drew tracks whole
            // whatever the clock said, and so overrode the player; this goes to the same picture and
            // leaves the player in charge.)
            var whole = new Button(() =>
            {
                EventPlayer.End();
                SceneView.RepaintAll();
            }) { text = "End", tooltip = "To the end of the event, paused: every track whole, every hit shown. Play goes on from there.", style = { marginLeft = 8 } };
            playRow.Add(whole);

            // What is drawn (stages, tracks, hits, field, outreach) is the Display overlay's; the filter and Fire, Physics'.

            EvenSpacing();

            // Kept in step with the player: it is also driven from the Events window, the Detector
            // view's Event line, and by itself while playing.
            root.schedule.Execute(() =>
            {
                if (containerWindow != null)
                {
                    float fit = Mathf.Clamp(containerWindow.position.width - 40f, 300f, WidestPx);
                    if (Mathf.Abs(root.resolvedStyle.maxWidth.value - fit) > 0.5f) root.style.maxWidth = fit;
                }
                Physics.Event current = EventQueue.Current;
                int kept = EventPlayer.Events.Count;
                bool any = kept > 0 && !current.IsEmpty;
                nothing.style.display = any ? DisplayStyle.None : DisplayStyle.Flex;
                controls.style.display = any ? DisplayStyle.Flex : DisplayStyle.None;
                if (!any) return;
                double span = current.TimeMax - current.TimeMin;
                bool playable = span > 0;
                play.text = EventPlayer.Playing ? "Pause" : "Play";
                play.SetEnabled(playable);
                back.SetEnabled(playable);
                forward.SetEnabled(playable);
                previous.SetEnabled(kept > 1);
                next.SetEnabled(kept > 1);
                clock.SetEnabled(playable);
                clock.SetValueWithoutNotify((float)EventPlayer.Progress);
                // The time since the event began, and how long it lasts: the same reading whichever event is shown.
                time.text = $"{EventQueue.Clock - current.TimeMin:F1} / {span:F1} ns";
                which.text = (EventPlayer.Index >= 0 ? $"{EventPlayer.Index + 1} of {kept}:  " : $"none of {kept}:  ") + EventPlayer.Describe(current);
                slow.SetValueWithoutNotify(slowDowns[EventPlayer.SlowDownIndex]);
                atEnd.SetValueWithoutNotify(EventPlayer.EndActionNames[(int)EventPlayer.AtTheEnd]);
                keepTime.SetValueWithoutNotify(EventPlayer.KeepTime);
                clock.tooltip = "Where the clock is in the event. Drag to scrub: tracks, hits and plots follow, forwards and back.";
            }).Every(50);
            return root;
        }
    }
}
