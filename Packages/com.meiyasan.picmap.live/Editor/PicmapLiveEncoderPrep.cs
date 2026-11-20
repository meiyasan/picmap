using System;
using System.IO;
using Unity.InferenceEngine;
using UnityEditor;

namespace Picmap.Live
{
    /// <summary>
    /// The collection's encoder.onnx made into encoder.sentis beside it, once: Unity's inference package reads ONNX
    /// only through its importer, so the file is imported in a folder of the project for a moment, saved in the
    /// package's own format, and the imported copy taken away. The result runs in the editor and in a build.
    /// </summary>
    public static class PicmapLiveEncoderPrep
    {
        const string Temporary = "Assets/__PicmapEncoderImport";

        /// <summary>What happened, in a few words.</summary>
        public static string Prepare(string folder)
        {
            string onnx = Path.Combine(folder, "encoder.onnx");
            if (!File.Exists(onnx)) return "no encoder.onnx in " + folder;
            string copy = Temporary + "/encoder.onnx";
            try
            {
                Directory.CreateDirectory(Temporary);
                File.Copy(onnx, copy, true);
                AssetDatabase.ImportAsset(copy, ImportAssetOptions.ForceSynchronousImport);
                ModelAsset asset = AssetDatabase.LoadAssetAtPath<ModelAsset>(copy);
                if (asset == null) return "Unity could not import encoder.onnx";
                Model model = ModelLoader.Load(asset);
                string sentis = LiveEncoder.ModelPath(folder);
                ModelWriter.Save(sentis, model);
                return "encoder.sentis made (" + (new FileInfo(sentis).Length / 1000000) + " MB, " + model.inputs.Count + " input, " + model.outputs.Count + " outputs)";
            }
            catch (Exception e) { return "not made: " + e.Message; }
            finally
            {
                AssetDatabase.DeleteAsset(Temporary);
                AssetDatabase.Refresh();
            }
        }
    }
}
