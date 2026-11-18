using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>
    /// Asks for a formula to fit, as ROOT's TF1 reads one: gaus, expo, pol2, landau, sums of them
    /// ("gaus(0)+pol1(3)"), or written out with parameters in brackets ("[0]*exp(-x/[1])+[2]").
    /// </summary>
    public sealed class FormulaWindow : EditorWindow
    {
        private string formula = string.Empty;
        private System.Action<string> chosen;
        private bool focused;

        public static void Ask(string start, System.Action<string> fit)
        {
            var window = CreateInstance<FormulaWindow>();
            window.titleContent = new GUIContent("Fit a formula");
            window.formula = start ?? string.Empty;
            window.chosen = fit;
            window.minSize = window.maxSize = new Vector2(440, 118);
            window.ShowUtility();
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("A formula ROOT reads (TF1), of x, with its parameters in brackets:", EditorStyles.wordWrappedLabel);
            GUI.SetNextControlName("formula");
            formula = EditorGUILayout.TextField(formula);
            if (!focused)
            {
                EditorGUI.FocusTextInControl("formula");
                focused = true;
            }
            EditorGUILayout.LabelField("gaus · expo · landau · pol0…pol9 · gaus(0)+pol1(3) · [0]*exp(-x/[1])+[2] · [0]/((x-[1])^2+[2])", EditorStyles.miniLabel);
            UnityEngine.Event e = UnityEngine.Event.current;
            bool enter = e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Cancel", GUILayout.Width(70))) Close();
                string text = (formula ?? string.Empty).Trim();
                using (new EditorGUI.DisabledScope(text.Length == 0))
                    if (GUILayout.Button("Fit", GUILayout.Width(70)) || (enter && text.Length > 0))
                    {
                        chosen?.Invoke(text);
                        Close();
                    }
            }
        }
    }
}
