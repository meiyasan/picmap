using NUnit.Framework;
using RootView.Player;
using UnityEngine;

namespace RootView.Tests
{
    /// <summary>
    /// Walking the figure in play mode: the mouse is the user's, and the view turns only for a drag
    /// that began in the game.
    /// </summary>
    public sealed class PlayInputTests
    {
        private static PlayInput Drag(bool held, float pixels) => new PlayInput { Available = true, LeftHeld = held, LeftPressed = held, PointerDelta = new Vector2(pixels, 0) };

        [Test]
        public void TheViewTurnsOnlyForADragBegunInTheGame()
        {
            var figure = new GameObject("test figure") { hideFlags = HideFlags.HideAndDontSave };
            CursorLockMode lockedBefore = Cursor.lockState;
            bool visibleBefore = Cursor.visible;
            try
            {
                var human = figure.AddComponent<PlayableHuman>();
                human.enabled = false; // stepped by hand here, not by the editor's updates
                human.Yaw = 0;

                // The pointer moving with no button held looks nowhere.
                human.AcceptsPointer = true;
                human.Step(new PlayInput { Available = true, PointerDelta = new Vector2(200, 0) }, 0.016f);
                Assert.AreEqual(0f, human.Yaw, "moving the mouse alone does not turn the view");

                // A drag begun over a panel is the panel's, even once it has strayed off it.
                human.AcceptsPointer = false;
                human.Step(Drag(true, 0), 0.016f);
                human.AcceptsPointer = true;
                human.Step(Drag(true, 100), 0.016f);
                Assert.IsFalse(human.Looking);
                Assert.AreEqual(0f, human.Yaw, "a drag begun on a panel does not turn the view");
                human.Step(Drag(false, 0), 0.016f);

                // A drag begun in the game turns it, and goes on doing so over a panel.
                human.Step(Drag(true, 0), 0.016f);
                Assert.IsTrue(human.Looking);
                human.Step(Drag(true, 100), 0.016f);
                Assert.AreEqual(100 * human.LookSpeed, human.Yaw, 1e-4f, "a drag begun in the game turns the view");
                human.AcceptsPointer = false;
                human.Step(Drag(true, 100), 0.016f);
                Assert.AreEqual(200 * human.LookSpeed, human.Yaw, 1e-4f, "and still does when it passes over a panel");

                // Let go: it stops.
                human.Step(Drag(false, 0), 0.016f);
                human.Step(new PlayInput { Available = true, PointerDelta = new Vector2(100, 0) }, 0.016f);
                Assert.IsFalse(human.Looking);
                Assert.AreEqual(200 * human.LookSpeed, human.Yaw, 1e-4f);

                Assert.AreEqual(CursorLockMode.None, Cursor.lockState, "the mouse is never held");
                Assert.IsTrue(Cursor.visible, "nor hidden");
            }
            finally
            {
                Object.DestroyImmediate(figure);
                Cursor.lockState = lockedBefore;
                Cursor.visible = visibleBefore;
            }
        }
    }
}
