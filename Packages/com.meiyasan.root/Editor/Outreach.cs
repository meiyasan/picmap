using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// The stand-in the Inspector shows for a tower or cone picked in the Scene view
    /// (<see cref="OutreachPick"/>). Named so that the Inspector's title reads "Jet cone (Outreach)".
    /// </summary>
    public sealed class Outreach : ScriptableObject { }

    [CustomEditor(typeof(Outreach))]
    public sealed class OutreachEditor : Editor
    {
        public override void OnInspectorGUI() => OutreachPick.DrawInspector();
    }
}
