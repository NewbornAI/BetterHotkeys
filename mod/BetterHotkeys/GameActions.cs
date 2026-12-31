// Rebinding the game's own input actions (local input settings only, nothing is sent to other players):
//   GameActionKeys { "Map/Action" or "Action": "Ctrl+H" }, QueueModifier (action "QueueOrder"),
//   AddToSelectionModifier (action "Control").
// A plain key is a binding override of the action's keyboard binding(s). A chord disables the keyboard bindings
// (override path "") and adds a "OneModifier"/"TwoModifiers" composite named "BetterHotkeys". Everything the
// mod changed is undone before re-applying (profile reload), and the player's own Controls-menu overrides are
// restored exactly.
// The game saves its Controls-menu keys with Unity's SaveBindingOverridesAsJson (HotkeyPreset_Custom.json). The
// mod's rebinds are taken out around every such save and put back after it, so they live only in profile.json.
// A key the player changes in the Controls menu while a mod rebind is active is kept as the player's.
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine.InputSystem;

namespace BetterHotkeys;

public static class GameActions
{
    private const string Marker = "BetterHotkeys";
    private static Profile _appliedFor;
    /// <summary>The input assets the rebinds were applied to. The wrapper is kept: it keeps the pointer from being
    /// reused for another asset.</summary>
    private static readonly Dictionary<IntPtr, InputActionAsset> AppliedAssets = new();
    /// <summary>A battle started or ended: check once that the rebinds are still in place.</summary>
    private static bool _verify;
    /// <summary>Profile names no applied asset has. In the menus the game's asset may not be on yet, and early in a
    /// battle another may still come: reported once a battle has run for a few seconds.</summary>
    private static readonly HashSet<string> Missing = new(StringComparer.OrdinalIgnoreCase);
    private static float _reportMissingAt;
    private static string _lastLine;
    private static float _nextAssetCheck;
    private static bool _dumped;
    /// <summary>(action, binding index, override path before the mod touched it, override path the mod set).</summary>
    private static readonly List<(InputAction action, int index, string previous, string mine)> Undo = new();
    private static int _suspendDepth;
    private static readonly List<InputAction> Added = new();

    public static void ResetBattle()
    {
        Bindings.Changed();
        _dumped = false;
        _verify = true;
        _nextAssetCheck = 0f;
        _reportMissingAt = UnityEngine.Time.unscaledTime + 5f;
    }

    /// <summary>Called every frame; applies once per profile, and to each new InputActionAsset as it appears. A new
    /// battle keeps the rebinds that are still in place (applying a full profile again cost 100-200 ms, and more
    /// with a slow log).</summary>
    public static void EnsureApplied()
    {
        if (!Patches.GameKeySaves) return; // the game would save the rebinds as the player's own keys
        var full = !ReferenceEquals(_appliedFor, Engine.Profile);
        if (!full && UnityEngine.Time.unscaledTime < _nextAssetCheck) return;
        _nextAssetCheck = UnityEngine.Time.unscaledTime + 0.5f;
        var actions = InputSystem.ListEnabledActions();
        if (actions.Count == 0) return;
        if (_verify && !full) full = !InPlace();
        _verify = false;
        var assets = AssetsOf(actions);
        if (!full)
        {
            assets.RemoveAll(a => AppliedAssets.ContainsKey(a.Pointer));
            if (assets.Count == 0) { ReportMissing(); return; }
        }
        _appliedFor = Engine.Profile;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var paused = 0;
        try
        {
            if (!_dumped && Plugin.DebugLog.Value) { Dump(actions); _dumped = true; }
            paused = WithMapsPaused(assets, () =>
            {
                if (full) Revert();
                Apply(assets, actions, full);
            });
        }
        catch (Exception e) { Plugin.L.LogError($"Game action rebinding failed: {e}"); }
        finally
        {
            Engine.ReapplyShadowing();
            ModifierGuard.Reapply();
        }
        Plugin.Dbg($"Game keys applied in {sw.ElapsedMilliseconds} ms ({paused} input maps paused{(full ? "" : ", new input asset only")}).");
    }

    private static List<InputActionAsset> AssetsOf(Il2CppSystem.Collections.Generic.List<InputAction> actions)
    {
        var result = new List<InputActionAsset>();
        var seen = new HashSet<IntPtr>();
        for (var i = 0; i < actions.Count; i++)
        {
            var asset = actions[i]?.actionMap?.asset;
            if (asset != null && seen.Add(asset.Pointer)) result.Add(asset);
        }
        return result;
    }

    /// <summary>Binding changes on an enabled map re-resolve its bindings each time: switch the maps off for the
    /// batch so they resolve once when switched back on. Returns how many were.</summary>
    private static int WithMapsPaused(List<InputActionAsset> assets, Action batch)
    {
        var paused = new List<InputActionMap>();
        try
        {
            foreach (var asset in assets)
                foreach (var m in asset.actionMaps.ToArray())
                    if (m != null && m.enabled) { m.Disable(); paused.Add(m); }
            batch();
        }
        finally { foreach (var m in paused) try { m.Enable(); } catch { /* best-effort */ } }
        return paused.Count;
    }

    /// <summary>Every rebind is still on its action, and no asset it was made on is gone.</summary>
    private static bool InPlace()
    {
        try
        {
            if (AppliedAssets.Values.Any(a => a == null)) return false; // destroyed (Unity's null)
            foreach (var (a, index, _, mine) in Undo)
                if (a == null || a.WasCollected || a.bindings[index].overridePath != mine) return false;
            foreach (var a in Added)
                if (a == null || a.WasCollected || !a.bindings.ToArray().Any(b => b.name == Marker)) return false;
            return true;
        }
        catch { return false; }
    }

    private static void ReportMissing()
    {
        if (Missing.Count == 0 || KingArt.BattleLib.Battle.Instance == null || UnityEngine.Time.unscaledTime < _reportMissingAt) return;
        Plugin.L.LogWarning($"GameActionKeys: no game action named {string.Join(", ", Missing.Select(k => $"'{k}'"))} (see the 'Game input actions' log line).");
        Missing.Clear();
    }

    private static void Dump(Il2CppSystem.Collections.Generic.List<InputAction> actions)
    {
        var lines = new List<string>();
        for (var i = 0; i < actions.Count; i++)
        {
            var a = actions[i];
            var keys = new List<string>();
            var b = a.bindings.ToArray();
            for (var j = 0; j < b.Length; j++)
            {
                var path = b[j].effectivePath ?? "";
                if (b[j].isComposite || !(path.StartsWith("<Keyboard>", StringComparison.OrdinalIgnoreCase) || path.StartsWith("<Mouse>", StringComparison.OrdinalIgnoreCase))) continue;
                var shown = path.StartsWith("<Keyboard>", StringComparison.OrdinalIgnoreCase)
                    ? path.Substring(11)
                    : "mouse:" + path.Substring(8);
                keys.Add((b[j].isPartOfComposite ? "+" : "") + shown);
            }
            lines.Add($"{a.actionMap?.name}/{a.name}=[{string.Join(" ", keys)}]");
        }
        Plugin.Dbg($"Game input actions ({actions.Count}): " + string.Join(", ", lines));
    }

    private static Dictionary<string, string> Wanted()
    {
        var p = Engine.Profile;
        var want = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (p.Disabled) return want;
        if (!string.IsNullOrWhiteSpace(p.QueueModifier)) want["QueueOrder"] = p.QueueModifier;
        if (!string.IsNullOrWhiteSpace(p.AddToSelectionModifier)) want["Control"] = p.AddToSelectionModifier;
        foreach (var (k, v) in p.GameActionKeys)
            if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v)) want[k.Trim()] = v.Trim();
        return want;
    }

    /// <summary>Every action of these input assets, disabled maps included (the build menu's keys are only enabled
    /// while it is open, but they must be rebound before it opens), then the enabled actions without an asset.</summary>
    private static List<InputAction> AllActions(List<InputActionAsset> assets, Il2CppSystem.Collections.Generic.List<InputAction> enabled)
    {
        var result = new List<InputAction>();
        var seen = new HashSet<IntPtr>();
        foreach (var asset in assets)
            foreach (var m in asset.actionMaps.ToArray())
                foreach (var a in m.actions.ToArray())
                    if (a != null && seen.Add(a.Pointer)) result.Add(a);
        for (var i = 0; i < enabled.Count; i++)
            if (enabled[i] != null && enabled[i].actionMap?.asset == null && seen.Add(enabled[i].Pointer)) result.Add(enabled[i]);
        return result;
    }

    /// <summary>Card-slot actions: the engine handles their keys per card (see Engine.CheckConflicts).</summary>
    private static bool IsCardSlot(string map, string name) => KeyConflicts.IsCardSlot(map, name);

    /// <summary>
    /// A mod hotkey wins over a game action on the same key (the game action is unbound while the mod key is set,
    /// e.g. the plan key on U takes U from the wargear menu). Card slots are left to the engine. A game key with
    /// no modifier would also fire on the mod key with modifiers: ModifierGuard switches it off while they are held.
    /// </summary>
    private static void TakeOverForModKeys(List<InputAction> actions, Dictionary<string, string> want)
    {
        var mods = GlobalHotkeys.All().Where(m => m.chord.Valid).ToList();
        if (mods.Count == 0) return;
        foreach (var a in actions)
        {
            if (a == null || string.IsNullOrEmpty(a.name)) continue;
            var map = a.actionMap?.name ?? "";
            if (KeyConflicts.Inactive(map)) continue; // never on during gameplay: no clash
            var full = $"{map}/{a.name}";
            if (want.ContainsKey(full) || want.ContainsKey(a.name)) continue; // the player chose its key
            var chords = Bindings.ReadChords(a, includeMultiPart: false);
            foreach (var (name, chord) in mods)
            {
                var label = GlobalHotkeys.Label(name);
                if (chords.Contains(chord))
                {
                    if (IsCardSlot(map, a.name)) continue;
                    want[full] = None;
                    Engine.Report($"[global] {chord.ToLabel()}: {label} takes it from the game's {full} (off while set).");
                    break;
                }
            }
        }
    }

    internal const string None = "None";

    private static bool IsKeyOrMousePath(string p) =>
        !string.IsNullOrEmpty(p) && (p.StartsWith("<Keyboard>", StringComparison.OrdinalIgnoreCase) || p.StartsWith("<Mouse>", StringComparison.OrdinalIgnoreCase));

    /// <summary>A keyboard or mouse binding, also one the player unbound in the Controls menu (override path ""):
    /// the mod sets its key on that binding instead of adding one.</summary>
    private static bool IsKeyOrMouse(InputBinding b) => IsKeyOrMousePath(b.effectivePath) || IsKeyOrMousePath(b.path);

    /// <summary>Rebinds the actions of these assets. full: they are all the assets there are and nothing is rebound
    /// (Revert ran); else they are new ones, next to those already rebound.</summary>
    private static void Apply(List<InputActionAsset> assets, Il2CppSystem.Collections.Generic.List<InputAction> enabled, bool full)
    {
        Bindings.Changed();
        if (full) AppliedAssets.Clear();
        foreach (var asset in assets) AppliedAssets[asset.Pointer] = asset;
        var want = Wanted();
        if (full) { Missing.Clear(); Missing.UnionWith(want.Keys); }
        var actions = AllActions(assets, enabled);
        TakeOverForModKeys(actions, want);
        var done = new List<string>();
        foreach (var a in actions)
        {
            if (a == null || string.IsNullOrEmpty(a.name)) continue; // the game has a nameless action ("/")
            var path = $"{a.actionMap?.name}/{a.name}";
            string text = null;
            if (want.TryGetValue(path, out var t1)) { text = t1; Missing.Remove(path); }
            else if (want.TryGetValue(a.name, out var t2)) { text = t2; Missing.Remove(a.name); }
            if (text == null) continue;
            try { if (Rebind(a, path, text) is string line) done.Add(line); }
            catch (Exception e) { Plugin.L.LogError($"Game action {path}: rebinding to {text} failed: {e.Message}"); }
        }
        // One line for the lot: a line per key was up to half of the time a full profile took to apply.
        var log = done.Count == 0 ? null : $"Game keys set: {string.Join(", ", done)}.";
        if (log != null && log != _lastLine) Plugin.L.LogInfo(log);
        _lastLine = log ?? _lastLine;
    }

    /// <summary>Returns what it did, for the log; null when the key can't be used.</summary>
    private static string Rebind(InputAction a, string full, string text)
    {
        if (text == None)
        {
            var wasOn = a.actionMap != null && a.actionMap.enabled;
            if (wasOn) a.actionMap.Disable();
            try
            {
                var bs = a.bindings.ToArray();
                for (var j = 0; j < bs.Length; j++)
                {
                    if (bs[j].isComposite || !IsKeyOrMouse(bs[j])) continue;
                    Undo.Add((a, j, bs[j].overridePath, ""));
                    a.ApplyBindingOverride(j, "");
                }
            }
            finally { if (wasOn) a.actionMap.Enable(); }
            return $"{full} off";
        }
        // A lone modifier ("Ctrl") or a single key: override the keyboard and mouse bindings' path.
        var mod = Modifier.Parse(text);
        var chord = Chord.Parse(text);
        var plainPath = !text.Contains('+') ? mod.Path : (chord.Valid && !chord.Ctrl && !chord.Shift && !chord.Alt ? Chord.PathOf(chord.Key) : null);
        List<string> mods = null;
        if (plainPath == null)
        {
            if (!chord.Valid) { Plugin.L.LogWarning($"GameActionKeys: can't parse '{text}' for {full}."); return null; }
            mods = new List<string>();
            if (chord.Ctrl) mods.Add("<Keyboard>/ctrl");
            if (chord.Shift) mods.Add("<Keyboard>/shift");
            if (chord.Alt) mods.Add("<Keyboard>/alt");
            if (mods.Count > 2) { Plugin.L.LogWarning($"GameActionKeys: {full}: at most two modifiers ({text})."); return null; }
        }
        var b = a.bindings.ToArray();
        var hasPlain = b.Any(bj => !bj.isComposite && !bj.isPartOfComposite && IsKeyOrMouse(bj));
        var map = a.actionMap;
        var wasEnabled = map != null && map.enabled;
        if (wasEnabled) map.Disable();
        try
        {
            var first = true;
            string groups = null;
            for (var j = 0; j < b.Length; j++)
            {
                var bj = b[j];
                if (bj.isComposite || !IsKeyOrMouse(bj)) continue;
                groups ??= bj.groups;
                var newPath = plainPath != null && hasPlain && first && !bj.isPartOfComposite ? plainPath : "";
                if (newPath != "") first = false;
                Undo.Add((a, j, bj.overridePath, newPath));
                a.ApplyBindingOverride(j, newPath);
            }
            if (plainPath != null)
            {
                if (!hasPlain)
                {
                    // The syntax's bindingIndex is the binding's index in the map in this Input System version, not
                    // in the action (ChangeBinding takes the action's): the new binding is the action's last.
                    var at = a.bindings.Count;
                    if (!Added.Contains(a)) Added.Add(a);
                    a.AddBinding(plainPath, null, null, groups);
                    a.ChangeBinding(at).WithName(Marker);
                }
                return $"{full} -> {text}{(hasPlain ? "" : " (binding added)")}";
            }
            var composite = a.bindings.Count; // the composite comes first, then its parts
            if (!Added.Contains(a)) Added.Add(a);
            _ = mods.Count == 1
                ? a.AddCompositeBinding("OneModifier", null, null).With("Modifier", mods[0], groups, null).With("Binding", Chord.PathOf(chord.Key), groups, null)
                : a.AddCompositeBinding("TwoModifiers", null, null).With("Modifier1", mods[0], groups, null).With("Modifier2", mods[1], groups, null).With("Binding", Chord.PathOf(chord.Key), groups, null);
            a.ChangeBinding(composite).WithName(Marker);
            return $"{full} -> {chord} (composite)";
        }
        finally { if (wasEnabled) map.Enable(); }
    }

    private static List<InputActionAsset> LiveAssets() => AppliedAssets.Values.Where(a => a != null).ToList();

    /// <summary>Takes the mod's rebinds out (before the game saves its own keys). Nested calls are counted.</summary>
    internal static bool Suspend()
    {
        if (_suspendDepth++ > 0 || (Undo.Count == 0 && Added.Count == 0)) return false;
        try { WithMapsPaused(LiveAssets(), Revert); Plugin.Dbg("Game key save: mod rebinds taken out."); }
        catch (Exception e) { Plugin.L.LogError($"Taking the mod's rebinds out before a key save failed: {e}"); }
        return true;
    }

    /// <summary>Puts the mod's rebinds back after the save.</summary>
    internal static void Resume(bool suspended)
    {
        _suspendDepth = Math.Max(0, _suspendDepth - 1);
        if (!suspended) return;
        try
        {
            // Every asset the rebinds were on, also one the game has switched off meanwhile.
            var assets = LiveAssets();
            WithMapsPaused(assets, () => Apply(assets, InputSystem.ListEnabledActions(), true));
            Engine.ReapplyShadowing();
            ModifierGuard.Reapply();
            Plugin.Dbg("Game key save: mod rebinds put back.");
        }
        catch (Exception e) { Plugin.L.LogError($"Putting the mod's rebinds back after a key save failed: {e}"); }
    }

    /// <summary>After the game loads its keys (preset change, Controls menu revert): re-apply on the next frame.</summary>
    internal static void Invalidate() { _appliedFor = null; AppliedAssets.Clear(); _nextAssetCheck = 0f; }

    /// <summary>Test host: give the game back its own bindings before this copy of the mod goes.</summary>
    internal static void Unload()
    {
        Revert();
        _appliedFor = null;
        AppliedAssets.Clear();
        _nextAssetCheck = 0f;
    }

    private static void Revert()
    {
        Bindings.Changed();
        foreach (var (a, index, previous, mine) in Enumerable.Reverse(Undo))
        {
            if (a == null || a.WasCollected) continue;
            try
            {
                // Changed since by the player (Controls menu) or by a preset load: theirs now, leave it.
                if (a.bindings[index].overridePath != mine) continue;
                if (previous == null) a.RemoveBindingOverride(index);
                else a.ApplyBindingOverride(index, previous);
            }
            catch { /* action gone with its asset */ }
        }
        Undo.Clear();
        foreach (var a in Added)
        {
            if (a == null || a.WasCollected) continue;
            InputActionMap map = null;
            var wasEnabled = false;
            try
            {
                map = a.actionMap;
                wasEnabled = map != null && map.enabled;
                if (wasEnabled) map.Disable();
                var b = a.bindings.ToArray();
                for (var j = b.Length - 1; j >= 0; j--)
                    if (b[j].name == Marker) a.ChangeBinding(j).Erase();
            }
            catch { /* gone */ }
            finally { if (wasEnabled && map != null && !map.WasCollected) try { map.Enable(); } catch { } }
        }
        Added.Clear();
    }
}

/// <summary>Keeps the mod's rebinds out of the game's saved keys (HotkeyPreset_*.json).</summary>
[HarmonyPatch]
internal static class Patch_SaveBindingOverrides
{
    static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
        Patches.Some(AccessTools.GetDeclaredMethods(typeof(InputActionRebindingExtensions))
            .Where(m => m.Name == nameof(InputActionRebindingExtensions.SaveBindingOverridesAsJson)), "SaveBindingOverridesAsJson");

    static void Prefix(out bool __state) => __state = GameActions.Suspend();
    static Exception Finalizer(bool __state, Exception __exception)
    {
        try
        {
            GameActions.Resume(__state);
            Bindings.ForgetAnywhere();
            GameKeys.Forget();
            Engine.ForceRebuild();
        }
        catch (Exception e) { Plugin.L.LogError(e); }
        return __exception; // the game's own exception, if it threw one
    }
}

/// <summary>The game loaded keys over ours: re-apply the mod's rebinds on top.</summary>
[HarmonyPatch]
internal static class Patch_LoadBindingOverrides
{
    static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
        Patches.Some(AccessTools.GetDeclaredMethods(typeof(InputActionRebindingExtensions))
            .Where(m => m.Name == nameof(InputActionRebindingExtensions.LoadBindingOverridesFromJson)), "LoadBindingOverridesFromJson");

    static void Postfix()
    {
        try
        {
            GameActions.Invalidate();
            Bindings.ForgetAnywhere();
            GameKeys.Forget();
            Engine.ForceRebuild();
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}
