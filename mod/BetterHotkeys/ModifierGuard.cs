// The game's keys ignore modifiers: a game action on F3 also fires on Ctrl+F3. When the mod has a chord with
// modifiers on a key (Ctrl+F3 for a building, Ctrl+F6 for a production, Shift+Q for an ability...), the game's
// actions bound to that key alone are switched off while exactly those modifiers are held, and back on when they
// are released. The modifiers go down before the key, so the game never sees the key press.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BetterHotkeys;

public static class ModifierGuard
{
    private static readonly Dictionary<IntPtr, InputAction> Off = new();
    /// <summary>Maps left with no enabled action by the guard itself: Unity then reads the map as disabled, as if the
    /// game had switched it off. The game has a Ctrl chord on each of the ten build menu slot keys, so Ctrl alone
    /// empties InGameCommandsBuilding.</summary>
    private static readonly HashSet<IntPtr> Emptied = new();
    private static (bool ctrl, bool shift, bool alt) _held;
    private static float _nextScan;

    /// <summary>The game actions switched off now ("Map/Action"), for tests and the log.</summary>
    public static IEnumerable<string> OffNow => Off.Values.Select(a => $"{a.actionMap?.name}/{a.name}");

    /// <summary>The game actions switched off now: still the game's keys (Bindings.Refresh keeps them).</summary>
    internal static IEnumerable<InputAction> OffActions => Off.Values;

    /// <summary>Every frame in battle (editor closed).</summary>
    public static void Update(Keyboard kb)
    {
        var held = (kb.ctrlKey.isPressed, kb.shiftKey.isPressed, kb.altKey.isPressed);
        if (!held.Item1 && !held.Item2 && !held.Item3) { Release(); _held = held; return; }
        // A scan reads every enabled action's keys (up to 20 ms with a big profile): only when what it depends on
        // changed (modifiers held, enabled actions, card, build menu, profile), at most 4 times a second, and
        // every 2 s as a fallback.
        if (held == _held && (Time.unscaledTime < _nextScan || (Signature() == _signature && Time.unscaledTime < _forceScan)))
        {
            // Something (a rebind, the game) may have switched one back on.
            Reapply();
            return;
        }
        _held = held;
        _nextScan = Time.unscaledTime + 0.25f;
        _forceScan = Time.unscaledTime + 2f;
        Scan(held.Item1, held.Item2, held.Item3);
        _signature = Signature();
    }

    private static float _forceScan;
    private static (int, int, int, int, Profile) _signature;
    private static readonly Il2CppSystem.Collections.Generic.List<InputAction> EnabledBuffer = new();

    private static (int enabled, int entity, int card, int menu, Profile profile) Signature()
    {
        var n = 0;
        try { EnabledBuffer.Clear(); n = InputSystem.ListEnabledActions(EnabledBuffer); } catch { n = -1; } // (it appends)
        // (A build menu opening or closing switches its input map, which changes the enabled count.)
        return (n, Engine.CardEntity, Engine.Card.Count, 0, Engine.Profile);
    }

    /// <summary>Keep currently guarded actions disabled after an action map is re-enabled.</summary>
    internal static void Reapply()
    {
        foreach (var a in Off.Values)
            if (a != null && !a.WasCollected) try { if (a.enabled) a.Disable(); } catch { /* gone */ }
    }

    /// <summary>The keys whose plain-key actions are switched off now (mod chords, chorded game actions, and the
    /// game's own keys the mod rebound to a chord).</summary>
    internal static HashSet<InputKey> GuardedKeys(bool ctrl, bool shift, bool alt)
    {
        var keys = new HashSet<InputKey>();
        if (!(ctrl || shift || alt)) return keys;
        foreach (var (_, c) in GlobalHotkeys.All())
            if (c.Valid && c.Ctrl == ctrl && c.Shift == shift && c.Alt == alt) keys.Add(c.Key);
        HotkeyRunner.Part("guard: start, global chords");
        foreach (var e in Engine.Card)
            if (!e.GameOwned && !e.Blocked && e.Chord.Valid && e.Chord.Ctrl == ctrl && e.Chord.Shift == shift && e.Chord.Alt == alt) keys.Add(e.Chord.Key);
        HotkeyRunner.Part("guard: card chords");
        foreach (var c in BuildMenuKeys.ActiveChords())
            if (c.Valid && c.Ctrl == ctrl && c.Shift == shift && c.Alt == alt) keys.Add(c.Key);
        HotkeyRunner.Part("guard: build menu chords");
        // The game's own chorded actions (its Controls menu, and GameActionKeys): the game ignores modifiers on
        // its plain-key actions, so those must not also fire while the chord's modifiers are held.
        var enabled = InputSystem.ListEnabledActions();
        for (var i = 0; i < enabled.Count; i++)
        {
            var a = enabled[i];
            if (a == null || a.WasCollected || string.IsNullOrEmpty(a.name)) continue;
            var map = a.actionMap?.name ?? "";
            // Debug/editor and menu chords must not switch off gameplay keys: the debug editor has Ctrl+Y and
            // Ctrl+Z, which would block adding to a control group or undoing with Ctrl held.
            if (map.StartsWith("Debug", StringComparison.OrdinalIgnoreCase) || map == "UI" || map == "General") continue;
            try
            {
                foreach (var c in Bindings.CachedChords(a, includeMultiPart: false))
                    if (c.Valid && c.Ctrl == ctrl && c.Shift == shift && c.Alt == alt) keys.Add(c.Key);
            }
            catch { /* action collected */ }
        }
        HotkeyRunner.Part("guard: game chords");
        if (Engine.Profile?.GameActionKeys != null)
            foreach (var (_, text) in Engine.Profile.GameActionKeys)
            {
                var c = Chord.Parse(text);
                if (c.Valid && c.Ctrl == ctrl && c.Shift == shift && c.Alt == alt) keys.Add(c.Key);
            }
        if (ctrl && !shift && !alt && Buildings.SeveralGalleries)
            foreach (var e in Engine.Card)
                if (Buildings.TakesCtrl(e)) keys.Remove(e.Chord.Key);
        return keys;
    }

    /// <summary>True when this plain key is another chord's key with these modifiers held: the game's handler of
    /// the plain action must be suppressed so the chord doesn't also fire the base key.</summary>
    internal static bool Guards(Chord own, Keyboard kb)
    {
        if (kb == null) return false;
        var ctrl = kb.ctrlKey.isPressed; var shift = kb.shiftKey.isPressed; var alt = kb.altKey.isPressed;
        if (!(ctrl || shift || alt)) return false;
        if (own.Ctrl == ctrl && own.Shift == shift && own.Alt == alt) return false; // the chord itself
        return GuardedKeys(ctrl, shift, alt).Contains(own.Key);
    }

    private static bool _warm;

    /// <summary>In the menus: runs a scan's reading part once, switching nothing. The first modifier press of a battle
    /// took 10-20 ms, most of it this code being run for the first time.</summary>
    internal static void WarmUp()
    {
        if (_warm || Loca.CurrentLanguageId == null) return; // (the game is still starting)
        _warm = true;
        try
        {
            GuardedKeys(true, false, false);
            Wanted(new HashSet<InputKey> { new InputKey(Key.F24) });
            Signature();
        }
        catch (Exception e) { Plugin.Dbg($"Modifier guard: not warmed up: {e.Message}"); }
    }

    /// <summary>The plain-key actions on these keys: enabled ones, and those the guard already holds off.</summary>
    private static Dictionary<IntPtr, InputAction> Wanted(HashSet<InputKey> keys)
    {
        var want = new Dictionary<IntPtr, InputAction>();
        if (keys.Count > 0)
        {
            var enabled = InputSystem.ListEnabledActions();
            for (var i = 0; i < enabled.Count; i++)
            {
                var a = enabled[i];
                if (a == null || a.WasCollected || string.IsNullOrEmpty(a.name)) continue;
                try
                {
                    if (Bindings.CachedChords(a, includeMultiPart: true).Any(c => !c.Ctrl && !c.Shift && !c.Alt && keys.Contains(c.Key))) want[a.Pointer] = a;
                }
                catch { /* action collected */ }
            }
            foreach (var (ptr, a) in Off.ToList())
            {
                if (a == null || a.WasCollected) { Off.Remove(ptr); continue; }
                try
                {
                    if (Bindings.CachedChords(a, includeMultiPart: true).Any(c => !c.Ctrl && !c.Shift && !c.Alt && keys.Contains(c.Key)))
                        want[ptr] = a;
                }
                catch { Off.Remove(ptr); }
            }
        }
        return want;
    }

    private static void Scan(bool ctrl, bool shift, bool alt)
    {
        var keys = GuardedKeys(ctrl, shift, alt);
        HotkeyRunner.Part("guard: keys");
        var want = Wanted(keys);
        HotkeyRunner.Part("guard: want");
        foreach (var (ptr, a) in Off.ToList())
            if (!want.ContainsKey(ptr)) { Enable(a); Off.Remove(ptr); }
        List<InputAction> switched = null;
        foreach (var (ptr, a) in want)
            if (!Off.ContainsKey(ptr))
            {
                try
                {
                    a.Disable();
                    if (a.actionMap != null && !a.actionMap.enabled) Emptied.Add(a.actionMap.Pointer);
                }
                catch { continue; }
                Off[ptr] = a;
                (switched ??= new()).Add(a);
            }
        HotkeyRunner.Part("guard: switch");
        // One line for the lot, and only when it changed (a line per action cost more than the switching).
        if (switched != null && Plugin.DebugLog.Value)
        {
            var names = switched.Select(a => $"{a.actionMap?.name}/{a.name}").OrderBy(n => n).ToList();
            var line = $"Modifier guard ({string.Join("+", new[] { ctrl ? "Ctrl" : null, shift ? "Shift" : null, alt ? "Alt" : null }.Where(x => x != null))} held): " +
                       string.Join(", ", names.Select(n => n + " off")) + ".";
            if (line != _lastLine) { _lastLine = line; Plugin.L.LogInfo(line); }
        }
        HotkeyRunner.Part("guard: log");
    }

    private static string _lastLine;

    /// <summary>Everything back on (modifiers released, editor opened, battle over, unload).</summary>
    public static void Release()
    {
        foreach (var a in Off.Values) Enable(a);
        Off.Clear();
        Emptied.Clear();
        _held = default;
        _lastLine = null;
    }

    private static void Enable(InputAction a)
    {
        if (a == null || a.WasCollected) return;
        try
        {
            // A global the card shadows stays off (Engine.ApplyShadowing owns it).
            if (Engine.IsShadowed(a.name) || Engine.IsShadowed($"{a.actionMap?.name}/{a.name}")) return;
            // The game switched the whole map off meanwhile (a menu closed): leave it off. Not a map that reads as
            // off only because the guard took its last action (in battle: the menus have no use for it).
            if (a.actionMap != null && !a.actionMap.enabled &&
                (!Emptied.Contains(a.actionMap.Pointer) || KingArt.BattleLib.Battle.Instance == null)) return;
            a.Enable();
        }
        catch { /* gone */ }
    }
}
