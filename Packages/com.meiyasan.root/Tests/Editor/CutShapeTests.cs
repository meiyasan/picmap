using NUnit.Framework;
using RootView.Rendering;
using UnityEngine;

namespace RootView.Tests
{
    /// <summary>A cut object's shape: what is inside a sphere, a box and a cylinder, turned and stretched with the object.</summary>
    public sealed class CutShapeTests
    {
        private static DetectorCut Make(CutShape shape, out GameObject holder)
        {
            holder = new GameObject("RootView test cut") { hideFlags = HideFlags.HideAndDontSave };
            holder.transform.position = new Vector3(10f, 2f, -3f);
            var cut = holder.AddComponent<DetectorCut>();
            cut.enabled = false; // only its shape is asked: it must not cut the user's detector meanwhile
            cut.Shape = shape;
            cut.Radius = 2f;
            cut.Proportions = new Vector3(1f, 0.5f, 2f); // half extents 2, 1, 4
            return cut;
        }

        [Test]
        public void ABoxIsItsHalfExtentsAlongItsOwnAxes()
        {
            DetectorCut cut = Make(CutShape.Box, out GameObject holder);
            try
            {
                Vector3 c = holder.transform.position;
                Assert.IsTrue(cut.Contains(c + new Vector3(1.9f, 0.9f, 3.9f)), "a corner inside");
                Assert.IsFalse(cut.Contains(c + new Vector3(2.1f, 0f, 0f)));
                Assert.IsFalse(cut.Contains(c + new Vector3(0f, 1.1f, 0f)));
                Assert.IsFalse(cut.Contains(c + new Vector3(0f, 0f, 4.1f)));
                // Turned a quarter about y: what was its depth (4) now lies along x.
                holder.transform.rotation = Quaternion.Euler(0f, 90f, 0f);
                Assert.IsTrue(cut.Contains(c + new Vector3(3.9f, 0f, 0f)));
                Assert.IsFalse(cut.Contains(c + new Vector3(0f, 0f, 2.1f)));
                // The matrix the shader is given takes the box's corner to the unit cube's.
                Vector3 corner = cut.ToLocal.MultiplyPoint3x4(holder.transform.TransformPoint(Vector3.zero) + holder.transform.rotation * new Vector3(2f, 1f, 4f));
                Assert.That(Vector3.Distance(corner, Vector3.one), Is.LessThan(1e-4f));
            }
            finally
            {
                Object.DestroyImmediate(holder);
            }
        }

        [Test]
        public void ACylinderRunsAlongItsOwnUp()
        {
            DetectorCut cut = Make(CutShape.Cylinder, out GameObject holder);
            try
            {
                cut.Proportions = new Vector3(1f, 2f, 1f); // radius 2, half height 4
                Vector3 c = holder.transform.position;
                Assert.IsTrue(cut.Contains(c + new Vector3(1.9f, 3.9f, 0f)));
                Assert.IsFalse(cut.Contains(c + new Vector3(1.5f, 0f, 1.5f)), "outside the round side (r = 2.12)");
                Assert.IsFalse(cut.Contains(c + new Vector3(0f, 4.1f, 0f)), "beyond its end");
                // Laid on its side: its length is along x.
                holder.transform.rotation = Quaternion.Euler(0f, 0f, 90f);
                Assert.IsTrue(cut.Contains(c + new Vector3(3.9f, 0f, 0f)));
                Assert.IsFalse(cut.Contains(c + new Vector3(0f, 2.1f, 0f)));
            }
            finally
            {
                Object.DestroyImmediate(holder);
            }
        }

        [Test]
        public void ASphereIsItsRadiusWhateverItsProportions()
        {
            DetectorCut cut = Make(CutShape.Sphere, out GameObject holder);
            try
            {
                Vector3 c = holder.transform.position;
                Assert.IsTrue(cut.Contains(c + new Vector3(0f, 0f, 1.9f)));
                Assert.IsFalse(cut.Contains(c + new Vector3(0f, 0f, 2.1f)), "the proportions are a box's and a cylinder's, not a sphere's");
                Assert.AreEqual(2f, cut.Sphere.w, 1e-6f);
            }
            finally
            {
                Object.DestroyImmediate(holder);
            }
        }
    }
}
