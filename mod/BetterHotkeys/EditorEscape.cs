// Escape in the editor is the editor's: it cancels a key capture or closes the editor. The game opens its
// pause menu from the HUD's own ToggleIngameMenu, not only from the input maps the editor switches off, so it
// took the same Escape (the editor closed and the game paused). While the editor is open, or holds the game's
// input until the key that closed it is up, the game's menu toggles do nothing. HUD only: nothing reaches the
// battle.
using System;
using HarmonyLib;

namespace BetterHotkeys;

internal static class EditorEscape
{
    internal static bool EditorHasKeys => Editor.Visible || Editor.HoldingInput;
}

[HarmonyPatch(typeof(KingArt.UI.ViewModels.InGameHudViewModel), nameof(KingArt.UI.ViewModels.InGameHudViewModel.ToggleIngameMenu))]
internal static class Patch_HudToggleIngameMenu
{
    static bool Prefix(ref bool __result)
    {
        try
        {
            if (!EditorEscape.EditorHasKeys) return true;
            Plugin.Dbg("Pause menu key taken by the editor.");
            __result = true; // handled
            return false;
        }
        catch (Exception e) { Plugin.L.LogError(e); return true; }
    }
}

[HarmonyPatch(typeof(KingArt.UI.ViewModels.InGameMenuViewModel), nameof(KingArt.UI.ViewModels.InGameMenuViewModel.ToggleIngameMenu))]
internal static class Patch_MenuToggleIngameMenu
{
    static bool Prefix(ref bool __result)
    {
        try
        {
            if (!EditorEscape.EditorHasKeys) return true;
            __result = true;
            return false;
        }
        catch (Exception e) { Plugin.L.LogError(e); return true; }
    }
}
