// Typing in a text field of the game (the match chat, the lobby chat, a save name): the keys are text, not hotkeys.
// The game puts input layers over its own keys while its chat box is selected, but the mod reads the keyboard
// itself, so its keys still fired; and a HUD button the mod presses selects itself, which took the focus from the
// chat box and closed it.
using System;
using TMPro;
using UnityEngine.EventSystems;

namespace BetterHotkeys;

internal static class TextInput
{
    private static bool _selected;
    private static IntPtr _object;
    private static bool _isField;

    /// <summary>Once a frame: true while a text field is selected, and one frame more, so the Enter or Escape that
    /// leaves the field isn't read as a hotkey either.</summary>
    internal static bool Update()
    {
        var was = _selected;
        _selected = FieldSelected();
        return _selected || was;
    }

    private static bool FieldSelected()
    {
        try
        {
            var events = EventSystem.current;
            var go = events == null ? null : events.currentSelectedGameObject;
            if (go == null || !go.activeInHierarchy) { _object = IntPtr.Zero; return false; }
            if (go.Pointer != _object)
            {
                _object = go.Pointer;
                _isField = go.GetComponent<TMP_InputField>() != null || go.GetComponent<UnityEngine.UI.InputField>() != null;
            }
            return _isField;
        }
        catch { _object = IntPtr.Zero; return false; }
    }
}
