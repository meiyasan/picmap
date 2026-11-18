using UnityEngine;
#if ROOTVIEW_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace RootView.Player
{
    /// <summary>
    /// What the player is asking for this frame, read from whichever input handling the project has
    /// switched on. Nothing else in RootView touches a keyboard or a mouse in play mode.
    ///
    /// The keys are the ones a first-person game leads one to expect: W A S D to move, Space up and
    /// Shift down, Ctrl to go fast; the mouse looks around while a button is held. Tab shows and
    /// hides what is drawn over the game.
    /// </summary>
    public struct PlayInput
    {
        /// <summary>Right and forward, each -1 to 1.</summary>
        public Vector2 Move;
        /// <summary>Up (+1) or down (-1).</summary>
        public float Rise;
        public bool Fast;
        /// <summary>How far the pointer moved this frame, in pixels, whether or not a button is held.</summary>
        public Vector2 PointerDelta;
        /// <summary>The left button went down this frame; the left or the right button is down.</summary>
        public bool LeftPressed, LeftHeld, RightHeld;
        /// <summary>Scroll, positive away from the user.</summary>
        public float Zoom;
        public bool TogglePerspective, TogglePanel, Release, Home;
        /// <summary>The event player: play or pause (P), the event after (] or Page Down) and before ([ or Page Up).</summary>
        public bool PlayPause, NextEvent, PreviousEvent;
        public Vector2 Pointer;
        public bool Available;

        public static PlayInput Read()
        {
            var input = new PlayInput();
#if ROOTVIEW_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
            Keyboard keys = Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keys != null)
            {
                input.Available = true;
                float x = (keys.dKey.isPressed || keys.rightArrowKey.isPressed ? 1f : 0f) - (keys.aKey.isPressed || keys.leftArrowKey.isPressed ? 1f : 0f);
                float y = (keys.wKey.isPressed || keys.upArrowKey.isPressed ? 1f : 0f) - (keys.sKey.isPressed || keys.downArrowKey.isPressed ? 1f : 0f);
                input.Move = new Vector2(x, y);
                input.Rise = (keys.spaceKey.isPressed || keys.eKey.isPressed ? 1f : 0f) - (keys.leftShiftKey.isPressed || keys.qKey.isPressed ? 1f : 0f);
                input.Fast = keys.leftCtrlKey.isPressed || keys.rightCtrlKey.isPressed || keys.rightShiftKey.isPressed;
                input.TogglePerspective = keys.vKey.wasPressedThisFrame || keys.f5Key.wasPressedThisFrame;
                input.TogglePanel = keys.tabKey.wasPressedThisFrame || keys.f1Key.wasPressedThisFrame;
                input.Release = keys.escapeKey.wasPressedThisFrame;
                input.Home = keys.hKey.wasPressedThisFrame;
                input.PlayPause = keys.pKey.wasPressedThisFrame;
                input.NextEvent = keys.rightBracketKey.wasPressedThisFrame || keys.pageDownKey.wasPressedThisFrame;
                input.PreviousEvent = keys.leftBracketKey.wasPressedThisFrame || keys.pageUpKey.wasPressedThisFrame;
            }
            if (mouse != null)
            {
                input.Available = true;
                input.Pointer = mouse.position.ReadValue();
                input.PointerDelta = mouse.delta.ReadValue();
                input.LeftPressed = mouse.leftButton.wasPressedThisFrame;
                input.LeftHeld = mouse.leftButton.isPressed;
                input.RightHeld = mouse.rightButton.isPressed;
                input.Zoom = mouse.scroll.ReadValue().y;
            }
#elif ENABLE_LEGACY_INPUT_MANAGER
            input.Available = true;
            input.Move = new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));
            input.Rise = (Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.Q) ? 1f : 0f);
            input.Fast = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) || Input.GetKey(KeyCode.RightShift);
            input.TogglePerspective = Input.GetKeyDown(KeyCode.V) || Input.GetKeyDown(KeyCode.F5);
            input.TogglePanel = Input.GetKeyDown(KeyCode.Tab) || Input.GetKeyDown(KeyCode.F1);
            input.Release = Input.GetKeyDown(KeyCode.Escape);
            input.Home = Input.GetKeyDown(KeyCode.H);
            input.PlayPause = Input.GetKeyDown(KeyCode.P);
            input.NextEvent = Input.GetKeyDown(KeyCode.RightBracket) || Input.GetKeyDown(KeyCode.PageDown);
            input.PreviousEvent = Input.GetKeyDown(KeyCode.LeftBracket) || Input.GetKeyDown(KeyCode.PageUp);
            input.Pointer = Input.mousePosition;
            input.PointerDelta = new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y")) * 12f;
            input.LeftPressed = Input.GetMouseButtonDown(0);
            input.LeftHeld = Input.GetMouseButton(0);
            input.RightHeld = Input.GetMouseButton(1);
            input.Zoom = Input.mouseScrollDelta.y * 120f;
#endif
            return input;
        }
    }
}
