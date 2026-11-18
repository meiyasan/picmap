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
        GUIStyle panel, title, small, big, center, wrap, tiny;
        Texture2D white, dark;
        Material lineMat;
        Vector2 scrollLeft, scrollRight, scrollHome, scrollLegend;
        string search = "";
        int tab, page;
        bool dragging;
        int dragButton;
        Vector2 dragFrom;
        float dragMoved;

        void Styles()
        {
            if (panel != null) return;
            white = new Texture2D(1, 1); white.SetPixel(0, 0, Color.white); white.Apply();
            dark = new Texture2D(1, 1); dark.SetPixel(0, 0, new Color(0.07f, 0.08f, 0.11f, 0.96f)); dark.Apply();
            panel = new GUIStyle(GUI.skin.box);
            panel.normal.background = dark;
            panel.padding = new RectOffset(10, 10, 10, 10);
            title = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold, wordWrap = true };
            small = new GUIStyle(GUI.skin.label) { fontSize = 11, wordWrap = true };
            small.normal.textColor = new Color(0.72f, 0.75f, 0.8f);
            big = new GUIStyle(GUI.skin.label) { fontSize = 26, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = true };
            center = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 12 };
            wrap = new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 14, alignment = TextAnchor.UpperCenter };
            tiny = new GUIStyle(GUI.skin.label) { fontSize = 10, alignment = TextAnchor.MiddleCenter };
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

        void OnGUI()
        {
            Styles();
            float s = Scale(), W = Screen.width / s, H = Screen.height / s;
            GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
            bool home = ds == null || !explore;
            bool outreach = !home && ds.mode == "outreach";
            if (home) view = new Rect(LeftW + 60f, 0f, W - LeftW - 60f, H);
            else if (outreach) view = new Rect(0f, 0f, W, H);
            else view = new Rect(LeftW, 0f, W - LeftW - RightW, H);

            if (home) Home(W, H);
            else if (outreach) Outreach(W, H);
            else { Left(H); Right(W, H); }

            if (ds != null && cur != null)
            {
                if (!outreach) Overlay();
                MapEvents(outreach || home);
            }
            if (status.Length > 0) GUI.Label(new Rect(view.x + 10f, H - 24f, view.width - 20f, 20f), status, small);
            if (error.Length > 0)
            {
                GUI.color = new Color(1f, 0.6f, 0.5f);
                GUI.Label(new Rect(view.x + 10f, H - 64f, view.width - 20f, 40f), error, small);
                GUI.color = Color.white;
            }
        }

        // -- choosing a dataset: search, list, live preview ------------------------------------
        void Home(float W, float H)
        {
            GUILayout.BeginArea(new Rect(0, 0, LeftW + 60f, H), panel);
            GUILayout.Label("Picmap", title);
            GUILayout.Label("Choose a collection. It is shown on the right while you choose.", small);
            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Search", GUILayout.Width(50));
            search = GUILayout.TextField(search);
            GUILayout.EndHorizontal();
            scrollHome = GUILayout.BeginScrollView(scrollHome);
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
                        if (GUILayout.Button(e.name + "   (" + e.n + ")")) Later(() => StartCoroutine(Open(entry)));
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
            if (GUI.Button(new Rect(12f, 12f, 110f, 28f), "< collections")) Later(() => { explore = false; playMorph = false; });
            float bw = Mathf.Min(760f, W - 40f), x = (W - bw) / 2f, y = H - 150f;
            GUI.Box(new Rect(x - 12f, y - 10f, bw + 24f, 140f), GUIContent.none, panel);
            GUI.Label(new Rect(x, y, 140f, 22f), "the shape, in 3-D");
            GUI.Label(new Rect(x + bw - 150f, y, 150f, 22f), "its flat map (UMAP)", new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleRight });
            float m = GUI.HorizontalSlider(new Rect(x, y + 24f, bw, 22f), Mathf.Clamp01(morph), 0f, 1f);
            if (Mathf.Abs(m - Mathf.Clamp01(morph)) > 1e-4f) Later(() => { morph = m; playMorph = false; });
            float bx = x;
            if (GUI.Button(new Rect(bx, y + 52f, 90f, 28f), playMorph ? "pause" : "play")) Later(() => playMorph = !playMorph);
            bx += 100f;
            bool rot = GUI.Toggle(new Rect(bx, y + 56f, 90f, 22f), autoRotate, " rotate");
            if (rot != autoRotate) Later(() => autoRotate = rot);
            bx += 96f;
            GUI.Label(new Rect(bx, y + 55f, 60f, 22f), "colour:");
            bx += 56f;
            for (int f = 0; f < ds.fields.Length; f++)
            {
                int k = f;
                GUI.color = colorBy == k ? new Color(0.6f, 0.9f, 1f) : Color.white;
                if (GUI.Button(new Rect(bx, y + 52f, 86f, 28f), ds.fields[k].name)) Later(() => SetColorBy(k));
                bx += 90f;
            }
            GUI.color = Color.white;
            GUI.Label(new Rect(x, y + 90f, 150f, 22f), "how UMAP flattens it:", small);
            bx = x + 150f;
            foreach (PicMap map in ds.maps)
            {
                if (map.method == "shape") continue;
                PicMap mm = map;
                string name = map.method == "pca" ? "shadow (PCA)" : map.settings.Replace(" neighbours, min. distance ", " / ");
                GUI.color = morphTarget == map.name ? new Color(0.6f, 0.9f, 1f) : Color.white;
                if (GUI.Button(new Rect(bx, y + 88f, 68f, 26f), name, GUI.skin.button)) Later(() => SetMorphTarget(mm.name));
                bx += 71f;
                if (bx > x + bw - 68f) break;
            }
            GUI.color = Color.white;
            GUI.Label(new Rect(x, y + 114f, bw, 18f), "buttons: neighbours UMAP looks at / how tightly it packs points. Drag to turn, wheel to zoom.", small);
        }

        // -- standard, left: map, colour, legend -------------------------------------------------
        void Left(float H)
        {
            GUILayout.BeginArea(new Rect(0, 0, LeftW, H), panel);
            if (GUILayout.Button("< collections", GUILayout.Width(110))) Later(() => explore = false);
            GUILayout.Label(ds.name, title);
            GUILayout.Label(ds.n + " items", small);
            scrollLeft = GUILayout.BeginScrollView(scrollLeft);

            GUILayout.Label("Map", center);
            string[] methods = { "umap", "tsne", "pca" };
            string[] shown = { "UMAP", "t-SNE", "PCA" };
            PicMap now = MapOf(mapName);
            for (int k = 0; k < methods.Length; k++)
            {
                PicMap m2 = null, m3 = null;
                foreach (PicMap m in ds.maps)
                    if (m.method == methods[k] && string.IsNullOrEmpty(m.group)) { if (m.dims == 2) m2 = m; else m3 = m; }
                if (m2 == null && m3 == null) continue;
                GUILayout.BeginHorizontal();
                GUILayout.Label(shown[k], GUILayout.Width(60));
                MapButton(m2, "2-D", now);
                MapButton(m3, "3-D", now);
                GUILayout.EndHorizontal();
            }
            bool anySettings = false;
            foreach (PicMap m in ds.maps) if (m.group == "settings") anySettings = true;
            if (anySettings)
            {
                GUILayout.Label("other UMAP settings", small);
                foreach (PicMap m in ds.maps)
                    if (m.group == "settings") MapButton(m, m.settings, now);
            }
            if (!livePca && now.quality >= 0f)
                GUILayout.Label(now.title + " (" + now.settings + ") keeps " + Mathf.RoundToInt(100f * now.quality) +
                                " % of each item's true neighbours next to it.", small);

            if (pcs != null)
            {
                GUILayout.Space(6);
                GUILayout.Label("Principal components, on any axis", center);
                string[] axis = { "x", "y", "z" };
                for (int a = 0; a < 3; a++)
                {
                    int ax = a;
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(axis[a], GUILayout.Width(14));
                    if (GUILayout.Button("-", GUILayout.Width(24))) Later(() => { pcAxis[ax] = Mathf.Max(ax == 2 ? -1 : 0, pcAxis[ax] - 1); ShowPca(); });
                    string what = pcAxis[a] < 0 ? "none (flat)" : "component " + (pcAxis[a] + 1) +
                        (ds.pc_variance != null && pcAxis[a] < ds.pc_variance.Length ? "  " + (100f * ds.pc_variance[pcAxis[a]]).ToString("0.0") + " %" : "");
                    GUILayout.Label(what, livePca ? center : small);
                    if (GUILayout.Button("+", GUILayout.Width(24))) Later(() => { pcAxis[ax] = Mathf.Min(ds.n_pcs - 1, pcAxis[ax] + 1); ShowPca(); });
                    GUILayout.EndHorizontal();
                }
                if (!livePca && GUILayout.Button("show these components")) Later(ShowPca);
            }

            GUILayout.Space(6);
            GUILayout.Label("View", center);
            GUILayout.BeginHorizontal();
            bool r = GUILayout.Toggle(autoRotate, " rotate");
            if (r != autoRotate) Later(() => autoRotate = r);
            bool nm = GUILayout.Toggle(names, " names");
            if (nm != names) Later(() => names = nm);
            if (cloud.HasPictures)
            {
                bool p = GUILayout.Toggle(pictures, " pictures");
                if (p != pictures) Later(() => { pictures = p; dirty = true; });
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("size", GUILayout.Width(34));
            float px = GUILayout.HorizontalSlider(pointPx, 1.5f, 24f);
            if (Mathf.Abs(px - pointPx) > 0.01f) Later(() => { pointPx = px; dirty = true; });
            if (GUILayout.Button("reset", GUILayout.Width(50))) Later(() => { yaw = 0; pitch = 0; pan = Vector2.zero; zoom = 1.25f; dirty = true; });
            GUILayout.EndHorizontal();

            if (atlasTex != null && !ds.glyph)
            {
                GUILayout.Space(6);
                GUILayout.Label("Picture contrast, per channel", center);
                string[] ch = { "red", "green", "blue" };
                Vector3 g2 = gain;
                for (int c = 0; c < 3; c++)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(ch[c], GUILayout.Width(40));
                    g2[c] = GUILayout.HorizontalSlider(gain[c], 0f, 4f);
                    GUILayout.Label("x " + gain[c].ToString("0.0"), GUILayout.Width(40));
                    GUILayout.EndHorizontal();
                }
                if (g2 != gain) { Vector3 v = g2; Later(() => gain = v); }
                GUILayout.BeginHorizontal();
                GUI.enabled = gain != gainShown;
                if (GUILayout.Button("apply")) Later(ApplyGains);
                GUI.enabled = true;
                if (GUILayout.Button("reset")) Later(() => { gain = Vector3.one; ApplyGains(); });
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(6);
            GUILayout.Label("Colour by", center);
            List<string> names2 = new List<string> { "your labels" };
            List<int> ids = new List<int> { ByLabel };
            for (int f = 0; f < ds.fields.Length; f++) { names2.Add(ds.fields[f].name); ids.Add(f); }
            if (!livePca && now.quality >= 0f) { names2.Add("map honesty"); ids.Add(ByHonesty); }
            int at = Mathf.Max(0, ids.IndexOf(colorBy));
            int pick = GUILayout.SelectionGrid(at, names2.ToArray(), 2);
            if (pick != at) { int by = ids[pick]; Later(() => SetColorBy(by)); }
            Legend();
            GUILayout.EndScrollView();
            GUILayout.EndArea();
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
                if (colorBy == ByHonesty) GUILayout.Label("dark: the map moved this item away from its true neighbours. bright: it kept them.", small);
                else if (colorBy >= 0) GUILayout.Label(ds.fields[colorBy].min.ToString("0.###") + " (dark)  to  " + ds.fields[colorBy].max.ToString("0.###") + " (bright)", small);
                return;
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("show all")) Later(() => { for (int k = 0; k < hidden.Length; k++) hidden[k] = false; Recolor(); });
            if (GUILayout.Button("hide all")) Later(() => { for (int k = 0; k < hidden.Length; k++) hidden[k] = true; Recolor(); });
            GUILayout.EndHorizontal();
            for (int k = 0; k <= nm.Length; k++)
            {
                if (k >= counts.Length || counts[k] == 0) continue;
                int kk = k;
                GUILayout.BeginHorizontal();
                Rect sw = GUILayoutUtility.GetRect(14, 14, GUILayout.Width(14), GUILayout.Height(18));
                GUI.color = k < nm.Length ? (Color)Palette(k) : new Color(0.47f, 0.49f, 0.53f);
                GUI.DrawTexture(new Rect(sw.x, sw.y + 3, 12, 12), white);
                GUI.color = Color.white;
                bool on = GUILayout.Toggle(!hidden[k], " " + (k < nm.Length ? nm[k] : (colorBy == ByLabel ? "not labelled" : "(none)")) + "  " + counts[k]);
                if (on == hidden[k]) Later(() => { hidden[kk] = !on; Recolor(); });
                if (GUILayout.Button("select", GUILayout.Width(52))) Later(() => SelectCategory(kk));
                GUILayout.EndHorizontal();
            }
        }

        // -- standard, right: selection, contours, labels, one item --------------------------------
        void Right(float W, float H)
        {
            GUILayout.BeginArea(new Rect(W - RightW, 0, RightW, H), panel);
            int t = GUILayout.Toolbar(tab, new[] { "Selection (" + selList.Count + ")", "One item" });
            if (t != tab) Later(() => tab = t);
            scrollRight = GUILayout.BeginScrollView(scrollRight);
            if (tab == 0) SelectionTab(); else ItemTab();
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        void SelectionTab()
        {
            GUILayout.Label("Drag on the map with", small);
            int tl = GUILayout.Toolbar(tool, new[] { "move / turn", "lasso" });
            if (tl != tool) Later(() => tool = tl);
            GUILayout.Label("A click or a lasso", small);
            int sm = GUILayout.Toolbar(selMode, new[] { "starts a new selection", "adds  +", "removes  -" });
            if (sm != selMode) Later(() => selMode = sm);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("clear")) Later(ClearSelection);
            GUI.enabled = nn != null && selList.Count > 0;
            if (GUILayout.Button("+ nearest neighbours")) Later(Grow);
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            GUILayout.Label("\"+ nearest neighbours\" adds the items most like those selected (true neighbours, not map neighbours). Press again to grow further.", small);
            if (selList.Count == 0) { GUILayout.Label("Nothing selected. Click an item, lasso a group, or use \"select\" in the legend.", small); return; }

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
                    GUI.color = k < nm.Length ? (Color)Palette(k) : new Color(0.47f, 0.49f, 0.53f);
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

            // contours
            GUILayout.Space(4);
            GUILayout.Label("Contour", center);
            GUILayout.BeginHorizontal();
            GUI.enabled = lastOutline != null;
            if (GUILayout.Button("keep the lasso")) Later(() => SaveContour(false));
            GUI.enabled = Flat();
            if (GUILayout.Button("outline of the selection")) Later(() => SaveContour(true));
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            if (contours.Count > 0)
            {
                foreach (SavedContour c in contours)
                {
                    SavedContour cc = c;
                    GUILayout.BeginHorizontal();
                    cc.name = GUILayout.TextField(cc.name, GUILayout.Width(150));
                    GUILayout.Label(c.items.Length + " items, " + c.map, small);
                    if (GUILayout.Button("select", GUILayout.Width(52))) Later(() => Select(new List<int>(cc.items), selMode));
                    if (GUILayout.Button("x", GUILayout.Width(22))) Later(() => contours.Remove(cc));
                    GUILayout.EndHorizontal();
                }
            }
            if (GUILayout.Button("export labels and contours to a file")) Later(WriteExport);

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
                        if (GUILayout.Button(ds.choices[j], GUILayout.Width((RightW - 40) / per))) Later(() => SetLabel(choice));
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
            float side = (RightW - 46) / Cols;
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
            if (focus < 0) { GUILayout.Label("Click an item on the map (with \"move / turn\"), or a picture in the selection.", small); return; }
            int i = focus;
            Rect r = GUILayoutUtility.GetRect(RightW - 40, RightW - 40, GUILayout.Width(RightW - 40), GUILayout.Height(RightW - 40));
            DrawItem(r, i);
            GUILayout.Label("item " + i + (label[i] >= 0 ? "    your label: " + ds.choices[label[i]] : "    not labelled"));
            for (int f = 0; f < ds.fields.Length; f++)
                GUILayout.Label(ds.fields[f].name + ": " + (ds.fields[f].type == "category" ? ds.fields[f].categories[cat[f][i]] : num[f][i].ToString("0.####")), small);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(sel[i] ? "take out of the selection" : "add to the selection")) Later(() => Select(new List<int> { i }, sel[i] ? 2 : 1));
            GUI.enabled = nn != null;
            if (GUILayout.Button("select it and its neighbours")) Later(() => SelectNeighbours(i));
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            if (nn != null)
            {
                GUILayout.Label("Its true nearest neighbours (click to go there)", center);
                int k = ds.k_neighbors;
                const int Cols = 5;
                float side = (RightW - 46) / Cols;
                for (int a = 0; a < k; a += Cols)
                {
                    GUILayout.BeginHorizontal();
                    for (int j = a; j < Mathf.Min(a + Cols, k); j++)
                    {
                        int other = nn[i * k + j];
                        Rect q = GUILayoutUtility.GetRect(side, side, GUILayout.Width(side), GUILayout.Height(side));
                        DrawItem(new Rect(q.x, q.y, side - 2, side - 2), other);
                        if (GUI.Button(q, GUIContent.none, GUIStyle.none)) Later(() => { focus = other; Recolor(); });
                    }
                    GUILayout.EndHorizontal();
                }
            }
            if (ds.choices != null && ds.choices.Length > 0 && selList.Count == 0)
            {
                GUILayout.Label("Label this item", center);
                for (int k = 0; k < ds.choices.Length; k += 3)
                {
                    GUILayout.BeginHorizontal();
                    for (int j = k; j < Mathf.Min(k + 3, ds.choices.Length); j++)
                    {
                        int choice = j;
                        if (GUILayout.Button(ds.choices[j], GUILayout.Width((RightW - 40) / 3))) Later(() => SetLabel(choice));
                    }
                    GUILayout.EndHorizontal();
                }
            }
        }

        void DrawItem(Rect r, int i)
        {
            GUI.DrawTexture(r, dark);
            Texture2D tex; Rect uv; int a, inside;
            if (Tile(i, out tex, out uv, out a, out inside))
            {
                Color32 c = color[i];
                GUI.color = ds.glyph ? new Color(Mathf.Max(c.r, 90) / 255f, Mathf.Max(c.g, 90) / 255f, Mathf.Max(c.b, 90) / 255f) : Color.white;
                GUI.DrawTextureWithTexCoords(r, tex, uv);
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
            string[] nm = ColorNames();
            int[] codes = ColorCodes();
            if (names && codes != null && nm.Length > 0 && nm.Length <= 40 && colorBy != ByLabel)
            {
                Vector3[] sum = new Vector3[nm.Length];
                int[] cnt = new int[nm.Length];
                int step = Mathf.Max(1, cur.Length / 6000);
                for (int i = 0; i < cur.Length; i += step)
                {
                    int k = codes[i];
                    if (k < 0 || k >= nm.Length || hidden[k]) continue;
                    sum[k] += cur[i];
                    cnt[k]++;
                }
                for (int k = 0; k < nm.Length; k++)
                {
                    if (cnt[k] == 0) continue;
                    Vector2 g = ToGui(rot * (sum[k] / cnt[k]));
                    if (!view.Contains(g)) continue;
                    GUI.color = Color.black;
                    GUI.Label(new Rect(g.x - 79, g.y - 9, 160, 20), nm[k], center);
                    GUI.color = Color.Lerp(Color.white, Palette(k), 0.35f);
                    GUI.Label(new Rect(g.x - 80, g.y - 10, 160, 20), nm[k], center);
                }
                GUI.color = Color.white;
            }
            if (lineMat == null) return;
            float s = Scale();
            GL.PushMatrix();
            lineMat.SetPass(0);
            GL.LoadPixelMatrix(0, Screen.width / s, Screen.height / s, 0);
            GL.Begin(GL.LINES);
            if (Flat())
            {
                string here = livePca ? "pca " + (pcAxis[0] + 1) + "-" + (pcAxis[1] + 1) : mapName;
                GL.Color(new Color(1f, 1f, 1f, 0.8f));
                foreach (SavedContour c in contours)
                {
                    if (c.map != here || c.x.Length < 3) continue;
                    for (int i = 0; i < c.x.Length; i++)
                    {
                        int j = (i + 1) % c.x.Length;
                        Vector2 a = ToGui(new Vector3(c.x[i], c.y[i], 0)), b = ToGui(new Vector3(c.x[j], c.y[j], 0));
                        GL.Vertex3(a.x, a.y, 0); GL.Vertex3(b.x, b.y, 0);
                    }
                }
            }
            if (lasso.Count > 1)
            {
                GL.Color(new Color(0.3f, 0.9f, 1f, 1f));
                for (int i = 0; i < lasso.Count; i++)
                {
                    Vector2 a = lasso[i], b = lasso[(i + 1) % lasso.Count];
                    GL.Vertex3(a.x, a.y, 0); GL.Vertex3(b.x, b.y, 0);
                }
            }
            GL.End();
            GL.PopMatrix();
        }

        // -- the mouse on the map ------------------------------------------------------------------------
        void MapEvents(bool viewOnly)
        {
            Event e = Event.current;
            bool lassoTool = !viewOnly && tool == 1;
            if (e.type == EventType.ScrollWheel && view.Contains(e.mousePosition))
            {
                float f = Mathf.Exp(e.delta.y * 0.04f);
                Later(() => { zoom = Mathf.Clamp(zoom * f, 0.02f, 8f); dirty = true; });
                e.Use();
            }
            else if (e.type == EventType.MouseDown && view.Contains(e.mousePosition))
            {
                dragging = true; dragButton = e.button; dragFrom = e.mousePosition; dragMoved = 0f;
                if (lassoTool && e.button == 0) { lasso.Clear(); lasso.Add(e.mousePosition); }
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && dragging)
            {
                Vector2 d = e.delta;
                dragMoved += d.magnitude;
                if (lassoTool && dragButton == 0)
                {
                    if ((lasso[lasso.Count - 1] - e.mousePosition).sqrMagnitude > 9f) lasso.Add(e.mousePosition);
                }
                else if (dragButton == 0 && !Flat())
                    Later(() => { yaw -= d.x * 0.4f; pitch = Mathf.Clamp(pitch - d.y * 0.4f, -89f, 89f); dirty = true; });
                else
                {
                    float perUnit = 2f * zoom / Mathf.Max(view.height, 1f);
                    Later(() => { pan += new Vector2(-d.x * perUnit, d.y * perUnit); dirty = true; });
                }
                e.Use();
            }
            else if (e.type == EventType.MouseUp && dragging)
            {
                dragging = false;
                Vector2 at = e.mousePosition;
                if (lassoTool && dragButton == 0 && dragMoved > 6f) Later(() => { LassoDone(); lasso.Clear(); });
                else if (!viewOnly && dragMoved <= 6f && dragButton == 0)
                    Later(() =>
                    {
                        lasso.Clear();
                        int hit = Pick(at, 12f);
                        if (hit < 0) return;
                        focus = hit;
                        if (selMode == 1) Select(new List<int> { hit }, 1);
                        else if (selMode == 2) Select(new List<int> { hit }, 2);
                        else Recolor();
                    });
                else Later(() => lasso.Clear());
                e.Use();
            }
            else if (e.type == EventType.KeyDown && GUIUtility.keyboardControl == 0)
            {
                if (e.keyCode == KeyCode.Space) { Later(() => autoRotate = !autoRotate); e.Use(); }
                else if (e.keyCode == KeyCode.Escape && !viewOnly) { Later(ClearSelection); e.Use(); }
            }
        }
    }
}
