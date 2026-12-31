// Control groups (local selection state only: nothing is sent to the other players).
//
// ControlGroupMode "Several": the game's AssignSelectedEntitiesToGroup takes the units out of their other
// groups. The mod remembers the groups just before and puts those units back into their other groups after.
// RemoveFromGroupModifier: with that modifier held, a control-group key (select, create, append or focus)
// takes the selected units out of that group instead (SelectionManager.RemoveEntitiesFromGroup, the game's own
// helper).
// AutoAddToGroupModifier (unbound by default; e.g. Ctrl+Shift): with those modifiers held, a control-group key remembers the
// selected units' types for that group (Profile.AutoGroups, kept between games). Every own unit of those types is
// put in the group with the game's own AddUnitToQuckSelectionGroup, now and whenever one appears (produced,
// deployed, or there at the start of a game). Per faction: setting a group, or creating it anew (Ctrl + key),
// which ends it, changes only the types of the faction played. (With nothing selected the game sends no group
// call, so that press can't end it.)
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using KingArt.Selection;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BetterHotkeys;

public static class Groups
{
    private static float _lastRemoval = -10f;
    private static int _lastRemovalGroup = -1;

    // ---------- auto-add unit type to group ----------

    private static float _lastAutoAdd = -10f;
    private static int _lastAutoAddGroup = -1;
    private static float _nextAutoScan;
    /// <summary>(group, entity) already put in their auto group this battle: a unit taken out by hand stays out.</summary>
    private static readonly HashSet<(int group, int entity)> AutoAdded = new();

    internal static void ResetBattle() { AutoAdded.Clear(); _nextAutoScan = 0; }

    /// <summary>True when exactly these modifiers ("Ctrl+Shift", "Alt"...) are held: Ctrl, Shift and Alt not
    /// named must be up. A single non-modifier key or mouse button works like any mod modifier.</summary>
    internal static bool ModifiersHeld(string text)
    {
        var kb = Keyboard.current;
        if (kb == null || string.IsNullOrWhiteSpace(text)) return false;
        bool ctrl = false, shift = false, alt = false;
        foreach (var part in text.Split('+'))
        {
            var m = Modifier.Parse(part);
            if (!m.Valid) return false;
            switch (m.Name)
            {
                case "ctrl": ctrl = true; break;
                case "shift": shift = true; break;
                case "alt": alt = true; break;
                default: if (!m.Held(kb)) return false; break;
            }
        }
        return kb.ctrlKey.isPressed == ctrl && kb.shiftKey.isPressed == shift && kb.altKey.isPressed == alt;
    }

    internal static string UnitType(int entity)
    {
        var id = GameState.EntityIdentifier(entity);
        return string.IsNullOrEmpty(id) ? null : UnitCatalog.ProfileOf(id);
    }

    /// <summary>Returns true when the call was an auto-add (skip the game's method).</summary>
    internal static bool TryAutoAdd(SelectionManager sm, int groupId, string from)
    {
        if (Engine.Profile.UnfairOff || !ModifiersHeld(Engine.Profile.AutoAddToGroupModifier)) return false;
        if (groupId == _lastAutoAddGroup && Time.unscaledTime - _lastAutoAdd < 0.5f) return true;
        _lastAutoAdd = Time.unscaledTime;
        _lastAutoAddGroup = groupId;
        var types = SelectedTypes(sm);
        var key = groupId.ToString();
        var groups = Engine.Profile.AutoGroups;
        // Per faction: group 1 can keep Vanguards for Adeptus Mechanicus and Warriors for Necrons. Setting or
        // ending a group here changes only the types of the faction played.
        var faction = FactionPlayed(types);
        var kept = OtherFactions(groups, key, faction);
        if (types.Count == 0)
        {
            if (DropFaction(groups, key, faction)) { Engine.SaveLive(); Plugin.L.LogInfo($"Auto-add to group {groupId}: off{Kept(kept)}."); }
            else Plugin.Dbg($"Auto-add to group {groupId} (via {from}): no unit of yours selected.");
            return true;
        }
        // One group per unit (the game's mode): a type belongs to one auto group, so it leaves the others.
        if (!Engine.Profile.SeveralGroups)
            foreach (var other in groups.Keys.Where(k => k != key).ToList())
            {
                var left = groups[other]?.Where(t => !types.Contains(t)).ToList() ?? new List<string>();
                if (left.Count == groups[other]?.Count) continue;
                if (left.Count == 0) groups.Remove(other); else groups[other] = left;
                Plugin.L.LogInfo($"Auto-add: {string.Join(", ", types)} moved from group {other} to group {groupId}.");
            }
        groups[key] = kept.Concat(types).ToList();
        Engine.SaveLive();
        Plugin.L.LogInfo($"Auto-add to group {groupId} (via {from}): {string.Join(", ", types)}{Kept(kept)}.");
        AutoAdded.RemoveWhere(x => x.group == groupId);
        // Added from the update loop, not inside the game's key handling: the game may still change the group
        // after this call.
        _nextAutoScan = 0;
        return true;
    }

    /// <summary>Creating a group anew (not appending, not an auto-add) ends its auto-add.</summary>
    internal static void EndAutoAdd(SelectionManager sm, int groupId)
    {
        if (Engine.Profile.UnfairOff) return;
        var groups = Engine.Profile.AutoGroups;
        var key = groupId.ToString();
        var faction = FactionPlayed(SelectedTypes(sm));
        var kept = OtherFactions(groups, key, faction);
        if (DropFaction(groups, key, faction))
        {
            Engine.SaveLive();
            Plugin.L.LogInfo($"Auto-add to group {groupId}: off (group created anew){Kept(kept)}.");
        }
    }

    /// <summary>The selected own units' types (profile ids), in selection order.</summary>
    private static List<string> SelectedTypes(SelectionManager sm)
    {
        var es = GameState.EntityService;
        var types = new List<string>();
        var selected = sm.CurrentlySelectedEntities;
        if (selected != null && es != null)
            for (var i = 0; i < selected.Count; i++)
            {
                var e = selected[i];
                try { if (!es.IsOwner(e) || es.GetEntityType(e) != KingArt.BattleLib.Entities.EntityType.Unit) continue; } catch { continue; }
                var t = UnitType(e);
                if (t != null && !types.Contains(t)) types.Add(t);
            }
        return types;
    }

    /// <summary>The faction played: the selected units', else the first own unit or structure found.</summary>
    private static string FactionPlayed(List<string> selectedTypes)
    {
        var f = selectedTypes.Select(FactionOf).FirstOrDefault(x => x != null) ?? BuildMenuCheck.LocalFaction();
        Plugin.Dbg($"Auto-add: faction played {f ?? "unknown"}.");
        return f;
    }

    /// <summary>A unit type's faction (Necron, AdeptusMechanicus...), null when unknown.</summary>
    private static string FactionOf(string type)
    {
        var f = UnitCatalog.Get(type)?.Faction;
        return f == "Neutral" ? null : f;
    }

    /// <summary>The group's types of other factions than this one; a type of unknown faction counts as another's
    /// (kept). None when the faction played is unknown.</summary>
    private static List<string> OtherFactions(Dictionary<string, List<string>> groups, string key, string faction) =>
        faction == null || !groups.TryGetValue(key, out var l) || l == null ? new List<string>()
            : l.Where(t => { var f = FactionOf(t); return f != faction; }).ToList();

    /// <summary>Takes the faction's types out of the group (every type when the faction is unknown).</summary>
    private static bool DropFaction(Dictionary<string, List<string>> groups, string key, string faction)
    {
        if (!groups.TryGetValue(key, out var l)) return false;
        var kept = OtherFactions(groups, key, faction);
        if (l != null && kept.Count == l.Count) return false;
        if (kept.Count == 0) groups.Remove(key); else groups[key] = kept;
        return true;
    }

    private static string Kept(List<string> kept) => kept.Count == 0 ? "" : $" (other factions kept: {string.Join(", ", kept)})";

    /// <summary>Twice a second in battle: own units of an auto group's types join it once
    /// (once more each time they come back from the reserve).</summary>
    internal static void AutoAddTick()
    {
        if (Engine.Profile.UnfairOff) return;
        var groups = Engine.Profile.AutoGroups;
        if (groups == null || groups.Count == 0 || Time.unscaledTime < _nextAutoScan) return;
        _nextAutoScan = Time.unscaledTime + 0.5f;
        var sm = GameState.Selection?.TryCast<SelectionManager>();
        if (sm == null) return;
        var wanted = new Dictionary<string, List<int>>();
        foreach (var (g, types) in groups)
        {
            if (!int.TryParse(g, out var gid) || types == null) continue;
            foreach (var t in types)
            {
                if (string.IsNullOrEmpty(t)) continue;
                if (!wanted.TryGetValue(t, out var list)) wanted[t] = list = new List<int>();
                if (!list.Contains(gid)) list.Add(gid);
            }
        }
        var unitService = sm.UnitService;
        // The game takes a unit out of its groups when it goes into the reserve (Necrons entering a structure), and
        // it comes back as the same entity: forget it while it is in there, so that it joins again. Units in the
        // reserve are not in the scan below (the game doesn't list them as selectable).
        if (unitService != null)
            AutoAdded.RemoveWhere(a => { try { return unitService.IsInReserve(a.entity); } catch { return false; } });
        var changed = new SortedSet<int>();
        foreach (var e in GlobalHotkeys.OwnEntities(KingArt.BattleLib.Entities.EntityType.Unit))
        {
            var t = UnitType(e);
            if (t == null || !wanted.TryGetValue(t, out var gids)) continue;
            try { if (unitService != null && (unitService.IsInReserve(e) || unitService.IsUncontrollable(e))) continue; } catch { }
            foreach (var gid in gids)
            {
                if (!AutoAdded.Add((gid, e))) continue;
                try
                {
                    if (Members(sm, gid).Contains(e)) continue;
                    // The game's helper adds to an existing group only: start an empty one first.
                    var dict = sm.QuickGroupSelectUnits;
                    if (dict != null && (!dict.ContainsKey(gid) || dict[gid] == null)) dict[gid] = new Il2CppSystem.Collections.Generic.List<int>();
                    sm.AddUnitToQuckSelectionGroup(gid, e);
                    // One group per unit: it leaves the group it was in, as with the game's own assignment.
                    if (!Engine.Profile.SeveralGroups)
                        foreach (var (og, oe) in Snapshot(sm, out _, gid))
                        {
                            if (oe != e || og == gid) continue;
                            if (dict == null || !dict.ContainsKey(og) || dict[og] == null) continue;
                            dict[og].Remove(e);
                            changed.Add(og);
                            Plugin.Dbg($"Auto-add: #{e} left group {og}.");
                        }
                    changed.Add(gid);
                    Plugin.Dbg($"Auto-add: {GameState.EntityIdentifier(e)} #{e} joined group {gid} (now {Members(sm, gid).Count}).");
                }
                catch (Exception ex) { Plugin.L.LogError($"Auto-add to group {gid}: {ex.Message}"); }
            }
        }
        foreach (var g in changed) TellUnitBar(sm, g);
    }

    /// <summary>The unit bar (its group frames) is redrawn from the message the game sends when a group is
    /// made; AddUnitToQuckSelectionGroup sends none, so the bar showed an auto-added unit ungrouped until it was
    /// rebuilt (Escape). The same local HUD message as the game's own group key: nothing reaches the battle.</summary>
    private static void TellUnitBar(SelectionManager sm, int groupId)
    {
        try
        {
            var bus = sm._bus;
            if (bus == null) return;
            var ids = new Il2CppSystem.Collections.Generic.List<int>();
            foreach (var e in Members(sm, groupId)) ids.Add(e);
            bus.Publish(new Assets.Code.Input.QuickSelectionCreatedMessage(sm, ids, groupId));
        }
        catch (Exception ex) { Plugin.L.LogError($"Auto-add: unit bar for group {groupId}: {ex.Message}"); }
    }

    internal static bool RemoveModifierHeld()
    {
        var m = Modifier.Parse(Engine.Profile.RemoveFromGroupModifier);
        var kb = Keyboard.current;
        return m.Valid && kb != null && m.Held(kb);
    }

    /// <summary>Returns true when the call was turned into a removal (skip the game's method).</summary>
    internal static bool TryRemove(SelectionManager sm, int groupId, string from)
    {
        if (Engine.Profile.UnfairOff || !RemoveModifierHeld()) return false;
        // The double-tap "focus camera" or a second group callback from the same key press: swallow silently.
        if (groupId == _lastRemovalGroup && Time.unscaledTime - _lastRemoval < 0.5f) return true;
        _lastRemoval = Time.unscaledTime;
        _lastRemovalGroup = groupId;
        var selected = sm.CurrentlySelectedEntities;
        var count = selected?.Count ?? 0;
        if (count == 0) { Plugin.Dbg($"Remove from group {groupId}: nothing selected."); return true; }
        var before = Plugin.DebugLog.Value ? Members(sm, groupId).Count : 0;
        sm.RemoveEntitiesFromGroup(selected, groupId);
        if (Plugin.DebugLog.Value)
            Plugin.Dbg($"Remove from group {groupId} (via {from}): {count} selected unit(s); group had {before}, now {Members(sm, groupId).Count}.");
        return true;
    }

    /// <summary>Raw (key, value) pairs of QuickGroupSelectUnits without guessing its orientation.</summary>
    internal static List<(int key, int value)> SnapshotRaw(SelectionManager sm)
    {
        var raw = new List<(int, int)>();
        var dict = sm?.QuickGroupSelectUnits;
        if (dict == null) return raw;
        foreach (var kv in dict)
        {
            if (kv.Value == null) continue;
            for (var i = 0; i < kv.Value.Count; i++) raw.Add((kv.Key, kv.Value[i]));
        }
        return raw;
    }

    private static bool IsGroupKeyed(SelectionManager sm, int knownGroup)
    {
        var dict = sm?.QuickGroupSelectUnits;
        if (dict == null || dict.Count == 0) return true;
        if (knownGroup >= 0 && dict.ContainsKey(knownGroup))
        {
            var list = dict[knownGroup];
            var sel = sm.CurrentlySelectedEntities;
            if (list != null && sel != null)
                for (var i = 0; i < sel.Count; i++)
                    if (list.Contains(sel[i])) return true;
        }
        var keys = new List<int>();
        foreach (var kv in dict) keys.Add(kv.Key);
        return keys.All(k => k >= 0 && k < 32) || (knownGroup >= 0 && keys.Contains(knownGroup) && keys.Count <= 10);
    }

    /// <summary>(group, entity) pairs of every control group. The game's dictionary is read both ways round:
    /// group -> entities, or entity -> groups.</summary>
    internal static HashSet<(int group, int entity)> Snapshot(SelectionManager sm, out bool groupKeyed, int knownGroup)
    {
        groupKeyed = IsGroupKeyed(sm, knownGroup);
        var pairs = new HashSet<(int, int)>();
        foreach (var (k, v) in SnapshotRaw(sm))
            pairs.Add(groupKeyed ? (k, v) : (v, k));
        return pairs;
    }

    internal static List<int> Members(SelectionManager sm, int groupId)
    {
        var all = Snapshot(sm, out _, groupId);
        return all.Where(p => p.group == groupId).Select(p => p.entity).ToList();
    }

    internal static void Restore(SelectionManager sm, List<(int key, int value)> beforeRaw, int assignedGroup)
    {
        var dict = sm?.QuickGroupSelectUnits;
        if (dict == null || beforeRaw == null || beforeRaw.Count == 0) return;
        var groupKeyed = IsGroupKeyed(sm, assignedGroup);
        var before = new HashSet<(int group, int entity)>();
        foreach (var (k, v) in beforeRaw) before.Add(groupKeyed ? (k, v) : (v, k));
        var now = new HashSet<(int group, int entity)>();
        foreach (var (k, v) in SnapshotRaw(sm)) now.Add(groupKeyed ? (k, v) : (v, k));
        var restored = 0;
        foreach (var (g, e) in before)
        {
            if (g == assignedGroup || now.Contains((g, e))) continue;
            try { if (GameState.EntityService != null && !GameState.EntityService.DoesEntityStillExist(e)) continue; } catch { }
            var key = groupKeyed ? g : e;
            var value = groupKeyed ? e : g;
            if (!dict.ContainsKey(key) || dict[key] == null) dict[key] = new Il2CppSystem.Collections.Generic.List<int>();
            var list = dict[key];
            if (!list.Contains(value)) list.Add(value);
            restored++;
        }
        if (restored > 0 || Plugin.DebugLog.Value)
            Plugin.Dbg($"Control groups (Several): assigned to group {assignedGroup}; kept {restored} unit/group membership(s) " +
                       $"the game had removed. Layout: {(groupKeyed ? "group -> units" : "unit -> groups")}.");
    }
}

[HarmonyPatch(typeof(SelectionManager), nameof(SelectionManager.AssignSelectedEntitiesToGroup))]
internal static class Patch_AssignToGroup
{
    static bool Prefix(SelectionManager __instance, int groupId, bool append, out List<(int, int)> __state)
    {
        __state = null;
        try
        {
            if (Groups.TryAutoAdd(__instance, groupId, append ? "append-to-group" : "create-group")) return false;
            if (Groups.TryRemove(__instance, groupId, append ? "append-to-group" : "create-group")) return false;
            if (!append) Groups.EndAutoAdd(__instance, groupId);
            if (!Engine.Profile.UnfairOff && Engine.Profile.SeveralGroups) __state = Groups.SnapshotRaw(__instance);
            Plugin.Dbg($"Assign selection to group {groupId} (append={append}).");
        }
        catch (Exception e) { Plugin.L.LogError(e); }
        return true;
    }

    static void Postfix(SelectionManager __instance, int groupId, List<(int, int)> __state)
    {
        if (__state == null) return;
        try { Groups.Restore(__instance, __state, groupId); }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(SelectionManager), nameof(SelectionManager.SelectGroup))]
internal static class Patch_SelectGroup
{
    static bool Prefix(SelectionManager __instance, int groupId)
    {
        try { return !Groups.TryAutoAdd(__instance, groupId, "select-group") && !Groups.TryRemove(__instance, groupId, "select-group"); }
        catch (Exception e) { Plugin.L.LogError(e); return true; }
    }
}

[HarmonyPatch(typeof(SelectionManager), nameof(SelectionManager.FocusCameraOnGroup))]
internal static class Patch_FocusGroup
{
    static bool Prefix(SelectionManager __instance, int groupId)
    {
        try { return !Groups.TryAutoAdd(__instance, groupId, "focus-group") && !Groups.TryRemove(__instance, groupId, "focus-group"); }
        catch (Exception e) { Plugin.L.LogError(e); return true; }
    }
}

/// <summary>The unit bar's group frames after a group is made (the game's key or an auto-add), for tests.</summary>
[HarmonyPatch(typeof(KingArt.UI.DataBindingItems.InGameHud.UnitCardModuleViewModel), nameof(KingArt.UI.DataBindingItems.InGameHud.UnitCardModuleViewModel.OnQuickSelectionCreated))]
internal static class Patch_UnitBarGroup
{
    static void Postfix(KingArt.UI.DataBindingItems.InGameHud.UnitCardModuleViewModel __instance)
    {
        if (!Plugin.DebugLog.Value) return;
        try
        {
            var groups = __instance.UnitGroups;
            var parts = new List<string>();
            for (var i = 0; groups != null && i < groups.Count; i++)
            {
                var g = groups[i];
                if (g != null) parts.Add($"{g.GroupId}={g.Units?.Count ?? 0}");
            }
            Plugin.Dbg($"Unit bar groups: {string.Join(", ", parts)}.");
        }
        catch (Exception e) { Plugin.Dbg($"Unit bar groups: {e.Message}"); }
    }
}
