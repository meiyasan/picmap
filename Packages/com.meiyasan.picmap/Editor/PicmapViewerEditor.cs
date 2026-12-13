using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Picmap
{
    /// <summary>The viewer's Inspector: the collection, the map and the display chosen from what the data folder holds.</summary>
    [CustomEditor(typeof(PicmapViewer))]
    public class PicmapViewerEditor : Editor
    {
        bool requestChanged, planeOn;

        // the fields this Inspector has a place for (and "map", which the Mapping choice replaced); any other
        // public field of the viewer - one just added to PicmapViewer.cs - is drawn under "Other", so it shows
        static readonly HashSet<string> Placed = new HashSet<string>
        {
            "m_Script", "map", "dataRoot", "dataset", "colourBy", "filters", "liveFade", "mapSet", "dimensions", "layout", "showPictures", "insideSum",
            "showInside", "insideMapping", "showLabels", "showAxes", "pictureSize", "pointSize", "attractMode", "pauseTime",
            "attractSpeed", "pointsGrow", "glow", "opacity", "hoverCard", "fixedPictureRange", "centreOnClick", "tagBy",
            "backdrop", "hideSceneGrid", "hud", "uiScale", "background", "debugInput", "onDatasetOpened", "onMapChanged",
            "onItemPicked", "onSelectionChanged",
        };

        void OtherFields()
        {
            List<SerializedProperty> rest = new List<SerializedProperty>();
            SerializedProperty it = serializedObject.GetIterator();
            for (bool enter = true; it.NextVisible(enter); enter = false)
                if (!Placed.Contains(it.name)) rest.Add(it.Copy());
            if (rest.Count == 0) return;
            if (!PicmapStyle.Section("viewer.other", "Other", rest.Count + (rest.Count == 1 ? " field" : " fields"), "Fields of the viewer this Inspector has no place for yet: a field just added to PicmapViewer.cs shows here.")) return;
            foreach (SerializedProperty p in rest) EditorGUILayout.PropertyField(p, true);
            PicmapStyle.End();
        }
        // (not kept over a script reload: Unity keeps an Inspector alive through it and hands its text fields back
        // empty, not null - an empty choice was then applied, and the viewer went back to its first mapping)
        [System.NonSerialized] string mappingPicked;
        int planeTurned = -1;

        static string Clean(string s)
        {
            return (s ?? "").Replace("/", " per ").Replace("&", "and");   // a popup reads these as sub-menus and shortcuts
        }

        static void Choice(SerializedProperty p, string label, List<string> values, List<string> shown)
        {
            int at = Mathf.Max(0, values.IndexOf(p.stringValue));
            if (values.IndexOf(p.stringValue) < 0) { values.Add(p.stringValue); shown.Add(Clean(p.stringValue) + "  (not in the data)"); at = values.Count - 1; }
            int pick = EditorGUILayout.Popup(label, at, shown.ToArray());
            if (pick != at) p.stringValue = values[pick];
        }

        // A viewer comes with its Writer: one made before there was a Writer gets it the first time it is
        // selected (an undoable change of the scene, to be saved with it).
        void OnEnable()
        {
            PicmapViewer.Changed -= Repaint;
            PicmapViewer.Changed += Repaint;      // the selection changed on the map: its figures here too
            PicmapViewer v = target as PicmapViewer;
            if (v == null || Application.isPlaying || v.Writer != null || EditorUtility.IsPersistent(v)) return;
            Undo.AddComponent<PicmapWriter>(v.gameObject);
        }


        // what the selection is made of: how many, the commonest classes of each class field (and how many times
        // commoner they are than in the whole dataset), each value's median beside the whole dataset's
        void SelectionSection(PicmapViewer v, PicDataset ds)
        {
            if (ds == null) return;
            string holds = v.Selection.Count == 0 ? "nothing selected" : v.Selection.Count + " of " + ds.n + "  (" + (100f * v.Selection.Count / ds.n).ToString(v.Selection.Count * 1000 < ds.n ? "0.00" : "0.0") + " %)";
            if (!PicmapStyle.Section("viewer.selection", "Selection", holds, "What the selection is made of: its commonest classes, and its values beside the whole dataset's.")) return;
            if (v.Selection.Count == 0)
            {
                EditorGUILayout.LabelField("Lasso or rectangle on the map; Shift adds, Ctrl removes.", EditorStyles.miniLabel);
                PicmapStyle.End();
                return;
            }
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Clear", EditorStyles.miniButton, GUILayout.Width(48))) v.ClearSelection();
            EditorGUILayout.EndHorizontal();
            foreach (PicmapViewer.FieldSummary f in v.SelectionSummary(4))
            {
                if (f.classes)
                {
                    EditorGUILayout.LabelField(f.title + (f.none > 0 ? "   (" + f.none + " without)" : ""), EditorStyles.miniBoldLabel);
                    for (int k = 0; k < f.names.Count; k++)
                    {
                        Rect r = EditorGUILayout.GetControlRect(false, 15f);
                        r = EditorGUI.IndentedRect(r);
                        float barW = 54f;
                        EditorGUI.DrawRect(new Rect(r.x, r.y + 4f, barW, 7f), new Color(1f, 1f, 1f, 0.08f));
                        EditorGUI.DrawRect(new Rect(r.x, r.y + 4f, barW * f.shares[k], 7f), f.colours[k]);
                        string lift = f.lifts[k] >= 1.95f ? "   \u00d7" + f.lifts[k].ToString("0.#") + " vs all" : f.lifts[k] > 0f && f.lifts[k] <= 0.5f ? "   \u00f7" + (1f / f.lifts[k]).ToString("0.#") + " vs all" : "";
                        EditorGUI.LabelField(new Rect(r.x + barW + 6f, r.y, r.width - barW - 6f, r.height),
                            f.names[k] + "   " + f.counts[k] + "  " + Mathf.RoundToInt(100f * f.shares[k]) + " %" + lift, EditorStyles.miniLabel);
                    }
                    if (f.more > 0) EditorGUILayout.LabelField("and " + f.more + " more classes", EditorStyles.miniLabel);
                }
                else
                {
                    EditorGUILayout.LabelField(new GUIContent(f.title + "   " + Short(f.median) + "  (" + Short(f.low) + " - " + Short(f.high) + ")",
                        "The selection's median, and its middle 80 % in brackets; the whole dataset: " + Short(f.allMedian) + "  (" + Short(f.allLow) + " - " + Short(f.allHigh) + ")"),
                        new GUIContent("all: " + Short(f.allMedian) + "  (" + Short(f.allLow) + " - " + Short(f.allHigh) + ")"), EditorStyles.miniLabel);
                }
            }
            PicmapStyle.End();
        }

        // Filter: one row per value filtered - a number's range, a category's classes - and a menu adding one.
        // Only what passes every filter is shown on the map, counted in the legend and named.
        void FilterSection(PicmapViewer v, PicDataset ds)
        {
            if (ds == null || ds.fields == null) return;
            List<string> filtered = new List<string>();
            foreach (PicmapViewer.PicFilter f in v.filters) if (f != null) filtered.Add(f.field);
            string holds = v.filters.Count == 0 ? "all " + ds.n : v.KeptCount + " of " + ds.n + " · " + string.Join(", ", filtered.ToArray());
            if (!PicmapStyle.Section("viewer.filter", "Filter", holds, "Only the items passing every filter are shown, counted and named. A filter is kept with the scene, by the value's name.")) return;
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.PrefixLabel(new GUIContent("Filter On", "Add a row for one of the dataset's values."));
            if (EditorGUILayout.DropdownButton(new GUIContent("Add a value"), FocusType.Passive))
            {
                GenericMenu menu = new GenericMenu();
                foreach (PicField f in ds.fields)
                {
                    if (v.FilterOn(f.name) != null || (f.type == "category" && (f.categories == null || f.categories.Length < 2))) continue;
                    PicField field = f;
                    menu.AddItem(new GUIContent(Clean(f.Shown)), false, () => AddFilter(v, field));
                }
                if (v.filters.Count > 0) { menu.AddSeparator(""); menu.AddItem(new GUIContent("Remove All"), false, () => { Undo.RecordObject(v, "Filter"); v.ClearFilters(); }); }
                menu.ShowAsContext();
            }
            EditorGUILayout.EndHorizontal();
            foreach (PicmapViewer.PicFilter f in v.filters.ToArray())
            {
                PicField field = null;
                foreach (PicField g in ds.fields) if (g.name == f.field) field = g;
                EditorGUILayout.BeginHorizontal();
                if (field == null)
                {
                    EditorGUILayout.LabelField(f.field, "not in this dataset", EditorStyles.miniLabel);
                }
                else if (field.type == "number")
                {
                    // a range slider (logarithmic for a value spanning decades), its two ends as numbers
                    bool log = field.log && field.min > 0f;
                    float lo = log ? Mathf.Log10(field.min) : field.min, hi = log ? Mathf.Log10(field.max) : field.max;
                    float a = log ? Mathf.Log10(Mathf.Max(f.min, field.min)) : f.min, b = log ? Mathf.Log10(Mathf.Max(f.max, field.min)) : f.max;
                    float min = f.min, max = f.max;
                    EditorGUI.BeginChangeCheck();
                    EditorGUILayout.MinMaxSlider(new GUIContent(Clean(field.Shown), field.about), ref a, ref b, lo, hi);
                    if (EditorGUI.EndChangeCheck()) { min = log ? Mathf.Pow(10f, a) : a; max = log ? Mathf.Pow(10f, b) : b; }
                    EditorGUI.BeginChangeCheck();
                    float typed = EditorGUILayout.DelayedFloatField(Round(min), GUILayout.Width(52));
                    if (EditorGUI.EndChangeCheck()) min = typed;
                    EditorGUI.BeginChangeCheck();
                    typed = EditorGUILayout.DelayedFloatField(Round(max), GUILayout.Width(52));
                    if (EditorGUI.EndChangeCheck()) max = typed;
                    if (min != f.min || max != f.max)
                    {
                        Undo.RecordObject(v, "Filter");
                        v.FilterRange(f.field, Mathf.Min(min, max), Mathf.Max(min, max));
                    }
                }
                else
                {
                    // a few classes: one toggle each; many: a menu with a tick per class
                    EditorGUILayout.PrefixLabel(new GUIContent(Clean(field.Shown), field.about));
                    int off = 0;
                    foreach (string c in field.categories) if (System.Array.IndexOf(f.off, c) >= 0) off++;
                    if (field.categories.Length <= 6)
                    {
                        foreach (string c in field.categories)
                        {
                            bool on = System.Array.IndexOf(f.off, c) < 0;
                            bool now = GUILayout.Toggle(on, Clean(c), EditorStyles.miniButton);
                            if (now != on) { Undo.RecordObject(v, "Filter"); v.FilterClass(f.field, c, now); GUIUtility.ExitGUI(); }
                        }
                    }
                    else if (EditorGUILayout.DropdownButton(new GUIContent((field.categories.Length - off) + " of " + field.categories.Length), FocusType.Passive, EditorStyles.miniPullDown))
                    {
                        GenericMenu menu = new GenericMenu();
                        foreach (string c in field.categories)
                        {
                            string cc = c;
                            bool on = System.Array.IndexOf(f.off, c) < 0;
                            menu.AddItem(new GUIContent(Clean(c)), on, () => { Undo.RecordObject(v, "Filter"); v.FilterClass(f.field, cc, !on); });
                        }
                        menu.ShowAsContext();
                    }
                }
                if (GUILayout.Button(new GUIContent("×", "Remove this filter"), EditorStyles.miniButton, GUILayout.Width(20)))
                {
                    Undo.RecordObject(v, "Filter");
                    v.RemoveFilter(f.field);
                    GUIUtility.ExitGUI();
                }
                EditorGUILayout.EndHorizontal();
            }
            PicmapStyle.End();
        }

        static void AddFilter(PicmapViewer v, PicField f)
        {
            Undo.RecordObject(v, "Filter");
            v.AddFilter(f.name);
        }

        static float Round(float x)
        {
            float a = Mathf.Abs(x);
            if (a == 0f) return 0f;
            float step = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(a)) - 2f);
            return Mathf.Round(x / step) * step;
        }

        static string ShowSummary(PicmapViewer v, PicDataset ds)
        {
            if (ds == null) return "no dataset open";
            string pca = v.PcaSummary;
            string s = ds.folder + " · " + v.MappingShortTitle(v.CurrentMapping) + (pca.Length > 0 ? " · " + pca : "") + " · " + PicmapViewer.LayoutName(v.Planes);
            return v.Planes == PicmapViewer.PlaneLayout.One ? s + " · " + v.dimensions + "-D" : s;
        }

        static string LookSummary(PicmapViewer v, PicDataset ds)
        {
            string by = string.IsNullOrEmpty(v.colourBy) ? (ds != null ? ds.default_color : "") : v.colourBy;
            string s = "colour: " + (by == "labels" ? "your labels" : by == "honesty" ? "map honesty" : by);
            if (v.showLabels) s += " · names";
            if (v.showAxes) s += " · axes";
            if (v.showPictures) s += " · pictures";
            return s;
        }

        static string Short(float x)
        {
            float a = Mathf.Abs(x);
            return a >= 1000f ? x.ToString("0") : a >= 10f ? x.ToString("0.#") : a >= 1f ? x.ToString("0.##") : x.ToString("0.###");
        }

        void OnDisable() { PicmapViewer.Changed -= Repaint; }

        public override bool RequiresConstantRepaint()
        {
            PicmapViewer v = (PicmapViewer)target;
            return v.Computing;
        }

        public override void OnInspectorGUI()
        {
            PicmapViewer v = (PicmapViewer)target;
            PicmapPack.HandleDrop(new Rect(), v);          // a .picmap dropped anywhere on it is opened
            if (!PicmapMainWindow.Hosting) { PicmapMainWindow.Card(ShowSummary(v, v.Dataset), "Viewer"); return; }
            serializedObject.Update();
            // what was shown, to go back to if the maps a new choice needs are not made
            string wasSet = v.mapSet;
            PicmapViewer.PlaneLayout wasLayout = v.layout;
            int wasPlanes = v.PlanesOn, wasDims = v.dimensions;

            SerializedProperty collection = serializedObject.FindProperty("dataset");
            PicDataset ds = v.Dataset;
            SerializedProperty colour = serializedObject.FindProperty("colourBy");
            bool showOpen = PicmapStyle.Section("viewer.show", "Show", ShowSummary(v, ds), "The dataset, its mapping and how it is laid out.");
            PicIndexEntry[] all = v.Datasets;
            if (!showOpen) { }
            else if (all != null && all.Length > 0)
            {
                List<string> values = new List<string> { "" }, shown = new List<string> { "(none: the list of datasets)" };
                foreach (PicIndexEntry e in all) { values.Add(e.folder); shown.Add(Clean(e.name) + "   (" + e.n + ", " + e.mode + ")"); }
                Choice(collection, "Dataset", values, shown);
            }
            else EditorGUILayout.PropertyField(collection);

            bool ready = ds != null && ds.folder == collection.stringValue && ds.maps != null;
            if (showOpen && ready)
            {
                // the mapping: one of the Picmap Writer's list; the rest only places its points
                List<string> keys = v.Mappings();
                string key = v.CurrentMapping;
                List<string> titles = new List<string>();
                foreach (string k in keys) titles.Add(v.MappingMenuName(k).Replace("&", "and"));
                SerializedProperty setP = serializedObject.FindProperty("mapSet");
                int si = keys.IndexOf(key);
                // grouped by where they come from; the button says the mapping's name
                Rect line = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent("Mapping", "Grouped by where they come from. The list is kept by the Picmap Writer: what is made, in what order, under what name."));
                string leaf = si >= 0 ? titles[si].Substring(titles[si].LastIndexOf('/') + 1) : "";
                if (EditorGUI.DropdownButton(line, new GUIContent(leaf, si >= 0 ? titles[si].Replace("/", " / ") : ""), FocusType.Keyboard))
                {
                    GenericMenu menu = new GenericMenu();
                    for (int k = 0; k < keys.Count; k++)
                    {
                        string chosen = keys[k];
                        menu.AddItem(new GUIContent(titles[k]), k == si, () => { mappingPicked = chosen; Repaint(); });
                    }
                    menu.DropDown(line);
                }
                if (!string.IsNullOrEmpty(mappingPicked)) { setP.stringValue = mappingPicked; key = mappingPicked; mappingPicked = null; requestChanged = true; }
                EditorGUI.BeginChangeCheck();
                SerializedProperty dm = serializedObject.FindProperty("dimensions");
                SerializedProperty lay = serializedObject.FindProperty("layout");
                // how it is shown: as far as this mapping can be (one map; side by side and the RGB box for one made
                // from the pictures' planes; the RGB space for any, with planes)
                // every layout is offered; one this mapping cannot take shows the pictures' mapping of the same method
                List<PicmapViewer.PlaneLayout> lays = v.AllLayouts;
                PicmapViewer.PlaneLayout layNow = v.LayoutsFor(key).Contains((PicmapViewer.PlaneLayout)lay.enumValueIndex) ? (PicmapViewer.PlaneLayout)lay.enumValueIndex : PicmapViewer.PlaneLayout.One;
                if (lays.Count > 1)
                {
                    int li = EditorGUILayout.Popup(new GUIContent("Layout", "R, G, B side by side, the RGB box and the overlay need a mapping made from the pictures: chosen on another one, they show the pictures' mapping of the same method."), lays.IndexOf(layNow), lays.ConvertAll(PicmapViewer.LayoutName).ToArray());
                    if (lays[li] != layNow)
                    {
                        layNow = lays[li];
                        if (!v.LayoutsFor(key).Contains(layNow))
                        {
                            string other = v.PictureMappingLike(key);
                            if (other != null) { setP.stringValue = other; key = other; }
                        }
                        lay.enumValueIndex = (int)layNow;
                    }
                }
                if (layNow == PicmapViewer.PlaneLayout.One)
                {
                    // its 2-D or 3-D: a mapping made from the pictures has both; one of the dataset's own, those it has
                    List<int> has = v.MappingIsPlanes(key) ? new List<int> { 2, 3 } : v.MappingDims(key);
                    if (has.Count > 1)
                    {
                        int di = Mathf.Max(0, has.IndexOf(dm.intValue));
                        int dPick = has[EditorGUILayout.Popup("Dimensions", di, has.ConvertAll(d => d + "-D").ToArray())];
                        if (dPick != dm.intValue) dm.intValue = dPick;
                    }
                }
                if (EditorGUI.EndChangeCheck()) requestChanged = true;
                // a PCA map shows only the variance of the components on its axes: said, so the view is judged by it
                string pcaHeld = v.PcaSummary;
                if (pcaHeld.Length > 0)
                    EditorGUILayout.LabelField(new GUIContent(" ", "A PCA map is the collection's own features, no fit: what it does not show is in the other components."),
                        new GUIContent("On the axes: " + pcaHeld), EditorStyles.wordWrappedMiniLabel);
                if (v.HasPictures && ds.channels != null && ds.channels.Length == 3 && (v.MappingIsPlanes(key) || layNow == PicmapViewer.PlaneLayout.Space || serializedObject.FindProperty("showPictures").boolValue))
                {
                    // one map: the map made from the planes on (all three: the planes together); else the panels shown
                    string[] planesNames = v.PlaneNames;
                    Rect row = EditorGUILayout.GetControlRect();
                    EditorGUI.LabelField(new Rect(row.x, row.y, EditorGUIUtility.labelWidth, row.height), new GUIContent("Planes", "One map: the map made from the planes on - all three: the planes together. RGB box: the 3-D map inside, of the planes on (the walls always show each plane). Side by side: the planes' maps shown. Off: its colour out of the pictures."));
                    row = new Rect(row.x + EditorGUIUtility.labelWidth + 2f, row.y, row.width - EditorGUIUtility.labelWidth - 2f, row.height);
                    float w = row.width / 3f;
                    for (int c = 0; c < 3; c++)
                    {
                        Color was = GUI.contentColor;
                        GUI.contentColor = Color.Lerp((Color)PicmapViewer.PlaneTint[c], Color.white, 0.25f);
                        bool on = EditorGUI.ToggleLeft(new Rect(row.x + c * w, row.y, w, row.height), planesNames[c], v.PlaneShown(c));
                        GUI.contentColor = was;
                        // applied once the Inspector has written its fields back (that write would undo it)
                        if (on != v.PlaneShown(c)) { planeTurned = c; planeOn = on; }
                    }
                }
                if (layNow == PicmapViewer.PlaneLayout.Walls)
                {
                    // inside the RGB cube: the walls summed, the 3-D map of the planes on, or nothing
                    SerializedProperty sum = serializedObject.FindProperty("insideSum"), insideOn = serializedObject.FindProperty("showInside"), other = serializedObject.FindProperty("insideMapping");
                    List<string> others = v.InsideCandidates();
                    List<string> insideNames = new List<string> { "Sum of the walls", "3-D map of the planes on", "Nothing" };
                    foreach (string k in others) insideNames.Add("Another mapping/" + v.MappingMenuName(k).Replace("&", "and"));
                    int otherAt = others.IndexOf(other.stringValue);
                    int now = !insideOn.boolValue ? 2 : otherAt >= 0 ? 3 + otherAt : sum.boolValue ? 0 : 1;
                    int pick = EditorGUILayout.Popup(new GUIContent("Inside", "Inside the cube: each item at the sum of its places on the walls of the planes on, the 3-D map made from those planes, another mapping's 3-D map (a classifier's, say), or nothing. Each item held is joined to its places on the walls."),
                                                     now, insideNames.ToArray());
                    if (pick != now)
                    {
                        insideOn.boolValue = pick != 2;
                        other.stringValue = pick >= 3 ? others[pick - 3] : "";
                        if (pick < 2) sum.boolValue = pick == 0;
                        requestChanged = true;
                    }
                }
            }
            if (showOpen && v.Computing && v.MakingStatus.Length > 0)
            {
                EditorGUI.ProgressBar(EditorGUILayout.GetControlRect(), 0f, "making " + v.MakingStatus);
                if (GUILayout.Button("Stop")) v.CancelCompute();
            }
            if (showOpen) PicmapStyle.End();

            if (PicmapStyle.Section("viewer.look", "Look", LookSummary(v, ds), "What colours the items, and what is drawn with them."))
            {
                if (ready)
                {
                    List<string> values = new List<string> { "", "labels" };
                    List<string> shown = new List<string> { "(the dataset's own: " + ds.default_color + ")", "your labels" };
                    foreach (PicField f in ds.fields) { values.Add(f.name); shown.Add(Clean(f.name)); }
                    values.Add("honesty"); shown.Add("map honesty");
                    Choice(colour, "Colour By", values, shown);
                }
                else EditorGUILayout.PropertyField(colour);
                EditorGUILayout.PropertyField(serializedObject.FindProperty("showLabels"), new GUIContent("Labels"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("showAxes"), new GUIContent("Axes"));
                using (new EditorGUI.DisabledScope(ds != null && !v.HasPictures))
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("showPictures"), new GUIContent("Pictures"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty(serializedObject.FindProperty("showPictures").boolValue ? "pictureSize" : "pointSize"), new GUIContent("Size"));
                PicmapStyle.End();
            }

            FilterSection(v, ds);

            SerializedProperty attract = serializedObject.FindProperty("attractMode");
            if (PicmapStyle.Section("viewer.motion", "Motion", attract.boolValue ? "attract mode · pauses " + v.pauseTime.ToString("0") + " s" : "still", "Attract Mode: the map turns on its own, and pauses while it is used."))
            {
                EditorGUILayout.PropertyField(attract, new GUIContent("Attract Mode"));
                if (attract.boolValue)
                {
                    EditorGUI.indentLevel++;
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("pauseTime"), new GUIContent("Pause Time (s)"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("attractSpeed"), new GUIContent("Turn Speed"));
                    EditorGUI.indentLevel--;
                }
                PicmapStyle.End();
            }
            SelectionSection(v, ds);
            OtherFields();

            if (PicmapStyle.Section("viewer.more", "More", "HUD " + v.hud + (v.glow ? " · glow" : "") + " · live fade " + v.liveFade.ToString("0") + " s", null, false))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("pointsGrow"), new GUIContent("Dots Grow With Zoom"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("glow"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("opacity"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("hoverCard"), new GUIContent("Card Over The Map"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("fixedPictureRange"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("centreOnClick"), new GUIContent("Centre On Double Click"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("tagBy"), new GUIContent("Tag Clusters By"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("backdrop"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("hideSceneGrid"), new GUIContent("Hide Unity Grid"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("liveFade"), new GUIContent("Live Fade (s)"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("hud"), new GUIContent("Interface (HUD)"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("uiScale"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("background"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("dataRoot"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("debugInput"), new GUIContent("Mouse Diagnosis"));
                PicmapStyle.End();
            }
            int listeners = v.onDatasetOpened.GetPersistentEventCount() + v.onMapChanged.GetPersistentEventCount() + v.onItemPicked.GetPersistentEventCount() + v.onSelectionChanged.GetPersistentEventCount();
            if (PicmapStyle.Section("viewer.events", "Events", listeners == 0 ? "none" : listeners + (listeners == 1 ? " listener" : " listeners"), "What other scripts are told: a dataset opened, a map shown, an item picked, the selection changed.", false))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("onDatasetOpened"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("onMapChanged"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("onItemPicked"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("onSelectionChanged"));
                PicmapStyle.End();
            }
            serializedObject.ApplyModifiedProperties();
            if (planeTurned >= 0)
            {
                Undo.RecordObject(v, "Picmap plane");
                v.ShowPlane(planeTurned, planeOn);
                EditorUtility.SetDirty(v);
                planeTurned = -1;
                requestChanged = true;
            }
            if (requestChanged && ds != null)
            {
                requestChanged = false;
                if (!v.ShowRequest())
                {
                    List<string> missing = v.MissingMaps();
                    if (EditorUtility.DisplayDialog("Not made yet",
                        "\"" + v.MappingTitle(v.CurrentMapping) + "\" has no map for: " + string.Join("; ", missing.ToArray()) + ".\n\nMake " + (missing.Count == 1 ? "it" : "them") + " now, the same way as the rest of it? " +
                        "About a minute each, in the background.", "Make", "Cancel"))
                        v.MakeMissing();
                    else
                    {
                        v.mapSet = wasSet; v.layout = wasLayout; v.PlanesOn = wasPlanes; v.dimensions = wasDims;
                        EditorUtility.SetDirty(v);
                    }
                }
            }
            requestChanged = false;

            EditorGUILayout.Space();
            if (!string.IsNullOrEmpty(v.Error)) EditorGUILayout.HelpBox(v.Error, MessageType.Error);
            if (v.DataMissing) DataMissingRow(v);
            if (v.startEmpty && ds != null)
            {
                EditorGUILayout.HelpBox("Started from zero: the maps of " + ds.name + " stay, its own points are hidden. The live detections make the map.", MessageType.Info);
                if (GUILayout.Button(new GUIContent("Back to the data", "The dataset's own points shown again; the live detections stay."))) ShowData(v);
            }
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(ds != null ? ds.n + " items, " + v.Selection.Count + " selected" : "no dataset open", EditorStyles.miniLabel);
            if (EditorGUILayout.DropdownButton(new GUIContent("Actions"), FocusType.Passive, GUILayout.Width(80f)))
            {
                GenericMenu menu = new GenericMenu();
                menu.AddItem(new GUIContent("Windows/Map"), false, () => PicmapWindow.Open());
                menu.AddItem(new GUIContent("Windows/Item"), false, () => PicmapItemWindow.Open());
                menu.AddItem(new GUIContent("Windows/Settings"), false, () => PicmapSettingsWindow.Open());
                menu.AddItem(new GUIContent("Windows/Legend"), false, () => PicmapLegendWindow.Open());
                menu.AddItem(new GUIContent("Windows/Selection"), false, () => PicmapSelectionWindow.Open());
                menu.AddItem(new GUIContent("Windows/Strip"), false, () => PicmapStripWindow.Open());
                menu.AddSeparator("Windows/");
                menu.AddItem(new GUIContent("Windows/All"), false, () => PicmapWindow.OpenAll());
                menu.AddItem(new GUIContent("Windows/New Dataset"), false, () => PicmapNewDataset.Open());
                if (ds != null)
                {
                    menu.AddItem(new GUIContent("Tag clusters"), false, () => v.TagClusters());
                    if (v.Tags.Count > 0) menu.AddItem(new GUIContent("Remove tags"), false, () => v.ClearTags());
                    if (ds.mode != "outreach") menu.AddItem(new GUIContent("Outreach"), v.Presenting, () => { if (v.Presenting) v.StopOutreach(); else v.StartOutreach(); });
                }
                menu.AddSeparator("");
                menu.AddItem(new GUIContent("Open .picmap..."), false, () => OpenPack(v));
                if (ds != null) menu.AddItem(new GUIContent("Export dataset as .picmap..."), false, () => EditorApplication.ExecuteMenuItem("Picmap/Export Dataset as .picmap..."));
                // a start from zero needs a dataset open (its maps); it is ended from here with or without one
                if (v.startEmpty) menu.AddItem(new GUIContent("Back to the data (the points shown again)"), false, () => ShowData(v));
                else if (ds != null) menu.AddItem(new GUIContent("Start from zero (the maps, without the points)"), false, () => StartFromZero(v));
                menu.AddItem(new GUIContent("Reload data"), false, () => v.Reload());
                menu.ShowAsContext();
            }
            EditorGUILayout.EndHorizontal();
        }

        // the data folder named is not on this machine: the ways on (no start from zero: without maps there is
        // nothing to place the live detections on)
        static void DataMissingRow(PicmapViewer v)
        {
            string[] shared = PicmapPack.Shared();
            EditorGUILayout.LabelField(shared.Length > 0
                ? "The project shares " + string.Join(", ", shared) + " in its " + PicmapPack.SharedFolder + "/ folder: drop it here or on the Map window, or open it."
                : "A .picmap of the maps and values alone, without the pictures, is a few MB and is enough.", EditorStyles.wordWrappedMiniLabel);
            foreach (string one in shared)
            {
                string name = one;
                if (GUILayout.Button(new GUIContent("Open " + PicmapPack.SharedFolder + "/" + name, "The maps and values the project shares, unpacked into " + PicmapPack.OpenedFolder + "/ and shown.")))
                    EditorApplication.delayCall += () => PicmapPack.Open(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.dataPath), PicmapPack.SharedFolder, name), v);
            }
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Open a .picmap...", "Datasets whose maps are made, in one file, written on the machine that has them (Picmap > Export Dataset as .picmap...). Also dropped here."))) OpenPack(v);
            if (GUILayout.Button(new GUIContent("Use the project's data", "The datasets in Assets/StreamingAssets/Picmap, which are in the repository.")))
            {
                Undo.RecordObject(v, "Picmap data");
                bool there = !string.IsNullOrEmpty(v.dataset) && System.IO.Directory.Exists(System.IO.Path.Combine(Application.streamingAssetsPath, "Picmap", v.dataset));
                v.UseData("", there ? v.dataset : "");
                EditorUtility.SetDirty(v);
            }
            EditorGUILayout.EndHorizontal();
        }

        // the file panel, then the unpacking and its progress, after this pass of the Inspector, not inside it (as a
        // drop is): a button calls it between two layout groups
        static void OpenPack(PicmapViewer v)
        {
            EditorApplication.delayCall += () =>
            {
                string path = EditorUtility.OpenFilePanel("Open a .picmap", PicmapPack.StartFolder, "picmap");
                if (!string.IsNullOrEmpty(path)) PicmapPack.Open(path, v);
            };
        }

        static void StartFromZero(PicmapViewer v)
        {
            Undo.RecordObject(v, "Picmap start from zero");
            v.StartFromZero();
            EditorUtility.SetDirty(v);
        }

        static void ShowData(PicmapViewer v)
        {
            Undo.RecordObject(v, "Picmap back to the data");
            v.ShowData();
            EditorUtility.SetDirty(v);
        }
    }
}
