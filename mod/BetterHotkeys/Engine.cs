// The hotkey engine: resolves the key of every HUD button of the main selection and dispatches key presses.
//
// Priority when several things want the same key while a unit is selected (strongest first):
//   1. unit override      (Units[unit][ability].Key)
//   2. ability override   (Abilities[ability].Key, every unit)
//   3. global game hotkey (Gameplay / UI / Camera maps, plus this mod's own global keys)
//   4. generic slot       (GenericUnitLayout, else the game's own key for that slot)
//
// Who fires a button (v0.7): a button whose key is still the game's own key for its slot is left to the game
// ("game-owned"): the game's own input action calls it exactly as without the mod. The engine only calls the
// buttons it re-keyed (overrides, generic layout), and handles the auto-cast toggle modifier. This way the mod
// can never swallow a key press the game would have handled (see the retreat investigation in README).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KingArt.BattleLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BetterHotkeys;

public class CardEntry
{
    public IHudButton Button;
    public string Slot;          // e.g. Order_Slot_3, Wargear_Slot_1
    public string Map;           // the game input action map: InGameCommands, InGameCommandsWargear...
    public int SlotIndex;
    public string OrderId;       // ability or order identifier
    public Chord Chord;
    public Tier Tier;
    public bool Blocked;         // loses its key to a stronger binding
    public bool GameOwned;       // the key is the game's own key for the slot: the game fires the button
    public bool FromProfile;     // key was explicitly set in profile.json (unit/ability override or GenericUnitLayout)
    public bool Passive;         // a weapon or empty upgrade slot: the HUD shows no key and it never fires
    public bool Shared;          // takes its key from a global hotkey silently while on the card
    public bool QuickCast;
    public SeveralUnitsMode Several;
    public bool HadAbility;
}

public static class Engine
{
    public static Profile Profile;
    /// <summary>True while the mod itself calls a button's hotkey handler.</summary>
    public static bool Dispatching;
    public static readonly List<CardEntry> Card = new();
    public static string CardUnit;
    public static int CardEntity = -1;
    private static int _cardButtonCount;
    private static readonly Dictionary<IntPtr, CardEntry> ManagedButtons = new();
    private static readonly HashSet<string> ShadowedGlobals = new();
    private static readonly HashSet<string> Reported = new();
    private static CardEntry _held;
    private static InputKey _heldKey;
    private static float _heldSince, _nextRepeat;
    private static readonly Dictionary<InputKey, List<IHudButton>> HeldModButtons = new();

    private static DateTime _profileTime;

    /// <summary>Raised after profile.json was (re)loaded.</summary>
    public static event Action ProfileChanged;

    public static void Init()
    {
        Profile = Profile.Load();
        _profileTime = File.GetLastWriteTimeUtc(Profile.FilePath);
        ResetConflictReport();
    }

    private static void ResetConflictReport()
    {
        Reported.Clear();
        try
        {
            File.WriteAllText(ConflictsPath, $"Better Hotkeys conflict report ({DateTime.Now:yyyy-MM-dd HH:mm})\n" +
                "Priority: unit override > ability override > global game hotkey > generic slot.\n\n");
        }
        catch { /* best-effort */ }
    }

    private static void AfterProfileReload()
    {
        ResetConflictReport();
        GameState.ResetAutoCastAttempts();
        if (Profile.UnfairOff)
        {
            QuickCast.Disarm();
            BuildingsBar.ResetBattle();
            GalleryPicks.ResetBattle();
        }
        if (Profile.Disabled)
        {
            ModifierGuard.Release();
            HudBadges.RestoreAll();
            foreach (var name in ShadowedGlobals)
                if (Bindings.GlobalActions.TryGetValue(name, out var a)) try { a.Enable(); } catch { /* action gone */ }
            ShadowedGlobals.Clear();
            Card.Clear();
            ManagedButtons.Clear();
            CardUnit = null;
            _held = null;
            HeldModButtons.Clear();
        }
        ForceRebuild();
        BuildMenuKeys.RefreshBadges();
    }

    /// <summary>Ranked state flipped (entered/left Multiplayer -> Ranked tab or ranked match).</summary>
    internal static void OnRankedStateChanged()
    {
        GameState.ResetAutoCastAttempts();
        if (Profile.UnfairOff)
        {
            QuickCast.Disarm();
            BuildingsBar.ResetBattle();
            GalleryPicks.ResetBattle();
        }
        ForceRebuild();
        GameActions.Invalidate();
        Editor.RefreshOnModeChange();
    }

    /// <summary>Reload profile.json when it changed on disk, then rebuild the current card.</summary>
    public static bool ReloadIfChanged()
    {
        DateTime t;
        try { t = File.GetLastWriteTimeUtc(Profile.FilePath); } catch { return false; }
        if (t == _profileTime) return false;
        _profileTime = t;
        Profile = Profile.Load();
        AfterProfileReload();
        Plugin.L.LogInfo("profile.json changed: reloaded.");
        try { ProfileChanged?.Invoke(); } catch (Exception e) { Plugin.L.LogError(e); }
        return true;
    }

    /// <summary>Test harness only: read and write the profile in another folder (null: the player's), now.</summary>
    public static void UseDir(string dir)
    {
        if (Profile.DirOverride == dir) return;
        if (dir != null) Directory.CreateDirectory(dir);
        Profile.DirOverride = dir;
        CardCache.Forget(); // the other folder has its own cards.json
        Profile = Profile.Load();
        try { _profileTime = File.GetLastWriteTimeUtc(Profile.FilePath); } catch { _profileTime = DateTime.MinValue; }
        AfterProfileReload();
        Plugin.L.LogInfo($"Profile folder: {Profile.Dir}{(dir == null ? " (the player's)" : " (tests)")}.");
        try { ProfileChanged?.Invoke(); } catch (Exception e) { Plugin.L.LogError(e); }
    }

    /// <summary>Save a profile edited in game and apply it at once.</summary>
    public static void SaveAndApply(Profile p)
    {
        p.Save();
        _profileTime = DateTime.MinValue; // make ReloadIfChanged pick it up now
        ReloadIfChanged();
    }

    /// <summary>Save the live profile without reloading it (state the mod keeps for the player, e.g. auto groups).</summary>
    public static void SaveLive()
    {
        try
        {
            Profile.Save();
            _profileTime = File.GetLastWriteTimeUtc(Profile.FilePath);
        }
        catch (Exception e) { Plugin.L.LogError($"Could not save profile.json: {e.Message}"); }
    }

    public static void ForceRebuild() => CardEntity = -1 - 1000; // differs from any entity and from "none"

    public static string ConflictsPath => Path.Combine(Profile.Dir, "conflicts.txt");

    /// <summary>A card button that wins over global keys (override or Shared) has this chord right now.</summary>
    public static bool CardTakes(Chord c)
    {
        foreach (var e in Card)
        {
            if (e.Passive || e.Blocked) continue;
            if ((e.Tier < Tier.Global || e.Shared) && e.Chord.Equals(c)) return true;
            // Ctrl + a production key sets the unit in every selected gallery.
            if (c.Ctrl && !c.Shift && !c.Alt && e.Chord.Equals(new Chord(c.Key)) && Buildings.TakesCtrl(e)) return true;
        }
        return false;
    }

    /// <summary>A global game action the engine switched off because a card button took its key.</summary>
    public static bool IsShadowed(string action) => ShadowedGlobals.Contains(action);

    public static bool IsManaged(IntPtr vm) => ManagedButtons.ContainsKey(vm);

    public static void Report(string msg)
    {
        if (!Reported.Add(msg)) return;
        Plugin.L.LogWarning(msg);
        try { File.AppendAllText(ConflictsPath, msg + "\n"); } catch { /* best-effort */ }
    }

    // ---------- card ----------

    /// <summary>Rebuild the card when the main selection or its set of buttons changes.</summary>
    private static bool _cardFilling;
    /// <summary>A card whose buttons the game is still filling ("-" ids) is rebuilt until then, for at most this
    /// long: some buttons keep the placeholder for good (an HQ, a whole army selected), and rebuilding 4 times a
    /// second for ever cost up to 14 ms a time. A button filled later changes its order id: CardChanged sees it.</summary>
    private static float _fillingUntil;

    public static void RefreshCard()
    {
        var sel = GameState.Selection;
        if (sel == null) return;
        var buttons = GameState.Buttons;
        int entity = -1;
        for (var i = buttons.Count - 1; i >= 0; i--)
        {
            var b = buttons[i];
            if (!b.Alive) continue;
            if (sel.IsMainSelection(b.EntityId)) { entity = b.EntityId; break; }
        }
        var count = entity < 0 ? 0 : buttons.Count(b => b.Alive && b.EntityId == entity);
        HotkeyRunner.Part("card: main unit");
        var sameCard = entity == CardEntity && count == _cardButtonCount;
        if (!sameCard) _fillingUntil = Time.unscaledTime + 1.5f;
        var same = sameCard && !(_cardFilling && Time.unscaledTime < _fillingUntil) && !CardChanged();
        HotkeyRunner.Part("card: changed?");
        if (same) return;
        CardEntity = entity;
        _cardButtonCount = count;
        Build(entity);
        HotkeyRunner.Part("card: build");
    }

    /// <summary>True when a button on the current card changed its order id or gained an ability (e.g. an upgrade
    /// finished installing and turned an upgrade slot into its granted ability).</summary>
    private static bool CardChanged()
    {
        foreach (var e in Card)
        {
            if (!e.Button.Alive) return true;
            // The HUD makes a building's upgrade buttons anew, one for one: the new ones have no badge of the mod yet.
            if (e.Button.Kind == "structure-upgrade" && !GameState.Buttons.Any(b => b.Ptr == e.Button.Ptr)) return true;
            if (!string.Equals(e.Button.OrderId, e.OrderId, StringComparison.OrdinalIgnoreCase)) return true;
            if (!e.HadAbility && e.Button.Ability != null) return true;
        }
        return false;
    }

    private static void Build(int entity)
    {
        Card.Clear();
        ManagedButtons.Clear();
        CardUnit = null;
        _cardFilling = false;
        if (entity < 0) { ApplyShadowing(); return; }
        Bindings.Refresh();

        // Latest button per input action for this entity.
        var bySlot = new Dictionary<string, IHudButton>();
        var buttons = GameState.Buttons;
        for (var i = buttons.Count - 1; i >= 0; i--)
        {
            var b = buttons[i];
            if (!b.Alive || b.EntityId != entity) continue;
            var slot = SlotName(b.InputAction);
            if (slot != null && !bySlot.ContainsKey(slot)) bySlot[slot] = b;
        }
        if (bySlot.Count == 0) { ApplyShadowing(); return; }
        CardUnit = GameState.EntityIdentifier(entity);

        foreach (var (slot, b) in bySlot)
        {
            var orderId = b.OrderId;
            var e = new CardEntry
            {
                Button = b, Slot = slot, Map = b.Map, SlotIndex = SlotIndex(slot), OrderId = orderId,
                // A weapon or an empty upgrade slot has a slot action but no action of its own: the HUD hides its
                // key and it must not suppress another button's key in the same map.
                Passive = (b.Ability == null && (b.Kind == "wargear" || b.Kind == "upgrade-ability" || orderId == slot)) || UnitCatalog.IsPassive(orderId),
            };
            var gameChord = Bindings.SlotChord(slot);
            var (text, tier) = Profile.ExplicitKey(CardUnit, orderId);
            if (text != null) { e.Chord = Chord.Parse(text); e.Tier = tier; e.FromProfile = true; }
            else
            {
                e.Tier = Tier.Slot;
                if (Profile.GenericUnitLayout.TryGetValue(slot, out var g) && !string.IsNullOrWhiteSpace(g))
                {
                    e.Chord = Chord.Parse(g);
                    e.FromProfile = true;
                }
                else e.Chord = gameChord;
            }
            e.GameOwned = e.Chord.Valid && e.Chord.Equals(gameChord) && b.GameHasKey;
            e.Shared = e.Chord.Valid && Profile.SharedFor(CardUnit, orderId, e.Chord);
            if (b.Ability != null)
            {
                e.HadAbility = true;
                e.QuickCast = Profile.QuickCastFor(CardUnit, orderId);
                e.Several = Profile.SeveralUnitsFor(CardUnit, orderId);
                GameState.ApplyAutoCastDefault(entity, b.Ability, b.IsAutoExecuting);
                foreach (var otherId in MultiCast.Selected())
                {
                    if (otherId == entity) continue;
                    var uid = GameState.EntityIdentifier(otherId);
                    if (uid == null) continue;
                    if (!string.Equals(uid, CardUnit, StringComparison.OrdinalIgnoreCase))
                    {
                        var cu = UnitCatalog.Get(uid);
                        if (cu == null || !cu.Buttons.Any(cb => string.Equals(cb.OrderId, b.Ability.Identifier, StringComparison.OrdinalIgnoreCase)))
                            continue;
                    }
                    GameState.ApplyAutoCastDefault(otherId, b.Ability, GameState.IsAutoExecuting(otherId, b.Ability));
                }
            }
            else if (string.Equals(orderId, "abi_attack_move", StringComparison.OrdinalIgnoreCase))
            {
                e.QuickCast = !Profile.UnfairOff && Profile.QuickAttackMove;
            }
            Card.Add(e);
            ManagedButtons[b.Ptr] = e;
        }
        Card.Sort((a, c) => a.Tier != c.Tier ? a.Tier.CompareTo(c.Tier) : a.SlotIndex.CompareTo(c.SlotIndex));
        // A card the game is still filling: keys apply now, but it is read again (not cached, not compared yet).
        _cardFilling = Card.Any(c => { try { return c.Button.Filling; } catch { return false; } });
        // A building under construction (or going up a tier) shows Cancel in place of its own buttons: not its card.
        var ownCard = !_cardFilling && !Card.Any(c => CardCache.IsCancel(c.OrderId));
        if (ownCard) CompareWithEditor();
        CheckConflicts();
        ApplyShadowing();
        ShowBadges();
        if (ownCard) CardCache.Remember(CardUnit, entity, Card);
        if (Plugin.DebugLog.Value)
        {
            Plugin.Dbg($"Card for {CardUnit} (#{entity}): " + string.Join(", ",
                Card.Select(c => $"{c.Slot}={c.OrderId}:{c.Chord}{(c.Tier < Tier.Slot ? "*" : "")}{(c.GameOwned ? "(game)" : "")}" +
                                 $"{(c.Shared ? "(shared)" : "")}{(c.QuickCast ? "(quick)" : "")}{(c.Several != SeveralUnitsMode.Default ? $"({c.Several})" : "")}" +
                                 $"{(c.Blocked ? "(blocked)" : "")}")));
            UpgradePlans.LogOptions(entity, CardUnit);
        }
    }

    /// <summary>The HUD's key badges show the key each button really has: the mod's where it is not the game's,
    /// none where the key does nothing for this button.</summary>
    private static void ShowBadges()
    {
        foreach (var e in Card)
        {
            try
            {
                if (e.Passive) { HudBadges.Restore(e.Button.View); continue; }
                var chord = e.Blocked ? default : e.Chord;
                // The game's own badge is not always the slot action's key (a wargear ability can show the
                // game's ability key while the action is Order_Slot_n). Compare the badge itself, not just
                // whether the slot action is the game's, so the displayed key is always the engine's key.
                // A command-card button the game shows without a badge (a reinforcement order it hides a key
                // for) keeps its hidden badge; only wargear buttons force their key visible.
                if (e.GameOwned && e.Button.Kind is not ("wargear" or "upgrade-ability" or "upgrade-menu") && !HudBadges.Visible(e.Button.View))
                    continue;
                if (HudBadges.Shows(e.Button.View, chord)) continue;
                HudBadges.Set(e.Button.View, chord);
            }
            catch (Exception ex) { Plugin.Dbg($"Badge {e.Slot}: {ex.Message}"); }
        }
    }

    private static readonly HashSet<string> CardChecked = new();

    /// <summary>Guard: the editor draws each unit's card from the game's data, without a battle. When the game's HUD
    /// builds the card of a unit, compare the two slot by slot (once per unit and battle) and warn when they differ,
    /// so a test (or a player's log) catches an editor card that would show wrong keys. An ability of an upgrade
    /// bought in this battle may sit elsewhere (it takes the next free slot, in buying order): not compared.</summary>
    private static void CompareWithEditor()
    {
        try
        {
            if (CardUnit == null || !CardChecked.Add(CardUnit)) return;
            var cu = UnitCatalog.Get(CardUnit);
            if (cu == null) return;
            // Production: the HUD's slot N holds the unit the editor shows in slot N (the Character slot: any character).
            var prodDiffs = new List<string>();
            foreach (var e in Card.Where(c => CardCache.IsProduction(c.Slot)))
            {
                var n = int.TryParse(e.Slot.Substring(e.Slot.LastIndexOf('_') + 1), out var v) ? v : -1; // Structure_Slot_N
                var ed = n >= 0 && n < cu.Production.Count ? cu.Production[n] : null;
                if (ed == null || !ed.AllIds.Contains(e.OrderId, StringComparer.OrdinalIgnoreCase))
                    prodDiffs.Add($"{e.Slot} game {e.OrderId}, editor {(ed == null ? "none" : string.Join("/", ed.AllIds))}");
            }
            if (Card.Any(c => CardCache.IsProduction(c.Slot)))
            {
                if (prodDiffs.Count > 0) Plugin.L.LogWarning($"Editor production differs from the game's HUD for {CardUnit}: {string.Join("; ", prodDiffs)}.");
                else Plugin.Dbg($"Editor production matches the game's HUD for {CardUnit}.");
            }
            // A later tier of a building listed once (Tomb Citadel III): its card differs from the first tier's.
            if (cu.IsBuilding && !string.Equals(cu.Id, CardUnit, StringComparison.OrdinalIgnoreCase)) return;
            var data = cu.Buttons.Where(b => b.Slot.Contains("Order_Slot")).GroupBy(b => b.Slot).ToDictionary(g => g.Key, g => g.First());
            var later = cu.Buttons.Where(b => b.Unbought).Select(b => b.OrderId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var diffs = new List<string>();
            foreach (var e in Card.Where(c => c.Slot.Contains("Order_Slot")))
            {
                var live = e.OrderId == e.Slot ? null : e.OrderId; // an empty slot shows its own name
                data.TryGetValue(e.Slot, out var d);
                var predicted = d == null || d.Unbought || d.OrderId == d.Slot ? null : d.OrderId;
                if (string.Equals(live, predicted, StringComparison.OrdinalIgnoreCase)) continue;
                if (live != null && (later.Contains(live) || cu.OnlyOnceBought(live))) continue;
                diffs.Add($"{e.Slot} game {live ?? "empty"}, editor {predicted ?? "empty"}");
            }
            foreach (var (slot, d) in data)
                if (!d.Unbought && d.OrderId != d.Slot && Card.All(c => c.Slot != slot)) diffs.Add($"{slot} game none, editor {d.OrderId}");
            if (diffs.Count > 0) Plugin.L.LogWarning($"Editor card differs from the game's HUD for {CardUnit}: {string.Join("; ", diffs)}.");
            else Plugin.Dbg($"Editor card matches the game's HUD for {CardUnit}.");
        }
        catch (Exception ex) { Plugin.Dbg($"Card check: {ex.Message}"); }
    }

    private static void CheckConflicts()
    {
        var modifier = Profile.UnfairOff ? default : Modifier.Parse(Profile.AutoCastToggleModifier);
        // The action maps are separate: the same key in InGameCommands and InGameCommandsWargear is vanilla.
        var taken = new Dictionary<(string Map, Chord Chord), CardEntry>();
        foreach (var e in Card) // strongest first
        {
            if (e.Passive || !e.Chord.Valid) continue;
            if (taken.TryGetValue((e.Map, e.Chord), out var winner))
            {
                if (e.Button is StructureUpgradeButton su && su.IsPowerNodeUpgrade &&
                    winner.Button is StructureUpgradeButton wu && wu.IsPowerNodeUpgrade)
                {
                    // Power Node generator slots on the same key: fire one after another (first free), as the
                    // base game does. The mod owns the whole group so a single press never fires both the
                    // game's first place and the mod's later places.
                    winner.GameOwned = false;
                    e.GameOwned = false;
                    continue;
                }
                e.Blocked = true;
                Report($"[{CardUnit}] {e.OrderId} ({e.Map}/{e.Slot}, {e.Tier}) and {winner.OrderId} ({winner.Map}/{winner.Slot}, {winner.Tier}) " +
                       $"both use {e.Chord}: {winner.OrderId} wins, {e.OrderId} has no working key.");
                continue;
            }
            var gameGlobals = Bindings.GlobalByChord.TryGetValue(e.Chord, out var gl) ? gl : null;
            var modGlobals = GlobalHotkeys.On(e.Chord).Select(GlobalHotkeys.Label).ToList();
            if ((gameGlobals != null && gameGlobals.Count > 0) || modGlobals.Count > 0)
            {
                if (e.Shared)
                {
                    // Accepted silently: the button takes the key while it is on the card.
                }
                else if (e.GameOwned && e.Button.Kind == "structure-upgrade" && modGlobals.Count > 0 && GlobalHotkeys.On(e.Chord).All(GlobalHotkeys.IsPlanKey))
                {
                    // One key to buy upgrades: the plan's key also buys the building's own next upgrade.
                }
                else if (modGlobals.Count > 0 && e.Tier == Tier.Slot)
                {
                    e.Blocked = true;
                    Report($"[{CardUnit}] {e.OrderId} ({e.Slot}) uses {e.Chord}, also bound to global {string.Join(", ", modGlobals)}: " +
                           $"the global hotkey wins, {e.OrderId} has no working key. Give it an override, or mark the key Shared.");
                    continue;
                }
                else if (e.FromProfile)
                {
                    var all = new List<string>();
                    if (gameGlobals != null) all.AddRange(gameGlobals);
                    all.AddRange(modGlobals);
                    Report($"[{CardUnit}] {e.OrderId} override {e.Chord} shadows global {string.Join(", ", all)} while this unit is selected " +
                           "(mark it Shared to silence this).");
                }
            }
            if (modifier.Valid && CanToggle(e) && modifier.In(e.Chord))
                Report($"[{CardUnit}] {e.OrderId} uses {e.Chord}, which includes the auto-cast toggle modifier ({Profile.AutoCastToggleModifier}): " +
                       "its auto-cast can't be toggled from the keyboard.");
            taken[(e.Map, e.Chord)] = e;
        }
    }

    /// <summary>Switch off global actions that a profile key (unit/ability override, generic layout, or shared key) takes over while this card is shown.</summary>
    private static void ApplyShadowing()
    {
        var want = new HashSet<string>();
        foreach (var e in Card)
            if (!e.Passive && !e.Blocked && (e.FromProfile || e.Shared) && Bindings.GlobalByChord.TryGetValue(e.Chord, out var g))
                foreach (var name in g) want.Add(name);
        foreach (var name in ShadowedGlobals.Where(n => !want.Contains(n)).ToList())
        {
            if (Bindings.GlobalActions.TryGetValue(name, out var a)) try { a.Enable(); } catch { /* gone */ }
            ShadowedGlobals.Remove(name);
        }
        foreach (var name in want.Where(n => !ShadowedGlobals.Contains(n)))
        {
            if (!Bindings.GlobalActions.TryGetValue(name, out var a)) continue;
            a.Disable();
            ShadowedGlobals.Add(name);
            Plugin.Dbg($"Global {name} off while {CardUnit} is selected (its key is taken by a card button).");
        }
    }

    /// <summary>Re-disable global actions currently shadowed by the card after an action map is re-enabled.</summary>
    internal static void ReapplyShadowing()
    {
        foreach (var name in ShadowedGlobals)
            if (Bindings.GlobalActions.TryGetValue(name, out var a) && a != null && !a.WasCollected)
                try { if (a.enabled) a.Disable(); } catch { /* gone */ }
    }

    public static void ResetBattle()
    {
        ModifierGuard.Release();
        BuildMenuCheck.ResetBattle();
        BuildMenuKeys.ResetBattle();
        HudBadges.ResetBattle();
        foreach (var name in ShadowedGlobals)
            if (Bindings.GlobalActions.TryGetValue(name, out var a)) try { a.Enable(); } catch { /* action gone */ }
        ShadowedGlobals.Clear();
        Card.Clear();
        ManagedButtons.Clear();
        CardChecked.Clear();
        CardEntity = -1;
        _cardButtonCount = 0;
        _held = null;
        HeldModButtons.Clear();
    }

    // ---------- the game's own hotkey handler of a card button ----------

    /// <summary>
    /// Called from the game's OnHotKeyPressed of a managed button. Returns true to let the game's handler run.
    /// Game-owned buttons run (and quick-cast / hold-repeat are noted); re-keyed and blocked ones are suppressed
    /// because the engine fires them on their new key; while the auto-cast toggle modifier is held, buttons
    /// that can auto-cast are suppressed because the engine toggles them instead.
    /// </summary>
    public static bool GameHotkey(IntPtr vm, bool down)
    {
        if (!ManagedButtons.TryGetValue(vm, out var e)) return true;
        if (!e.GameOwned || e.Blocked)
        {
            if (down) Plugin.Dbg($"Game key for {e.OrderId} ({e.Slot}) ignored: {(e.Blocked ? "blocked" : $"re-keyed to {e.Chord}")}.");
            return false;
        }
        var kb = Keyboard.current;
        if (!Profile.UnfairOff && kb != null && Modifier.Parse(Profile.AutoCastToggleModifier).Held(kb) && CanToggle(e)) return false;
        if (kb != null && ModifierGuard.Guards(e.Chord, kb))
        {
            if (down) Plugin.Dbg($"Game key for {e.OrderId} ({e.Slot}) ignored: {e.Chord} is another chord's key while its modifiers are held.");
            return false;
        }
        if (down)
        {
            Plugin.Dbg($"Game key -> {e.OrderId} ({e.Slot}) on {CardUnit} (game-owned).");
            Pressed(e);
        }
        return true;
    }

    // ---------- key handling ----------

    /// <summary>Every frame, before OnKeys: let go of the keys that are up, repeat the one held (not while typing).</summary>
    public static void ReleaseKeys(bool typing)
    {
        // Release every mod-dispatched key that is no longer held (independent of _held so overlapping keys
        // never drop a release).
        if (HeldModButtons.Count > 0)
        {
            List<InputKey> released = null;
            foreach (var kv in HeldModButtons)
                if (!kv.Key.IsPressed) (released ??= new()).Add(kv.Key);
            if (released != null)
                foreach (var k in released)
                {
                    var btns = HeldModButtons[k];
                    HeldModButtons.Remove(k);
                    foreach (var btn in btns) Call(btn, false);
                }
        }
        if (_held != null && (typing || !_heldKey.IsPressed)) _held = null;
        else if (_held != null) RepeatHeld();
    }

    public static void OnKeys(Keyboard kb)
    {
        bool ctrl = kb.ctrlKey.isPressed, shift = kb.shiftKey.isPressed, alt = kb.altKey.isPressed;
        var mod = Profile.UnfairOff ? default : Modifier.Parse(Profile.AutoCastToggleModifier);
        var queueMod = QueueModifier();
        bool modHeld = mod.Valid && mod.Held(kb);

        HashSet<Chord> firedStructureUpgrades = null;
        foreach (var e in Card)
        {
            if (e.Passive || e.Blocked || !e.Chord.Valid || !e.Chord.Key.WasPressedThisFrame) continue;
            var c = e.Chord;
            // The toggle modifier held on top of the chord means "toggle auto-cast" instead of "use".
            var toggle = modHeld && !mod.In(c) && CanToggle(e);
            bool ec = ctrl, es = shift, ea = alt;
            if (toggle) Strip(mod, ref ec, ref es, ref ea);
            // A chord without the queue modifier still fires with it held: the game reads it as "queue this order".
            if (!queueMod.In(c)) Strip(queueMod, ref ec, ref es, ref ea);
            if (ec && !c.Ctrl && Buildings.TakesCtrl(e)) ec = false;
            if (c.Ctrl != ec || c.Alt != ea || c.Shift != es) continue;
            if (toggle) { ToggleAutoCast(e); return; }
            if (e.GameOwned) continue; // the game's own input action fires it (see GameHotkey)
            if (e.Button is StructureUpgradeButton sb && sb.IsPowerNodeUpgrade)
            {
                if (firedStructureUpgrades != null && firedStructureUpgrades.Contains(c)) continue;
                (firedStructureUpgrades ??= new()).Add(c);
                // When several Power Node generator slots share one key, fire the first free one (never cancel an
                // already-upgrading slot on a repeat press), matching the base game's single-key queueing.
                var group = Card.Where(x => !x.Passive && !x.Blocked && !x.GameOwned &&
                                 x.Button is StructureUpgradeButton u && u.IsPowerNodeUpgrade && x.Chord.Equals(c))
                    .OrderBy(x => x.SlotIndex).ToList();
                var shared = group.Count > 1;
                foreach (var u in group)
                {
                    var btn = (StructureUpgradeButton)u.Button;
                    if (shared && !btn.CanBuy) continue;
                    if (!CallHandled(btn, true)) continue;
                    Plugin.Dbg($"Key {c} -> {u.OrderId} ({u.Button.Kind}) on {CardUnit}");
                    if (!HeldModButtons.TryGetValue(c.Key, out var h)) HeldModButtons[c.Key] = h = new List<IHudButton>();
                    if (!h.Contains(u.Button)) h.Add(u.Button);
                    Pressed(u);
                    break;
                }
                continue;
            }
            Plugin.Dbg($"Key {c} -> {e.OrderId} ({e.Button.Kind}) on {CardUnit}");
            if (!HeldModButtons.TryGetValue(c.Key, out var held)) HeldModButtons[c.Key] = held = new List<IHudButton>();
            if (!held.Contains(e.Button)) held.Add(e.Button);
            Pressed(e);
            Call(e.Button, true);
            // Keep scanning: the same chord in another action map is a different button and may fire too.
        }
    }

    internal static void Strip(Modifier m, ref bool ctrl, ref bool shift, ref bool alt)
    {
        if (m.Name == "ctrl") ctrl = false;
        else if (m.Name == "shift") shift = false;
        else if (m.Name == "alt") alt = false;
    }

    /// <summary>The queue modifier setting (Shift when unset).</summary>
    internal static Modifier QueueModifier() =>
        Modifier.Parse(string.IsNullOrWhiteSpace(Profile.QueueModifier) ? "Shift" : Profile.QueueModifier);

    /// <summary>Pressed this frame with exactly its modifiers, or with the queue modifier held on top: the game
    /// reads that as "queue this order" (a chord that has the queue modifier itself needs exactly it).</summary>
    internal static bool PressedOrQueued(Chord c, Keyboard kb)
    {
        if (!c.Valid || kb == null || !c.Key.WasPressedThisFrame) return false;
        bool ctrl = kb.ctrlKey.isPressed, shift = kb.shiftKey.isPressed, alt = kb.altKey.isPressed;
        var queue = QueueModifier();
        if (!queue.In(c)) Strip(queue, ref ctrl, ref shift, ref alt);
        return c.Ctrl == ctrl && c.Shift == shift && c.Alt == alt;
    }

    private static bool CanToggle(CardEntry e) => e.Button.Ability != null && e.Button.Ability.CanAutoExecute;

    /// <summary>A key press fired this entry (from the engine or the game): note it for quick-cast and hold-repeat.</summary>
    private static void Pressed(CardEntry e)
    {
        _held = e; _heldKey = e.Chord.Key;
        _heldSince = Time.unscaledTime;
        _nextRepeat = _heldSince + Math.Max(0.15f, Profile.SingleCastRepeatSeconds);
        if (e.QuickCast && (e.Button.Ability != null || string.Equals(e.OrderId, "abi_attack_move", StringComparison.OrdinalIgnoreCase)))
            QuickCast.Arm(e.OrderId, CardUnit);
    }

    /// <summary>Single-cast: holding the key keeps casting with the next squad.</summary>
    private static void RepeatHeld()
    {
        var e = _held;
        var interval = Profile.SingleCastRepeatSeconds;
        if (interval <= 0 || e.Several is not (SeveralUnitsMode.Single or SeveralUnitsMode.Closest) || e.Button.Ability == null || !e.Button.Alive) return;
        if (e.Button is UnitSkillButton u && u.Vm.IsHoldToExecute) return;
        // A targeted ability without quick-cast waits for a click: repeating the press would only re-open targeting.
        if (!e.QuickCast && QuickCast.TargetingSince(_heldSince)) return;
        if (Time.unscaledTime < _nextRepeat) return;
        _nextRepeat = Time.unscaledTime + Math.Max(0.15f, interval);
        Plugin.Dbg($"Single-cast repeat: {e.OrderId} (key held).");
        Call(e.Button, false);
        if (e.QuickCast) QuickCast.Arm(e.OrderId, CardUnit);
        Call(e.Button, true);
    }

    private static void Call(IHudButton b, bool down)
    {
        if (b == null || !b.Alive) return;
        Dispatching = true;
        try { b.Hotkey(down); }
        catch (Exception ex) { Plugin.L.LogError(ex); }
        finally { Dispatching = false; }
    }

    private static bool CallHandled(StructureUpgradeButton b, bool down)
    {
        if (b == null || !b.Alive) return false;
        Dispatching = true;
        try { return b.TryHotkey(down); }
        catch (Exception ex) { Plugin.L.LogError(ex); return false; }
        finally { Dispatching = false; }
    }

    private static void ToggleAutoCast(CardEntry e)
    {
        var ability = e.Button.Ability;
        var sel = GameState.Selection;
        var battle = Battle.Instance;
        if (ability == null || sel == null || battle == null) return;
        var turnOn = !e.Button.IsAutoExecuting;
        var done = new HashSet<int>();
        // Every selected squad that has this ability: tracked HUD buttons first, plus any other selected squad
        // of the same unit type (or whose catalog entry has this ability) that was never main-selected yet.
        var buttons = GameState.Buttons;
        for (var i = buttons.Count - 1; i >= 0; i--)
        {
            var b = buttons[i];
            if (!b.Alive || done.Contains(b.EntityId) || !sel.IsSelected(b.EntityId)) continue;
            if (b.Ability?.Identifier != ability.Identifier) continue;
            battle.RequestToggleAutoAbility(turnOn, ability.Type, ability.Identifier, b.EntityId, false);
            GameState.AutoCastHandled.Add($"{b.EntityId}:{ability.Identifier}");
            done.Add(b.EntityId);
        }
        foreach (var id in MultiCast.Selected())
        {
            if (done.Contains(id)) continue;
            var uid = GameState.EntityIdentifier(id);
            if (uid == null) continue;
            var same = string.Equals(uid, CardUnit, StringComparison.OrdinalIgnoreCase);
            if (!same)
            {
                var cu = UnitCatalog.Get(uid);
                if (cu == null || !cu.Buttons.Any(b => string.Equals(b.OrderId, ability.Identifier, StringComparison.OrdinalIgnoreCase)))
                    continue;
            }
            battle.RequestToggleAutoAbility(turnOn, ability.Type, ability.Identifier, id, false);
            GameState.AutoCastHandled.Add($"{id}:{ability.Identifier}");
            done.Add(id);
        }
        Plugin.Dbg($"Auto-cast {(turnOn ? "ON" : "OFF")}: {ability.Identifier} on {done.Count} squad(s).");
    }

    // ---------- helpers ----------

    public static string SlotName(string inputAction)
    {
        if (string.IsNullOrEmpty(inputAction)) return null;
        var i = inputAction.LastIndexOf('/');
        return i >= 0 ? inputAction.Substring(i + 1) : inputAction;
    }

    /// <summary>Card slots first, then wargear, then anything else.</summary>
    private static int SlotIndex(string slot)
    {
        var i = slot.LastIndexOf('_');
        var n = i >= 0 && int.TryParse(slot.Substring(i + 1), out var v) ? v : 99;
        if (slot.StartsWith("Order_Slot")) return n;
        if (slot.StartsWith("Wargear_Slot")) return 100 + n;
        return 200 + n;
    }
}
