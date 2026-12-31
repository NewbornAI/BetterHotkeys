// Enforces Fair mode on the Multiplayer -> Ranked tab, in a ranked lobby, and throughout any ranked match,
// and defaults to Fair mode in any other multiplayer lobby/match (where the player can still override it with
// the Fair / Disable buttons).
// Event-driven (Harmony hooks on menu navigation, leaderboard, game setup, and match lifecycle) plus a one-shot
// sync when the editor opens: zero per-frame polling and zero IL2CPP calls during battle.
// The player's own singleplayer FairMode preference in profile.json is never overwritten.
using System;
using Assets.Code;
using Assets.Code.GameSetup;
using Assets.Code.Multiplayer;
using Assets.Code.UI.com.kingart.dow.ui.ViewModels;
using HarmonyLib;
using KingArt.BattleLib;
using KingArt.UI.ViewModels;

namespace BetterHotkeys;

internal static class RankedGuard
{
    private static MainMenuNavigationViewModel _nav;
    private static GameSetupService _setup;
    private static bool _leaderboardOpen;
    private static bool _matchStartedRanked;
    private static bool _matchStartedMultiplayer;
    private static bool _active;
    private static bool _inMultiplayer;
    private static bool _mpOverride;

    /// <summary>True while the player is on the Multiplayer -> Ranked tab in the main menu.</summary>
    internal static bool OnRankedTab { get; private set; }

    /// <summary>True while in a ranked lobby or an active ranked match.</summary>
    internal static bool InRankedMatch { get; private set; }

    /// <summary>Test-only overrides (null = live game detection).</summary>
    internal static bool? TestForceRanked;
    internal static bool? TestForceMultiplayer;

    /// <summary>True whenever Fair mode is enforced and locked by Ranked. Plain bool read: zero per-frame cost.</summary>
    internal static bool Active => TestForceRanked ?? _active;

    /// <summary>True while in any multiplayer screen, lobby, or match.</summary>
    internal static bool InMultiplayer => TestForceMultiplayer ?? _inMultiplayer;

    /// <summary>True when non-ranked multiplayer defaulted Fair mode on and the player hasn't overridden it in this session.</summary>
    internal static bool MultiplayerFairActive => InMultiplayer && !Active && !_mpOverride;

    /// <summary>The player clicked Fair in non-ranked multiplayer to turn Fair off for this multiplayer session.</summary>
    internal static void OverrideMultiplayerFair() { _mpOverride = true; }

    internal static void ResetMultiplayerOverride() { _mpOverride = false; }

    internal static void CaptureNav(MainMenuNavigationViewModel nav)
    {
        if (nav == null || nav.WasCollected) return;
        _nav = nav;
        try { if (nav._gameSetupService != null && !nav._gameSetupService.WasCollected) _setup = nav._gameSetupService; }
        catch { /* best effort */ }
        Sync();
    }

    internal static void CaptureSetup(GameSetupService setup)
    {
        if (setup != null && !setup.WasCollected) _setup = setup;
        Sync();
    }

    internal static void SetLeaderboardOpen(bool open)
    {
        _leaderboardOpen = open;
        Sync();
    }

    internal static void OnMultiplayerStart(GameSetupService setup, bool forceMultiplayer = false)
    {
        if (setup != null && !setup.WasCollected) _setup = setup;
        if (forceMultiplayer || IsSetupMultiplayer(_setup?.CurrentSetup) || IsSetupMultiplayer(_setup?.LastSetup))
            _matchStartedMultiplayer = true;
        if (IsSetupRanked(_setup?.CurrentSetup) || IsSetupRanked(_setup?.LastSetup))
            _matchStartedRanked = true;
        Sync();
    }

    internal static void OnSingleplayerStart(GameSetupService setup)
    {
        if (setup != null && !setup.WasCollected) _setup = setup;
        _matchStartedRanked = false;
        _matchStartedMultiplayer = false;
        Sync();
    }

    internal static void OnMatchEnded()
    {
        _matchStartedRanked = false;
        _matchStartedMultiplayer = false;
        Sync();
    }

    internal static void OnBattleChanged(bool inBattle)
    {
        if (!inBattle)
        {
            _matchStartedRanked = false;
            _matchStartedMultiplayer = false;
        }
        Sync(inBattle);
    }

    private static bool IsSetupRanked(GameSetupConfig cfg)
    {
        if (cfg == null || cfg.WasCollected) return false;
        try
        {
            if (cfg.IsRankedGame) return true;
            var rank = cfg.RankName;
            return !string.IsNullOrEmpty(rank) &&
                   rank.IndexOf("Ranked", StringComparison.OrdinalIgnoreCase) >= 0 &&
                   !rank.Equals("Unranked", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static bool IsSetupMultiplayer(GameSetupConfig cfg)
    {
        if (cfg == null || cfg.WasCollected) return false;
        try
        {
            return cfg.IsMultiplayer ||
                   cfg.SetupType is GameSetupType.Multiplayer or GameSetupType.Matchmaking or GameSetupType.Coop;
        }
        catch { return false; }
    }

    /// <summary>Recompute Ranked and Multiplayer state from cached references (called only on state transitions and editor open).</summary>
    internal static void Sync(bool? inBattleOverride = null)
    {
        var inBattle = inBattleOverride ?? (Battle.Instance != null);
        bool nextMp;
        if (inBattle)
        {
            OnRankedTab = false;
            InRankedMatch = _matchStartedRanked || IsSetupRanked(_setup?.CurrentSetup);
            nextMp = InRankedMatch || _matchStartedMultiplayer || IsSetupMultiplayer(_setup?.CurrentSetup);
        }
        else
        {
            var navLive = _nav != null && !_nav.WasCollected;
            var inMpMenu = false;
            if (navLive)
            {
                try
                {
                    inMpMenu = _nav._currentState == MainMenuState.Multiplayer;
                    OnRankedTab = inMpMenu && _nav.CurrentSubMenuState == SubMenuState.Leaderboard;
                }
                catch { OnRankedTab = _leaderboardOpen; }
            }
            else
            {
                OnRankedTab = _leaderboardOpen;
            }
            InRankedMatch = IsSetupRanked(_setup?.CurrentSetup);
            nextMp = OnRankedTab || InRankedMatch || inMpMenu || IsSetupMultiplayer(_setup?.CurrentSetup);
        }

        var nextRanked = OnRankedTab || InRankedMatch;
        var prevEffectiveMp = MultiplayerFairActive;
        var rankedChanged = nextRanked != _active;
        var mpChanged = nextMp != _inMultiplayer;

        if (mpChanged)
        {
            _inMultiplayer = nextMp;
            _mpOverride = false; // entering or leaving multiplayer resets any session override
        }
        _active = nextRanked;

        if (rankedChanged)
        {
            Plugin.L.LogInfo(nextRanked
                ? $"Ranked {(InRankedMatch ? "match" : "tab")} active: Fair mode enforced and locked."
                : "Left ranked: Fair mode lock released.");
        }
        else if (mpChanged)
        {
            Plugin.L.LogInfo(nextMp
                ? "Multiplayer active: Fair mode on by default (can be overridden)."
                : "Left multiplayer: default Fair mode cleared.");
        }

        if (rankedChanged || prevEffectiveMp != MultiplayerFairActive)
            Engine.OnRankedStateChanged();
    }
}

[HarmonyPatch(typeof(MainMenuNavigationViewModel), nameof(MainMenuNavigationViewModel.Initialize))]
internal static class Patch_MainMenuNavInit
{
    static void Postfix(MainMenuNavigationViewModel __instance)
    {
        try { RankedGuard.CaptureNav(__instance); } catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(MainMenuNavigationViewModel), nameof(MainMenuNavigationViewModel.OnEnterMainMenuState))]
internal static class Patch_MainMenuNavEnter
{
    static void Postfix(MainMenuNavigationViewModel __instance)
    {
        try { RankedGuard.CaptureNav(__instance); } catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(MainMenuNavigationViewModel), nameof(MainMenuNavigationViewModel.RefreshSubMenuButtonActiveStates))]
internal static class Patch_MainMenuNavSubState
{
    static void Postfix(MainMenuNavigationViewModel __instance)
    {
        try { RankedGuard.CaptureNav(__instance); } catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(LeaderboardViewModel), nameof(LeaderboardViewModel.Prepare))]
internal static class Patch_LeaderboardPrepare
{
    static void Postfix(LeaderboardViewModel __instance)
    {
        try
        {
            if (__instance == null || __instance.WasCollected) return;
            // TLSLeaderboardViewModel inherits LeaderboardViewModel (PvE Last Stand): only Multiplayer Ranked locks Fair mode.
            if (__instance.TryCast<TLSLeaderboardViewModel>() != null) return;
            RankedGuard.CaptureSetup(__instance._gameSetupService);
            RankedGuard.SetLeaderboardOpen(true);
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(LeaderboardViewModel), nameof(LeaderboardViewModel.Cleanup))]
internal static class Patch_LeaderboardCleanup
{
    static void Postfix(LeaderboardViewModel __instance)
    {
        try
        {
            if (__instance == null || __instance.WasCollected) return;
            if (__instance.TryCast<TLSLeaderboardViewModel>() != null) return;
            RankedGuard.SetLeaderboardOpen(false);
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(GameSetupService), nameof(GameSetupService.SetupMatchmakingGame))]
internal static class Patch_SetupMatchmakingGame
{
    static void Postfix(GameSetupService __instance)
    {
        try { RankedGuard.CaptureSetup(__instance); } catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(GameSetupService), nameof(GameSetupService.DiscardCurrentGameSetup))]
internal static class Patch_DiscardGameSetup
{
    static void Postfix(GameSetupService __instance)
    {
        try { RankedGuard.CaptureSetup(__instance); } catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(GameSetupService), nameof(GameSetupService.OnGameStarted))]
internal static class Patch_GameSetupStarted
{
    static void Prefix(GameSetupService __instance)
    {
        try { RankedGuard.OnMultiplayerStart(__instance); } catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(GameSetupService), nameof(GameSetupService.StartSinglePlayerGameAsync))]
internal static class Patch_SingleplayerStarted
{
    static void Prefix(GameSetupService __instance)
    {
        try { RankedGuard.OnSingleplayerStart(__instance); } catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(MultiplayerGameHandlerService), nameof(MultiplayerGameHandlerService.OnMultiplayerScenarioStarted))]
internal static class Patch_MultiplayerScenarioStarted
{
    static void Postfix(MultiplayerGameHandlerService __instance)
    {
        try { RankedGuard.OnMultiplayerStart(__instance?._gameSetupService, forceMultiplayer: true); }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(MultiplayerGameHandlerService), nameof(MultiplayerGameHandlerService.MatchEnded))]
internal static class Patch_MultiplayerMatchEnded
{
    static void Postfix()
    {
        try { RankedGuard.OnMatchEnded(); } catch (Exception e) { Plugin.L.LogError(e); }
    }
}
