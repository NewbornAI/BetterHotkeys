// The end of a match writes statistics and achievements to the player's profile, sends the result and reports to telemetry.
// A test match must do none of that (buildings_bar_hides surrenders one). Only those writes are blocked: the end sequence and
// the result screen play as usual, the specs look at them.
// An idle harness game is the player's again: a match they start in it counts as always. One the harness started never does.
using System;
using Assets.Code.Gameplay;
using Assets.Code.Telemetry;
using HarmonyLib;
using KingArt.BattleLib;
using Task = Il2CppSystem.Threading.Tasks.Task;

namespace BetterHotkeys.TestHost;

internal static class ProfileGuard
{
    private static bool _idle;
    private static IntPtr _ours;

    /// <summary>Throws if a method is gone (game update): then no test may run.</summary>
    public static void Install()
    {
        var h = new Harmony("dow4.betterhotkeys.testhost.guard");
        void Block(Type type, string method, string ours) =>
            h.Patch(AccessTools.Method(type, method) ?? throw new Exception($"{type.Name}.{method} not found"), new HarmonyMethod(typeof(ProfileGuard), ours));
        Block(typeof(GameResultService), nameof(GameResultService.UpdateStatistics), nameof(Statistics));
        Block(typeof(GameResultService), nameof(GameResultService.UpdateAchievements), nameof(Achievements));
        Block(typeof(GameResultService), nameof(GameResultService.SubmitGameResult), nameof(Submit));
        Block(typeof(TelemetrySenderService), nameof(TelemetrySenderService.SendEvent), nameof(Telemetry));
        Host.L.LogInfo("Profile guard: on. Test matches don't count for statistics or achievements.");
    }

    /// <summary>Every frame, before the plugins' ticks.</summary>
    public static void Tick(bool idle)
    {
        _idle = idle;
        var battle = Current();
        if (!idle || battle == IntPtr.Zero) _ours = battle;
    }

    private static IntPtr Current() { var b = Battle.Instance; return b == null ? IntPtr.Zero : b.Pointer; }
    private static bool Test => !_idle || (_ours != IntPtr.Zero && Current() == _ours);

    private static bool Kept(string what)
    {
        if (!Test) return true;
        Host.L.LogInfo($"Profile guard: {what} of a test match blocked.");
        return false;
    }

    private static bool Statistics() => Kept("statistics");
    private static bool Achievements() => Kept("achievements");
    private static bool Telemetry() => !Test;
    private static bool Submit(ref Task __result)
    {
        if (Kept("result submission")) return true;
        __result = Task.CompletedTask;
        return false;
    }
}
