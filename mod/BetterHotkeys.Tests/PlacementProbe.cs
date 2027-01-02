// The game opened a building's placement (from a build menu key or click), noted in the log for the tests: under a
// source of its own, as the log check leaves the test plugin's lines out.
using BepInEx.Logging;
using HarmonyLib;
using KingArt.Input.InputModes;

namespace BetterHotkeys.Tests;

[HarmonyPatch(typeof(ConstructionPlacementInputMode), nameof(ConstructionPlacementInputMode.Activate))]
internal static class Patch_PlacementActivate
{
    private static readonly ManualLogSource Game = Logger.CreateLogSource("Dawn of War IV");
    static void Postfix() => Game.LogInfo("Construction placement opened.");
}
