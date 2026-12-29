// The reserve (Space Marines, Necrons), for the "reserve" test step: what it can produce, what it holds, and the
// state of a unit that went through it.
using System;
using System.Collections.Generic;
using System.Linq;
using KingArt.BattleLib;
using KingArt.BattleLib.Actors.Production;
using KingArt.Selection;

namespace BetterHotkeys.Tests;

public static class ReserveProbe
{
    public static List<ProductionOptionActor> Options()
    {
        var result = new List<ProductionOptionActor>();
        var actor = Service<Assets.Code.Entities.ReserveProductionService>()?.GetReserveActor((KingArt.BattleLib.Factions.BattleSlotId)Probes.LocalSlot);
        if (actor == null) return result;
        var list = new Il2CppSystem.Collections.Generic.List<ProductionOptionActor>();
        actor.GetProductionOptions(ref list);
        for (var i = 0; list != null && i < list.Count; i++) result.Add(list[i]);
        return result;
    }

    public static List<DeployableReservistActor> Reservists()
    {
        var result = new List<DeployableReservistActor>();
        var actor = Service<Assets.Code.Entities.ReserveService>()?.GetReserveActor((KingArt.BattleLib.Factions.BattleSlotId)Probes.LocalSlot);
        if (actor == null) return result;
        var list = new Il2CppSystem.Collections.Generic.List<DeployableReservistActor>();
        actor.GetDeployableReservists(ref list);
        for (var i = 0; list != null && i < list.Count; i++) result.Add(list[i]);
        return result;
    }

    private static T Service<T>() where T : Il2CppSystem.Object
    {
        var m = GlobalHotkeys.ReserveModule;
        if (m == null || m.WasCollected) return null;
        return typeof(T) == typeof(Assets.Code.Entities.ReserveService) ? m._reserveService as T : m._reserveProductionService as T;
    }

    public static string Describe(int e)
    {
        try
        {
            var es = Probes.Entities;
            var units = GameState.Selection.TryCast<SelectionManager>().UnitService;
            KingArt.BattleLib.Battle.SpatialSystem.TryGetPosition(e, out var pos);
            units.TryGetCurrentOrder(e, out var order);
            return $"#{e} {Probes.Id(e)}: own {es.IsOwner(e)}, selectable {es.IsSelectable(e)}, reserve {units.IsInReserve(e)}, uncontrollable {units.IsUncontrollable(e)}, order {order}, at ({pos.X:0}, {pos.Y:0}); reservists: "
                   + string.Join(", ", Reservists().Select(x => $"#{x.UnitEntityId} prepared {x.Prepared} triggered {x.DeploymentTriggered} progress {x.DeploymentProgress:0.00} of {x.DeploymentDuration:0.0}s, entrance {x.EntranceStructureEntityId}"));
        }
        catch (Exception x) { return $"#{e}: {x.GetType().Name} {x.Message}"; }
    }
}
