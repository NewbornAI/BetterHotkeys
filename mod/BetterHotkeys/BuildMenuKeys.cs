// A key for one item of a faction's build menu (Gauss Pylon on F, wherever it sits). The game gives build menu
// items the slot keys only (Building_Slot_N, the same for every faction). The mod watches the menu's items (the game
// fills one per slot when the menu opens), fires an item's own hotkey handler on its own key (what its slot key
// does), and holds the slot key back for that item. Keys are stored per faction menu: Units["buildmenu:Necron"].
using System;
using System.Collections.Generic;
using System.Linq;
using KingArt.BattleLib.Entities;
using KingArt.UI.DataBindingItems.InGameHud.Construction;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BetterHotkeys;

public static class BuildMenuKeys
{
    public const string Prefix = "buildmenu:";
    private static readonly Dictionary<IntPtr, ConstructionItemViewModel> Items = new();
    private static readonly Dictionary<IntPtr, Chord> CachedChords = new();
    private static readonly List<IntPtr> Dead = new();
    private static Profile _cacheProfile;
    private static string _faction;
    private static IntPtr _itemLayer; // the input layer of the item seen last

    public static void Track(ConstructionItemViewModel vm)
    {
        if (vm == null) return;
        DropReplaced(vm);
        if (Items.TryAdd(vm.Pointer, vm)) Plugin.Dbg($"Build menu item seen: {vm.Identifier ?? vm._identifier} ({vm._inputAction}).");
        else Items[vm.Pointer] = vm;
        CachedChords.Remove(vm.Pointer);
        var own = CachedKeyOf(vm.Pointer, vm);
        if (own.Valid) HudBadges.Set(vm, own); else HudBadges.Restore(vm);
    }

    /// <summary>The pause menu makes the game build its HUD again: a new menu, new items and a new input layer of the
    /// same name. The old items are never unregistered, so they still read as live: forget those on a replaced layer.</summary>
    private static void DropReplaced(ConstructionItemViewModel added)
    {
        var layer = added._inputLayer;
        if (layer == null) return;
        if (layer.Pointer == _itemLayer) return; // the rest of the same menu
        _itemLayer = layer.Pointer;
        string group = layer.Group, id = layer.Id;
        Dead.Clear();
        foreach (var (ptr, vm) in Items)
        {
            try
            {
                var l = vm == null || vm.WasCollected ? null : vm._inputLayer;
                if (l == null || (l.Pointer != layer.Pointer && l.Group == group && l.Id == id)) Dead.Add(ptr);
            }
            catch { Dead.Add(ptr); }
        }
        foreach (var ptr in Dead) { Items.Remove(ptr); CachedChords.Remove(ptr); }
        if (Dead.Count > 0) Plugin.Dbg($"Build menu built again by the game: {Dead.Count} old items dropped.");
        Dead.Clear();
    }

    /// <summary>Re-apply build-menu badges after a profile or keyboard-layout change.</summary>
    public static void RefreshBadges()
    {
        CachedChords.Clear();
        _cacheProfile = Engine.Profile;
        foreach (var (ptr, vm) in Items)
        {
            if (vm == null || vm.WasCollected) continue;
            var own = CachedKeyOf(ptr, vm);
            if (own.Valid) HudBadges.Set(vm, own); else HudBadges.Restore(vm);
        }
    }

    /// <summary>Live build-menu chords currently in play (for ModifierGuard).</summary>
    public static IEnumerable<Chord> ActiveChords()
    {
        if (Items.Count == 0 || !HasProfileBindings()) yield break;
        EnsureCache();
        foreach (var (ptr, vm) in Items)
        {
            if (!Live(vm) || !Open(vm)) continue;
            var c = CachedKeyOf(ptr, vm);
            if (c.Valid) yield return c;
        }
    }

    /// <summary>The structures the HUD's menu shows now, by slot (Building_Slot_N), when every slot up to the last is known.</summary>
    public static List<string> HudMenu()
    {
        var bySlot = new SortedDictionary<int, string>();
        foreach (var vm in Items.Values)
        {
            if (!Live(vm)) continue;
            var a = vm._inputAction ?? "";
            var n = a.LastIndexOf('_');
            if (!a.StartsWith("Building_Slot_") || !int.TryParse(a.Substring(n + 1), out var i)) continue;
            bySlot[i] = Structure(vm);
        }
        if (bySlot.Count == 0 || bySlot.Keys.Last() != bySlot.Count - 1) return null;
        return bySlot.Values.ToList();
    }

    /// <summary>The build menu as the HUD draws it now: its visible cards (the views bound to the items), left to
    /// right and row by row, as "structure#slot". Null while no card is on screen.</summary>
    public static List<string> HudDrawn()
    {
        if (Items.Count == 0 || !Items.Values.Any(v => Live(v) && Open(v))) return null; // the scene search only with the menu open
        var cards = new List<(float x, float y, string text)>();
        int views = 0, bound = 0;
        string error = null;
        foreach (var view in UnityEngine.Object.FindObjectsOfType<KingArt.Ui.Public.MVVM.PoolableBindingView>())
        {
            views++;
            try
            {
                var target = view?.BindingTarget;
                if (target == null || !Items.TryGetValue(target.Pointer, out var vm) || !Live(vm)) continue;
                bound++;
                if (!view.isActiveAndEnabled) continue;
                var a = vm._inputAction ?? "";
                var n = a.LastIndexOf('_');
                if (!a.StartsWith("Building_Slot_") || !int.TryParse(a.Substring(n + 1), out var slot)) continue;
                var p = view.transform.position; // (a C# cast to RectTransform throws on an Il2Cpp object)
                cards.Add((p.x, p.y, $"{Structure(vm)}#{slot}"));
            }
            catch (Exception e) { error ??= e.Message; }
        }
        if (cards.Count == 0)
        {
            if (!_drawnNoted) { _drawnNoted = true; Plugin.Dbg($"Build menu HUD cards: none on screen ({views} views, {bound} bound to an item{(error != null ? ", error " + error : "")})."); }
            return null;
        }
        // Rows first (top to bottom: a card's height apart is a new row), then left to right.
        var rowGap = 20f;
        return cards.OrderByDescending(c => Mathf.Round(c.y / rowGap)).ThenBy(c => c.x).Select(c => c.text).ToList();
    }

    private static bool _drawnNoted;

    public static void ResetBattle() { _drawnNoted = false; _itemLayer = default; Items.Clear(); CachedChords.Clear(); _cacheProfile = null; _faction = null; }

    /// <summary>The player's faction (its build menu), once per battle.</summary>
    private static string Faction() => _faction ??= BuildMenuCheck.LocalFaction();

    private static bool HasProfileBindings()
    {
        var f = Faction();
        var p = Engine.Profile;
        return f != null && p?.Units != null && p.Units.TryGetValue(Prefix + f, out var u) && u != null && u.Count > 0;
    }

    private static void EnsureCache()
    {
        if (!ReferenceEquals(_cacheProfile, Engine.Profile))
            RefreshBadges();
    }

    private static Chord CachedKeyOf(IntPtr ptr, ConstructionItemViewModel vm)
    {
        EnsureCache();
        if (CachedChords.TryGetValue(ptr, out var c)) return c;
        c = KeyOf(vm);
        CachedChords[ptr] = c;
        return c;
    }

    private static string Structure(ConstructionItemViewModel vm)
    {
        var id = vm.Identifier ?? vm._identifier;
        if (string.IsNullOrEmpty(id)) return null;
        return BuildMenuCheck.Options().TryGetValue(id, out var o) && o.structure != null ? o.structure : id;
    }

    /// <summary>The key the player gave this item in their faction's build menu (none: its slot key).</summary>
    private static Chord KeyOf(ConstructionItemViewModel vm)
    {
        if (!Patches.HotkeyHandlers || (Engine.Profile?.Disabled ?? false)) return default; // the game's slot key would fire too
        var f = Faction();
        var st = Structure(vm);
        if (f == null || st == null) return default;
        var p = Engine.Profile;
        if (!p.Units.TryGetValue(Prefix + f, out var u) || u == null) return default;
        var cu = UnitCatalog.Get(st);
        if (u.TryGetValue(st, out var s1) && s1?.Key != null) return Chord.Parse(s1.Key);
        if (cu?.Id != null && u.TryGetValue(cu.Id, out var s2) && s2?.Key != null) return Chord.Parse(s2.Key);
        return default;
    }

    private static bool Live(ConstructionItemViewModel vm)
    {
        try { return vm != null && !vm.WasCollected && vm._inputRegistered && vm._hasOptionSet; } catch { return false; }
    }

    private static readonly Dictionary<string, bool> LayerOn = new();
    private static int _layerFrame = -1;

    /// <summary>The menu is open: its input layer, as the game's input service holds it, is on (what the game's
    /// own slot keys go by). The item stays registered while the menu is closed (Necron, with the HQ or a unit
    /// selected), and its own layer reference reads enabled throughout.</summary>
    private static bool Open(ConstructionItemViewModel vm)
    {
        if (Time.frameCount != _layerFrame) { LayerOn.Clear(); _layerFrame = Time.frameCount; }
        try
        {
            var layer = vm._inputLayer;
            var input = vm.InputService; // (the field fills on first use)
            if (layer == null || input == null) return false;
            var key = layer.Group + "/" + layer.Id;
            if (LayerOn.TryGetValue(key, out var on)) return on;
            try { on = input.GetInputLayer(layer.Group, layer.Id)?.Enabled == true; } catch { on = false; }
            LayerOn[key] = on;
            return on;
        }
        catch { return false; }
    }

    /// <summary>The game's slot key reached an item that has its own key: hold it back.</summary>
    public static bool Blocks(IntPtr vm)
    {
        if (Engine.Dispatching || !Items.TryGetValue(vm, out var item) || !Live(item)) return false;
        return CachedKeyOf(vm, item).Valid;
    }

    public static void OnKeys(Keyboard kb)
    {
        if (Items.Count == 0) return; // (anyKey.wasPressedThisFrame misses F7 while Ctrl is already held)
        EnsureCache();
        if (!HasProfileBindings()) return;
        Dead.Clear();
        ConstructionItemViewModel hit = null;
        Chord hitChord = default;
        foreach (var (ptr, vm) in Items)
        {
            if (!Live(vm))
            {
                if (vm == null || vm.WasCollected) Dead.Add(ptr);
                continue;
            }
            var c = CachedKeyOf(ptr, vm);
            if (!Engine.PressedOrQueued(c, kb)) continue; // Shift on top queues, as with the game's slot keys
            if (!Open(vm)) { Plugin.Dbg($"Key {c} -> {Structure(vm)}: build menu closed, not sent."); continue; }
            hit = vm;
            hitChord = c;
            break;
        }
        for (var i = 0; i < Dead.Count; i++) { Items.Remove(Dead[i]); CachedChords.Remove(Dead[i]); }
        if (hit == null) return;
        Plugin.Dbg($"Key {hitChord} -> {Structure(hit)} (build menu, {Faction()}).");
        Engine.Dispatching = true;
        try { hit.OnHotKeyPressed(true, false); hit.OnHotKeyPressed(false, false); }
        catch (Exception e) { Plugin.L.LogError(e); }
        finally { Engine.Dispatching = false; }
    }
}
