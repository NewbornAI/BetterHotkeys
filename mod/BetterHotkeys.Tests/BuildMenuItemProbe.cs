// A build menu item got its key: noted in the log for the tests, with whether the item belongs to the menu on screen or
// to one the game has replaced (the pause menu makes it build the HUD again, with a new input layer).
using System;
using BepInEx.Logging;
using HarmonyLib;
using KingArt.UI.DataBindingItems.InGameHud.Construction;

namespace BetterHotkeys.Tests;

[HarmonyPatch(typeof(ConstructionItemViewModel), nameof(ConstructionItemViewModel.OnHotKeyPressed))]
internal static class Patch_BuildMenuItemKey
{
    private static readonly ManualLogSource Game = Logger.CreateLogSource("Dawn of War IV");

    static void Postfix(ConstructionItemViewModel __instance, bool __0)
    {
        if (!__0) return;
        try
        {
            var layer = __instance._inputLayer;
            var now = __instance.InputService?.GetInputLayer(layer.Group, layer.Id);
            Game.LogInfo(now != null && now.Pointer == layer.Pointer
                ? "Build menu key reached the current menu." : "Build menu key reached a replaced menu.");
        }
        catch (Exception e) { Game.LogInfo($"Build menu key probe: {e.Message}"); }
    }
}
