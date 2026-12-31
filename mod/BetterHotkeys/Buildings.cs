// Several buildings selected at once (BuildingSelection "All").
//
// The game's selection takes several buildings, Tab cycles its main one and a rally point goes to every selected
// building. What it lacks: its building keys select one building, and an order goes to one building. Here:
//   - a building key selects every building of its group; pressed again it changes the main one, all stay selected;
//   - production and research orders made with several buildings selected go to the least busy one that offers it;
//   - a Resurrection Gallery's unit is set in the active one (the game's way), with Ctrl held in every selected one
//     (Ctrl + click, or Ctrl + the unit's key).
// Orders are redirected where the game queues its commands (Patch_CommandRequest), by sending the same command for
// another of your buildings: what a player does by selecting that building first.
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using KingArt.BattleLib;
using KingArt.BattleLib.Actors.Production;
using KingArt.BattleLib.Control.Commands;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Production;
using KingArt.BattleLib.Research.Commands;
using KingArt.Input.InputModes;
using UnityEngine;

namespace BetterHotkeys;

public static class Buildings
{
    /// <summary>Orders sent a moment ago: the queue shows them a little later, and the next order must count them.</summary>
    private static readonly Dictionary<int, (int queued, int sent, float until)> Sent = new();
    private static bool _unlock;

    internal static void ResetBattle() { Sent.Clear(); _unlock = false; }

    /// <summary>The selected buildings, in selection order.</summary>
    internal static List<int> Selected() => MultiCast.Selected().Where(IsBuilding).ToList();

    private static bool IsBuilding(int e)
    {
        try { return GameState.EntityService.GetEntityType(e) == EntityType.Structure; } catch { return false; }
    }

    // ---------- what a building is doing ----------

    internal static ProducerActor Producer(int e)
    {
        try { var a = GameState.BattleView?.ProductionSystemActor; return a != null && a.IsProducer(e) ? a.GetProducerActor(e) : null; } catch { return null; }
    }

    internal static RestorerActor Restorer(int e)
    {
        try { var a = GameState.BattleView?.RestorationSystemActor; return a != null && a.TryGetRestorerActor(e, out var r) ? r : null; } catch { return null; }
    }

    private static List<ProductionProgressActor> Progress(Func<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<ProductionProgressActor>> read)
    {
        var l = new List<ProductionProgressActor>();
        try { var q = read(); for (var i = 0; q != null && i < q.Length; i++) if (q[i] != null) l.Add(q[i]); } catch { /* none */ }
        return l;
    }

    /// <summary>What a building has in production, the first in its queue first.</summary>
    internal static List<string> Queue(int e) => Progress(() => Producer(e)?.ActiveProductionProgress()).Select(p => p.ProductionIdentifier).ToList();

    /// <summary>How far the unit being produced or resurrected now is (0 to 1); null when idle.</summary>
    internal static float? Making(int e)
    {
        var q = Progress(() => Producer(e)?.ActiveProductionProgress());
        if (q.Count == 0) q = Progress(() => Restorer(e)?.ActiveProductionProgress());
        return q.Count == 0 ? null : Mathf.Clamp01(q[0].ProductionProgressNormalized);
    }

    /// <summary>The unit a Resurrection Gallery brings back (null: none chosen), and whether it is doing so now.</summary>
    internal static (string unit, bool busy) Restores(int e)
    {
        var r = Restorer(e);
        if (r == null) return (null, false);
        var chosen = RestoreOptions(r).FirstOrDefault(o => o.ProductionOptionModelId == r.SelectedUnitToRestore);
        return (chosen?.Identifier, Progress(() => r.ActiveProductionProgress()).Count > 0);
    }

    private static List<ProductionOptionActor> Options(ProducerActor a)
    {
        var l = new List<ProductionOptionActor>();
        if (a == null) return l;
        try { foreach (var kv in a._productionOptionIdToActorId) { var o = a._productionOptionPool[kv.Value]; if (o != null) l.Add(o); } }
        catch (Exception e) { Plugin.Dbg($"Buildings: production options: {e.Message}"); }
        return l;
    }

    private static List<ProductionOptionActor> RestoreOptions(RestorerActor a)
    {
        var l = new List<ProductionOptionActor>();
        if (a == null) return l;
        try { foreach (var kv in a._restorationOptionIdToActorId) { var o = a._restorationOptionPool[kv.Value]; if (o != null) l.Add(o); } }
        catch (Exception e) { Plugin.Dbg($"Buildings: restoration options: {e.Message}"); }
        return l;
    }

    private static bool Offered(ProductionOptionActor o)
    {
        try
        {
            if (o.Status != ProductionOptionModel.ProductionOptionStatus.Visible) return false;
            var c = o.ConditionsActor?.Conditions;
            for (var i = 0; c != null && i < c.Count; i++) if (c[i] != null && !c[i].IsValid) return false;
        }
        catch { /* no conditions */ }
        return true;
    }

    // ---------- spreading orders ----------

    private static int Load(int e, int queued) =>
        Sent.TryGetValue(e, out var s) && Time.unscaledTime < s.until ? Math.Max(queued, s.queued + s.sent) : queued;

    private static void Count(int e, int queued)
    {
        var s = Sent.TryGetValue(e, out var old) && Time.unscaledTime < old.until ? old : (queued, 0, 0f);
        Sent[e] = (s.Item1, s.Item2 + 1, Time.unscaledTime + 1.5f);
    }

    /// <summary>A command about to be queued. True: it was sent for other buildings instead.</summary>
    internal static bool OnCommand(KingArt.CommandStream.Control.ICommand cmd)
    {
        if (Engine.Profile.UnfairOff || !Engine.Profile.AllBuildings) return false;
        var produce = cmd.TryCast<StartProductionCommand>();
        if (produce != null) return Spread(produce);
        var research = cmd.TryCast<StartResearchCommand>();
        if (research != null) return Spread(research);
        var restore = cmd.TryCast<SetRestorationProductionUnitCommand>();
        return restore != null && SetAll(restore);
    }

    private static bool Several(int building, out List<int> selected)
    {
        selected = Selected();
        return selected.Count > 1 && selected.Contains(building) && Battle.Instance != null;
    }

    private static void Send(Action<Battle> request)
    {
        MultiCast.Inside = true; // our own command goes through as it is
        try { request(Battle.Instance); }
        finally { MultiCast.Inside = false; }
    }

    private static bool Spread(StartProductionCommand cmd)
    {
        var from = cmd.EntityId;
        if (!Several(from, out var selected)) return false;
        var id = Options(Producer(from)).FirstOrDefault(o => o.ProductionOptionModelId == cmd.ProductionOptionId)?.Identifier;
        if (id == null) return false;
        var best = selected
            .Select(b => (b, option: Options(Producer(b)).FirstOrDefault(o => o.Identifier == id && Offered(o)), queue: Progress(() => Producer(b)?.ActiveProductionProgress())))
            .Where(x => x.option != null)
            // Shortest queue; between equal ones, the building whose unit is closest to done.
            .OrderBy(x => Load(x.b, x.queue.Count)).ThenByDescending(x => x.queue.Count > 0 ? x.queue[0].ProductionProgressNormalized : 0)
            .FirstOrDefault();
        if (best.option == null) return false;
        Count(best.b, best.queue.Count);
        _unlock = true;
        Plugin.Dbg($"Buildings: {id} to #{best.b} ({best.queue.Count} in its queue), one of {selected.Count} selected.");
        if (best.b == from) return false;
        Send(b => b.RequestStartProduction(best.b, cmd.BattleSlotId, best.option.ProductionOptionModelId));
        return true;
    }

    private static bool Spread(StartResearchCommand cmd)
    {
        var from = cmd.ResearcherEntityId;
        if (!Several(from, out var selected)) return false;
        var offers = ResearchPlans.Offers().Where(x => selected.Contains(x.building)).ToList();
        var id = offers.FirstOrDefault(x => x.building == from && x.option.ModelId == cmd.ResearchOptionId).option?.Identifier;
        if (id == null) return false;
        var best = offers.Where(x => x.option.Identifier == id && x.option.IsAvailable)
            .Select(x => (x.building, x.option, queued: offers.Count(o => o.building == x.building && o.option.QueuePosition >= 0)))
            .OrderBy(x => Load(~x.building, x.queued)).ThenBy(x => Load(x.building, Queue(x.building).Count)).FirstOrDefault();
        if (best.option == null) return false;
        Count(~best.building, best.queued); // ~: research is counted apart from production
        Plugin.Dbg($"Buildings: research {id} to #{best.building}, one of {selected.Count} selected.");
        if (best.building == from) return false;
        Send(b => b.RequestStartResearch(best.building, cmd.BattleSlotId, best.option.ModelId));
        return true;
    }

    private static bool SetAll(SetRestorationProductionUnitCommand cmd)
    {
        var from = cmd.EntityId;
        if (UnityEngine.InputSystem.Keyboard.current?.ctrlKey.isPressed != true || !Several(from, out var selected)) return false;
        var id = RestoreOptions(Restorer(from)).FirstOrDefault(o => o.ProductionOptionModelId == cmd.ProductionOptionId)?.Identifier;
        if (id == null) return false;
        foreach (var other in selected.Where(b => b != from))
        {
            var option = RestoreOptions(Restorer(other)).FirstOrDefault(o => o.Identifier == id);
            if (option == null) continue;
            Send(b => b.RequestSetRestorationProductionUnit(other, cmd.BattleSlotId, option.ProductionOptionModelId));
            Plugin.Dbg($"Buildings: #{other} resurrects {id} too.");
        }
        return false; // the game's own command sets this one
    }

    /// <summary>Ctrl + this button's key sets the unit in every selected gallery: the key works with Ctrl held, and
    /// no other Ctrl + key hotkey takes it meanwhile.</summary>
    internal static bool TakesCtrl(CardEntry e) => CardCache.IsProduction(e.Slot) && SeveralGalleries;

    internal static bool SeveralGalleries => !Engine.Profile.UnfairOff && Engine.Profile.AllBuildings && Selected().Count(b => Restorer(b) != null) > 1;

    /// <summary>The production panel waits for its own building to start an order before it sends the next one: an
    /// order that went to another building would hold it. Forget what it waits for.</summary>
    internal static void Tick()
    {
        if (!_unlock) return;
        _unlock = false;
        foreach (var b in GameState.Buttons)
        {
            if (b is not ProductionButton p || !p.Alive) continue;
            var m = p.Vm._module;
            if (m == null || m.WasCollected) continue;
            m._pendingProductionRequests?.Clear();
            return;
        }
    }

    // ---------- selecting ----------

    /// <summary>A building key was pressed. It selects every building of its group; pressed again, all stay selected and
    /// the next one becomes the main one (its command card shows). A quick double tap moves the camera to the main one,
    /// as the game's own building keys do. False: the game's (or the key's) usual single building.</summary>
    internal static bool SelectOrCycle(List<int> group)
    {
        if (Engine.Profile.UnfairOff || !Engine.Profile.AllBuildings || group.Count < 2) return false;
        var twice = GlobalHotkeys.DoubleTap("buildings " + string.Join(",", group));
        var main = GameState.Selection.MainSelection;
        var now = MultiCast.Selected();
        if (now.Count != group.Count || !now.All(group.Contains)) SelectAll(group);
        else if (!twice)
        {
            var next = group[(group.IndexOf(main) + 1) % group.Count];
            GameState.Selection.SetMainSelection(next);
            Plugin.Dbg($"Buildings: #{next} is the main one of {group.Count}.");
        }
        if (twice) GlobalHotkeys.FocusCamera(group.Contains(main) ? main : group[0]);
        return true;
    }

    /// <summary>Selects all of them; the main one stays when it is among them.</summary>
    internal static void SelectAll(List<int> group)
    {
        var main = GameState.Selection.MainSelection;
        GlobalHotkeys.Replace(group, group.Contains(main) ? main : group[0]);
        Plugin.Dbg($"Buildings: selected all {group.Count} ({string.Join(", ", group.Select(GameState.EntityIdentifier).Distinct())}).");
    }

    internal static string Describe(int e)
    {
        var rally = "none";
        try { if (Battle.ProductionSystem.TryGetRallyPoint(e, out var p) || Battle.RestorationSystem.TryGetRallyPoint(e, out p)) rally = p.Exists ? $"({p.Position.X:0}, {p.Position.Y:0})" : "unset"; } catch { }
        var r = Restores(e);
        return $"#{e} queue [{string.Join(", ", Queue(e))}] rally {rally}" + (Restorer(e) == null ? "" : $" resurrects {r.unit ?? "nothing"}{(r.busy ? " (now)" : "")}");
    }
}

/// <summary>The game's building keys (HQ, production 1-3, research).</summary>
[HarmonyPatch(typeof(StructureSelectionHotkeyInputMode), nameof(StructureSelectionHotkeyInputMode.SelectNext))]
internal static class Patch_SelectNextStructure
{
    static bool Prefix(StructureSelectionHotkeyInputMode __instance, KingArt.UI.Ingame.Config.StructureGroups group)
    {
        try
        {
            if (Engine.Profile.UnfairOff || !Engine.Profile.AllBuildings) return true;
            var list = __instance.GroupStructureSelectionService?.GetGroupStructures(group);
            var ids = new List<int>();
            for (var i = 0; list != null && i < list.Count; i++) if (!ids.Contains(list[i])) ids.Add(list[i]);
            return !Buildings.SelectOrCycle(ids);
        }
        catch (Exception e) { Plugin.L.LogError(e); return true; }
    }
}
