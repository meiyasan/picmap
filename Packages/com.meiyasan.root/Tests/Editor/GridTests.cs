using NUnit.Framework;
using RootView.Rendering;
using UnityEngine;

namespace RootView.Tests
{
    /// <summary>The detector's grids: fixed planes, any number at once, the floor where it is put.</summary>
    public sealed class GridTests
    {
        [Test]
        public void TheGridsLieOnTheirOwnPlanesAndTheFloorStaysWhereItIsPut()
        {
            var host = new GameObject("RootView test grid") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                host.transform.position = new Vector3(2f, 3f, -1f);
                var grid = host.AddComponent<DetectorGrid>();
                grid.FacingView = false; // the fixed planes alone first
                grid.Floor = true;
                grid.Across = true;
                grid.Along = true;
                grid.FloorHeight = -1.5f;
                Transform planes = host.transform.Find("Grid (generated)");
                Assert.That(planes, Is.Not.Null, "the grids are drawn");
                Transform x = planes.GetChild(0), y = planes.GetChild(1), z = planes.GetChild(2);
                Assert.That(x.gameObject.activeSelf && y.gameObject.activeSelf && z.gameObject.activeSelf, "all three at once");
                // Each quad lies across its local Y: that is the plane's normal.
                Assert.That(Vector3.Angle(x.up, Vector3.right) % 180f, Is.LessThan(0.01f).Or.GreaterThan(179.99f), "X: across x");
                Assert.That(Vector3.Angle(y.up, Vector3.up), Is.LessThan(0.01f), "the floor is level");
                Assert.That(Vector3.Angle(z.up, Vector3.forward) % 180f, Is.LessThan(0.01f).Or.GreaterThan(179.99f), "Z: across the beam");
                Assert.That(y.position.y, Is.EqualTo(-1.5f).Within(1e-5f), "the floor at its own height, not the detector's");
                Assert.That(x.position.x, Is.EqualTo(2f).Within(1e-5f), "X through the detector's origin");
                Assert.That(z.position.z, Is.EqualTo(-1f).Within(1e-5f), "Z through the detector's origin");

                // Moving the detector does not move the floor up or down.
                host.transform.position = new Vector3(0f, 10f, 0f);
                grid.Apply();
                Assert.That(y.position.y, Is.EqualTo(-1.5f).Within(1e-5f));
                grid.Across = false;
                grid.Along = false;
                Assert.That(grid.Shows(1, Vector3.forward) && !grid.Shows(2, Vector3.forward) && !grid.Shows(0, Vector3.forward), "each on its own switch");
                // Unity's default: an orthographic view straight along an axis sees that axis' plane, whatever is chosen.
                Assert.That(grid.Shows(0, Vector3.left, true) && !grid.Shows(1, Vector3.left, true), "Side, without perspective: the plane across x, not the floor seen edge-on");
                Assert.That(grid.Shows(1, Quaternion.Euler(30f, 317f, 0f) * Vector3.forward, true), "a 3/4 view: the chosen plane");
                grid.Floor = false;
                Assert.That(planes.gameObject.activeSelf, Is.False, "none: nothing drawn");
                Assert.That(x.gameObject.activeSelf && y.gameObject.activeSelf && z.gameObject.activeSelf || !planes.gameObject.activeSelf, "the planes are ready together");

                // The plane facing each view: along the beam the one across it, from above the floor, from the side X.
                grid.FacingView = true;
                Assert.That(planes.gameObject.activeSelf, "a view has a grid of its own");
                Assert.That(DetectorGrid.FacingAxis(Vector3.forward), Is.EqualTo(2), "looking along the beam: Z");
                Assert.That(DetectorGrid.FacingAxis(Vector3.down), Is.EqualTo(1), "from above: the floor");
                Assert.That(DetectorGrid.FacingAxis(Vector3.right), Is.EqualTo(0), "from the side: X");
                Assert.That(DetectorGrid.FacingAxis(Quaternion.Euler(30f, 317f, 0f) * Vector3.forward), Is.EqualTo(1), "an iso view, looking down 30 degrees: the floor first");
                Assert.That(DetectorGrid.FacingAxis(Quaternion.Euler(16f, 317f, 0f) * Vector3.forward), Is.EqualTo(1), "still the floor just past 15 degrees");
                Assert.That(DetectorGrid.FacingAxis(Quaternion.Euler(10f, 317f, 0f) * Vector3.forward), Is.EqualTo(2), "nearly level: the upright plane it faces more (Z)");
                Assert.That(DetectorGrid.FacingAxis(Quaternion.Euler(10f, 60f, 0f) * Vector3.forward), Is.EqualTo(0), "or X");
                Assert.That(grid.Shows(2, Vector3.forward) && !grid.Shows(1, Vector3.forward) && !grid.Shows(0, Vector3.forward), "one grid for that view");
                grid.Floor = true;
                Assert.That(grid.Shows(2, Vector3.forward) && !grid.Shows(1, Vector3.forward), "one grid at a time, whatever else is switched on");
                Assert.That(grid.Shows(1, Quaternion.Euler(50f, 317f, 0f) * Vector3.forward), "from high enough above, the floor");
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }
    }
}
