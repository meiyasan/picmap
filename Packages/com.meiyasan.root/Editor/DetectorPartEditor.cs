using System.Collections.Generic;
using RootView.Geometry;
using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// A part of the detector in the Inspector: its object is selected in the Hierarchy or by a
    /// click in the Scene view. Shown or hidden; where it has been moved to; the element picked in
    /// it, if one was clicked, with its material and a way to change it; what the part is made of.
    /// Everything changed here is a change to the geometry, kept apart from its file and written
    /// into what is exported.
    /// </summary>
    [CustomEditor(typeof(DetectorPart))]
    public sealed class DetectorPartEditor : Editor
    {
        public override bool RequiresConstantRepaint() => false;

        private static readonly Dictionary<string, List<(string material, int solids)>> madeOf = new Dictionary<string, List<(string, int)>>();

        public override void OnInspectorGUI()
        {
            var part = (DetectorPart)target;
            DetectorRenderer renderer = part.Detector;
            DetectorRenderer.Subsystem subsystem = part.Subsystem;
            if (renderer == null || subsystem == null || renderer.Bundle == null)
            {
                EditorGUILayout.HelpBox("This part belongs to a detector that has been built again. Select the part in the Hierarchy, under Detector.", MessageType.Info);
                return;
            }
            DetectorBundle bundle = renderer.Bundle;
            GeometryEdits edits = GeometryEdits.For(bundle.Source);

            // ---- shown, moved ----
            bool shown = EditorGUILayout.Toggle(new GUIContent("Shown", "Hidden, it is not drawn, not picked, shows no cut face — and is left out of what is exported or simulated, if that is asked."), !subsystem.Hidden);
            if (shown == subsystem.Hidden)
            {
                renderer.SetSubsystemVisible(part.Index, shown);
                SceneView.RepaintAll();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                Vector3 moved = new Vector3((float)subsystem.Moved.X, (float)subsystem.Moved.Y, (float)subsystem.Moved.Z);
                EditorGUI.BeginChangeCheck();
                Vector3 asked = EditorGUILayout.Vector3Field(new GUIContent("Moved by (cm)", "Where the part is, from where the file puts it, in the detector's frame. The move tool in the Scene view does the same. It is a change to the geometry: kept, exported, simulated."), moved);
                if (EditorGUI.EndChangeCheck())
                {
                    renderer.SetSubsystemMoved(part.Index, new Vec3(asked.x, asked.y, asked.z));
                    SceneView.RepaintAll();
                }
            }
            {
                Vector3 turned = DetectorFrame.Rotation(subsystem.Turned).eulerAngles;
                for (int a = 0; a < 3; a++) if (turned[a] > 180f) turned[a] -= 360f;
                EditorGUI.BeginChangeCheck();
                Vector3 asked = EditorGUILayout.Vector3Field(new GUIContent("Turned by (°)", "How the part is turned about the detector's origin, as the scene's rotation angles. The rotate tool in the Scene view does the same. It is a change to the geometry: kept, exported, simulated. (Stretching is not: ROOT would need another solid, and the scale tool's change is undone.)"), turned);
                if (EditorGUI.EndChangeCheck())
                {
                    renderer.SetSubsystemTurned(part.Index, DetectorFrame.ToDetector(Quaternion.Euler(asked)));
                    SceneView.RepaintAll();
                }
            }
            using (new EditorGUI.DisabledScope(subsystem.Moved.SqrMagnitude == 0 && subsystem.Turned.IsIdentity))
                if (GUILayout.Button(new GUIContent("Back where the file puts it", "Undo the move and the turn."), GUILayout.Width(190)))
                {
                    renderer.SetSubsystemTurned(part.Index, Rotation3.Identity, false);
                    renderer.SetSubsystemMoved(part.Index, Vec3.Zero);
                    SceneView.RepaintAll();
                }

            // ---- the element picked in it, and the part itself ----
            EditorGUILayout.Space(6);
            int solid = renderer.HighlightedSolid;
            if (solid >= 0 && (solid >= renderer.SolidCount || renderer.SolidAt(solid).Subsystem != part.Index)) solid = -1;
            DetectorPartPanelEditor.Draw(renderer, part.Index, solid);

            // ---- the picked element's material, changed ----
            if (solid >= 0)
            {
                BundleVolume volume = bundle.Volumes[renderer.SolidAt(solid).Volume];
                string volumeName = bundle.Name(volume.Name);
                List<MaterialInfo> all = edits.MaterialList(bundle.Source, out string problem);
                if (all.Count > 0 && volume.Material >= 0 && volume.Material < bundle.Materials.Length)
                {
                    edits.Materials.TryGetValue(volumeName, out string given);
                    var names = new List<string> { "as in the file: " + bundle.Name(bundle.Materials[volume.Material].Name) };
                    foreach (MaterialInfo one in all) names.Add(one.Name);
                    int at = given != null ? Mathf.Max(0, names.IndexOf(given)) : 0;
                    int chosen = EditorGUILayout.Popup(new GUIContent("Material changed to", $"Give every volume called {volumeName} another of the geometry's materials. Kept beside the file, and in what is exported."), at, names.ToArray());
                    if (chosen != at)
                    {
                        if (chosen == 0) edits.Materials.Remove(volumeName);
                        else edits.Materials[volumeName] = names[chosen];
                        edits.Keep(bundle.Source);
                    }
                }
                else if (problem != null) EditorGUILayout.LabelField(" ", problem, EditorStyles.wordWrappedMiniLabel);
            }

            // ---- what the part is made of ----
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Made of", EditorStyles.boldLabel);
            string key = bundle.Source + "|" + subsystem.Name + "|" + renderer.SolidCount;
            if (!madeOf.TryGetValue(key, out List<(string material, int solids)> materials))
            {
                var counts = new Dictionary<string, int>();
                for (int i = 0; i < renderer.SolidCount; i++)
                {
                    DetectorRenderer.Solid one = renderer.SolidAt(i);
                    if (one.Subsystem != part.Index) continue;
                    int material = bundle.Volumes[one.Volume].Material;
                    string name = material >= 0 && material < bundle.Materials.Length ? bundle.Name(bundle.Materials[material].Name) : "(none)";
                    counts.TryGetValue(name, out int n);
                    counts[name] = n + 1;
                }
                materials = new List<(string, int)>();
                foreach (KeyValuePair<string, int> count in counts) materials.Add((count.Key, count.Value));
                materials.Sort((a, b) => b.Item2.CompareTo(a.Item2));
                madeOf[key] = materials;
            }
            if (materials.Count == 0) EditorGUILayout.LabelField(" ", "nothing of it is drawn at this level of detail", EditorStyles.miniLabel);
            foreach ((string material, int solids) in materials) EditorGUILayout.LabelField(material, solids.ToString("N0") + (solids == 1 ? " solid" : " solids"));

            // Which system the part is in: as the rules say, or placed by hand (one line of the user's file).
            EditorGUILayout.Space(6);
            {
                string placed = DetectorKinds.ChosenFor(subsystem.Name), now = DetectorKinds.SystemOf(renderer, part.Index);
                var options = new List<string> { placed == null ? $"by the rules: {now}" : "by the rules" };
                foreach (string system in DetectorKinds.Groups) options.Add(system);
                int at = placed == null ? 0 : Mathf.Max(0, options.IndexOf(placed));
                int chosen = EditorGUILayout.Popup(new GUIContent("System", "The system this part is grouped in (Detector window, Systems). By the rules: what the detector's description says of it, then the rules of UserSettings/RootView-detector-systems.json. Choosing one here places this part by hand, which is one line of that file."), at, options.ToArray());
                if (chosen != at)
                {
                    DetectorKinds.Choose(subsystem.Name, chosen == 0 ? null : options[chosen]);
                    DetectorKinds.Apply(renderer);
                    SceneView.RepaintAll();
                }
            }

            EditorGUILayout.Space(6);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Detectors…", "The Detectors window: the whole tree, the material list, the changes and the export."), GUILayout.ExpandWidth(false))) GeometryWindow.ShowWindow();
                if (GUILayout.Button(new GUIContent("Select the detector", "The detector's own object: its geometry file, its views, its tracks, hits and field."), GUILayout.ExpandWidth(false))) Selection.activeGameObject = renderer.gameObject;
            }
        }
    }

    /// <summary>
    /// What the editor does for every detector that is built: its meshes are not outlined by Unity
    /// when a part is selected (the part is picked out in RootView's own way, and an outline of two
    /// million triangles is slow and says nothing), and what the user moved is kept with the
    /// geometry's other changes — and put back on a detector built from the same file.
    /// </summary>
    [InitializeOnLoad]
    internal static class DetectorHierarchy
    {
        static DetectorHierarchy()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            DetectorRenderer.AnyRebuilt -= OnRebuilt;
            DetectorRenderer.AnyRebuilt += OnRebuilt;
            DetectorRenderer.PartMoved -= OnMoved;
            DetectorRenderer.PartMoved += OnMoved;
            EditorApplication.delayCall += () =>
            {
                foreach (DetectorRenderer renderer in DetectorRenderer.All)
                    if (renderer != null) OnRebuilt(renderer);
            };
        }

        // Unity is told not to outline the generated meshes when a part is selected.
        private static void HideOutlines(DetectorRenderer renderer)
        {
            if (renderer == null) return;
            foreach (MeshRenderer mesh in renderer.GetComponentsInChildren<MeshRenderer>(true))
                if (mesh.GetComponentInParent<ScaleFigure>() == null) EditorUtility.SetSelectedRenderState(mesh, EditorSelectedRenderState.Hidden);
        }

        private static void OnRebuilt(DetectorRenderer renderer)
        {
            HideOutlines(renderer);
            if (renderer == null) return;
            if (renderer.Bundle == null) return;
            GeometryEdits edits = GeometryEdits.For(renderer.Bundle.Source);
            for (int i = 0; i < renderer.Subsystems.Count; i++)
            {
                if (edits.Moves.TryGetValue(renderer.Subsystems[i].Name, out double[] by) && by != null && by.Length == 3)
                    renderer.SetSubsystemMoved(i, new Vec3(by[0], by[1], by[2]), false);
                if (edits.Turns.TryGetValue(renderer.Subsystems[i].Name, out double[] turn) && turn != null && turn.Length == 9)
                    renderer.SetSubsystemTurned(i, Rotation3.FromArray(turn), false);
            }
        }

        private static void OnMoved(DetectorRenderer renderer, int index)
        {
            if (renderer == null || renderer.Bundle == null || index < 0 || index >= renderer.Subsystems.Count) return;
            DetectorRenderer.Subsystem part = renderer.Subsystems[index];
            GeometryEdits edits = GeometryEdits.For(renderer.Bundle.Source);
            if (part.Moved.SqrMagnitude > 0) edits.Moves[part.Name] = new[] { part.Moved.X, part.Moved.Y, part.Moved.Z };
            else edits.Moves.Remove(part.Name);
            if (!part.Turned.IsIdentity) edits.Turns[part.Name] = part.Turned.ToArray();
            else edits.Turns.Remove(part.Name);
            edits.Keep(renderer.Bundle.Source);
            SceneView.RepaintAll();
        }
    }
}
