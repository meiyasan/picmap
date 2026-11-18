using System;
using System.Collections.Generic;
using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// What is in the event shown, as a table: its particles, each with the quantities one asks
    /// about first, and its hits by collection. A click on a particle picks it out in the scene —
    /// its track heavier, its hits larger, the rest fainter — and lists everything known about it;
    /// a click on a column's heading sorts by it.
    ///
    /// The Physics window's Particles and Hits tabs are these tables (<see cref="DrawContent"/>);
    /// its other tabs are where events are made, chosen and filtered. A particle the filter leaves
    /// out is listed greyed.
    /// </summary>
    public sealed class EventBrowserWindow : EditorWindow
    {
        private static readonly string[] Columns = { "#", "particle", "pdg", "q", "p", "pT", "eta", "phi", "t", "hits" };
        private static readonly float[] Widths = { 28, 82, 52, 26, 56, 56, 52, 52, 50, 36 };

        private Vector2 scroll, detailScroll;
        [SerializeField] private int sortBy;
        [SerializeField] private bool descending;
        [SerializeField] private int tab;
        private long builtFor = -1;
        private int[] order = Array.Empty<int>(), hitCount = Array.Empty<int>();
        private int sortedBy = -1;
        private bool sortedDescending;

        /// <summary>The Physics window, on its Particles tab: the browser is a part of it.</summary>
        public static void ShowWindow() => EventsWindow.ShowWindow(EventsWindow.ParticlesTab);

        private void OnInspectorUpdate() => Repaint();

        private static string NameOf(int code)
        {
            ParticleInfo info = EventTools.Particle(code);
            return info != null ? info.Name : code.ToString();
        }

        // What a layout pass drew with, kept for the passes that follow it until the next one: the
        // event, the rows in view, the particle picked. IMGUI lays a window out, then draws it, and
        // the two must make the same controls; an event replaced by the player, a scroll, or a click
        // that opens the details between them made Unity abort the window ("Invalid GUILayout state").
        private Physics.Event laidOut;
        private int rowsFirst, rowsLast, laidOutPick = -1;

        // On its own (an instance left from before it joined the Physics window): the same two tables.
        private void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.FlexibleSpace();
                tab = GUILayout.Toolbar(tab, new[] { "Particles", "Hits" }, EditorStyles.toolbarButton, GUILayout.Width(120));
            }
            DrawContent(tab == 0 ? Table.Particles : Table.Hits);
        }

        public enum Table { Particles, Hits }

        /// <summary>One of the tables of the event shown; the Physics window draws them on its tabs.</summary>
        public void DrawContent(Table table) => DrawContent(table, 0f);

        // The list's own height inside a window that scrolls as a whole (the ROOT window); 0: all the window has.
        private float listHeight;

        /// <summary>A table with a list <paramref name="height"/> points tall (0: as tall as the window).</summary>
        public void DrawContent(Table table, float height)
        {
            listHeight = height;
            if (UnityEngine.Event.current.type == EventType.Layout || laidOut == null)
            {
                laidOut = EventQueue.Current;
                laidOutPick = EventSelection.Particle;
            }
            Physics.Event current = laidOut;
            if (current.IsEmpty)
            {
                EditorGUILayout.HelpBox("No event is shown. Read an event file or fire the particle gun (Physics window, Gun tab); what comes is listed here.", MessageType.Info);
                return;
            }
            if (table == Table.Particles) Particles(current);
            else Hits(current);
        }

        private double Value(Physics.Event e, int column, int i)
        {
            ParticleTable p = e.Particles;
            switch (column)
            {
                case 0: return i;
                case 1: return p.Pdg[i];
                case 2: return p.Pdg[i];
                case 3: return p.Charge[i];
                case 4: return p.Momentum[i].Magnitude;
                case 5: return p.Momentum[i].Perp;
                case 6: return p.Momentum[i].Eta;
                case 7: return p.Momentum[i].Phi;
                case 8: return p.Time[i];
                default: return i < hitCount.Length ? hitCount[i] : 0;
            }
        }

        private void Particles(Physics.Event current)
        {
            ParticleTable particles = current.Particles;
            if (builtFor != EventQueue.Version || order.Length != particles.Count)
            {
                builtFor = EventQueue.Version;
                order = new int[particles.Count];
                for (int i = 0; i < order.Length; i++) order[i] = i;
                hitCount = new int[particles.Count];
                for (int h = 0; h < current.Hits.Count; h++)
                {
                    int owner = current.Hits.Particle[h];
                    if (owner >= 0 && owner < hitCount.Length) hitCount[owner]++;
                }
                sortedBy = -1;
            }
            if (sortedBy != sortBy || sortedDescending != descending)
            {
                Physics.Event e = current;
                int column = sortBy;
                bool down = descending;
                Array.Sort(order, (a, b) =>
                {
                    int compared = Value(e, column, a).CompareTo(Value(e, column, b));
                    if (compared == 0) compared = a.CompareTo(b);
                    return down ? -compared : compared;
                });
                sortedBy = sortBy;
                sortedDescending = descending;
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
                for (int c = 0; c < Columns.Length; c++)
                {
                    string heading = Columns[c] + (sortBy == c ? (descending ? " ▼" : " ▲") : "");
                    if (!GUILayout.Button(heading, EditorStyles.toolbarButton, GUILayout.Width(Widths[c]))) continue;
                    if (sortBy == c) descending = !descending;
                    else
                    {
                        sortBy = c;
                        descending = false;
                    }
                }

            EventFilter filter = EventFilter.Current;
            bool filtering = !filter.IsOpen;
            ParticleStyleTable look = ParticleStyleTable.Current;
            scroll = listHeight > 0 ? EditorGUILayout.BeginScrollView(scroll, GUILayout.Height(listHeight)) : EditorGUILayout.BeginScrollView(scroll);
            // Only the rows in view are drawn: an event of a hundred thousand particles is still a list.
            const float rowHeight = 18f;
            if (UnityEngine.Event.current.type == EventType.Layout)
            {
                rowsFirst = Mathf.Max(0, (int)(scroll.y / rowHeight) - 2);
                rowsLast = Mathf.Min(order.Length, rowsFirst + (int)((listHeight > 0 ? listHeight : position.height) / rowHeight) + 6);
            }
            int first = Mathf.Min(rowsFirst, order.Length), last = Mathf.Min(rowsLast, order.Length);
            GUILayout.Space(first * rowHeight);
            for (int r = first; r < last; r++)
            {
                int i = order[r];
                bool passes = !filtering || filter.PassesParticle(current, i);
                bool picked = EventSelection.Particle == i;
                Rect line = EditorGUILayout.GetControlRect(false, rowHeight - 2f);
                if (picked) EditorGUI.DrawRect(line, new Color(0.24f, 0.49f, 0.9f, 0.35f));
                Color was = GUI.color;
                if (!passes) GUI.color = new Color(1f, 1f, 1f, 0.4f);
                float x = line.x;
                Vec3 momentum = particles.Momentum[i];
                string[] cells =
                {
                    i.ToString(), NameOf(particles.Pdg[i]), particles.Pdg[i].ToString(), particles.Charge[i].ToString("+0;-0;0"),
                    momentum.Magnitude.ToString("F3"), momentum.Perp.ToString("F3"), momentum.Eta.ToString("F2"), momentum.Phi.ToString("F2"),
                    particles.Time[i].ToString("F2"), hitCount[i].ToString(),
                };
                for (int c = 0; c < cells.Length; c++)
                {
                    var cell = new Rect(x + 2, line.y, Widths[c] - 4, line.height);
                    if (c == 1)
                    {
                        // The colour its track is drawn in.
                        Color colour = look.Resolve(current, i).Colour;
                        EditorGUI.DrawRect(new Rect(cell.x, cell.y + 4, 8, 8), new Color(colour.r, colour.g, colour.b, passes ? 1f : 0.4f));
                        cell.xMin += 12;
                    }
                    GUI.Label(cell, cells[c], c <= 1 ? EditorStyles.label : RightAligned);
                    x += Widths[c];
                }
                GUI.color = was;
                if (UnityEngine.Event.current.type == EventType.MouseDown && line.Contains(UnityEngine.Event.current.mousePosition))
                {
                    EventSelection.Particle = picked ? -1 : i;
                    SceneView.RepaintAll();
                    UnityEngine.Event.current.Use();
                    Repaint();
                    GUIUtility.ExitGUI(); // the details open at the next layout, not half way through this pass
                }
            }
            GUILayout.Space(Mathf.Max(0, order.Length - last) * rowHeight);
            EditorGUILayout.EndScrollView();
            // a click in the list that no row took (below the last, beside them): the particle is let go
            Rect list = GUILayoutUtility.GetLastRect();
            if (UnityEngine.Event.current.type == EventType.MouseDown && list.Contains(UnityEngine.Event.current.mousePosition) && EventSelection.Particle >= 0)
            {
                EventSelection.Particle = -1;
                SceneView.RepaintAll();
                UnityEngine.Event.current.Use();
                Repaint();
            }

            int shown = filtering ? filter.CountPassing(current) : particles.Count;
            EditorGUILayout.LabelField($"{particles.Count} particles" + (filtering ? $", {shown} shown by the filter" : "") + $"; {current.Hits.Count} hits; {current.TimeMin:F2} to {current.TimeMax:F2} ns. Units: GeV/c, rad, ns.", EditorStyles.miniLabel);
            if (laidOutPick >= 0 && laidOutPick < particles.Count) Details(current, laidOutPick);
        }

        private static GUIStyle rightAligned;
        private static GUIStyle RightAligned => rightAligned ?? (rightAligned = new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleRight });

        // Everything the contract's quantities say about one particle, and where it left hits.
        private void Details(Physics.Event current, int index)
        {
            ParticleTable p = current.Particles;
            detailScroll = EditorGUILayout.BeginScrollView(detailScroll, EditorStyles.helpBox, GUILayout.Height(150));
            ParticleInfo info = EventTools.Particle(p.Pdg[index]);
            EditorGUILayout.LabelField($"Particle {index}: {NameOf(p.Pdg[index])}" + (info != null && !string.IsNullOrEmpty(info.Class) ? $"  ({info.Class})" : ""), EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Stage, status", $"{p.Stage[index]}, {p.Status[index]}; collection {current.CollectionName(ItemKind.Particle, index)}" + (p.Parent[index] >= 0 ? $"; parent {p.Parent[index]}" : ""));
            var values = new List<string>();
            foreach (Quantity quantity in Quantities.For(ItemKind.Particle))
                values.Add($"{quantity.Name} = {quantity.Evaluate(current, index):G5}" + (quantity.Unit.Length > 0 ? " " + quantity.Unit : ""));
            EditorGUILayout.LabelField(string.Join("    ", values), EditorStyles.wordWrappedMiniLabel);
            if (p.HasEndpoint[index])
            {
                Vec3 end = p.Endpoint[index];
                EditorGUILayout.LabelField("Followed to", $"({end.X:F1}, {end.Y:F1}, {end.Z:F1}) cm", EditorStyles.miniLabel);
            }
            var crossed = new List<string>();
            for (int h = 0; h < current.Hits.Count && crossed.Count < 40; h++)
                if (current.Hits.Particle[h] == index)
                    crossed.Add($"{current.CollectionName(ItemKind.Hit, h)} at {current.Hits.Time[h]:F2} ns (r {current.Hits.Position[h].Perp:F1}, z {current.Hits.Position[h].Z:F1} cm)");
            if (crossed.Count > 0) EditorGUILayout.LabelField("Hits: " + string.Join(";  ", crossed), EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.EndScrollView();
        }

        // The hits, by collection: how many, when, how much energy.
        private void Hits(Physics.Event current)
        {
            HitTable hits = current.Hits;
            if (hits.Count == 0)
            {
                EditorGUILayout.HelpBox("This event has no hits. The particle gun leaves hits on scoring surfaces: open \"Scoring surfaces\" under the gun (Sources; Example tracker), and fire again.", MessageType.Info);
                return;
            }
            var count = new int[current.Collections.Count];
            var energy = new double[count.Length];
            var earliest = new double[count.Length];
            var latest = new double[count.Length];
            for (int c = 0; c < count.Length; c++)
            {
                earliest[c] = double.PositiveInfinity;
                latest[c] = double.NegativeInfinity;
            }
            for (int h = 0; h < hits.Count; h++)
            {
                int c = hits.Collection[h];
                count[c]++;
                energy[c] += hits.Energy[h];
                earliest[c] = Math.Min(earliest[c], hits.Time[h]);
                latest[c] = Math.Max(latest[c], hits.Time[h]);
            }
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label("collection", GUILayout.Width(160));
                GUILayout.Label("hits", GUILayout.Width(50));
                GUILayout.Label("from (ns)", GUILayout.Width(70));
                GUILayout.Label("to (ns)", GUILayout.Width(70));
                GUILayout.Label("energy (GeV)", GUILayout.Width(90));
            }
            scroll = listHeight > 0 ? EditorGUILayout.BeginScrollView(scroll, GUILayout.Height(listHeight)) : EditorGUILayout.BeginScrollView(scroll);
            for (int c = 0; c < count.Length; c++)
            {
                if (count[c] == 0) continue;
                using (new EditorGUILayout.HorizontalScope())
                {
                    Rect swatch = GUILayoutUtility.GetRect(10, 10, GUILayout.Width(10), GUILayout.Height(10));
                    swatch.y += 4;
                    EditorGUI.DrawRect(swatch, HitLayer.CollectionColour(c, count.Length));
                    GUILayout.Label(current.Collections[c], GUILayout.Width(146));
                    GUILayout.Label(count[c].ToString(), RightAligned, GUILayout.Width(50));
                    GUILayout.Label(earliest[c].ToString("F3"), RightAligned, GUILayout.Width(70));
                    GUILayout.Label(latest[c].ToString("F3"), RightAligned, GUILayout.Width(70));
                    GUILayout.Label(energy[c].ToString("G4"), RightAligned, GUILayout.Width(90));
                }
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.LabelField($"{hits.Count} hits in all. The swatch is a collection's colour when hits are coloured by collection.", EditorStyles.miniLabel);
        }
    }
}
