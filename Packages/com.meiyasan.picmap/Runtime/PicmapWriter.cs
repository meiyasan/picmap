using UnityEngine;

namespace Picmap
{
    /// <summary>
    /// Writes the mappings the viewer offers: makes a mapping from the dataset's pictures (a method, its options,
    /// a title: every combination of planes in 2-D and 3-D), and keeps the list - its order, its names, what is
    /// removed from it - in the dataset folder (maps/ and mappings.json). The Picmap Viewer on the same object only
    /// shows what is written; it computes nothing.
    /// </summary>
    [AddComponentMenu("Picmap/Picmap Writer")]
    [RequireComponent(typeof(PicmapViewer))]
    [DisallowMultipleComponent]
    public class PicmapWriter : MonoBehaviour
    {
        [Tooltip("The name the mapping is listed under in the viewer.")]
        public string title = "";
        [Tooltip("t-SNE: the perplexity.")]
        [Range(5, 100)]
        public int perplexity = 30;

        [Tooltip("\"pca\", \"umap\" or \"tsne\".")]
        public string method = "umap";
        [Range(2, 3)]
        public int dimensions = 2;
        [Tooltip("What a new mapping is made from: \"pictures\" (the dataset's own), \"space\" (one of the dataset's feature spaces: a model's latent space...), or \"features\" (a file of your own: one row of numbers per item).")]
        public string source = "pictures";
        [Tooltip("Space: the name of the dataset's feature space it is made from.")]
        public string space = "";
        [Tooltip("Features: the file (.npy, .csv / .tsv / .txt, or float32 .bytes), one row per item in the dataset's order.")]
        public string featuresFile = "";
        [Tooltip("Features: what they are, in a word or two (\"classifier\", \"embedding\"): the mapping is grouped as \"<this> features\".")]
        public string featuresName = "classifier";

        [Tooltip("The dimensions a new mapping is made in: 0 both 2-D and 3-D (14 maps), 2 or 3 one of them (7 maps).")]
        public int makeDimensions = 0;
        [Tooltip("UMAP: neighbours of each item it looks at. t-SNE: the perplexity.")]
        [Range(2, 100)]
        public int neighbours = 15;
        [Tooltip("UMAP: how tightly it may pack items together.")]
        [Range(0f, 0.99f)]
        public float minDistance = 0.1f;
        [Tooltip("UMAP: how hard random other items push each item away (umap-learn's repulsion_strength). 1 as umap-learn; more spreads clusters apart, less lets them pack.")]
        [Range(0.1f, 5f)]
        public float repulsion = 1f;
        [Tooltip("Pictures with their own time axis (each covering its own stretch of time): 0 takes each as it is; a number of seconds lays every picture on that fixed window about its middle, so a second is as wide in every picture and short glitches are not stretched (nor long ones squeezed) before the map is made.")]
        public float timeWindow = 0f;                // below 0: the four time slices, 0.5 + 1 + 2 + 4 s
        [Tooltip("UMAP on colour pictures: how much each of the three colour planes counts. Each plane builds its own graph of neighbours; the three are mixed by these weights into one map. (1, 0, 0): the first plane alone.")]
        public Vector3 planeWeights = Vector3.one;

        PicmapViewer viewer;

        public PicmapViewer Viewer
        {
            get { if (viewer == null) viewer = GetComponent<PicmapViewer>(); return viewer; }
        }

        public bool Computing { get { return Viewer != null && Viewer.Computing; } }
        public string Status { get { return Viewer != null ? Viewer.ComputeStatus : ""; } }

        /// <summary>Starts computing, in the background; the viewer shows the map as it forms.</summary>
        public void Compute()
        {
            if (Viewer != null) Viewer.Compute();
        }

        /// <summary>Makes a mapping under `title`: every combination of planes (each alone, each pair, all
        /// three) in 2-D and 3-D, by this method and these options. The viewer then lists it under its title.</summary>
        public void Make()
        {
            if (Viewer == null) return;
            if (source == "features" || source == "space")
            {
                PicFeatureSpace s = source == "space" ? Space : null;
                string problem = source == "space" && s == null ? "The dataset has no feature space \"" + space + "\"." :
                    Viewer.MakeFromFeatures(Title, s != null ? Viewer.FeatureSpaceFile(s) : featuresFile, s != null ? s.Shown : featuresName, method, neighbours, minDistance, perplexity, makeDimensions, repulsion);
                if (problem != null) Debug.LogWarning("Picmap Writer: " + problem);
                LastProblem = problem;
            }
            else Viewer.MakeSet(Title, method, neighbours, minDistance, perplexity, makeDimensions, repulsion, timeWindow);
        }

        /// <summary>The dataset's feature space chosen (source "space"), or null.</summary>
        public PicFeatureSpace Space
        {
            get { return Viewer != null ? Viewer.FeatureSpaces.Find(s => s.name == space) : null; }
        }

        /// <summary>Keeps the features file in the dataset, as a feature space named after "They Are", and makes
        /// mappings from it from now on (source "space"). False, with the reason in LastProblem, if it cannot.</summary>
        public bool KeepFeatures()
        {
            if (Viewer == null) return false;
            PicFeatureSpace kept;
            LastProblem = Viewer.AddFeatureSpace(featuresFile, featuresName, featuresName, "from " + System.IO.Path.GetFileName(featuresFile), out kept);
            if (LastProblem != null) return false;
            space = kept.name;
            source = "space";
            return true;
        }

        /// <summary>The dataset's name, short: what comes before its parenthesis ("LIGO glitches").</summary>
        public string DatasetName
        {
            get
            {
                PicDataset ds = Viewer != null ? Viewer.Dataset : null;
                if (ds == null) return "";
                string name = string.IsNullOrEmpty(ds.name) ? ds.folder : ds.name;
                int cut = name.IndexOf(" (");
                return (cut > 0 ? name.Substring(0, cut) : name).Trim();
            }
        }

        /// <summary>The title, or one made from the dataset, the method and its options when none is given.</summary>
        public string Title
        {
            get
            {
                if (!string.IsNullOrEmpty(title)) return title;
                PicFeatureSpace s = source == "space" ? Space : null;
                string how = (s != null ? s.Shown + " · " : source == "features" && !string.IsNullOrEmpty(featuresName) ? featuresName + " · " : "") +
                             (method == "umap" ? "UMAP " + neighbours + " / " + minDistance.ToString("0.##") + (Mathf.Abs(repulsion - 1f) > 1e-4f ? " / repulsion " + repulsion.ToString("0.##") : "") : method == "tsne" ? "t-SNE " + perplexity : "PCA") +
                             (source != "pictures" || timeWindow == 0f || Viewer == null || !Viewer.HasTimeAxis ? "" :
                              timeWindow > 0f ? " · " + timeWindow.ToString("0.##") + " s fixed" : " · time slices " + string.Join(" + ", System.Array.ConvertAll(PicmapViewer.TimeSlices, w => w.ToString("0.##"))) + " s");
                return DatasetName.Length > 0 ? DatasetName + " · " + how : how;
            }
        }

        /// <summary>Every mapping the dataset can have, with the usual settings: its pictures by UMAP, t-SNE and PCA
        /// (each plane combination, 2-D and 3-D), each of its feature spaces by the same three and, if a features
        /// file is chosen, that file too. What is made already is skipped; after it, every layout and view is shown
        /// at once.</summary>
        public int MakeEverything()
        {
            if (Viewer == null) return -1;
            int n = Viewer.MakeEverything(source != "space" && !string.IsNullOrEmpty(featuresFile) ? featuresFile : null, featuresName);
            LastProblem = n < 0 ? Viewer.Error : null;
            return n;
        }

        /// <summary>What went wrong with the last features file, or null.</summary>
        public string LastProblem { get; private set; }

        public void Cancel()
        {
            if (Viewer != null) Viewer.CancelCompute();
        }
    }
}
