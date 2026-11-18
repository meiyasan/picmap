using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using RootView.Bridge;
using RootView.Physics;
using RootView.Rendering;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>An orthographic view of the detector, given in the detector's own frame (cm).</summary>
    public sealed class ReferenceView
    {
        /// <summary>Middle of the image plane.</summary>
        public Vec3 Center;
        /// <summary>Viewing direction.</summary>
        public Vec3 Direction = new Vec3(0, 0, -1);
        /// <summary>The image's vertical.</summary>
        public Vec3 Up = new Vec3(0, 1, 0);
        public double WidthCm = 100, HeightCm = 100;
        public int PixelsX = 256, PixelsY = 256;
        /// <summary>
        /// If set, the camera's cut is part of the comparison: everything nearer the viewer than a
        /// plane across the view, this many centimetres beyond <see cref="Center"/>, is removed.
        /// </summary>
        public double? CutDepthCm;

        /// <summary>A view that just contains a box, seen along <paramref name="direction"/>.</summary>
        public static ReferenceView Around(Vec3 min, Vec3 max, Vec3 direction, Vec3 up, int pixelsAcross = 384, double margin = 1.04)
        {
            Vec3 d = direction / direction.Magnitude;
            Vec3 u = up - d * Vec3.Dot(up, d);
            u = u / u.Magnitude;
            Vec3 r = Vec3.Cross(d, u);
            Vec3 centre = (min + max) * 0.5;
            double halfWidth = 0, halfHeight = 0;
            for (int corner = 0; corner < 8; corner++)
            {
                var p = new Vec3((corner & 1) == 0 ? min.X : max.X, (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z) - centre;
                halfWidth = Math.Max(halfWidth, Math.Abs(Vec3.Dot(p, r)));
                halfHeight = Math.Max(halfHeight, Math.Abs(Vec3.Dot(p, u)));
            }
            double width = 2 * halfWidth * margin, height = 2 * halfHeight * margin;
            int nx = width >= height ? pixelsAcross : Math.Max(8, (int)Math.Round(pixelsAcross * width / height));
            int ny = width >= height ? Math.Max(8, (int)Math.Round(pixelsAcross * height / width)) : pixelsAcross;
            return new ReferenceView { Center = centre, Direction = d, Up = u, WidthCm = width, HeightCm = height, PixelsX = nx, PixelsY = ny };
        }
    }

    public sealed class ComparisonResult
    {
        public string Error;
        public int PixelsX, PixelsY;
        /// <summary>Pixels where ROOT's ray met something drawn / where Unity drew something.</summary>
        public long RootHits, UnityHits;
        public long Both, OnlyRoot, OnlyUnity;
        /// <summary>Overlap of the two silhouettes: pixels in both, over pixels in either. 1 is identical.</summary>
        public double SilhouetteIoU;
        /// <summary>Differences in distance to the nearest surface, over pixels both see, cm.</summary>
        public double MedianAbsDepthCm, P95AbsDepthCm, RmsDepthCm;
        /// <summary>Fraction of the pixels both see whose distances agree within <see cref="ToleranceCm"/>.</summary>
        public double WithinTolerance;
        public double ToleranceCm;
        /// <summary>
        /// Disagreeing pixels explained by an outline or a steep surface: one picture's value there
        /// lies within the range the other takes over the surrounding 3 x 3 pixels. Along any
        /// outline the two renderers must differ in a pixel here and there, because one draws true
        /// circles and the other polygons a fraction of a millimetre inside them; on a surface seen
        /// nearly edge-on that fraction of a millimetre becomes metres along the ray. These are
        /// counted here and not as disagreements.
        /// </summary>
        public long EdgePixels;

        /// <summary>
        /// Pixels that disagree and are not explained by an edge: surfaces that are really missing,
        /// extra or misplaced. This is the number that should be zero.
        /// </summary>
        public long InteriorDisagreements;

        /// <summary>
        /// Of the pixels that disagree by more than the tolerance: where Unity's surface is the
        /// nearer one, and where ROOT's is, with the typical size of the gap. Unity nearer means
        /// Unity draws something ROOT's navigator does not find there — a daughter sticking out of
        /// its mother, typically. ROOT nearer means Unity is missing a surface.
        /// </summary>
        public long UnityNearer, RootNearer;
        public double UnityNearerMedianCm, RootNearerMedianCm;
        /// <summary>
        /// Pixels left out of every figure above because ROOT itself cannot be trusted there: its
        /// navigator has no inside/outside test for some solids (tessellated CAD parts) and treats
        /// them as their bounding boxes. <see cref="NotComparableVolumes"/> names them.
        /// </summary>
        public long NotComparable;
        public List<string> NotComparableVolumes = new List<string>();

        /// <summary>
        /// The volumes ROOT's rays met at the pixels that disagree, most frequent first, with pixel
        /// counts: what turns "3% of pixels are wrong" into the name of the solid to look at.
        /// </summary>
        public List<KeyValuePair<string, int>> DisagreeingVolumes = new List<KeyValuePair<string, int>>();
        /// <summary>Fraction of Unity's nearest surfaces whose normal faces the viewer. Below 1 means inside-out triangles.</summary>
        public double NormalsFacing;
        /// <summary>True if the comparison was of a sectional view, with ROOT making the same cuts.</summary>
        public bool Sectional;
        /// <summary>
        /// For a sectional view: pixels where ROOT's ray stopped on a solid's cut face, where Unity
        /// drew one, and where both did. A cut face Unity paints in empty space, or leaves hollow,
        /// shows here and as a disagreement in distance.
        /// </summary>
        public long CutFaceRoot, CutFaceUnity, CutFaceBoth;
        /// <summary>
        /// For a sectional view: pixels where Unity shows the inside of a solid's skin — a face seen
        /// from behind that is not a cut face. ROOT's solids are solid, so it never sees one.
        /// </summary>
        public long InnerSurfacePixels;
        public double RootSeconds, UnitySeconds;
        public string DiffImage;
    }

    /// <summary>
    /// Measures a rendered detector against ROOT.
    ///
    /// ROOT's navigator sends parallel rays through the geometry as it is defined — true cylinders,
    /// true cones, no triangles — and reports the distance to the first drawn surface. Unity renders
    /// its triangles from the same camera into a distance image. Comparing the two pixel by pixel
    /// tests everything between the file and the screen at once: where solids are placed, the mirror
    /// between the two frames, which volumes the visibility rule selects, and the tessellation.
    ///
    /// What is rendered here is the meshes the <see cref="DetectorRenderer"/> actually built, drawn
    /// directly into a texture. It does not depend on the Scene view, on focus, or on the frame loop.
    ///
    /// If the detector's <see cref="DetectorView"/> has its section on, or the view asks for a camera
    /// cut, the comparison is of the cut detector: ROOT removes the same wedge and the same near
    /// side of the same plane, so its rays stop on cut faces exactly where a solid is cut, and
    /// Unity's picture is drawn by the detector's real shader passes — the counting images, the
    /// depth pass, then the colour pass — with the colour replaced by distance.
    /// </summary>
    public static class ReferenceComparison
    {
        /// <summary>A comparison whose ROOT half is under way.</summary>
        public sealed class Pending
        {
            public DetectorRenderer Renderer;
            public ReferenceView View;
            public string Error;
            internal string RawFile;
            /// <summary>The wedge both sides cut, as the shaders are told it; x is 0 if there is none.</summary>
            internal Vector4 Section;
            /// <summary>The cut objects both sides cut, as the shaders are told them (world space).</summary>
            internal Vector4 Sphere0, Sphere1;
            internal bool AnyCut => Section.x > 0.5f || View.CutDepthCm.HasValue || Sphere0.w > 0f || Sphere1.w > 0f;
            /// <summary>ROOT's ray cast, running off the main thread. Null if <see cref="Error"/> is set.</summary>
            public System.Threading.Tasks.Task<BridgeResult> Cast;
            public bool IsReady => Cast == null || Cast.IsCompleted;
        }

        /// <summary>Does the whole comparison and waits for it. Fine for small geometries and tests.</summary>
        public static ComparisonResult Run(DetectorRenderer renderer, ReferenceView view, string diffImagePath = null) =>
            Finish(Begin(renderer, view), diffImagePath);

        /// <summary>
        /// Starts ROOT's ray cast and returns at once. On a full detector ROOT needs tens of seconds;
        /// call <see cref="Finish"/> when <see cref="Pending.IsReady"/>.
        /// </summary>
        public static Pending Begin(DetectorRenderer renderer, ReferenceView view)
        {
            var pending = new Pending { Renderer = renderer, View = view };
            if (renderer == null || renderer.Bundle == null)
            {
                pending.Error = "There is no loaded detector to compare.";
                return pending;
            }
            string source = renderer.Bundle.Source;
            if (string.IsNullOrEmpty(source) || !File.Exists(source))
            {
                pending.Error = $"The geometry file the bundle was made from is no longer at {source}.";
                return pending;
            }
            string F(double x) => x.ToString("R", CultureInfo.InvariantCulture);
            string V(Vec3 v) => F(v.X) + "," + F(v.Y) + "," + F(v.Z);
            var arguments = new List<string>
            {
                "raycast", source, "--out", null,
                "--center", V(view.Center), "--dir", V(view.Direction), "--up", V(view.Up),
                "--width", F(view.WidthCm), "--height", F(view.HeightCm),
                "--pixels", view.PixelsX + "," + view.PixelsY, "--vis-level", renderer.VisLevel.ToString(CultureInfo.InvariantCulture),
            };
            DetectorView sectionView = renderer.GetComponent<DetectorView>();
            bool wedge = sectionView != null && sectionView.isActiveAndEnabled && sectionView.WedgeIsCut;
            bool plane = sectionView != null && sectionView.isActiveAndEnabled && sectionView.PlaneIsCut;
            if (view.CutDepthCm.HasValue && (sectionView == null || !sectionView.isActiveAndEnabled || !sectionView.CameraCut))
            {
                // With nothing cut the detector's materials do not draw the far sides of solids,
                // and a cut face is carried by one.
                pending.Error = "A camera cut is compared only while the detector's view has its camera cut on.";
                return pending;
            }
            if ((wedge && !Toolchain.BridgeCapabilities.Has("raycastSection")) || (plane && !Toolchain.BridgeCapabilities.Has("raycastSlab")) ||
                (view.CutDepthCm.HasValue && !Toolchain.BridgeCapabilities.Has("raycastCutDepth")))
            {
                pending.Error = "The built bridge cannot make these cuts in its ray cast; rebuild it.";
                return pending;
            }
            if (wedge)
            {
                // The wedge faces a viewer far back along the view, as it does for an orthographic
                // camera. ROOT is given the numbers the shaders get, rounded as they are rounded.
                pending.Section = sectionView.CutsToward(view.Direction * -1e6, null).Section;
                arguments.Add("--section");
                arguments.Add((int)pending.Section.y + "," + F(pending.Section.z) + "," + F(pending.Section.w));
            }
            if (plane)
            {
                // Which side goes is decided as for a viewer far back along the view.
                pending.Section = sectionView.CutsToward(view.Direction * -1e6, null).Section;
                arguments.Add("--slab");
                arguments.Add((int)pending.Section.y + "," + F(pending.Section.z) + "," + F(pending.Section.w));
            }
            if (view.CutDepthCm.HasValue)
            {
                arguments.Add("--cut-depth");
                arguments.Add(F(view.CutDepthCm.Value));
            }
            if (sectionView != null && sectionView.isActiveAndEnabled && DetectorCut.All.Count > 0)
            {
                if (!Toolchain.BridgeCapabilities.Has("raycastSpheres"))
                {
                    pending.Error = "The built bridge cannot cut spheres in its ray cast; rebuild it.";
                    return pending;
                }
                DetectorView.Cuts cuts = sectionView.CutsToward(view.Direction * -1e6, null);
                pending.Sphere0 = cuts.Sphere0;
                pending.Sphere1 = cuts.Sphere1;
                // ROOT is told them in the detector's frame, in centimetres.
                var spheres = new List<string>();
                double toCm = 1.0 / (DetectorFrame.MetresPerCentimetre * renderer.transform.lossyScale.x);
                foreach (Vector4 sphere in cuts.Spheres)
                {
                    if (sphere.w <= 0f) continue;
                    Vector3 centre = sectionView.WorldToDetector.MultiplyPoint3x4(sphere);
                    spheres.Add(F(centre.x) + "," + F(centre.y) + "," + F(centre.z) + "," + F(sphere.w * toCm));
                }
                arguments.Add("--spheres");
                arguments.Add(string.Join(";", spheres));
            }
            pending.RawFile = Path.Combine(Path.GetTempPath(), "rootview-raycast-" + Guid.NewGuid().ToString("N") + ".f32");
            arguments[3] = pending.RawFile;
            pending.Cast = Toolchain.RunBridgeAsync(arguments.ToArray());
            return pending;
        }

        /// <summary>Renders Unity's half and compares. Waits for ROOT if it has not finished. Main thread only.</summary>
        public static ComparisonResult Finish(Pending pending, string diffImagePath = null)
        {
            ReferenceView view = pending.View;
            DetectorRenderer renderer = pending.Renderer;
            var result = new ComparisonResult { PixelsX = view.PixelsX, PixelsY = view.PixelsY };
            if (pending.Error != null)
            {
                result.Error = pending.Error;
                return result;
            }
            if (renderer == null || renderer.Bundle == null)
            {
                result.Error = "The detector was closed while ROOT was working.";
                return result;
            }
            string rawFile = pending.RawFile;
            BridgeResult cast = pending.Cast.Result;
            if (!cast.Ok)
            {
                result.Error = "ROOT's ray cast failed: " + cast.Error;
                return result;
            }
            result.RootSeconds = cast.Seconds;
            int pixelCount = view.PixelsX * view.PixelsY;
            bool sectional = pending.AnyCut;
            result.Sectional = sectional;
            var root = new float[pixelCount];
            var rootVolume = new int[pixelCount];
            var rootCutFace = new int[sectional ? pixelCount : 0];
            try
            {
                byte[] bytes = File.ReadAllBytes(rawFile);
                if (bytes.Length != pixelCount * (sectional ? 12 : 8))
                {
                    result.Error = "ROOT's ray cast returned an image of the wrong size.";
                    return result;
                }
                Buffer.BlockCopy(bytes, 0, root, 0, pixelCount * 4);
                Buffer.BlockCopy(bytes, pixelCount * 4, rootVolume, 0, pixelCount * 4);
                if (sectional) Buffer.BlockCopy(bytes, pixelCount * 8, rootCutFace, 0, pixelCount * 4);
            }
            finally
            {
                File.Delete(rawFile);
            }
            var volumeNames = new List<string>();
            if (cast.Json["volumes"] is Newtonsoft.Json.Linq.JArray names)
                foreach (Newtonsoft.Json.Linq.JToken name in names) volumeNames.Add(name.ToString());
            var disagreeing = new Dictionary<int, int>();
            var noNavigation = new HashSet<int>();
            if (cast.Json["volumesWithoutNavigation"] is Newtonsoft.Json.Linq.JArray unreliable)
                foreach (Newtonsoft.Json.Linq.JToken index in unreliable)
                {
                    noNavigation.Add((int)index);
                    if ((int)index < volumeNames.Count) result.NotComparableVolumes.Add(volumeNames[(int)index]);
                }
            double backCm = cast.Json.Value<double>("startBehindPlaneCm");
            var rightD = cast.Json["right"];
            var upD = cast.Json["up"];
            var right = new Vec3((double)rightD[0], (double)rightD[1], (double)rightD[2]);
            var up = new Vec3((double)upD[0], (double)upD[1], (double)upD[2]);
            Vec3 dir = view.Direction / view.Direction.Magnitude;

            // ---- Unity's picture ----------------------------------------------------------------
            var watch = System.Diagnostics.Stopwatch.StartNew();
            float[] unityCutFace = null;
            float[] unity, facing;
            if (sectional)
            {
                unity = RenderSection(renderer, view, new DetectorView.Cuts { Section = pending.Section, Sphere0 = pending.Sphere0, Sphere1 = pending.Sphere1 },
                    dir, up, right, backCm, out facing, out unityCutFace, out string problem);
                if (unity == null)
                {
                    result.Error = problem;
                    return result;
                }
            }
            else
            {
                unity = RenderDistance(renderer, view, dir, up, right, backCm, out facing);
                if (unity == null)
                {
                    result.Error = "The depth-probe shader is missing from the package.";
                    return result;
                }
            }
            result.UnitySeconds = watch.Elapsed.TotalSeconds;

            // ---- the comparison -----------------------------------------------------------------
            // A pixel covers this much of the detector; surfaces seen at a slant differ by about that
            // much in distance from one pixel to the next, so agreement is judged at a few pixels.
            double pixelCm = Math.Max(view.WidthCm / view.PixelsX, view.HeightCm / view.PixelsY);
            result.ToleranceCm = 3 * pixelCm;
            var differences = new List<double>();
            var unityNearer = new List<double>();
            var rootNearer = new List<double>();
            long facingCount = 0;
            double sumSquares = 0;
            for (int i = 0; i < root.Length; i++)
            {
                bool r = root[i] >= 0, u = unity[i] >= 0;
                if (r && noNavigation.Contains(rootVolume[i]))
                {
                    result.NotComparable++;       // ROOT is guessing here; see NotComparable
                    root[i] = unity[i];           // and the picture shows agreement by default, not a false alarm
                    rootVolume[i] = int.MinValue; // left out of every later pass too
                    continue;
                }
                if (r) result.RootHits++;
                if (u)
                {
                    result.UnityHits++;
                    if (facing[i] > 0.5f) facingCount++;
                }
                if (sectional)
                {
                    bool rc = r && rootCutFace[i] != 0, uc = u && unityCutFace[i] > 0.5f;
                    if (rc) result.CutFaceRoot++;
                    if (uc) result.CutFaceUnity++;
                    if (rc && uc) result.CutFaceBoth++;
                    if (u && !uc && facing[i] < 0.5f) result.InnerSurfacePixels++;
                }
                if (r && u)
                {
                    result.Both++;
                    double d = Math.Abs(unity[i] - root[i]);
                    differences.Add(d);
                    sumSquares += d * d;
                    if (d > result.ToleranceCm)
                    {
                        (unity[i] < root[i] ? unityNearer : rootNearer).Add(d);
                        disagreeing[rootVolume[i]] = disagreeing.TryGetValue(rootVolume[i], out int seen) ? seen + 1 : 1;
                    }
                }
                else if (r)
                {
                    result.OnlyRoot++;
                    disagreeing[rootVolume[i]] = disagreeing.TryGetValue(rootVolume[i], out int seen) ? seen + 1 : 1;
                }
                else if (u) result.OnlyUnity++;
            }
            long either = result.Both + result.OnlyRoot + result.OnlyUnity;
            result.SilhouetteIoU = either > 0 ? (double)result.Both / either : 1;
            result.NormalsFacing = result.UnityHits > 0 ? (double)facingCount / result.UnityHits : 1;
            if (differences.Count > 0)
            {
                differences.Sort();
                result.MedianAbsDepthCm = differences[differences.Count / 2];
                result.P95AbsDepthCm = differences[(int)(differences.Count * 0.95)];
                result.RmsDepthCm = Math.Sqrt(sumSquares / differences.Count);
                int within = differences.BinarySearch(result.ToleranceCm);
                if (within < 0) within = ~within;
                result.WithinTolerance = (double)within / differences.Count;
            }
            // Sort the disagreements into edges and the rest. A pixel is explained by an edge or a
            // steep surface if one picture's value there lies within the range the other picture
            // takes over the 3 x 3 pixels around it. That covers an outline falling on the other
            // side of a pixel centre, and also a surface seen nearly edge-on — a long tube viewed
            // down its axis — where distance changes by metres from one pixel to the next and a
            // facet gap of half a millimetre is worth metres along the ray.
            int nx = view.PixelsX, ny = view.PixelsY;
            double tolerance = result.ToleranceCm;
            const float Nothing = float.MaxValue; // a ray that meets nothing is "infinitely far"
            bool Agree(float a, float b) => (a < 0 && b < 0) || (a >= 0 && b >= 0 && Math.Abs(a - b) <= tolerance);
            bool WithinNeighbourhood(float value, float[] other, int x, int y)
            {
                float v = value < 0 ? Nothing : value, lo = Nothing, hi = float.MinValue;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int xx = x + dx, yy = y + dy;
                        if (xx < 0 || yy < 0 || xx >= nx || yy >= ny) continue;
                        float o = other[yy * nx + xx];
                        if (o < 0) o = Nothing;
                        if (o < lo) lo = o;
                        if (o > hi) hi = o;
                    }
                if (v == Nothing) return hi == Nothing;
                return v >= lo - tolerance && (hi == Nothing || v <= hi + tolerance);
            }
            var interior = new Dictionary<int, int>();
            for (int y = 0; y < ny; y++)
                for (int x = 0; x < nx; x++)
                {
                    int i = y * nx + x;
                    if (rootVolume[i] == int.MinValue || Agree(root[i], unity[i])) continue;
                    if (WithinNeighbourhood(unity[i], root, x, y) || WithinNeighbourhood(root[i], unity, x, y))
                    {
                        result.EdgePixels++;
                    }
                    else
                    {
                        result.InteriorDisagreements++;
                        interior[rootVolume[i]] = interior.TryGetValue(rootVolume[i], out int seen) ? seen + 1 : 1;
                    }
                }
            disagreeing = interior; // name the volumes behind the disagreements that matter

            foreach (KeyValuePair<int, int> entry in disagreeing)
                result.DisagreeingVolumes.Add(new KeyValuePair<string, int>(
                    entry.Key >= 0 && entry.Key < volumeNames.Count ? volumeNames[entry.Key] : "?", entry.Value));
            result.DisagreeingVolumes.Sort((a, b) => b.Value.CompareTo(a.Value));
            unityNearer.Sort();
            rootNearer.Sort();
            result.UnityNearer = unityNearer.Count;
            result.RootNearer = rootNearer.Count;
            result.UnityNearerMedianCm = unityNearer.Count > 0 ? unityNearer[unityNearer.Count / 2] : 0;
            result.RootNearerMedianCm = rootNearer.Count > 0 ? rootNearer[rootNearer.Count / 2] : 0;
            if (!string.IsNullOrEmpty(diffImagePath))
            {
                WriteDiffImage(diffImagePath, view, root, unity, result.ToleranceCm);
                result.DiffImage = diffImagePath;
            }
            return result;
        }

        /// <summary>
        /// The same picture for a cut detector, drawn by the detector's own shader: the counting
        /// images first, then the depth pass and the colour pass as the pipeline orders them, with
        /// the colour replaced by distance. <paramref name="facing"/> is 1 where the surface shown
        /// is a solid's outside or a cut face, 0 where it is the inside of a skin.
        /// </summary>
        private static float[] RenderSection(DetectorRenderer renderer, ReferenceView view, DetectorView.Cuts cuts, Vec3 dir, Vec3 up, Vec3 right, double backCm,
            out float[] facing, out float[] cutFace, out string problem)
        {
            facing = cutFace = null;
            problem = null;
            DetectorView sectionView = renderer.GetComponent<DetectorView>();
            if (sectionView == null || sectionView.SectionIsCut != cuts.Section.x > 0.5f)
            {
                problem = "The section was changed while ROOT was working.";
                return null;
            }
            if (!DetectorView.CanFillCutFaces)
            {
                problem = "This GPU cannot make the images filled cut faces are decided from.";
                return null;
            }
            ProbeCamera(renderer, view, dir, up, right, backCm, out Vector3 origin, out Vector3 forward, out Matrix4x4 viewMatrix, out Matrix4x4 projection);
            int nx = view.PixelsX, ny = view.PixelsY;
            var eye = new DetectorView.Eye
            {
                View = viewMatrix, Projection = projection, Position = origin, Forward = forward, Orthographic = true, Width = nx, Height = ny,
            };

            RenderTexture target = RenderTexture.GetTemporary(nx, ny, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            RenderTexture previous = RenderTexture.active;
            var readback = new Texture2D(nx, ny, TextureFormat.RGBAFloat, false, true) { hideFlags = HideFlags.HideAndDontSave };
            bool keywordWasOn = Shader.IsKeywordEnabled(DetectorView.Keyword);
            var cmd = new UnityEngine.Rendering.CommandBuffer { name = "RootView section probe" };
            int drawn = 0;
            try
            {
                cmd.EnableShaderKeyword(DetectorView.Keyword);
                // The eye is one world diagonal behind the image plane's centre; the camera's cut is
                // told to the shaders as a distance from the eye.
                float scaleToWorld = (float)DetectorFrame.MetresPerCentimetre * renderer.transform.lossyScale.x;
                if (view.CutDepthCm.HasValue) cuts.CameraCut = new Vector4(1f, (float)(backCm + view.CutDepthCm.Value) * scaleToWorld, 0f, 0f);
                sectionView.DrawInsideImages(cmd, eye, cuts);
                cmd.SetGlobalFloat("_RVProbe", 1f);
                cmd.SetRenderTarget(target);
                cmd.ClearRenderTarget(true, true, new Color(0, 0, 0, 0));
                cmd.SetViewProjectionMatrices(viewMatrix, projection);
                // Depth first, then colour tested against it, as the pipeline does: a cut face that
                // the two passes put at different depths would vanish here as it would on screen.
                foreach (string passName in new[] { "DepthOnly", "Forward" })
                    for (int m = 0; m < renderer.Meshes.Count; m++)
                    {
                        Material material = renderer.MeshMaterials[m];
                        if (renderer.Meshes[m] == null || renderer.MeshTransforms[m] == null || material == null) continue;
                        int pass = material.FindPass(passName);
                        if (pass < 0) continue;
                        cmd.DrawMesh(renderer.Meshes[m], renderer.MeshTransforms[m].localToWorldMatrix, material, 0, pass);
                        drawn++;
                    }
                cmd.SetGlobalFloat("_RVProbe", 0f);
                DetectorView.ReleaseInsideImages(cmd);
                if (!keywordWasOn) cmd.DisableShaderKeyword(DetectorView.Keyword);
                Graphics.ExecuteCommandBuffer(cmd);
                RenderTexture.active = target;
                readback.ReadPixels(new Rect(0, 0, nx, ny), 0, 0);
                readback.Apply();
            }
            finally
            {
                cmd.Release();
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
            }
            Color[] pixels = readback.GetPixels();
            UnityEngine.Object.DestroyImmediate(readback);
            if (drawn == 0)
            {
                problem = "The detector's shader has no passes to draw the section with.";
                return null;
            }

            var distance = new float[nx * ny];
            facing = new float[nx * ny];
            cutFace = new float[nx * ny];
            double scale = 1.0 / DetectorFrame.MetresPerCentimetre / renderer.transform.lossyScale.x;
            for (int i = 0; i < pixels.Length; i++)
            {
                // Alpha is 1 only where the colour pass drew; the depth pass alone leaves it 0.
                bool hit = pixels[i].a > 0.5f;
                distance[i] = hit ? (float)(pixels[i].r * scale) : -1f;
                cutFace[i] = hit ? pixels[i].g : 0f;
                facing[i] = hit && (pixels[i].b > 0.5f || pixels[i].g > 0.5f) ? 1f : 0f;
            }
            return distance;
        }

        // The comparison's camera, brought into Unity's frame through the one mapping everything uses.
        private static void ProbeCamera(DetectorRenderer renderer, ReferenceView view, Vec3 dir, Vec3 up, Vec3 right, double backCm,
            out Vector3 origin, out Vector3 forward, out Matrix4x4 viewMatrix, out Matrix4x4 projection)
        {
            Transform host = renderer.transform;
            Vec3 originD = view.Center - dir * backCm;
            origin = host.TransformPoint(DetectorFrame.Point(originD));
            forward = host.TransformDirection(DetectorFrame.Direction(dir.X, dir.Y, dir.Z)).normalized;
            Vector3 upward = host.TransformDirection(DetectorFrame.Direction(up.X, up.Y, up.Z)).normalized;
            Vector3 rightward = host.TransformDirection(DetectorFrame.Direction(right.X, right.Y, right.Z)).normalized;

            // View space: x right, y up, looking down -z.
            viewMatrix = Matrix4x4.identity;
            viewMatrix.SetRow(0, new Vector4(rightward.x, rightward.y, rightward.z, -Vector3.Dot(rightward, origin)));
            viewMatrix.SetRow(1, new Vector4(upward.x, upward.y, upward.z, -Vector3.Dot(upward, origin)));
            viewMatrix.SetRow(2, new Vector4(-forward.x, -forward.y, -forward.z, Vector3.Dot(forward, origin)));
            float halfWidth = (float)(view.WidthCm * DetectorFrame.MetresPerCentimetre / 2);
            float halfHeight = (float)(view.HeightCm * DetectorFrame.MetresPerCentimetre / 2);
            float far = (float)(2 * backCm * DetectorFrame.MetresPerCentimetre) + 1f;
            projection = Matrix4x4.Ortho(-halfWidth, halfWidth, -halfHeight, halfHeight, 0f, far);
        }

        /// <summary>Distance in cm from the rays' starting plane to the nearest surface per pixel, row 0 at the bottom; -1 where nothing is drawn.</summary>
        private static float[] RenderDistance(DetectorRenderer renderer, ReferenceView view, Vec3 dir, Vec3 up, Vec3 right, double backCm, out float[] facing)
        {
            facing = null;
            Shader shader = Shader.Find("Hidden/RootView/DepthProbe");
            if (shader == null) return null;
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };

            Transform host = renderer.transform;
            ProbeCamera(renderer, view, dir, up, right, backCm, out Vector3 origin, out Vector3 forward, out Matrix4x4 viewMatrix, out Matrix4x4 projection);

            int nx = view.PixelsX, ny = view.PixelsY;
            RenderTexture target = RenderTexture.GetTemporary(nx, ny, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            RenderTexture previous = RenderTexture.active;
            var readback = new Texture2D(nx, ny, TextureFormat.RGBAFloat, false, true) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                // Everything the shader needs is handed to it; see the note in DepthProbe.shader.
                // GetGPUProjectionMatrix makes the projection right for this graphics API and for
                // rendering into a texture (depth range, reversed depth, vertical flip).
                Matrix4x4 viewProjection = GL.GetGPUProjectionMatrix(projection, true) * viewMatrix;
                material.SetMatrix("_ProbeViewProjection", viewProjection);
                material.SetVector("_ProbeOrigin", origin);
                material.SetVector("_ProbeForward", forward);

                RenderTexture.active = target;
                GL.Clear(true, true, new Color(0, 0, 0, 0));
                // Meshes hang under their subsystem's object, which an exploded view moves: each is
                // drawn where it actually is.
                for (int m = 0; m < renderer.Meshes.Count; m++)
                {
                    if (renderer.Meshes[m] == null || renderer.MeshTransforms[m] == null) continue;
                    material.SetMatrix("_ProbeObjectToWorld", renderer.MeshTransforms[m].localToWorldMatrix);
                    material.SetPass(0); // after the property change, so it is the one in effect
                    Graphics.DrawMeshNow(renderer.Meshes[m], Matrix4x4.identity);
                }
                readback.ReadPixels(new Rect(0, 0, nx, ny), 0, 0);
                readback.Apply();
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
            }

            Color[] pixels = readback.GetPixels();
            UnityEngine.Object.DestroyImmediate(readback);
            UnityEngine.Object.DestroyImmediate(material);
            var distance = new float[nx * ny];
            facing = new float[nx * ny];
            double scale = 1.0 / DetectorFrame.MetresPerCentimetre / host.lossyScale.x;
            for (int i = 0; i < pixels.Length; i++)
            {
                bool hit = pixels[i].g > 0.5f;
                distance[i] = hit ? (float)(pixels[i].r * scale) : -1f;
                facing[i] = pixels[i].b;
            }
            return distance;
        }

        /// <summary>Three panels side by side: ROOT's distances, Unity's, and where they disagree (red: only ROOT, blue: only Unity, yellow: distance differs).</summary>
        private static void WriteDiffImage(string path, ReferenceView view, float[] root, float[] unity, double toleranceCm)
        {
            int nx = view.PixelsX, ny = view.PixelsY;
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (float[] image in new[] { root, unity })
                foreach (float d in image)
                    if (d >= 0) { lo = Mathf.Min(lo, d); hi = Mathf.Max(hi, d); }
            if (lo > hi) { lo = 0; hi = 1; }
            float span = Mathf.Max(hi - lo, 1e-3f);

            var texture = new Texture2D(nx * 3 + 8, ny, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
            var colours = new Color32[texture.width * ny];
            var gap = new Color32(30, 30, 34, 255);
            for (int i = 0; i < colours.Length; i++) colours[i] = gap;
            for (int y = 0; y < ny; y++)
                for (int x = 0; x < nx; x++)
                {
                    int i = y * nx + x;
                    colours[y * texture.width + x] = Shade(root[i], lo, span);
                    colours[y * texture.width + nx + 4 + x] = Shade(unity[i], lo, span);
                    bool r = root[i] >= 0, u = unity[i] >= 0;
                    Color32 mark = new Color32(18, 18, 20, 255);
                    if (r && u) mark = Math.Abs(root[i] - unity[i]) <= toleranceCm ? new Color32(70, 110, 80, 255) : new Color32(235, 200, 40, 255);
                    else if (r) mark = new Color32(230, 60, 60, 255);
                    else if (u) mark = new Color32(70, 120, 240, 255);
                    colours[y * texture.width + 2 * nx + 8 + x] = mark;
                }
            texture.SetPixels32(colours);
            texture.Apply();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            File.WriteAllBytes(path, texture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(texture);
        }

        private static Color32 Shade(float distance, float lo, float span)
        {
            if (distance < 0) return new Color32(18, 18, 20, 255);
            byte v = (byte)(255 - 190 * Mathf.Clamp01((distance - lo) / span));
            return new Color32(v, v, v, 255);
        }
    }
}
