// Without graphics the game has no keyboard and no mouse, and nothing that reads them works.
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace BetterHotkeys.TestHost;

internal static class VirtualInput
{
    /// <summary>First frame: earlier the Input System isn't ready.</summary>
    public static void Add()
    {
        if (Keyboard.current == null) InputSystem.AddDevice<Keyboard>("Keyboard");
        if (Mouse.current != null) return;
        var mouse = InputSystem.AddDevice<Mouse>("Mouse");
        // A new mouse stands at 0,0: the game would scroll the camera into that corner.
        InputSystem.QueueStateEvent(mouse, new MouseState { position = new Vector2(Screen.width / 2f, Screen.height / 2f) }, -1);
        Host.L.LogInfo("No graphics: keyboard and mouse added.");
    }
}
