using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Picmap
{
    // The interface. Immediate-mode, so it needs no scene, prefab, font or input set-up.
    // Anything that changes the data goes through `deferred` and runs in Update, between
    // two passes of OnGUI, never in the middle of one.
    public partial class PicmapViewer
    {
        const float LeftW = 300f, RightW = 400f;
        [NonSerialized] GUIStyle panel, title, small, big, center, wrap, tiny, strong, note;
        [NonSerialized] GUIStyle tipText, tipBold, tipCenter, tipTitle, tipRight, tipLeft, tipSmall, tipButton, drop, dropItem, dropBox;
        Texture2D white, dark;
        Material lineMat;
        Vector2 scrollLeft, scrollRight, scrollHome, scrollLegend;
        string search = "";
        int tab, page;
        bool dragging;
        int dragButton;
        Vector2 dragFrom;
        float dragMoved;

        void Textures()
        {
            if (white != null && dark != null) return;
            white = new Texture2D(1, 1); white.SetPixel(0, 0, Color.white); white.Apply();
            dark = new Texture2D(1, 1); dark.SetPixel(0, 0, Color.black); dark.Apply();      // black is black in every colour space and every view
            white.hideFlags = HideFlags.HideAndDontSave;
            dark.hideFlags = HideFlags.HideAndDontSave;
        }

        // Styles of their own, so the card and the axes read the same in the Game view and in a Scene view.
        void TipStyles()
        {
            if (tipText != null) return;
            tipText = new GUIStyle { fontSize = 11, clipping = TextClipping.Clip };
            tipText.normal.textColor = new Color(0.82f, 0.85f, 0.9f);
            tipBold = new GUIStyle(tipText) { fontStyle = FontStyle.Bold };
            tipBold.normal.textColor = Color.white;
            tipCenter = new GUIStyle(tipText) { alignment = TextAnchor.MiddleCenter, fontSize = 10, clipping = TextClipping.Overflow };
            tipCenter.normal.textColor = new Color(0.62f, 0.66f, 0.72f);
            tipTitle = new GUIStyle(tipCenter) { fontSize = 11, fontStyle = FontStyle.Bold };
            tipTitle.normal.textColor = new Color(0.85f, 0.88f, 0.93f);
            tipRight = new GUIStyle(tipCenter) { alignment = TextAnchor.MiddleRight };
            tipLeft = new GUIStyle(tipCenter) { alignment = TextAnchor.MiddleLeft };
            tipSmall = new GUIStyle(tipText) { fontSize = 9 };
            tipSmall.normal.textColor = new Color(0.62f, 0.66f, 0.72f);
            tipButton = new GUIStyle(tipText) { alignment = TextAnchor.MiddleCenter };
            tipButton.normal.background = white;
            tipButton.normal.textColor = new Color(0.07f, 0.08f, 0.11f);
        }

        /// <summary>A tick's value, level; an axis' name, turned to run along its axis as it is seen (the name of
        /// an upright axis reads upwards), and never upside down.</summary>
        void AxisText(Vector2 g, Vector2 further, PicmapAxes.Text t)
        {
            Rect r = new Rect(g.x - 90f, g.y - 9f, 180f, 18f);
            if (!t.title) { GUI.Label(r, t.text, tipCenter); return; }
            Vector2 d = further - g;
            float angle = d.sqrMagnitude < 1e-6f ? 0f : Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
            if (angle >= 90f) angle -= 180f;
            else if (angle < -90f) angle += 180f;
            Matrix4x4 was = GUI.matrix;
            GUIUtility.RotateAroundPivot(angle, was.MultiplyPoint3x4(g));    // the pivot as the screen has it: after the interface's scale
            GUI.Label(r, t.text, tipTitle);
            GUI.matrix = was;
        }

        /// <summary>Item i's value of field f, as text; "(none)" where it has no class.</summary>
        string ValueOf(int f, int i)
        {
            PicField field = ds.fields[f];
            if (field.type != "category") return num[f] != null && i < num[f].Length ? num[f][i].ToString("0.####") : "";
            if (cat[f] == null || i >= cat[f].Length) return "";
            int c = cat[f][i];
            return c >= 0 && c < field.categories.Length ? field.categories[c] : "(none)";
        }

        struct Name
        {
            public Vector3 at;       // the middle of the group, in the map's own space
            public float spread;     // how far its items lie from that middle, typically
            public string text;
            public Color colour;
        }

        readonly List<Name> nameList = new List<Name>();
        readonly List<Rect> platesPlaced = new List<Rect>();
        readonly List<Vector2> nameAnchors = new List<Vector2>();
        readonly List<float> nameRadii = new List<float>();

        // where each name stands, per view: its goal (from its group's middle, in pixels) and where it is on its way
        // there. A name keeps its place while that place stays free, so turning the map does not make names jump
        // from side to side; when it has to move, it slides.
        class NamePlace { public Vector2 goal, now; public float seen; }
        readonly Dictionary<string, NamePlace> namePlaces = new Dictionary<string, NamePlace>();
        readonly List<int> nameOrder = new List<int>();
        float namesDrawnAt;
        /// <summary>Until when names are still sliding to a new place (the views are drawn again till then).</summary>
        public float NamesSlideUntil { get; private set; }

        /// <summary>The names on the map: the clusters' tags when the map has been tagged, else each class. A name
        /// stands beside its group, not on it, with a line to the group's middle: outwards from the middle of the
        /// map to start with, then wherever it covers neither another name nor another group's middle.
        /// `place` gives where a position of the map is in the view being drawn.
        /// `into`: drawn into that list (a map panel's) rather than on the interface being drawn.</summary>
        void MapNames(Func<Vector3, Vector2> place, Rect within, PicmapDraw into = null)
        {
            if (!names || NoPlaneOn || InsideHidden) return;      // no points (no plane on, nothing inside the cube): no names
            if (into == null && Event.current.type != EventType.Repaint) return;
            if (into == null) { TipStyles(); Textures(); }
            nameList.Clear();
            if (TagsShown)
            {
                foreach (Tag t in tags) nameList.Add(new Name { at = t.at, spread = t.spread, text = t.text, colour = t.colour });
            }
            else
            {
                string[] nm = ColorNames();
                int[] codes = ColorCodes();
                if (codes == null || nm.Length == 0 || nm.Length > 40) return;
                Vector3[] sum = new Vector3[nm.Length];
                float[] sq = new float[nm.Length];
                int[] cnt = new int[nm.Length];
                int step = Mathf.Max(1, cur.Length / 6000);
                for (int i = 0; i < cur.Length; i += step)
                {
                    int k = codes[i];
                    if (k < 0 || k >= nm.Length || hidden[k] || !Kept(i)) continue;
                    sum[k] += cur[i];
                    sq[k] += cur[i].sqrMagnitude;
                    cnt[k]++;
                }
                for (int k = 0; k < nm.Length; k++)
                {
                    if (cnt[k] == 0) continue;
                    Vector3 mid = sum[k] / cnt[k];
                    nameList.Add(new Name { at = mid, spread = Mathf.Sqrt(Mathf.Max(0f, sq[k] / cnt[k] - mid.sqrMagnitude)), text = nm[k].Replace('_', ' '), colour = ClassColour(k) });
                }
            }
            if (nameList.Count == 0) return;

            // where each group's middle is in this view, and how wide the group looks there
            nameAnchors.Clear(); nameRadii.Clear(); platesPlaced.Clear();
            Vector2 centre = Vector2.zero;
            int seen = 0;
            foreach (Name nme in nameList)
            {
                Vector2 g = place(nme.at);
                float r = 0f;
                for (int ax = 0; ax < 3; ax++)
                {
                    Vector3 off = Vector3.zero;
                    off[ax] = nme.spread;
                    r = Mathf.Max(r, (place(nme.at + off) - g).magnitude);
                }
                nameAnchors.Add(g);
                nameRadii.Add(Mathf.Clamp(r * 1.25f, 6f, 160f));
                if (within.Contains(g)) { centre += g; seen++; }
            }
            if (seen == 0) return;
            centre /= seen;
            float clock = Time.realtimeSinceStartup;
            float dt = Mathf.Clamp(clock - namesDrawnAt, 0f, 0.1f);
            namesDrawnAt = clock;
            string view = Mathf.Round(within.width / 8f) + "x" + Mathf.Round(within.height / 8f) + ":";
            // the names that have a place already are placed first, so a new one does not push them away
            nameOrder.Clear();
            for (int k = 0; k < nameList.Count; k++) if (namePlaces.ContainsKey(view + nameList[k].text)) nameOrder.Add(k);
            for (int k = 0; k < nameList.Count; k++) if (!namePlaces.ContainsKey(view + nameList[k].text)) nameOrder.Add(k);
            foreach (int k in nameOrder)
            {
                Vector2 g = nameAnchors[k];
                if (!within.Contains(g)) continue;
                Vector2 size = into == null ? tipTitle.CalcSize(new GUIContent(nameList[k].text)) : into.Size(nameList[k].text, PicmapFont.BoldCentre);
                float w = size.x + 8f, h = 16f;
                Vector2 outward = g - centre;
                float baseAngle = outward.sqrMagnitude < 4f ? -90f : Mathf.Atan2(outward.y, outward.x) * Mathf.Rad2Deg;
                Rect best = new Rect();
                bool found = false;
                string key = view + nameList[k].text;
                NamePlace place0;
                bool had = namePlaces.TryGetValue(key, out place0) && clock - place0.seen < 1f;
                if (had)
                {
                    // the place it had, if it is still free: a little overlap is let pass, so it does not flicker on an edge
                    Rect r = new Rect(g.x + place0.goal.x - w / 2f, g.y + place0.goal.y - h / 2f, w, h);
                    Rect core = new Rect(r.x + 4f, r.y + 3f, r.width - 8f, r.height - 6f);
                    bool clear = r.xMin >= within.xMin - 4f && r.xMax <= within.xMax + 4f && r.yMin >= within.yMin - 4f && r.yMax <= within.yMax + 4f;
                    foreach (Rect other in platesPlaced) if (clear && other.Overlaps(core)) clear = false;
                    for (int o = 0; o < nameAnchors.Count && clear; o++)
                        if (o != k && core.Contains(nameAnchors[o])) clear = false;
                    // and not now much further from its group than a fresh place would be
                    if (clear && place0.goal.magnitude > nameRadii[k] + 12f + 3f * 22f + w) clear = false;
                    if (clear) { best = r; found = true; }
                }
                // nearest first: just beyond the group, outwards; then round it; then further off
                for (int ring = 0; ring < 4 && !found; ring++)
                    for (int turn = 0; turn < 12 && !found; turn++)
                    {
                        float angle = (baseAngle + (turn % 2 == 0 ? 1 : -1) * 30f * ((turn + 1) / 2)) * Mathf.Deg2Rad;
                        Vector2 dir = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                        float reach = nameRadii[k] + 12f + ring * 22f + Mathf.Abs(dir.x) * w * 0.5f + Mathf.Abs(dir.y) * h * 0.5f;
                        Vector2 c = g + dir * reach;
                        Rect r = new Rect(c.x - w / 2f, c.y - h / 2f, w, h);
                        if (r.xMin < within.xMin || r.xMax > within.xMax || r.yMin < within.yMin || r.yMax > within.yMax) continue;
                        bool clear = true;
                        foreach (Rect other in platesPlaced) if (other.Overlaps(r)) { clear = false; break; }
                        for (int o = 0; o < nameAnchors.Count && clear; o++)
                            if (o != k && new Rect(r.x - 6f, r.y - 6f, r.width + 12f, r.height + 12f).Contains(nameAnchors[o])) clear = false;
                        if (!clear) continue;
                        best = r; found = true;
                    }
                if (!found) best = new Rect(g.x - w / 2f, g.y - nameRadii[k] - 12f - h, w, h);       // no free place: above, as a last resort
                platesPlaced.Add(best);
                // where it is drawn: on its way to that place
                Vector2 goal = best.center - g;
                if (!had) { place0 = new NamePlace { goal = goal, now = goal }; namePlaces[key] = place0; }
                place0.goal = goal;
                place0.seen = clock;
                place0.now = Vector2.Lerp(place0.now, goal, 1f - Mathf.Exp(-dt * 14f));
                if ((place0.now - goal).sqrMagnitude > 0.25f) NamesSlideUntil = clock + 0.1f;
                else place0.now = goal;
                best = new Rect(g.x + place0.now.x - w / 2f, g.y + place0.now.y - h / 2f, w, h);
                // the line: from the group's middle to the nearest point of the plate
                Vector2 end = new Vector2(Mathf.Clamp(g.x, best.xMin, best.xMax), Mathf.Clamp(g.y, best.yMin, best.yMax));
                Color line = Color.Lerp(nameList[k].colour, Color.white, 0.45f);
                line.a = 0.9f;
                if (into != null) { namesInto.Add(new KeyValuePair<int, Rect>(k, best)); nameEnds.Add(new KeyValuePair<Vector2, Vector2>(g, end)); continue; }
                GuiLine(g, end, line);
                GUI.color = Color.white;
                GUI.DrawTexture(new Rect(g.x - 2f, g.y - 2f, 4f, 4f), white);
                Plate(best, nameList[k].text, nameList[k].colour);
            }
            GUI.color = Color.white;
            if (into == null) return;
            // into a list: the lines first, then each group's dot and its name's plate
            into.BeginLines(new Rect(0f, 0f, 0f, 0f));
            for (int n = 0; n < namesInto.Count; n++)
            {
                Color line = Color.Lerp(nameList[namesInto[n].Key].colour, Color.white, 0.45f);
                into.Line(nameEnds[n].Key.x, nameEnds[n].Key.y, nameEnds[n].Value.x, nameEnds[n].Value.y, new Color(line.r, line.g, line.b, 0.9f));
            }
            into.EndLines();
            for (int n = 0; n < namesInto.Count; n++)
            {
                Name nme = nameList[namesInto[n].Key];
                Vector2 g = nameEnds[n].Key;
                Rect r = namesInto[n].Value;
                into.Rect(new Rect(g.x - 2f, g.y - 2f, 4f, 4f), Color.white);
                into.Rect(r, new Color(nme.colour.r * 0.45f, nme.colour.g * 0.45f, nme.colour.b * 0.45f, 0.9f));
                into.Text(r, nme.text, PicmapFont.BoldCentre, new Color(0.85f, 0.88f, 0.93f));
            }
            namesInto.Clear();
            nameEnds.Clear();
        }

        readonly List<KeyValuePair<int, Rect>> namesInto = new List<KeyValuePair<int, Rect>>();
        readonly List<KeyValuePair<Vector2, Vector2>> nameEnds = new List<KeyValuePair<Vector2, Vector2>>();

        /// <summary>The map's names, as the Game view shows them, into `d` for a view `c` is drawing now (its
        /// target `pixels` texture pixels per unit of `d`, `w` x `h` units): beside their groups, with their lines.</summary>
        public void NamesInto(PicmapDraw d, Camera c, float pixels, float w, float h)
        {
            if (ds == null || cur == null || c == null) return;
            Quaternion rot = Rot();
            float th = c.pixelHeight;
            MapNames(q =>
            {
                Vector3 sp = c.WorldToScreenPoint(MapToWorld(rot * q));
                return sp.z > 0f ? new Vector2(sp.x / pixels, (th - sp.y) / pixels) : new Vector2(-9999f, -9999f);
            }, new Rect(8f, 6f, w - 16f, h - 12f), d);
        }

        void Plate(Rect r, string text, Color colour)
        {
            GUI.color = new Color(colour.r * 0.45f, colour.g * 0.45f, colour.b * 0.45f, 0.9f);
            GUI.DrawTexture(r, white);
            GUI.color = Color.white;
            GUI.Label(r, text, tipTitle);
        }

        /// <summary>A line one unit wide between two points of the interface, in any view: a strip, turned.</summary>
        void GuiLine(Vector2 a, Vector2 b, Color colour)
        {
            Vector2 d = b - a;
            float len = d.magnitude;
            if (len < 1f) return;
            Matrix4x4 was = GUI.matrix;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg, was.MultiplyPoint3x4(a));
            GUI.color = colour;
            GUI.DrawTexture(new Rect(a.x, a.y - 0.5f, len, 1f), white);
            GUI.matrix = was;
            GUI.color = Color.white;
        }

        /// <summary>The pointing hand, while the mouse is at `at` (in the interface being drawn): over something
        /// that a click acts on. In the editor's views; a player keeps its own cursor.</summary>
        void HandCursor(Vector2 at)
        {
#if UNITY_EDITOR
            if (Event.current.type == EventType.Repaint)
                // Over the whole view: a patch round the mouse is missed (a Scene view's own bars shift it). It is
                // asked for only while the mouse is over something to click, and the view is drawn again at every
                // move of the mouse, so it goes as soon as the mouse leaves.
                UnityEditor.EditorGUIUtility.AddCursorRect(new Rect(-10000f, -10000f, 20000f, 20000f), UnityEditor.MouseCursor.Link);
#endif
        }

        /// <summary>A small square around the item the card is about.</summary>
        void Marker(Vector2 g)
        {
            const float R = 7f;
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(g.x - R, g.y - R, 2 * R, 1), white);
            GUI.DrawTexture(new Rect(g.x - R, g.y + R, 2 * R + 1, 1), white);
            GUI.DrawTexture(new Rect(g.x - R, g.y - R, 1, 2 * R), white);
            GUI.DrawTexture(new Rect(g.x + R, g.y - R, 1, 2 * R), white);
        }

        /// <summary>The card of the item under the mouse: its picture, its number, its values, its label.</summary>
        void Tip(Vector2 mouse, int i, float W, float H)
        {
            bool pic = atlasTex != null;
            int lines = 1 + ds.fields.Length + (label != null && label[i] >= 0 ? 1 : 0);
            float w = 170f, ph = pic ? 116f : 0f, h = 8f + ph + lines * 16f + 6f;
            Rect r = new Rect(mouse.x + 18f, mouse.y + 18f, w, h);
            if (r.xMax > W) r.x = mouse.x - 18f - w;
            if (r.yMax > H) r.y = mouse.y - 18f - h;
            r.x = Mathf.Max(0f, r.x); r.y = Mathf.Max(0f, r.y);
            GUI.color = new Color(0.55f, 0.6f, 0.7f, 0.9f);
            GUI.DrawTexture(new Rect(r.x - 1, r.y - 1, r.width + 2, r.height + 2), white);
            GUI.color = Color.white;
            GUI.DrawTexture(r, dark);
            GUI.DrawTexture(r, dark);
            if (pic) DrawItem(new Rect(r.x + (w - 108f) / 2f, r.y + 6f, 108f, 108f), i);
            float y = r.y + 6f + ph;
            GUI.Label(new Rect(r.x + 8f, y, w - 16f, 16f), "item " + i, tipBold); y += 16f;
            for (int f = 0; f < ds.fields.Length; f++)
            {
                string v = ds.fields[f].type == "category"
                    ? (cat[f] != null && cat[f][i] >= 0 && cat[f][i] < ds.fields[f].categories.Length ? ds.fields[f].categories[cat[f][i]] : "(none)")
                    : (num[f] != null ? num[f][i].ToString("0.####") : "");
                GUI.Label(new Rect(r.x + 8f, y, w - 16f, 16f), ds.fields[f].Shown + ": " + v, tipText); y += 16f;
            }
            if (label != null && label[i] >= 0) GUI.Label(new Rect(r.x + 8f, y, w - 16f, 16f), "your label: " + ds.choices[label[i]], tipText);
        }

        string openDrop = "";
        bool groupsDirty;

        /// <summary>A drop-down list: a button showing the choice; pressed, the choices unfold under it.
        /// Returns the choice picked this time, or -1.</summary>
        int Dropdown(string id, string shown, IList<string> options, int current, float width)
        {
            return Dropdown(id, null, 0f, null, shown, options, current, width);
        }

        /// <summary>A dropdown with its label on its own row; its list opens below the row, the whole width (a
        /// list opened inside the caller's row went off to its right, out of the window).</summary>
        int Dropdown(string id, string label, float labelWidth, GUIStyle labelStyle, string shown, IList<string> options, int current, float width, bool groups = false)
        {
#if UNITY_EDITOR
            // in the editor's windows and overlays: the editor's own dropdown ("group/name" makes submenus)
            if (editorUI)
            {
                string[] shownOptions = new string[options.Count];
                for (int k = 0; k < options.Count; k++) shownOptions[k] = groups ? options[k] : (options[k] ?? "").Replace("/", "\u2215");
                float full2 = width + (label != null ? labelWidth + 4f : 0f);
                if (groups)
                {
                    // grouped ("group/name"): the button says the name, the menu groups them
                    if (menuPickFor == id) { int got2 = menuPick; menuPickFor = null; return got2 != current ? got2 : -1; }
                    GUILayout.BeginHorizontal(GUILayout.Width(full2));
                    if (label != null) GUILayout.Label(label, labelStyle ?? GUI.skin.label, GUILayout.Width(labelWidth));
                    string leaf = current >= 0 && current < shownOptions.Length ? shownOptions[current].Substring(shownOptions[current].LastIndexOf('/') + 1) : "";
                    Rect button = GUILayoutUtility.GetRect(new GUIContent(leaf), UnityEditor.EditorStyles.popup, GUILayout.Width(width));
                    if (UnityEditor.EditorGUI.DropdownButton(button, new GUIContent(leaf, current >= 0 && current < shownOptions.Length ? shownOptions[current].Replace("/", " / ") : ""), FocusType.Passive))
                    {
                        UnityEditor.GenericMenu menu = new UnityEditor.GenericMenu();
                        for (int k = 0; k < shownOptions.Length; k++)
                        {
                            int choice = k;
                            menu.AddItem(new GUIContent(shownOptions[k]), k == current, () => { menuPickFor = id; menuPick = choice; dirty = true; });
                        }
                        menu.DropDown(button);
                    }
                    GUILayout.EndHorizontal();
                    return -1;
                }
                float was = UnityEditor.EditorGUIUtility.labelWidth;
                UnityEditor.EditorGUIUtility.labelWidth = label != null ? labelWidth : 1f;
                int got = label != null ? UnityEditor.EditorGUILayout.Popup(label, current, shownOptions, GUILayout.Width(full2))
                                        : UnityEditor.EditorGUILayout.Popup(current, shownOptions, GUILayout.Width(full2));
                UnityEditor.EditorGUIUtility.labelWidth = was;
                return got != current ? got : -1;
            }
#endif
            int picked = -1;
            bool open = openDrop == id;
            float full = width + (label != null ? labelWidth + 4f : 0f);
            GUILayout.BeginHorizontal(GUILayout.Width(full));
            if (label != null) GUILayout.Label(label, labelStyle ?? GUI.skin.label, GUILayout.Width(labelWidth));
            if (GUILayout.Button(shown, drop, GUILayout.Width(width - 26f))) Later(() => openDrop = open ? "" : id);
            if (GUILayout.Button(open ? "^" : "v", GUILayout.Width(22f))) Later(() => openDrop = open ? "" : id);
            GUILayout.EndHorizontal();
            if (!open) return -1;
            GUILayout.BeginVertical(dropBox, GUILayout.Width(full));
            for (int k = 0; k < options.Count; k++)
            {
                GUI.color = k == current ? new Color(0.6f, 0.9f, 1f) : Color.white;
                if (GUILayout.Button(options[k], dropItem, GUILayout.Width(full - 12f))) { picked = k; Later(() => openDrop = ""); }
            }
            GUI.color = Color.white;
            GUILayout.EndVertical();
            return picked;
        }

        [NonSerialized] GUISkin ownSkin, skinWas, stylesFor;
        Texture2D flatUp, flatOver, flatDown, flatField;

        static Texture2D Flat(Color c)
        {
            Texture2D t = new Texture2D(1, 1);
            t.SetPixel(0, 0, c); t.Apply();
            t.hideFlags = HideFlags.HideAndDontSave;
            return t;
        }

        static void Paint(GUIStyle s, Texture2D up, Texture2D over, Texture2D down, Color text)
        {
            GUIStyleState[] states = { s.normal, s.hover, s.active, s.focused, s.onNormal, s.onHover, s.onActive, s.onFocused };
            Texture2D[] tex = { up, over, down, up, down, down, down, down };
            for (int k = 0; k < states.Length; k++)
            {
                states[k].background = tex[k];
                states[k].scaledBackgrounds = new Texture2D[0];      // else a dense screen brings the skin's own picture back
                states[k].textColor = text;
            }
            s.border = new RectOffset(0, 0, 0, 0);
        }

        /// <summary>Unity's default skin outside the editor is grey and bevelled: the Game view and a player get this one.</summary>
        void UseOwnSkin()
        {
            if (ownSkin == null)
            {
                flatUp = Flat(new Color(0.11f, 0.11f, 0.125f)); flatOver = Flat(new Color(0.17f, 0.18f, 0.2f));
                flatDown = Flat(new Color(0.13f, 0.32f, 0.42f)); flatField = Flat(new Color(0.06f, 0.06f, 0.07f));
                ownSkin = Instantiate(GUI.skin);
                ownSkin.hideFlags = HideFlags.HideAndDontSave;
                Color text = new Color(0.86f, 0.88f, 0.92f);
                Paint(ownSkin.button, flatUp, flatOver, flatDown, text);
                Paint(ownSkin.box, dark, dark, dark, text);
                Paint(ownSkin.textField, flatField, flatField, flatField, text);
                ownSkin.label.normal.textColor = text;
                ownSkin.toggle.normal.textColor = text; ownSkin.toggle.onNormal.textColor = text;
                ownSkin.toggle.hover.textColor = Color.white; ownSkin.toggle.onHover.textColor = Color.white;
                ownSkin.button.padding = new RectOffset(6, 6, 4, 4);
                ownSkin.button.margin = new RectOffset(2, 2, 2, 2);
                panel = null;                                    // the styles are made again, from this skin
            }
            GUI.skin = ownSkin;
        }

        void Styles()
        {
            Textures();
            TipStyles();
            if (panel != null && stylesFor == GUI.skin) return;      // the editor's windows and the Game view have different skins
            stylesFor = GUI.skin;
            panel = new GUIStyle(GUI.skin.box);
            panel.normal.background = dark;
            panel.normal.scaledBackgrounds = new Texture2D[0];
            panel.padding = new RectOffset(10, 10, 10, 10);
            title = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold, wordWrap = true };
            small = new GUIStyle(GUI.skin.label) { fontSize = 11, wordWrap = true };
            small.normal.textColor = new Color(0.72f, 0.75f, 0.8f);
            big = new GUIStyle(GUI.skin.label) { fontSize = 26, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = true };
            center = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 12 };
            wrap = new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 14, alignment = TextAnchor.UpperCenter };
            tiny = new GUIStyle(GUI.skin.label) { fontSize = 10, alignment = TextAnchor.MiddleCenter };
            strong = new GUIStyle(small) { fontSize = 12, fontStyle = FontStyle.Bold };
            strong.normal.textColor = new Color(0.9f, 0.92f, 0.96f);
            note = new GUIStyle(small) { fontSize = 10, padding = new RectOffset(12, 2, 0, 3) };
            note.normal.textColor = new Color(0.6f, 0.63f, 0.68f);
            drop =new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
            dropItem = new GUIStyle(GUI.skin.label) { fontSize = 12, clipping = TextClipping.Clip, padding = new RectOffset(8, 4, 3, 3) };
            dropItem.hover.textColor = new Color(0.6f, 0.9f, 1f);
            dropBox = new GUIStyle(GUI.skin.box);
            dropBox.normal.background = dark;
            dropBox.normal.scaledBackgrounds = new Texture2D[0];
            Shader s = Shader.Find("Hidden/Internal-Colored");
            if (s != null)
            {
                lineMat = new Material(s);
                lineMat.hideFlags = HideFlags.HideAndDontSave;
                lineMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                lineMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                lineMat.SetInt("_Cull", (int)CullMode.Off);
                lineMat.SetInt("_ZWrite", 0);
            }
        }

        void Later(Action a)
        {
            deferred.Add(a);
        }

        // ---- the map turned, zoomed and moved from elsewhere (a panel showing it), as a drag and the wheel on it do

        /// <summary>Turns the map by degrees: left-right about its vertical, up-down about its horizontal.</summary>
        public void Turn(float yawBy, float pitchBy)
        {
            Touch(true);
            Later(() => { faceFront = false; yaw -= yawBy; pitch = Mathf.Clamp(pitch - pitchBy, -89f, 89f); dirty = true; });
        }

        /// <summary>Zooms by a factor (above 1: out), about the map's middle.</summary>
        public void ZoomBy(float factor)
        {
            Touch(true);
            Later(() => { panGliding = false; zoom = Mathf.Clamp(zoom * factor, 0.02f, 8f); dirty = true; });
        }

        /// <summary>Moves the map by a share of the view's height (x right, y up).</summary>
        public void MoveBy(Vector2 share)
        {
            Touch(true);
            Later(() => { panGliding = false; pan -= share * 2f * zoom; dirty = true; });
        }

        /// <summary>Shows the mapping in 2-D or 3-D, when it has maps in those dimensions.</summary>
        public void ShowDimensions(int dims)
        {
            dimensions = dims;
            ShowRequest();
        }

        /// <summary>Space is another component's (Picmap Live's player, in Play mode): it no longer turns Attract
        /// Mode on and off.</summary>
        public bool SpaceTaken { get; set; }

        // drawing in one of the editor's windows or overlays (its own dropdowns), not in the Game view
        bool editorUI;
        string menuPickFor;           // a grouped menu's choice, given back at the next drawing
        int menuPick;

        void OnGUI()
        {
            editorUI = false;
            if (cam == null || stoodDown || !InGameView) return;
            if (window != null && !Application.isPlaying)
            {
                GUI.Label(new Rect(10f, 10f, 600f, 20f), "Picmap is shown in its own window (Picmap > Map).");
                return;
            }
            Gui(Screen.width, Screen.height, false);
        }

        float pw = 256f;                 // the width the panel being drawn lays its rows out to
        const float ExplorerW = 280f;
        Vector2 scrollItem, scrollStrip, scrollSettings, scrollCompute;

        /// <summary>One part of the interface, alone, w x h: "settings", "legend", "selection", "item" or "strip".
        /// For the editor's Picmap windows, and for an interface of your own built from these parts.</summary>
        GUIStyle bare;

        public void DrawPanel(string which, float w, float h)
        {
            if (cam == null) return;
            editorUI = true;
            Styles();
            pw = Mathf.Max(180f, w - 34f);
            // in a window of its own the panel takes the window's colours (black is for over the map)
            if (bare == null || bare.normal.background != null) { bare = new GUIStyle(panel); bare.normal.background = null; }
            GUILayout.BeginArea(new Rect(0f, 0f, w, h), bare);
            if (ds == null || cur == null)
            {
                GUILayout.Label(index == null ? (error.Length > 0 ? error : "reading the data folder") : "Choose a dataset", small);
                if (index != null && index.datasets != null)
                    foreach (PicIndexEntry e in index.datasets)
                    {
                        string folder = e.folder;
                        if (GUILayout.Button(e.name + "   (" + e.n + ")", GUILayout.Width(pw))) Later(() => OpenDataset(folder));
                    }
                GUILayout.EndArea();
                return;
            }
            if (!explore) Later(() => { explore = true; dirty = true; });
            if (which == "strip") StripBody(h);
            else
            {
                computeApart = which != "settings" ? computeApart : ComputeViews > 0;
                Vector2 was = which == "settings" ? scrollSettings : which == "legend" ? scrollLegend : which == "selection" ? scrollRight : which == "compute" ? scrollCompute : scrollItem;
                Vector2 now = GUILayout.BeginScrollView(was, false, true, GUIStyle.none, GUI.skin.verticalScrollbar);
                if (which == "settings") { scrollSettings = now; SettingsBody(); }
                else if (which == "legend") { scrollLegend = now; LegendBody(); }
                else if (which == "selection") { scrollRight = now; SelectionTab(); }
                else if (which == "compute") { scrollCompute = now; ComputeBody(); }
                else { scrollItem = now; ItemTab(); }
                GUILayout.EndScrollView();
            }
            GUILayout.EndArea();
        }

        /// <summary>One part of the interface laid out in the caller's own flow, `width` wide, with no area, ground
        /// or scrolling of its own: for an overlay, or a panel of your own.</summary>
        public void DrawInline(string which, float width) { DrawInline(which, width, 360f); }

        /// <summary>The same, the item's picture up to `pictureMost` wide (a window gives it its whole width).</summary>
        public void DrawInline(string which, float width, float pictureMost)
        {
            if (cam == null) return;
            editorUI = true;
            Styles();
            pw = width;
            itemMost = pictureMost;
            if (ds == null || cur == null) { GUILayout.Label("No dataset is open.", GUILayout.Width(width)); return; }
            if (which == "settings") { computeApart = ComputeViews > 0; SettingsBody(); }
            else if (which == "compute") ComputeBody();
            else if (which == "legend") { legendScrolls = true; LegendBody(); legendScrolls = false; }
            else if (which == "selection") SelectionTab();
            else ItemTab();
        }

        float itemMost = 360f;              // the widest the item's picture is drawn (DrawInline)

        // In a caller's own flow (an overlay) nothing scrolls the legend for it: its list of classes scrolls itself.
        bool legendScrolls;
        // "Colour by" shows what colours the items now; pressed, the choices (a dataset can have twenty).
        bool colourChoices;
        const float LegendRows = 14f;       // classes shown before the list scrolls
        GUIStyle legendRow;

        /// <summary>The whole interface, W0 x H0 pixels. mapOnly: the map with what is drawn over it and the mouse,
        /// and no panel (the editor's map window; the panels are windows of their own there).</summary>
        void Gui(float W0, float H0, bool mapOnly)
        {
            skinWas = GUI.skin;
            Textures();
            if (viewRenderer == null) UseOwnSkin();              // not an editor window: the Game view, a player
            Styles();
            screenW = W0; screenH = H0; guiSeen = true;
            float s = Scale(), W = W0 / s, H = H0 / s;
            Matrix4x4 matrixWas = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
            bool bare = mapOnly || hud == Hud.None;
            if (bare && ds != null && !explore) Later(() => { explore = true; dirty = true; });
            bool home = ds == null || (!explore && !bare);
            bool outreach = !home && Presenting;
            bool side = !bare && !home && !outreach && hud == Hud.Explorer;
            if (bare || outreach) view = new Rect(0f, 0f, W, H);
            else if (home) view = new Rect(LeftW + 60f, 0f, W - LeftW - 60f, H);
            else if (side) view = new Rect(ExplorerW, 0f, W - ExplorerW, H);
            else view = new Rect(LeftW, 0f, W - LeftW - RightW, H);
            if (viewRenderer != null && Event.current.type == EventType.Repaint) viewRenderer(view, s);

            if (outreach) Outreach(W, H);
            else if (bare) { if (ds == null) GUI.Label(new Rect(20f, 20f, W - 40f, 40f), error.Length > 0 ? error : "No dataset is open: choose one in Picmap Settings.", small); }
            else if (home) Home(W, H);
            else if (side) ExplorerSide(H);
            else { Left(H); Right(W, H); }

            if (ds != null && cur != null)
            {
                if (!outreach) Overlay();
                else HeldInOutreach(W, H);
                MapEvents(outreach || home, home);
                if (!outreach && Event.current.type == EventType.Repaint)
                {
                    // the item under the mouse: looked for again only when the mouse or the map moved
                    Vector2 m = Event.current.mousePosition;
                    int hoverWas = hover;
                    if (dragging || !view.Contains(m)) hover = -1;
                    else if (hoverStale || (m - hoverMouse).sqrMagnitude > 0.25f) { hover = Pick(m, 9f); hoverMouse = m; hoverStale = false; }
                    if (hover != hoverWas && Changed != null) Changed();      // the Item window follows the mouse
                    if (hover >= 0 && hover < cur.Length)
                    {
                        HandCursor(m);                               // an item can be clicked: the mouse says so
                        Marker(ToGui(Rot() * cur[hover]));
                        if (!side && CardOverMap) Tip(m, hover, W, H);      // else a side panel or the Item window shows it
                    }
                }
            }
            if (status.Length > 0) GUI.Label(new Rect(view.x + 10f, H - 24f, view.width - 20f, 20f), status, small);
            if (error.Length > 0)
            {
                GUI.color = new Color(1f, 0.6f, 0.5f);
                GUI.Label(new Rect(view.x + 10f, H - 64f, view.width - 20f, 40f), error, small);
                GUI.color = Color.white;
            }
            GUI.matrix = matrixWas;
            GUI.skin = skinWas;
        }

        // -- choosing a dataset: search, list, live preview ------------------------------------
        void Home(float W, float H)
        {
            GUILayout.BeginArea(new Rect(0, 0, LeftW + 60f, H), panel);
            GUILayout.Label("Picmap", title);
            GUILayout.Label("Choose a dataset", small);
            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Search", GUILayout.Width(50));
            search = GUILayout.TextField(search);
            GUILayout.EndHorizontal();
            scrollHome = GUILayout.BeginScrollView(scrollHome, false, true, GUIStyle.none, GUI.skin.verticalScrollbar);
            if (index != null && index.datasets != null)
            {
                foreach (string mode in new[] { "outreach", "standard" })
                {
                    GUILayout.Space(8);
                    GUILayout.Label(mode == "outreach" ? "Outreach: a shape and its flat map" : "Standard: explore, select, label", center);
                    foreach (PicIndexEntry e in index.datasets)
                    {
                        if (e.mode != mode) continue;
                        string hay = (e.name + " " + e.about + " " + e.folder).ToLowerInvariant();
                        if (search.Length > 0 && !hay.Contains(search.ToLowerInvariant())) continue;
                        bool isOpen = opening == e;
                        GUI.color = isOpen ? new Color(0.6f, 0.9f, 1f) : Color.white;
                        PicIndexEntry entry = e;
                        if (GUILayout.Button(e.name + "   (" + e.n + ")")) Later(() => Run(Open(entry, null)));
                        GUI.color = Color.white;
                        if (isOpen)
                        {
                            GUILayout.Label(e.about, small);
                            if (ds != null && ds.folder == e.folder)
                            {
                                GUILayout.Label(ds.maps.Length + " maps, " + ds.fields.Length + " values per item" +
                                                (atlasTex != null ? ", pictures" : "") + (ds.n_choices > 0 ? ", " + ds.n_choices + " label choices" : ""), small);
                                if (GUILayout.Button("Open", GUILayout.Height(30))) Later(() => { explore = true; playMorph = ds.mode == "outreach"; dirty = true; });
                            }
                        }
                    }
                }
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        // -- outreach: one slider between the shape and its map --------------------------------
        void Outreach(float W, float H)
        {
            GUI.Label(new Rect(W * 0.15f, 14f, W * 0.7f, 40f), ds.name, big);
            GUI.Label(new Rect(W * 0.2f, 56f, W * 0.6f, 60f), ds.about, wrap);
            bool shape = ds.mode == "outreach";
            if (!shape) { if (GUI.Button(new Rect(12f, 12f, 110f, 28f), "< back")) Later(StopOutreach); }
            else if (hud != Hud.Zoo) { if (GUI.Button(new Rect(12f, 12f, 110f, 28f), "< datasets")) Later(() => { explore = false; playMorph = false; }); }
            if (hud == Hud.Zoo && index != null && index.datasets != null)
            {
                // the other shapes, as in a zoo: one press away
                float zy = 12f;
                foreach (PicIndexEntry e in index.datasets)
                {
                    if (e.mode != "outreach") continue;
                    string folder = e.folder;
                    GUI.color = e.folder == ds.folder ? new Color(0.6f, 0.9f, 1f) : Color.white;
                    if (GUI.Button(new Rect(12f, zy, 150f, 26f), e.name)) Later(() => OpenDataset(folder));
                    zy += 30f;
                }
                GUI.color = Color.white;
            }
            float bw = Mathf.Min(760f, W - 40f), x = (W - bw) / 2f, y = H - 150f;
            GUI.Box(new Rect(x - 12f, y - 10f, bw + 24f, 140f), GUIContent.none, panel);
            GUI.Label(new Rect(x, y, 140f, 22f), shape ? "the shape, in 3-D" : "in 3-D");
            GUI.Label(new Rect(x + bw - 150f, y, 150f, 22f), "its flat map (UMAP)", new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleRight });
            float m = GUI.HorizontalSlider(new Rect(x, y + 24f, bw, 22f), Mathf.Clamp01(morph), 0f, 1f);
            if (Mathf.Abs(m - Mathf.Clamp01(morph)) > 1e-4f) Later(() => { morph = m; playMorph = false; });
            float bx = x;
            if (GUI.Button(new Rect(bx, y + 52f, 90f, 28f), playMorph ? "pause" : "play")) Later(() => playMorph = !playMorph);
            bx += 100f;
            bool rot = GUI.Toggle(new Rect(bx, y + 56f, 90f, 22f), outreachTurn, " rotate");
            if (rot != outreachTurn) Later(() => outreachTurn = rot);
            bx += 96f;
            GUI.Label(new Rect(bx, y + 55f, 60f, 22f), "colour:");
            bx += 56f;
            for (int f = 0; f < ds.fields.Length; f++)
            {
                if (bx > x + bw - 86f) break;
                int k = f;
                GUI.color = colorBy == k ? new Color(0.6f, 0.9f, 1f) : Color.white;
                if (GUI.Button(new Rect(bx, y + 52f, 86f, 28f), ds.fields[k].name)) Later(() => SetColorBy(k));
                bx += 90f;
            }
            GUI.color = Color.white;
            GUI.Label(new Rect(x, y + 90f, 150f, 22f), shape ? "how UMAP flattens it:" : "flattened by:", small);
            bx = x + 150f;
            foreach (PicMap map in ds.maps)
            {
                if (map.method == "shape" || (!shape && (map.dims != 2 || !string.IsNullOrEmpty(map.group)))) continue;
                PicMap mm = map;
                string name = !shape ? map.title : map.method == "pca" ? "shadow (PCA)" : map.settings.Replace(" neighbours, min. distance ", " / ");
                GUI.color = morphTarget == map.name ? new Color(0.6f, 0.9f, 1f) : Color.white;
                if (GUI.Button(new Rect(bx, y + 88f, 68f, 26f), name, GUI.skin.button)) Later(() => SetMorphTarget(mm.name));
                bx += 71f;
                if (bx > x + bw - 68f) break;
            }
            GUI.color = Color.white;
            GUI.Label(new Rect(x, y + 114f, bw, 18f), shape ? "buttons: neighbours UMAP looks at / how tightly it packs points. Drag to turn, wheel to zoom." : "Drag to turn, wheel to zoom.", small);
        }

        // -- standard, left: map, colour, legend -------------------------------------------------
        void Left(float H)
        {
            pw = LeftW - 44f;
            GUILayout.BeginArea(new Rect(0, 0, LeftW, H), panel);
            if (GUILayout.Button("< datasets", GUILayout.Width(110))) Later(() => { explore = false; dirty = true; });
            scrollLeft = GUILayout.BeginScrollView(scrollLeft, false, true, GUIStyle.none, GUI.skin.verticalScrollbar);
            computeApart = false;
            SettingsBody();
            GUILayout.Space(6);
            LegendBody();
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        /// <summary>The map and nothing but a side panel: the item under the mouse, large (as the UMAP explorer).</summary>
        void ExplorerSide(float H)
        {
            pw = ExplorerW - 30f;
            GUILayout.BeginArea(new Rect(0, 0, ExplorerW, H), panel);
            GUILayout.Label(ds.name, title, GUILayout.Width(pw));
            GUILayout.Label(ds.about, small, GUILayout.Width(pw));
            GUILayout.Space(8);
            // the item held, else the one under the mouse
            int i = focus >= 0 && focus < cur.Length ? focus : hover;
            Rect r = GUILayoutUtility.GetRect(pw, pw, GUILayout.Width(pw), GUILayout.Height(pw));
            GUI.DrawTexture(r, dark);
            if (i >= 0 && i < cur.Length)
            {
                DrawItem(r, i);
                GUILayout.Label((i == focus ? "held: item " : "item ") + i + (label[i] >= 0 ? "    your label: " + ds.choices[label[i]] : ""), GUILayout.Width(pw));
                for (int f = 0; f < ds.fields.Length; f++)
                    GUILayout.Label(new GUIContent(ds.fields[f].Shown + ": " + ValueOf(f, i), ds.fields[f].about ?? ""), small, GUILayout.Width(pw));
            }
            else GUILayout.Label("Hover an item", small, GUILayout.Width(pw));
            GUILayout.FlexibleSpace();
            GUILayout.BeginHorizontal(GUILayout.Width(pw));
            if (cloud.HasPictures)
            {
                bool p = GUILayout.Toggle(pictures, " pictures");
                if (p != pictures) Later(() => { pictures = p; dirty = true; });
            }
            bool nm = GUILayout.Toggle(names, " names");
            if (nm != names) Later(() => names = nm);
            GUILayout.EndHorizontal();
            if (GUILayout.Button("every tool", GUILayout.Width(pw))) Later(() => hud = Hud.Classic);
            GUILayout.EndArea();
        }

        /// <summary>The selection laid out in a row, ordered by one of its values (time, for a chain of events):
        /// each item's picture, its value, and the step from the one before.</summary>
        int stripField = -1, stripStamp = -1, stripFor = -2;
        readonly List<int> stripOrder = new List<int>();

        void StripBody(float h)
        {
            List<int> numbers = new List<int>();
            List<string> numberNames = new List<string>();
            for (int f = 0; f < ds.fields.Length; f++)
                if (ds.fields[f].type == "number" && num[f] != null) { numbers.Add(f); numberNames.Add(ds.fields[f].name); }
            if (numbers.Count == 0) { GUILayout.Label("This dataset has no number to order a row of items by.", small); return; }
            if (!numbers.Contains(stripField))
            {
                stripField = numbers[0];
                foreach (int f in numbers) if (ds.fields[f].name.StartsWith("gps") || ds.fields[f].name.StartsWith("time")) stripField = f;
            }
            int pickF = Dropdown("strip", "The " + selList.Count + " selected, in order of", 190f, null, ds.fields[stripField].name, numberNames, numbers.IndexOf(stripField), 180f);
            if (pickF >= 0) { int f = numbers[pickF]; Later(() => stripField = f); }
            if (selList.Count == 0) { GUILayout.Label("Nothing selected", small); return; }
            if (stripStamp != selStamp || stripFor != stripField)
            {
                stripStamp = selStamp; stripFor = stripField;
                stripOrder.Clear();
                stripOrder.AddRange(selList);
                float[] v = num[stripField];
                stripOrder.Sort((a, b) => v[a].CompareTo(v[b]));
            }
            float[] val = num[stripField];
            float tile = Mathf.Clamp(h - 110f, 48f, 160f);
            int shown = Mathf.Min(stripOrder.Count, 400);
            scrollStrip = GUILayout.BeginScrollView(scrollStrip, true, false, GUI.skin.horizontalScrollbar, GUIStyle.none);
            GUILayout.BeginHorizontal();
            for (int k = 0; k < shown; k++)
            {
                int item = stripOrder[k];
                Rect r = GUILayoutUtility.GetRect(tile + 6f, tile + 34f, GUILayout.Width(tile + 6f), GUILayout.Height(tile + 34f));
                DrawItem(new Rect(r.x, r.y, tile, tile), item);
                if (item == focus) Marker(new Vector2(r.x + tile / 2f, r.y + tile / 2f));
                if (GUI.Button(new Rect(r.x, r.y, tile, tile), GUIContent.none, GUIStyle.none)) Later(() => { focus = item; tab = 1; Recolor(); });
                GUI.Label(new Rect(r.x, r.y + tile + 1f, tile, 14f), val[item].ToString("0.#####"), tiny);
                if (k > 0) GUI.Label(new Rect(r.x, r.y + tile + 15f, tile, 14f), "+" + (val[item] - val[stripOrder[k - 1]]).ToString("0.#####"), tiny);
            }
            GUILayout.EndHorizontal();
            GUILayout.EndScrollView();
            if (stripOrder.Count > shown) GUILayout.Label("the first " + shown + " of " + stripOrder.Count, small);
        }

        void SettingsBody()
        {
            GUILayout.Label("Dataset", center);
            if (index != null && index.datasets != null)
            {
                List<string> names0 = new List<string>();
                int at0 = -1;
                for (int k = 0; k < index.datasets.Length; k++)
                {
                    names0.Add(index.datasets[k].name + "   (" + index.datasets[k].n + ")");
                    if (index.datasets[k].folder == ds.folder) at0 = k;
                }
                int go = Dropdown("collection", ds.name + "   (" + ds.n + ")", names0, at0, pw);
                if (go >= 0 && go != at0) { string folder = index.datasets[go].folder; Later(() => OpenDataset(folder)); }
            }

            GUILayout.Space(6);
            MapsBlock();

            if (pcs != null && (livePca || MappingIsPca(CurrentMapping)))
            {
                GUILayout.Space(6);
                GUILayout.Label("Principal components, on any axis", center);
                string[] axis = { "x", "y", "z" };
                for (int a = 0; a < 3; a++)
                {
                    int ax = a;
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(axis[a], GUILayout.Width(14));
                    if (GUILayout.Button("-", GUILayout.Width(24))) Later(() => { pcAxis[ax] = Mathf.Max(ax == 2 ? -1 : 0, pcAxis[ax] - 1); PcaAxesChanged(); });
                    string what = pcAxis[a] < 0 ? "none (flat)" : "component " + (pcAxis[a] + 1) +
                        (ds.pc_variance != null && pcAxis[a] < ds.pc_variance.Length ? "  " + (100f * ds.pc_variance[pcAxis[a]]).ToString("0.0") + " %" : "");
                    GUILayout.Label(what, livePca ? center : small);
                    if (GUILayout.Button("+", GUILayout.Width(24))) Later(() => { pcAxis[ax] = Mathf.Min(ds.n_pcs - 1, pcAxis[ax] + 1); PcaAxesChanged(); });
                    GUILayout.EndHorizontal();
                }
                if (livePca && GUILayout.Button("back to components 1, 2" + (dimensions == 3 ? ", 3" : ""), GUILayout.Width(pw)))
                    Later(() => { pcAxis[0] = 0; pcAxis[1] = 1; pcAxis[2] = dimensions == 3 ? 2 : -1; PcaAxesChanged(); });
            }

            GUILayout.Space(6);
            GUILayout.Label("View", center);
            GUILayout.BeginHorizontal(GUILayout.Width(pw));
            bool r = GUILayout.Toggle(attractMode, " attract mode");
            if (r != attractMode) Later(() => { if (r) StartAttract(); else attractMode = attractWas = false; dirty = true; });
            bool nm = GUILayout.Toggle(names, " names");
            if (nm != names) Later(() => names = nm);
            bool frame = GUILayout.Toggle(showAxes, " axes");
            if (frame != showAxes) Later(() => { showAxes = frame; dirty = true; });
            if (cloud.HasPictures)
            {
                bool p = GUILayout.Toggle(pictures, " pics");
                if (p != pictures) Later(() => { pictures = p; dirty = true; });
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal(GUILayout.Width(pw));
            GUILayout.Label("size", GUILayout.Width(34));
            float px = GUILayout.HorizontalSlider(pointPx, 0.5f, 24f);
            if (Mathf.Abs(px - pointPx) > 0.01f) Later(() => { pointPx = px; dirty = true; });
            if (GUILayout.Button("fit", GUILayout.Width(36))) Later(() => { yaw = 0; pitch = 0; pan = Vector2.zero; turnShift = Vector3.zero; zoom = HomeZoom(); dirty = true; });
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal(GUILayout.Width(pw));
            bool gl = GUILayout.Toggle(glow, " glow", GUILayout.Width(60));
            if (gl != glow) Later(() => { glow = gl; dirty = true; });
            GUILayout.Label("opacity", GUILayout.Width(52));
            float op = GUILayout.HorizontalSlider(opacity, 0.05f, 1f);
            if (Mathf.Abs(op - opacity) > 0.005f) Later(() => { opacity = op; dirty = true; });
            GUILayout.EndHorizontal();
            if (ds.mode != "outreach" && GUILayout.Button("outreach", GUILayout.Width(pw))) Later(StartOutreach);

            GUILayout.Space(6);
            GUILayout.Label("Clusters", center, GUILayout.Width(pw));
            List<string> byValues = new List<string> { "" }, byShown = new List<string> { "what colours the map" };
            for (int f = 0; f < ds.fields.Length; f++)
                if (ds.fields[f].type == "category") { byValues.Add(ds.fields[f].name); byShown.Add(ds.fields[f].Shown); }
            byValues.Add("labels"); byShown.Add("your labels");
            int byNow = Mathf.Max(0, byValues.IndexOf(tagBy ?? ""));
            int byPick = Dropdown("tagby", "named after", 74f, small, byShown[byNow], byShown, byNow, pw - 78f);
            if (byPick >= 0) { string chosen = byValues[byPick]; Later(() => { tagBy = chosen; if (TagsShown) TagClusters(); }); }
            if (GUILayout.Button(TagsShown ? "tag again" : "tag clusters", GUILayout.Width(pw))) Later(TagClusters);
            if (TagsShown)
            {
                GUILayout.Label(tags.Count + " clusters found and named" + (tagField.Length > 0 ? " after \"" + tagField + "\"" : "") +
                                "", small, GUILayout.Width(pw));
                GUILayout.BeginHorizontal(GUILayout.Width(pw));
                if (GUILayout.Button("keep as collections")) Later(TagsToCollections);
                if (GUILayout.Button("remove the tags")) Later(ClearTags);
                GUILayout.EndHorizontal();
            }


            // the planes' strengths (the switches are with the mapping, where they act)
            if (atlasTex != null && !ds.glyph && pictures)
            {
                GUILayout.Space(6);
                GUILayout.Label("Pictures' planes", center, GUILayout.Width(pw));
                GainControls(pw);
            }
        }

        /// <summary>A slider per colour of the pictures, named as the dataset names them, and one for all three.
        /// Shown at once everywhere (the map, the panels); the data is not changed.</summary>
        void GainControls(float width)
        {
            PlaneSwitches(width);
            bool open = GUILayout.Toggle(gainsOpen, gainsOpen ? " strength" : " strength ...", small);
            if (open != gainsOpen) Later(() => gainsOpen = open);
            if (!gainsOpen) return;
            string[] ch = PlaneNames;
            Color[] tints = { new Color(1f, 0.35f, 0.35f), new Color(0.35f, 1f, 0.35f), new Color(0.45f, 0.6f, 1f) };
            Vector3 g2 = gain;
            float b2 = brightness;
            for (int c = 0; c < 3; c++)
            {
                GUILayout.BeginHorizontal(GUILayout.Width(width));
                GUI.color = tints[c];
                GUILayout.Label(ch[c], small, GUILayout.Width(78));
                GUI.color = Color.white;
                g2[c] = GUILayout.HorizontalSlider(gain[c], 0f, 4f);
                GUILayout.Label("x " + gain[c].ToString("0.0"), small, GUILayout.Width(36));
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal(GUILayout.Width(width));
            GUILayout.Label("all three", small, GUILayout.Width(78));
            b2 = GUILayout.HorizontalSlider(brightness, 0.25f, 8f);
            GUILayout.Label("x " + brightness.ToString("0.0"), small, GUILayout.Width(36));
            GUILayout.EndHorizontal();
            if (g2 != gain || Mathf.Abs(b2 - brightness) > 0.004f) { Vector3 v = g2; float all = b2; Later(() => SetGains(v, all)); }
            if (GUILayout.Button("reset", GUILayout.Width(width))) Later(() => SetGains(Vector3.one, 1f));
        }

        bool gainsOpen;

        bool computeOpen, computeApart;

        /// <summary>Working a new map out, here and now: what to compute, with what settings, and how far it is.
        /// Apart from "Map shown", which only chooses among the maps that exist.</summary>
        void ComputeBody()
        {
            GUILayout.Label("Compute a new map", center, GUILayout.Width(pw));
            GUILayout.Label((atlasTex != null ? "From the pictures themselves" : "From the stored components") +
                            "", small, GUILayout.Width(pw));
            List<string> kinds = new List<string> { "PCA, 2-D", "PCA, 3-D", "UMAP, 2-D", "UMAP, 3-D", "t-SNE, 2-D", "t-SNE, 3-D" };
            int kindNow = (computeMethod == "pca" ? 0 : computeMethod == "tsne" ? 4 : 2) + (computeDimensions == 3 ? 1 : 0);
            int kind = Dropdown("compute", "compute", 64f, null, kinds[kindNow], kinds, kindNow, pw - 68f);
            if (kind >= 0) Later(() => { computeMethod = kind < 2 ? "pca" : kind < 4 ? "umap" : "tsne"; computeDimensions = kind % 2 == 0 ? 2 : 3; });
            if (computeMethod != "pca" && atlasTex != null && !ds.glyph)
            {
                // the three colour planes are three views of an item: how much each counts in the map
                string[] ch = ds.channels != null && ds.channels.Length == 3 ? ds.channels : new[] { "red", "green", "blue" };
                Color[] tints = { new Color(1f, 0.35f, 0.35f), new Color(0.35f, 1f, 0.35f), new Color(0.45f, 0.6f, 1f) };
                GUILayout.Label("plane weights", small, GUILayout.Width(pw));
                Vector3 w2 = computeWeights;
                for (int c = 0; c < 3; c++)
                {
                    GUILayout.BeginHorizontal(GUILayout.Width(pw));
                    GUI.color = tints[c];
                    GUILayout.Label(ch[c], small, GUILayout.Width(78));
                    GUI.color = Color.white;
                    w2[c] = Mathf.Round(GUILayout.HorizontalSlider(computeWeights[c], 0f, 1f) * 20f) / 20f;
                    GUILayout.Label(computeWeights[c].ToString("0.##"), small, GUILayout.Width(30));
                    GUILayout.EndHorizontal();
                }
                if (w2 != computeWeights) { Vector3 v = w2; Later(() => computeWeights = v); }
            }
            if (computeMethod != "pca")
            {
                GUILayout.BeginHorizontal(GUILayout.Width(pw));
                GUILayout.Label((computeMethod == "tsne" ? "perplexity " : "neighbours ") + computeNeighbours, small, GUILayout.Width(110));
                int cn = Mathf.RoundToInt(GUILayout.HorizontalSlider(computeNeighbours, 2f, 100f));
                if (cn != computeNeighbours) Later(() => computeNeighbours = cn);
                GUILayout.EndHorizontal();
                if (computeMethod != "tsne")
                {
                    GUILayout.BeginHorizontal(GUILayout.Width(pw));
                    GUILayout.Label("min. distance " + computeMinDistance.ToString("0.00"), small, GUILayout.Width(110));
                    float md = GUILayout.HorizontalSlider(computeMinDistance, 0f, 0.99f);
                    if (Mathf.Abs(md - computeMinDistance) > 0.004f) Later(() => computeMinDistance = md);
                    GUILayout.EndHorizontal();
                }
            }
            if (job == null) { if (GUILayout.Button("compute " + kinds[kindNow] + " now", GUILayout.Width(pw))) Later(Compute); }
            else
            {
                GUILayout.Label(ComputeStatus, small, GUILayout.Width(pw));
                if (GUILayout.Button("stop", GUILayout.Width(pw))) Later(CancelCompute);
            }
            int made = 0;
            foreach (PicMap m in ds.maps) if (m.group == "computed") made++;
            if (made > 0)
            {
                GUILayout.Space(4);
                GUILayout.Label("computed:", small, GUILayout.Width(pw));
                PicMap now = MapOf(mapName);
                foreach (PicMap m in ds.maps)
                    if (m.group == "computed")
                    {
                        GUILayout.BeginHorizontal(GUILayout.Width(pw));
                        MapButton(m, m.title + " " + m.dims + "-D   " + m.settings, now);
                        GUILayout.EndHorizontal();
                    }
            }
        }

        /// <summary>The three colour planes of the pictures: how their maps are laid out (nothing computed anew), and
        /// which of them are shown - on the maps and in the pictures' colours alike.</summary>
        // a view asked for whose maps are not made yet, and the view to go back to if the making is cancelled
        List<string> notMade;
        string wasSet;
        PlaneLayout wasLayout;
        int wasPlanes, wasDims;

        /// <summary>Changes what is asked to be shown (configuration, layout, planes on, dimensions) and shows it,
        /// or, when it needs maps not made yet, asks whether to make them.</summary>
        void Ask(Action change)
        {
            if (notMade == null) { wasSet = mapSet; wasLayout = layout; wasPlanes = PlanesOn; wasDims = dimensions; }
            change();
            notMade = ShowRequest() ? null : MissingMaps();
        }

        // the click that brought Unity to the front (editor only): not a click on the map
        static bool AppJustFocused
        {
#if UNITY_EDITOR
            get { return FocusingClick; }
#else
            get { return false; }
#endif
        }

        void MapsBlock()
        {
            // the mapping: one of the Writer's list; the rest only places its points
            List<string> keys = Mappings();
            string key = CurrentMapping;
            List<string> titles = new List<string>();
            foreach (string k in keys) titles.Add(editorUI ? MappingMenuName(k) : MappingTitle(k));
            int si = keys.IndexOf(key);
            int pick = Dropdown("mapping", "mapping", 56f, small, si >= 0 ? titles[si] : "", titles, si, pw - 60f, true);
            if (pick >= 0 && (pick != si || livePca)) { string chosen = keys[pick]; Later(() => Ask(() => { mapSet = chosen; livePca = false; })); }

            // how it is shown: one map, side by side, the RGB box, the RGB space - as far as this mapping can be
            // (every layout is offered: one this mapping cannot take shows the pictures' mapping of the same method)
            List<PlaneLayout> lays = AllLayouts;
            PlaneLayout layNow = EffectiveLayout(key);
            if (lays.Count > 1)
            {
                List<string> layShown = lays.ConvertAll(LayoutName);
                int li = lays.IndexOf(layNow);
                int lp = Dropdown("layout", "layout", 56f, small, layShown[li], layShown, li, pw - 60f);
                if (lp >= 0 && lp != li) { PlaneLayout chosen = lays[lp]; Later(() => Ask(() => ChooseLayout(chosen))); }
            }

            if (!MappingIsPlanes(key) || !HasPlanes)
            {
                // one of the dataset's own, or made from pictures without planes: its 2-D or 3-D
                List<int> has = MappingIsPlanes(key) ? new List<int> { 2, 3 } : MappingDims(key);
                if (has.Count > 1 && layNow == PlaneLayout.One)
                {
                    GUILayout.BeginHorizontal(GUILayout.Width(pw));
                    GUILayout.Space(60f);
                    foreach (int d in has)
                    {
                        int dims = d;
                        bool on = GUILayout.Toggle(MapOf(mapName).dims == d, d + "-D", GUI.skin.button);
                        if (on && MapOf(mapName).dims != d) Later(() => Ask(() => dimensions = dims));
                    }
                    GUILayout.EndHorizontal();
                }
                if (pictures || layNow == PlaneLayout.Space) PlaneSwitches(pw);      // a dataset map: the planes only change the pictures' colours (and the RGB space)
            }
            else
            {
                // a mapping made from the pictures: the planes on choose its map
                if (layNow == PlaneLayout.One)
                {
                    GUILayout.BeginHorizontal(GUILayout.Width(pw));
                    GUILayout.Space(60f);
                    for (int d = 2; d <= 3; d++)
                    {
                        int dims = d;
                        bool on = GUILayout.Toggle(dimensions == d, d + "-D", GUI.skin.button);
                        if (on && dimensions != d) Later(() => Ask(() => dimensions = dims));
                    }
                    GUILayout.EndHorizontal();
                }
                PlaneSwitches(pw);
                if (Planes == PlaneLayout.Walls)
                {
                    List<string> others = InsideCandidates();
                    List<string> insideShown = new List<string> { "sum of the walls", "3-D map of the planes on", "nothing" };
                    foreach (string k in others) insideShown.Add(editorUI ? "another mapping/" + MappingMenuName(k) : "inside: " + MappingTitle(k));
                    int otherAt = others.IndexOf(insideMapping);
                    int insideNow = !showInside ? 2 : otherAt >= 0 ? 3 + otherAt : insideSum ? 0 : 1;
                    int insidePick = Dropdown("inside", "inside", 56f, small, insideShown[insideNow], insideShown, insideNow, pw - 60f, true);
                    if (insidePick >= 0 && insidePick != insideNow)
                        Later(() => Ask(() => { showInside = insidePick != 2; insideMapping = insidePick >= 3 ? others[insidePick - 3] : ""; if (insidePick < 2) insideSum = insidePick == 0; dirty = true; }));
                }
                if (Computing && MakingStatus.Length > 0)
                {
                    GUILayout.Label("making " + MakingStatus, small, GUILayout.Width(pw));
                    if (GUILayout.Button("stop", GUILayout.Width(60))) Later(CancelCompute);
                }
            }

            if (notMade != null && notMade.Count > 0)
            {
                GUILayout.BeginVertical(dropBox, GUILayout.Width(pw));
                GUILayout.Label("Not made yet: " + string.Join("; ", notMade.ToArray()) + ".", small, GUILayout.Width(pw - 16f));
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("make")) Later(() => { notMade = null; MakeMissing(); });
                if (GUILayout.Button("cancel")) Later(() => { notMade = null; mapSet = wasSet; layout = wasLayout; PlanesOn = wasPlanes; dimensions = wasDims; });
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
            }
        }

        /// <summary>A switch per plane, named and coloured as the dataset has them. Off: its colour out of the
        /// pictures and its map not drawn; with a configuration shown as one map, the map made from the planes on
        /// (all three: the planes together).</summary>
        void PlaneSwitches(float width)
        {
            if (atlasTex == null || ds.glyph) return;
            string[] ch = PlaneNames;
            GUILayout.BeginHorizontal(GUILayout.Width(width));
            for (int c = 0; c < 3; c++)
            {
                int plane = c;
                bool was = PlaneShown(c);
                GUI.color = was ? Color.Lerp((Color)PlaneTint[c], Color.white, 0.35f) : new Color(0.55f, 0.55f, 0.55f);
                bool on = GUILayout.Toggle(was, ch[c], GUI.skin.button, GUILayout.MinWidth(0));
                GUI.color = Color.white;
                if (on != was) Later(() => Ask(() => ShowPlane(plane, on)));
            }
            GUILayout.EndHorizontal();
        }

        void LegendBody()
        {
            PicMap now = MapOf(mapName);
            GUILayout.Label("Colour by", center);
            List<string> names2 = new List<string> { "your labels" };
            List<int> ids = new List<int> { ByLabel };
            for (int f = 0; f < ds.fields.Length; f++) { names2.Add(ds.fields[f].Shown); ids.Add(f); }
            if (!livePca && now.quality >= 0f) { names2.Add("map honesty"); ids.Add(ByHonesty); }
            int at = Mathf.Max(0, ids.IndexOf(colorBy));
            // one line says what colours the items; the choices open under it and close on a choice
            if (GUILayout.Button(names2[at] + (colourChoices ? "   (close)" : "   (change)"), GUILayout.Width(pw))) Later(() => colourChoices = !colourChoices);
            if (colourChoices)
            {
                int pick = GUILayout.SelectionGrid(at, names2.ToArray(), 2, GUILayout.Width(pw));
                if (pick != at) { int by = ids[pick]; Later(() => { SetColorBy(by); colourChoices = false; }); }
            }
            // what the chosen one is, in a line: two fields can have names as close as "suggested" and "auto"
            string what = colorBy == ByLabel ? "The labels you gave here, by hand." : colorBy >= 0 && colorBy < ds.fields.Length ? ds.fields[colorBy].about : "";
            if (!string.IsNullOrEmpty(what)) GUILayout.Label(what, small, GUILayout.Width(pw));
            if (atlasTex != null && !ds.glyph && !HasPlaneValues &&
                GUILayout.Button("add plane values", GUILayout.Width(pw))) Later(AddPlaneValues);
            Legend();
        }

        void MapButton(PicMap m, string text, PicMap now)
        {
            if (m == null) { GUILayout.Label("", GUILayout.Width(60)); return; }
            GUI.color = !livePca && now.name == m.name ? new Color(0.6f, 0.9f, 1f) : Color.white;
            if (GUILayout.Button(text)) { string name = m.name; Later(() => ShowMap(name)); }
            GUI.color = Color.white;
        }

        void Legend()
        {
            string[] nm = ColorNames();
            if (nm.Length == 0)
            {
                if (colorBy == ByHonesty) GUILayout.Label("dark: neighbours lost   bright: kept", small);
                else if (colorBy >= 0) GUILayout.Label(ds.fields[colorBy].min.ToString("0.###") + " (dark)  to  " + ds.fields[colorBy].max.ToString("0.###") + " (bright)", small);
                return;
            }
            GUILayout.BeginHorizontal(GUILayout.Width(pw));
            if (GUILayout.Button("show all")) Later(() => { for (int k = 0; k < hidden.Length; k++) hidden[k] = false; Recolor(); });
            if (GUILayout.Button("hide all")) Later(() => { for (int k = 0; k < hidden.Length; k++) hidden[k] = true; Recolor(); });
            GUILayout.EndHorizontal();
            if (legendRow == null || legendRow.font != GUI.skin.label.font)
                legendRow = new GUIStyle(GUI.skin.label) { clipping = TextClipping.Clip, wordWrap = false, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0), margin = new RectOffset(0, 0, 0, 0) };
            int shown = 0;
            for (int k = 0; k <= nm.Length; k++) if (k < counts.Length && counts[k] > 0) shown++;
            // more classes than fit: the list scrolls (the wheel, or its bar), where nothing else scrolls it
            bool scrolls = legendScrolls && shown > LegendRows;
            if (scrolls) scrollLegend = GUILayout.BeginScrollView(scrollLegend, false, true, GUIStyle.none, GUI.skin.verticalScrollbar, GUILayout.Width(pw + 16f), GUILayout.Height(LegendRows * 22f));
            float rowW = scrolls ? pw - 4f : pw;
            // The items with no value first (not labelled, no class given): they are the ones a list
            // that ends below the screen hides, and on the map they are the grey ones.
            for (int at = -1; at < nm.Length; at++)
            {
                int k = at < 0 ? nm.Length : at;
                if (k >= counts.Length || counts[k] == 0) continue;
                int kk = k;
                // one row, one height: the class's colour is its tick box (filled and ticked: shown; an outline:
                // hidden), its name and count beside it, centred on the same line; the box or the name turns it
                GUILayout.BeginHorizontal(GUILayout.Width(rowW));
                const float RowH = 20f, Box = 14f;
                Rect row = GUILayoutUtility.GetRect(rowW - 60f, RowH, GUILayout.Width(rowW - 60f), GUILayout.Height(RowH));
                Color c = k < nm.Length ? (Color)ClassColour(k) : new Color(0.47f, 0.49f, 0.53f);
                string name = k < nm.Length ? nm[k] : (colorBy == ByLabel ? "not labelled" : "no value (grey on the map)");
                bool on = !hidden[k];
                Rect box = new Rect(row.x + 2f, Mathf.Round(row.y + (RowH - Box) / 2f), Box, Box);
                ColourCheck(box, c, on);
                GUI.color = on ? Color.white : new Color(1f, 1f, 1f, 0.45f);
                GUI.Label(new Rect(box.xMax + 7f, row.y, row.xMax - box.xMax - 7f, RowH), new GUIContent(name + "  " + counts[k], name + ": " + counts[k] + " items; click to " + (on ? "hide" : "show") + " them"), legendRow);
                GUI.color = Color.white;
                if (GUI.Button(row, GUIContent.none, GUIStyle.none)) Later(() => { hidden[kk] = on; Recolor(); });
                if (GUILayout.Button("select", GUILayout.Width(52), GUILayout.Height(RowH))) Later(() => SelectCategory(kk));
                GUILayout.EndHorizontal();
            }
            if (scrolls) GUILayout.EndScrollView();
        }

        /// <summary>A tick box in a class's own colour: filled with it and ticked when shown, only its outline when
        /// hidden. The tick is drawn as pixels (a turned line would pivot wrongly inside a scrolling list), dark on
        /// a light colour, white on a dark one.</summary>
        void ColourCheck(Rect r, Color c, bool on)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (on)
            {
                GUI.color = c;
                GUI.DrawTexture(r, white);
                float light = 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;
                GUI.color = light > 0.62f ? new Color(0.08f, 0.09f, 0.11f) : Color.white;
                // the tick: down from the left to a third of the way, then up to the top right
                float s = r.width / 14f;
                Vector2 a = new Vector2(3f, 7f), m = new Vector2(6f, 10f), b = new Vector2(11f, 4f);
                for (int seg = 0; seg < 2; seg++)
                {
                    Vector2 p = seg == 0 ? a : m, q = seg == 0 ? m : b;
                    int steps = Mathf.CeilToInt((q - p).magnitude * 2f);
                    for (int i = 0; i <= steps; i++)
                    {
                        Vector2 at = Vector2.Lerp(p, q, i / (float)steps);
                        GUI.DrawTexture(new Rect(r.x + (at.x - 1f) * s, r.y + (at.y - 1f) * s, 2f * s, 2f * s), white);
                    }
                }
            }
            else
            {
                GUI.color = new Color(c.r, c.g, c.b, 0.18f);
                GUI.DrawTexture(r, white);
                GUI.color = c;
                GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1f), white);
                GUI.DrawTexture(new Rect(r.x, r.yMax - 1f, r.width, 1f), white);
                GUI.DrawTexture(new Rect(r.x, r.y, 1f, r.height), white);
                GUI.DrawTexture(new Rect(r.xMax - 1f, r.y, 1f, r.height), white);
            }
            GUI.color = Color.white;
        }

        // -- standard, right: selection, contours, labels, one item --------------------------------
        void Right(float W, float H)
        {
            pw = RightW - 44f;
            GUILayout.BeginArea(new Rect(W - RightW, 0, RightW, H), panel);
            int t = GUILayout.Toolbar(tab, new[] { "Selection (" + selList.Count + ")", "One item" });
            if (t != tab) Later(() => tab = t);
            scrollRight = GUILayout.BeginScrollView(scrollRight, false, true, GUIStyle.none, GUI.skin.verticalScrollbar);
            if (tab == 0) SelectionTab(); else ItemTab();
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        void SelectionTab()
        {
            GUILayout.Label("Drag on the map with", small);
            int tl = GUILayout.Toolbar(tool, new[] { "move / turn", "lasso", "rectangle" }, GUILayout.Width(pw));
            if (tl != tool) Later(() => tool = tl);
            GUILayout.Label("Shift adds, Ctrl removes", small, GUILayout.Width(pw));
            int sm = GUILayout.Toolbar(selMode, new[] { "new selection", "adds  +", "removes  -" }, GUILayout.Width(pw));
            if (sm != selMode) Later(() => selMode = sm);
            GUILayout.BeginHorizontal(GUILayout.Width(pw));
            if (GUILayout.Button("clear")) Later(ClearSelection);
            GUI.enabled = nn != null && selList.Count > 0;
            if (GUILayout.Button("+ nearest neighbours")) Later(Grow);
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            // collections: selections that were given a name, kept on this machine
            GUILayout.Space(4);
            GUILayout.Label("Collections", center);
            List<string> gNames = new List<string> { "(none)" };
            foreach (SavedContour c in contours) gNames.Add(c.name + "   (" + c.items.Length + ")");
            gNames.Add(selList.Count > 0 ? "+ new collection from the " + selList.Count + " selected" : "+ new collection (select items first)");
            int gPick = Dropdown("group", shownGroup >= 0 && shownGroup < contours.Count ? gNames[shownGroup + 1] : "highlight a collection", gNames, shownGroup + 1, pw);
            if (gPick == 0) Later(() => HighlightCollection(""));
            else if (gPick == gNames.Count - 1) Later(() => NewCollection());
            else if (gPick > 0) { string name = contours[gPick - 1].name; Later(() => HighlightCollection(name)); }
            if (shownGroup >= 0 && shownGroup < contours.Count)
            {
                SavedContour g = contours[shownGroup];
                GUILayout.BeginHorizontal(GUILayout.Width(pw));
                string renamed = GUILayout.TextField(g.name, GUILayout.Width(150));
                if (renamed != g.name) { g.name = renamed; groupsDirty = true; }
                GUILayout.Label(g.items.Length + " items", small, GUILayout.Width(90));
                if (GUILayout.Button("delete", GUILayout.Width(54))) Later(() => { contours.Remove(g); shownGroup = -1; SaveGroups(); });
                GUILayout.EndHorizontal();
            }
            else if (groupsDirty) { groupsDirty = false; Later(SaveGroups); }
            GUILayout.BeginHorizontal(GUILayout.Width(pw));
            GUI.enabled = selList.Count > 0;
            if (GUILayout.Button("new collection")) Later(() => NewCollection());
            GUI.enabled = true;
            if (GUILayout.Button("export labels and collections")) Later(WriteExport);
            GUILayout.EndHorizontal();

            if (selList.Count == 0) { GUILayout.Label("Nothing selected", small, GUILayout.Width(pw)); return; }

            // what the selection is made of
            GUILayout.Space(4);
            string[] nm = ColorNames();
            int[] codes = ColorCodes();
            if (codes != null && nm.Length > 0)
            {
                int[] c = new int[nm.Length + 1];
                foreach (int i in selList) c[codes[i] >= 0 && codes[i] < nm.Length ? codes[i] : nm.Length]++;
                List<int> order = new List<int>();
                for (int k = 0; k < c.Length; k++) if (c[k] > 0) order.Add(k);
                order.Sort((a, b) => c[b].CompareTo(c[a]));
                for (int o = 0; o < Mathf.Min(order.Count, 6); o++)
                {
                    int k = order[o];
                    Rect r = GUILayoutUtility.GetRect(100, 16, GUILayout.ExpandWidth(true));
                    GUI.color = k < nm.Length ? (Color)ClassColour(k) : new Color(0.47f, 0.49f, 0.53f);
                    GUI.DrawTexture(new Rect(r.x, r.y + 2, (r.width - 150) * c[k] / selList.Count, 12), white);
                    GUI.color = Color.white;
                    GUI.Label(new Rect(r.xMax - 148, r.y - 2, 148, 18), (k < nm.Length ? nm[k] : "(none)") + "  " + c[k], small);
                }
            }
            else if (colorBy >= 0)
            {
                List<float> v = new List<float>();
                foreach (int i in selList) v.Add(num[colorBy][i]);
                v.Sort();
                GUILayout.Label(ds.fields[colorBy].name + ": " + v[0].ToString("0.###") + " to " + v[v.Count - 1].ToString("0.###") +
                                ", middle " + v[v.Count / 2].ToString("0.###"), small);
            }
            if (atlasTex != null)
            {
                GUILayout.BeginHorizontal();
                if (meanTex == null) { if (GUILayout.Button("what they have in common", GUILayout.Width(190))) Later(MakeMean); }
                else
                {
                    Rect r = GUILayoutUtility.GetRect(84, 84, GUILayout.Width(84), GUILayout.Height(84));
                    GUI.DrawTexture(r, dark);
                    GUI.DrawTexture(r, meanTex);
                    GUILayout.Label("the average picture of the selection", small);
                }
                GUILayout.EndHorizontal();
            }

            // labels
            if (ds.choices != null && ds.choices.Length > 0)
            {
                GUILayout.Space(4);
                GUILayout.Label("Label the " + selList.Count + " selected", center);
                int per = 3;
                for (int k = 0; k < ds.choices.Length; k += per)
                {
                    GUILayout.BeginHorizontal();
                    for (int j = k; j < Mathf.Min(k + per, ds.choices.Length); j++)
                    {
                        int choice = j;
                        GUI.color = j < ds.n_choices ? Color.Lerp(Color.white, Palette(j), 0.45f) : new Color(0.8f, 0.8f, 0.8f);
                        if (GUILayout.Button(ds.choices[j], GUILayout.Width((pw + 4f) / per))) Later(() => SetLabel(choice));
                    }
                    GUI.color = Color.white;
                    GUILayout.EndHorizontal();
                }
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("remove the label")) Later(() => SetLabel(-1));
                for (int f = 0; f < ds.fields.Length; f++)
                {
                    if (ds.fields[f].type != "category" || Array.IndexOf(ds.fields[f].categories, ds.choices[0]) < 0) continue;
                    int field = f;
                    if (GUILayout.Button("use \"" + ds.fields[f].name + "\"")) Later(() => CopyFieldToLabel(field));
                }
                GUILayout.EndHorizontal();
            }

            // the items
            GUILayout.Space(4);
            const int Per = 60, Cols = 5;
            int pages = (selList.Count + Per - 1) / Per;
            int pg = Mathf.Clamp(page, 0, pages - 1);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Items " + (pg * Per + 1) + " to " + Mathf.Min(selList.Count, (pg + 1) * Per) + " of " + selList.Count, small);
            if (pages > 1)
            {
                if (GUILayout.Button("<", GUILayout.Width(28))) Later(() => page = Mathf.Max(0, pg - 1));
                if (GUILayout.Button(">", GUILayout.Width(28))) Later(() => page = Mathf.Min(pages - 1, pg + 1));
            }
            GUILayout.EndHorizontal();
            float side = (pw - 2f) / Cols;
            for (int k = pg * Per; k < Mathf.Min(selList.Count, (pg + 1) * Per); k += Cols)
            {
                GUILayout.BeginHorizontal();
                for (int j = k; j < Mathf.Min(k + Cols, Mathf.Min(selList.Count, (pg + 1) * Per)); j++)
                {
                    int item = selList[j];
                    Rect r = GUILayoutUtility.GetRect(side, side + 14, GUILayout.Width(side), GUILayout.Height(side + 14));
                    DrawItem(new Rect(r.x, r.y, side - 2, side - 2), item);
                    if (GUI.Button(new Rect(r.x, r.y, side - 16, side - 2), GUIContent.none, GUIStyle.none)) Later(() => { focus = item; tab = 1; Recolor(); });
                    if (GUI.Button(new Rect(r.x + side - 18, r.y, 16, 16), "-")) Later(() => Select(new List<int> { item }, 2));
                    GUI.Label(new Rect(r.x, r.y + side - 3, side - 2, 14), label[item] >= 0 ? ds.choices[label[item]] : "", tiny);
                }
                GUILayout.EndHorizontal();
            }
        }

        void ItemTab()
        {
            // the item pinned by a click on the map; a click on nothing lets it go, and the panel is then empty
            bool held = focus >= 0 && focus < cur.Length;
            if (!held) { GUILayout.Label("Click an item on the map.", small, GUILayout.Width(pw)); return; }
            int i = focus;
            float big = Mathf.Min(pw, itemMost);

            // what it is: its label - given by hand, else the one inferred (the dataset's label field) - else what
            // the map's colour says; and a way to let it go
            if (!itemHeaderApart) ItemHeader(i, held);

            // its picture, large, on its axes when the dataset gives them
            if (pictureAxes != null)
            {
                const float Left = 46f, Under = 30f, Over = 16f;
                Rect all = GUILayoutUtility.GetRect(big, big - Left + Under + Over, GUILayout.Width(big), GUILayout.Height(big - Left + Under + Over));
                Rect pic = new Rect(all.x + Left, all.y + Over, big - Left, big - Left);
                float bandLo = pictureAxes[4 * i + 2], bandHi = pictureAxes[4 * i + 3];
                float axisLo = fixedPictureRange ? axesLo.y : bandLo, axisHi = fixedPictureRange ? axesHi.y : bandHi;
                bool logY = ds.picture_axes.y != null && ds.picture_axes.y.log && axisLo > 0f && axisHi > axisLo;
                float from = logY ? Mathf.Log(bandLo / axisLo) / Mathf.Log(axisHi / axisLo) : (bandLo - axisLo) / Mathf.Max(axisHi - axisLo, 1e-9f);
                float to = logY ? Mathf.Log(bandHi / axisLo) / Mathf.Log(axisHi / axisLo) : (bandHi - axisLo) / Mathf.Max(axisHi - axisLo, 1e-9f);
                from = Mathf.Clamp01(from); to = Mathf.Clamp(to, from + 0.004f, 1f);
                GUI.DrawTexture(pic, dark);
                DrawItem(new Rect(pic.x, pic.yMax - to * pic.height, pic.width, (to - from) * pic.height), i, sharp, Color.white);
                PictureAxes(pic, i, axisLo, axisHi);
            }
            else
            {
                Rect r = GUILayoutUtility.GetRect(big, big, GUILayout.Width(big), GUILayout.Height(big));
                DrawItem(r, i, sharp, Color.white);
            }
            if (HasFullPictures) FullPictures(i, held, big);
            GUILayout.Space(6);

            // its values, a line each; what a field means is its tooltip; empty ones are left out
            float names = Mathf.Min(170f, pw * 0.45f);
            for (int f = 0; f < ds.fields.Length; f++)
            {
                if ((!HasInferredLabels && f == colorBy) || ds.fields[f].label > 0 || IsLabelConfidence(f) || ds.fields[f].detail) continue;
                string v = ValueOf(f, i);
                if (string.IsNullOrEmpty(v) || v == "(none)" || v == "none" || v == "-") continue;
                Row(ds.fields[f].Shown, v, ds.fields[f].about, names);
            }

            // its nearest neighbours: a click goes to one
            if (nn != null)
            {
                GUILayout.Space(6);
                GUILayout.Label("Nearest", strong);
                int k = ds.k_neighbors;
                const int Cols = 5;
                float side = Mathf.Min(pw, big) * 0.9f / Cols;
                for (int a = 0; a < k; a += Cols)
                {
                    // centred under the picture
                    GUILayout.BeginHorizontal(GUILayout.Width(pw));
                    GUILayout.FlexibleSpace();
                    for (int j = a; j < Mathf.Min(a + Cols, k); j++)
                    {
                        int other = nn[i * k + j];
                        Rect q = GUILayoutUtility.GetRect(side, side, GUILayout.Width(side), GUILayout.Height(side));
                        DrawItem(new Rect(q.x, q.y, side - 2, side - 2), other);
                        string name = colorBy >= 0 && colorBy < ds.fields.Length ? ValueOf(colorBy, other) : "item " + other;
                        if (GUI.Button(q, new GUIContent("", name), GUIStyle.none)) Later(() => { focus = other; Recolor(); });
                    }
                    GUILayout.FlexibleSpace();
                    GUILayout.EndHorizontal();
                }
            }
            if (ds.choices != null && ds.choices.Length > 0 && selList.Count == 0)
            {
                GUILayout.Space(6);
                // a label given by hand can be taken back: the inferred one (or none) shows again
                GUILayout.BeginHorizontal(GUILayout.Width(pw));
                GUILayout.Label("Label it", strong);
                GUILayout.FlexibleSpace();
                if (label[i] >= 0 && GUILayout.Button(HasInferredLabels ? "back to inferred" : "remove my label", GUILayout.Width(130))) Later(() => SetLabel(-1, i));
                GUILayout.EndHorizontal();
                int per = pw >= 520f ? 3 : 2;
                for (int k = 0; k < ds.choices.Length; k += per)
                {
                    GUILayout.BeginHorizontal();
                    for (int j = k; j < Mathf.Min(k + per, ds.choices.Length); j++)
                    {
                        int choice = j;
                        if (GUILayout.Button(ds.choices[j].Replace('_', ' '), GUILayout.Width((pw - 4f * per) / per))) Later(() => SetLabel(choice, i));
                    }
                    GUILayout.EndHorizontal();
                }
            }
        }

        /// <summary>The Item panel's top line alone, for a window that keeps it above the rest as that scrolls:
        /// the pinned item's label (by hand, else inferred, with how sure).</summary>
        public void DrawItemHeader(float width)
        {
            if (cam == null || ds == null || cur == null) return;
            editorUI = true;
            Styles();
            pw = width;
            if (focus < 0 || focus >= cur.Length) return;
            ItemHeader(focus, true);
        }

        /// <summary>The Item panel without its top line (drawn apart by DrawItemHeader).</summary>
        public bool itemHeaderApart;

        void ItemHeader(int i, bool held)
        {
            string what, source = "";
            if (label[i] >= 0) { what = ds.choices[label[i]]; source = "by hand"; }
            else if (HasInferredLabels)
            {
                if (InferredLabel(i, out string v, out string sure)) { what = v; source = "inferred" + (sure.Length > 0 ? " " + sure : ""); }
                else what = "not labelled";
            }
            else what = colorBy >= 0 && colorBy < ds.fields.Length ? ValueOf(colorBy, i) : "item " + i;
            GUILayout.BeginHorizontal(GUILayout.Width(pw));
            GUILayout.Label(what.Replace('_', ' '), strong);
            if (source.Length > 0) { Color was = GUI.color; GUI.color = new Color(1f, 1f, 1f, 0.6f); GUILayout.Label(source, small); GUI.color = was; }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        // the dataset's inferred labels (dataset.json: "label": 1, 2...), best first
        bool HasInferredLabels { get { foreach (PicField f in ds.fields) if (f.label > 0) return true; return false; } }

        // the first inferred label the item has, and how sure it is ("0.62"), when its field names a confidence
        bool InferredLabel(int i, out string value, out string sure)
        {
            value = sure = "";
            int best = -1;
            for (int rank = 1; rank <= 9 && best < 0; rank++)
                for (int f = 0; f < ds.fields.Length; f++)
                {
                    if (ds.fields[f].label != rank || ds.fields[f].type != "category") continue;
                    string v = ValueOf(f, i);
                    if (string.IsNullOrEmpty(v) || v == "(none)" || v == "none" || v == "-") continue;
                    best = f; value = v; break;
                }
            if (best < 0) return false;
            string c = ds.fields[best].confidence;
            if (!string.IsNullOrEmpty(c))
                for (int f = 0; f < ds.fields.Length; f++)
                    if (ds.fields[f].name == c && float.TryParse(ValueOf(f, i), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x)) sure = x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }

        // a number field a label field names as its confidence
        bool IsLabelConfidence(int f)
        {
            foreach (PicField l in ds.fields) if (l.label > 0 && l.confidence == ds.fields[f].name) return true;
            return false;
        }

        // a value beside its name, the name dim; its meaning on hover
        void Row(string name, string value, string about, float names)
        {
            GUILayout.BeginHorizontal(GUILayout.Width(pw));
            Color was = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.6f);
            GUILayout.Label(new GUIContent(name, about ?? ""), small, GUILayout.Width(names));
            GUI.color = was;
            GUILayout.Label(new GUIContent(value.Replace('_', ' '), about ?? ""), small);
            GUILayout.EndHorizontal();
        }

        int fullView = -1;           // the full picture shown large; -1: all of them side by side

        // the item's full-resolution pictures: for the item held (a click), fetched as they are asked for
        void FullPictures(int i, bool held, float big)
        {
            if (!held) { GUILayout.Label("Click it for its full pictures", small, GUILayout.Width(pw)); return; }
            string[] views = FullViews;
            if (fullView >= views.Length) fullView = -1;
            if (views.Length > 1)
            {
                GUILayout.BeginHorizontal(GUILayout.Width(big));
                if (GUILayout.Toggle(fullView < 0, "all", GUI.skin.button)) { if (fullView >= 0) Later(() => fullView = -1); }
                for (int k = 0; k < views.Length; k++)
                {
                    int kk = k;
                    if (GUILayout.Toggle(fullView == k, FullViewTitle(k), GUI.skin.button) && fullView != k) Later(() => fullView = kk);
                }
                GUILayout.EndHorizontal();
            }
            bool failed = false;
            if (fullView < 0 && views.Length > 1)
            {
                // side by side, as many as fit across, each with its name under it
                float side = (big - 2f * (views.Length - 1)) / views.Length;
                Rect row = GUILayoutUtility.GetRect(big, side + 16f, GUILayout.Width(big), GUILayout.Height(side + 16f));
                for (int k = 0; k < views.Length; k++)
                {
                    Rect r = new Rect(row.x + k * (side + 2f), row.y, side, side);
                    failed |= FullPicture(r, i, views[k]);
                    GUI.Label(new Rect(r.x, r.yMax, side, 16f), FullViewTitle(k), center);
                }
            }
            else
            {
                Rect r = GUILayoutUtility.GetRect(big, big, GUILayout.Width(big), GUILayout.Height(big));
                failed |= FullPicture(r, i, views[Mathf.Max(0, fullView)]);
            }
            if (failed && GUILayout.Button("ask again", GUILayout.Width(90))) Later(RetryFullPictures);
        }

        // one full picture in r, or why it is not there; true when it could not be had
        bool FullPicture(Rect r, int i, string view)
        {
            string state;
            Texture2D tex = FullPicture(i, view, out state);
            if (Event.current.type != EventType.Repaint) return state.Length > 0 && state != "loading";
            GUI.DrawTexture(r, dark);
            if (tex != null) { GUI.DrawTexture(r, tex, ScaleMode.ScaleToFit, true); return false; }
            GUI.Label(new Rect(r.x + 4f, r.y + 4f, r.width - 8f, r.height - 8f), state == "loading" ? "loading..." : state, note);
            return state != "loading";
        }

        static string Short(float v)
        {
            float a = Mathf.Abs(v);
            return a >= 10000f ? (v / 1000f).ToString("0") + "k" : a >= 1000f ? (v / 1000f).ToString("0.#") + "k" : a >= 100f ? v.ToString("0") : a >= 10f ? v.ToString("0.#") : a >= 1f ? v.ToString("0.##") : v.ToString("0.###");
        }

        /// <summary>The axes of item i's own picture, around it: each picture covers its own stretch (of time, of
        /// frequency...), so the values are this picture's, not the dataset's.</summary>
        void PictureAxes(Rect pic, int i, float axisLo, float axisHi)
        {
            if (Event.current.type != EventType.Repaint) return;
            TipStyles();
            float x0 = pictureAxes[4 * i], x1 = pictureAxes[4 * i + 1], y0 = pictureAxes[4 * i + 2], y1 = pictureAxes[4 * i + 3];
            PicAxis ax = ds.picture_axes.x, ay = ds.picture_axes.y;
            Color lineCol = new Color(0.6f, 0.63f, 0.7f);
            GUI.color = lineCol;
            GUI.DrawTexture(new Rect(pic.x - 1f, pic.y, 1f, pic.height + 1f), white);
            GUI.DrawTexture(new Rect(pic.x - 1f, pic.yMax, pic.width + 1f, 1f), white);
            GUI.color = Color.white;
            for (int axis = 0; axis < 2; axis++)
            {
                PicAxis a = axis == 0 ? ax : ay;
                float lo = axis == 0 ? x0 : axisLo, hi = axis == 0 ? x1 : axisHi;
                bool log = a != null && a.log && lo > 0f && hi > lo;
                List<float> ticks = new List<float>();
                if (log)
                {
                    // each power of ten inside; with 2 and 5 times it when the span is short
                    float decades = Mathf.Log10(hi / lo);
                    for (int e10 = Mathf.FloorToInt(Mathf.Log10(lo)); e10 <= Mathf.CeilToInt(Mathf.Log10(hi)); e10++)
                        foreach (float m in decades < 1.6f ? new[] { 1f, 2f, 5f } : new[] { 1f })
                        {
                            float v = m * Mathf.Pow(10f, e10);
                            if (v >= lo && v <= hi) ticks.Add(v);
                        }
                }
                else
                {
                    float step = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(Mathf.Max(hi - lo, 1e-9f) / 3f)));
                    float f = (hi - lo) / 3f / step;
                    step *= f < 1.5f ? 1f : f < 3.5f ? 2f : f < 7.5f ? 5f : 10f;
                    for (float v = Mathf.Ceil(lo / step) * step; v <= hi + step * 0.001f; v += step) ticks.Add(v);
                }
                if (ticks.Count < 2) { ticks.Clear(); ticks.Add(lo); ticks.Add(hi); }      // a narrow picture: its two edges
                foreach (float v in ticks)
                {
                    float t = log ? Mathf.Log(v / lo) / Mathf.Log(hi / lo) : (v - lo) / Mathf.Max(hi - lo, 1e-9f);
                    if (t < -0.001f || t > 1.001f) continue;
                    GUI.color = lineCol;
                    if (axis == 0)
                    {
                        float x = pic.x + t * pic.width;
                        GUI.DrawTexture(new Rect(x, pic.yMax, 1f, 4f), white);
                        GUI.color = Color.white;
                        GUI.Label(new Rect(x - 30f, pic.yMax + 4f, 60f, 12f), Short(v), tipCenter);
                    }
                    else
                    {
                        float y = pic.yMax - t * pic.height;
                        GUI.DrawTexture(new Rect(pic.x - 5f, y, 4f, 1f), white);
                        GUI.color = Color.white;
                        GUI.Label(new Rect(pic.x - 44f, y - 6f, 38f, 12f), Short(v), tipRight);
                    }
                }
                GUI.color = Color.white;
            }
            string xt = (ax != null ? ax.title : "x") + (ax != null && !string.IsNullOrEmpty(ax.unit) ? " (" + ax.unit + ")" : "");
            string yt = (ay != null ? ay.title : "y") + (ay != null && !string.IsNullOrEmpty(ay.unit) ? " (" + ay.unit + ")" : "") + "";
            GUI.Label(new Rect(pic.x, pic.yMax + 16f, pic.width, 12f), xt, tipCenter);
            // the upright axis' name lies level above it: turned, a panel this narrow would cut it
            GUI.Label(new Rect(pic.x - 44f, pic.y - 15f, pic.width + 44f, 12f), yt, tipLeft);
        }

        // An item's picture is a small tile shown large: drawn smoothed it is a blur, which reads as a
        // fault of the picture; drawn as its own pixels it is what the data holds.
        bool sharp = true;


        void DrawItem(Rect r, int i) { DrawItem(r, i, false, Color.white); }
        void DrawItem(Rect r, int i, bool pixels) { DrawItem(r, i, pixels, Color.white); }

        // pixels: the tile's own pixels, enlarged as squares. channel: white for the picture as it is; pure
        // red, green or blue to keep that one of its three colours.
        void DrawItem(Rect r, int i, bool pixels, Color channel)
        {
            GUI.DrawTexture(r, dark);
            Texture2D tex; Rect uv; int a, inside;
            if (Tile(i, out tex, out uv, out a, out inside))
            {
                Color32 c = color[i];
                GUI.color = ds.glyph ? new Color(Mathf.Max(c.r, 90) / 255f, Mathf.Max(c.g, 90) / 255f, Mathf.Max(c.b, 90) / 255f) : channel;
                // The picture is drawn at once, so the texture's filter can be changed for this one
                // drawing and put back: the map goes on drawing the same texture smoothed.
                FilterMode was = tex.filterMode;
                bool square = pixels && Event.current.type == EventType.Repaint;
                Texture2D shown = tex;
                Rect part = uv;
                if (!ds.glyph && Gains != Vector3.one)
                {
                    Texture2D made = GainedTile(i, tex, uv, ds.atlases[a].tile);
                    if (made != null) { shown = made; part = new Rect(0f, 0f, 1f, 1f); was = made.filterMode; }
                }
                if (square) shown.filterMode = FilterMode.Point;
                GUI.DrawTextureWithTexCoords(r, shown, part);
                if (square) shown.filterMode = was;
                GUI.color = Color.white;
            }
            else
            {
                GUI.color = (Color)color[i];
                GUI.DrawTexture(new Rect(r.x + r.width * 0.3f, r.y + r.height * 0.3f, r.width * 0.4f, r.height * 0.4f), white);
                GUI.color = Color.white;
            }
        }

        // -- drawn over the map: class names, contours, the lasso ------------------------------------
        void Overlay()
        {
            if (Event.current.type != EventType.Repaint) return;
            Quaternion rot = Rot();
            AxisTexts(rot);
            string[] nm = ColorNames();
            int[] codes = ColorCodes();
            MapNames(p => ToGui(rot * p), new Rect(view.x + 40f, view.y + 10f, view.width - 80f, view.height - 20f));
            string hoverWas = liveHover;
            LiveOverlay(ToGui, Event.current.mousePosition, view.Contains(Event.current.mousePosition) && !dragging);
            if (liveHover != hoverWas) dirty = true;             // the point under the mouse is drawn larger
            if (PlanesLinked)
            {
                // which plane each of the three maps is
                string[] ch = ds.channels != null && ds.channels.Length == 3 ? ds.channels : new[] { "red", "green", "blue" };
                List<PicMap> planes = PlaneMaps();
                string[] where = PlanesAsWalls ? new[] { "xy", "yz", "zx" }
                    : PlanesSuperimposed ? new[] { "", "the mouse acts here", "" } : new[] { "", "", "" };
                for (int q = 0; q < 3; q++)
                {
                    int which = panelPlane[q];
                    if (which >= 0 && which < 3 && !PlaneShown(which)) continue;
                    Vector2 g = ToGui(rot * panelLabel[q]);
                    string text = (which >= 0 && which < 3 ? ch[which] : "") + (where[q].Length > 0 ? "   (" + where[q] + ")" : "");
                    if (PlanesSuperimposed && which >= 0 && which < 3 && PlaneFit(which) >= 0f) text += "   off by " + (100f * PlaneFit(which)).ToString("0") + " %";
                    if (PlanesSuperimposed && which >= 0 && which < 3) GUI.color = (Color)PlaneTint[which];
                    if (PlanesAsWalls && which >= 0 && which < 3) GUI.color = Color.Lerp((Color)PlaneTint[which], Color.white, 0.3f);
                    GUI.Label(new Rect(g.x - 130f, g.y - 9f, 260f, 18f), text, tipTitle);
                    GUI.color = Color.white;
                }
            }
            if (lineMat == null && lineDrawer == null) return;
            segments.Clear();
            if (Flat())
            {
                string here = livePca ? "pca " + (pcAxis[0] + 1) + "-" + (pcAxis[1] + 1) : mapName;
                Color white8 = new Color(1f, 1f, 1f, 0.8f);
                foreach (SavedContour c in contours)
                {
                    if (c.map != here || c.x.Length < 3) continue;
                    for (int i = 0; i < c.x.Length; i++)
                    {
                        int j = (i + 1) % c.x.Length;
                        segments.Add(new Segment(ToGui(rot * new Vector3(c.x[i], c.y[i], 0)), ToGui(rot * new Vector3(c.x[j], c.y[j], 0)), white8));
                    }
                }
            }
            if (lasso.Count > 1)
            {
                Color cyan = new Color(0.3f, 0.9f, 1f, 1f);
                for (int i = 0; i < lasso.Count; i++) segments.Add(new Segment(lasso[i], lasso[(i + 1) % lasso.Count], cyan));
            }
            if (segments.Count == 0) return;
            if (lineDrawer != null)
            {
                foreach (Segment g in segments) lineDrawer(g.a, g.b, g.color);
                return;
            }
            float s = Scale();
            GL.PushMatrix();
            lineMat.SetPass(0);
            GL.LoadPixelMatrix(0, screenW / s, screenH / s, 0);
            GL.Begin(GL.LINES);
            foreach (Segment g in segments)
            {
                GL.Color(g.color);
                GL.Vertex3(g.a.x, g.a.y, 0); GL.Vertex3(g.b.x, g.b.y, 0);
            }
            GL.End();
            GL.PopMatrix();
        }

        // the frame's values and the axes' names, over the map
        void AxisTexts(Quaternion rot)
        {
            if (!axes.Shown) return;
            foreach (PicmapAxes.Text t in axes.Texts)
            {
                Vector2 g = ToGui(rot * t.at);
                if (g.x < view.x + 40f || g.x > view.xMax - 40f || g.y < view.y + 9f || g.y > view.yMax - 9f) continue;
                AxisText(g, ToGui(rot * (t.at + t.along * 0.2f)), t);
            }
        }

        /// <summary>Outreach, an item clicked: the map holds still (it no longer turns, its morph waits) and shows
        /// its frame; the item is marked where it lies, its card beside it - its picture and its description.</summary>
        void HeldInOutreach(float W, float H)
        {
            if (Event.current.type != EventType.Repaint || focus < 0 || focus >= cur.Length) return;
            Quaternion rot = Rot();
            AxisTexts(rot);
            Vector2 g = ToGui(rot * cur[focus]);
            Marker(g);
            Tip(g, focus, W, H - 160f);                     // above the outreach controls
            GUI.Label(new Rect(view.x + 10f, H - 176f, view.width - 20f, 16f), "click elsewhere on the map to let it go: it turns again", small);
        }

        struct Segment
        {
            public Vector2 a, b;
            public Color color;
            public Segment(Vector2 a, Vector2 b, Color color) { this.a = a; this.b = b; this.color = color; }
        }

        readonly List<Segment> segments = new List<Segment>();

        // -- the mouse on the map ------------------------------------------------------------------------
        int dragTool, dragMode;

        /// <summary>What a click or a drag does to the selection: Shift adds, Ctrl / Cmd removes, else as the panel says.
        /// (Option / Alt is the camera's: with it a drag moves the view instead of turning it.)</summary>
        int ModeOf(Event e)
        {
            return e.shift ? 1 : (e.control || e.command) ? 2 : selMode;
        }

        static readonly int mapControlHint = "PicmapMap".GetHashCode();
        float dragYaw, dragPitch;
        Vector2 dragPan;
        bool dragMoves;
        int dragClicks;

        // viewOnly: no selecting (outreach, the home screen); noClicks: no holding an item either (the home screen)
        void MapEvents(bool viewOnly, bool noClicks)
        {
            Event e = Event.current;
            // The drag is this control's while it lasts ("hot"): the window then keeps sending it the mouse, and
            // nothing else of the window takes it. What a drag does is worked out from where it started, not
            // summed step by step: however many events a mouse sends for one movement, the result is the same.
            int control = GUIUtility.GetControlID(mapControlHint, FocusType.Passive, view);
            // using the map pauses Attract Mode: the mouse moving over it (so that what it aims at holds still), a
            // click, a drag, the wheel, a key
            if (e.type == EventType.MouseDrag || e.type == EventType.MouseDown || e.type == EventType.ScrollWheel || e.type == EventType.KeyDown) Touch(true);
            else if (e.type == EventType.MouseMove && view.Contains(e.mousePosition)) Touch(true);
            if (e.type == EventType.ScrollWheel && view.Contains(e.mousePosition))
            {
                // the zoom keeps what is under the mouse under the mouse
                float f = Mathf.Exp(e.delta.y * 0.04f);
                Vector2 at = e.mousePosition;
                Later(() =>
                {
                    Vector2 before = ToMap(at);
                    panGliding = false;
                    zoom = Mathf.Clamp(zoom * f, 0.02f, 8f);
                    pan += before - ToMap(at);
                    dirty = true;
                });
                e.Use();
            }
            else if (e.type == EventType.MouseDown && view.Contains(e.mousePosition))
            {
                dragging = true; dragButton = e.button; dragFrom = e.mousePosition; dragMoved = 0f;
                panGliding = false;                              // a hand on the view stops it gliding to an item
                dragClicks = e.clickCount;
                dragYaw = yaw; dragPitch = pitch; dragPan = pan;
                dragMoves = e.alt || e.button != 0;              // Option, or another button: the view moves instead of turning
                GUIUtility.hotControl = control;
                // 0: move / turn, 1: lasso, 2: rectangle. Shift + drag with "move / turn" is a rectangle that adds.
                dragTool = viewOnly || e.button != 0 ? 0 : tool == 0 && e.shift ? 2 : tool;
                lasso.Clear();
                if (dragTool == 1) lasso.Add(e.mousePosition);
                GUIUtility.keyboardControl = 0;
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && dragging)
            {
                Vector2 d = e.mousePosition - dragFrom;
                dragMoved = Mathf.Max(dragMoved, d.magnitude);
                if (dragTool == 1)
                {
                    if ((lasso[lasso.Count - 1] - e.mousePosition).sqrMagnitude > 9f) lasso.Add(e.mousePosition);
                }
                else if (dragTool == 2)
                {
                    Vector2 m = e.mousePosition;
                    lasso.Clear();
                    lasso.Add(dragFrom); lasso.Add(new Vector2(m.x, dragFrom.y)); lasso.Add(m); lasso.Add(new Vector2(dragFrom.x, m.y));
                }
                else if (!dragMoves)
                    Later(() => { faceFront = false; yaw = dragYaw - d.x * 0.4f; pitch = Mathf.Clamp(dragPitch - d.y * 0.4f, -89f, 89f); dirty = true; });
                else
                {
                    float perUnit = 2f * zoom / Mathf.Max(view.height, 1f);
                    Later(() => { pan = dragPan + new Vector2(-d.x * perUnit, d.y * perUnit); dirty = true; });
                }
                e.Use();
            }
            else if ((e.type == EventType.MouseUp || e.rawType == EventType.MouseUp) && dragging)
            {
                dragging = false;
                if (GUIUtility.hotControl == control) GUIUtility.hotControl = 0;
                Vector2 at = e.mousePosition;
                int mode = ModeOf(e);
                bool twice = dragClicks >= 2;                    // a double click: the view goes to the item
                if (dragTool != 0 && dragMoved > 6f) Later(() => { LassoDone(mode); lasso.Clear(); });
                else if (!noClicks && dragMoved <= 6f && dragButton == 0)
                    Later(() =>
                    {
                        lasso.Clear();
                        int hit = Pick(at, 12f);
                        // an item added while running, when it is nearer than the dataset's own
                        string liveHit = PickLive(ToGui, at, 12f, out float liveD);
                        if (liveHit != null && (hit < 0 || liveD < (ToGui(Rot() * cur[hit]) - at).sqrMagnitude)) { PickedLive(liveHit); return; }
                        if (hit < 0 && LiveHeld != null && !twice) { PickedLive(null); }
                        if (hit < 0)
                        {
                            // a double click on nothing centres the view there; a click lets go of the item held
                            if (centreOnClick && twice) { panGoal = ToMap(at) + (Vector2)turnShift; panGliding = true; }
                            else if (focus >= 0 && !AppJustFocused) { focus = -1; Recolor(); }
                            return;
                        }
                        focus = hit;
                        LiveHeld = null;                 // one thing held on the map at a time
                        tab = 1;
                        if (centreOnClick && twice) { Vector3 q = Rot() * cur[hit] + turnShift; panGoal = new Vector2(q.x, q.y); panGliding = true; }
                        if (mode != 0 && !viewOnly) Select(new List<int> { hit }, mode);
                        else Recolor();
                    });
                else Later(() => lasso.Clear());
                e.Use();
            }
            else if (e.type == EventType.KeyDown && GUIUtility.keyboardControl == 0)
            {
                if (e.keyCode == KeyCode.Space && !SpaceTaken) { Later(() => { if (attractMode) attractMode = attractWas = false; else StartAttract(); }); e.Use(); }      // Space: Attract Mode on / off
                else if (e.keyCode == KeyCode.Escape && !viewOnly) { Later(ClearSelection); e.Use(); }
            }
        }
    }
}
