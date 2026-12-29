// Installs the Harmony patches one class at a time: a game update that breaks one of them costs the feature that
// needs it, not the whole mod (PatchAll stops at the first failure, before the mod's update loop is even added).
// Two failures would do harm with the rest of the mod still on, so what depends on them stays off:
//   - the game's hotkey handlers: without the patch a card or build menu key fires the game's action and the mod's;
//   - the save / load of the game's keys: without them the mod's rebinds would be saved as the player's own keys.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace BetterHotkeys;

internal static class Patches
{
    private static readonly HashSet<string> Installed = new();

    /// <summary>The game's hotkey handlers are patched: the mod may handle card and build menu keys itself.</summary>
    internal static bool HotkeyHandlers { get; private set; }

    /// <summary>The save and load of the game's keys are patched: the mod may rebind game keys.</summary>
    internal static bool GameKeySaves { get; private set; }

    internal static void Install(Harmony harmony)
    {
        Installed.Clear();
        var fail = (Plugin.HostFailPatches ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var failed = new List<string>();
        foreach (var type in AccessTools.GetTypesFromAssembly(typeof(Patches).Assembly))
        {
            try
            {
                if (!type.IsDefined(typeof(HarmonyPatch), false)) continue;
                if (fail.Contains(type.Name)) throw new InvalidOperationException("failure asked for by the test host");
                harmony.CreateClassProcessor(type).Patch();
                Installed.Add(type.Name);
            }
            catch (Exception e)
            {
                failed.Add(type.Name);
                Plugin.L.LogError($"Patch {type.Name} not installed: {e}");
            }
        }
        // By what was installed, not by what failed: a class whose own types are gone is not even listed.
        HotkeyHandlers = Installed.Contains(nameof(Patch_AllHotkeyHandlers));
        GameKeySaves = Installed.Contains(nameof(Patch_SaveBindingOverrides)) && Installed.Contains(nameof(Patch_LoadBindingOverrides));
        if (failed.Count > 0)
            Plugin.L.LogWarning($"{failed.Count} patch(es) not installed ({string.Join(", ", failed)}), probably after a game update: " +
                                "the features that need them don't work, the rest of the mod does.");
        if (!HotkeyHandlers) Plugin.L.LogWarning("Command card and build menu keys: left to the game (its hotkey handlers could not be patched).");
        if (!GameKeySaves) Plugin.L.LogWarning("Game key rebinds: off (they could have been saved as the player's own keys).");
    }

    /// <summary>The targets of a patch, which must have at least one: a renamed method is a failed patch.</summary>
    internal static List<MethodBase> Some(IEnumerable<MethodBase> targets, string what)
    {
        var found = targets.Where(m => m != null).ToList();
        if (found.Count == 0) throw new MissingMethodException($"no game method found: {what}");
        return found;
    }
}
