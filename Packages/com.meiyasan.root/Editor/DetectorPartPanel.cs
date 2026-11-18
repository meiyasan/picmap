using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    // In a file of its own, named after it: Unity finds a ScriptableObject's script by the file's
    // name, and one it cannot find shows as an empty Inspector.
    /// <summary>
    /// A part of the detector that has been picked, as something the Inspector can show: a single
    /// solid (clicked in the Scene view) with the subsystem it belongs to, or a whole subsystem
    /// (clicked by its name).
    ///
    /// It is what the selection holds while a part is picked. The generated mesh objects are not
    /// selected: one of those is a batch of many solids, and all its Inspector could show is a mesh
    /// renderer.
    /// </summary>
    public sealed class DetectorPartPanel : ScriptableObject
    {
        public DetectorRenderer Renderer;
        public int Subsystem = -1;
        /// <summary>The solid picked, or -1 when the subsystem as a whole is.</summary>
        public int Solid = -1;

        /// <summary>The panel of a part or a solid, selected; with <paramref name="open"/> its settings are also put on screen (a window if no Inspector can show them).</summary>
        public static DetectorPartPanel Show(DetectorRenderer renderer, int subsystem, int solid, bool focus = false, bool open = true)
        {
            DetectorPartPanel panel = null;
            foreach (DetectorPartPanel existing in Resources.FindObjectsOfTypeAll<DetectorPartPanel>())
                if (existing != null) panel = existing;
            if (panel == null)
            {
                panel = CreateInstance<DetectorPartPanel>();
                panel.hideFlags = HideFlags.DontSave;
            }
            panel.Renderer = renderer;
            panel.Subsystem = subsystem;
            panel.Solid = solid;
            panel.name = solid >= 0 && renderer.Bundle != null
                ? renderer.Bundle.Name(renderer.Bundle.Volumes[renderer.SolidAt(solid).Volume].Name)
                : renderer.Subsystems[subsystem].Name;
            if (open) InspectorAccess.Show(panel, focus);
            else InspectorAccess.Select(panel);
            return panel;
        }
    }
}
