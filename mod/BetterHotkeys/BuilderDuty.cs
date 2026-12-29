// Builder identity: who builds, who can repair and what keeps a builder busy. Global hotkeys ask for idle
// builders. Repairing itself is the game's: the mod only toggles the repair ability's auto-cast.
using System;
using KingArt.BattleLib;
using KingArt.BattleLib.Abilities;
using KingArt.BattleLib.Actors;
using KingArt.BattleLib.Entities.Control;

namespace BetterHotkeys;

internal static class BuilderDuty
{
    /// <summary>True when the game constructor system lists this entity as a builder.</summary>
    internal static bool IsBuilder(int entityId)
    {
        try
        {
            var constructors = GameState.BattleView?.ConstructorSystemActor;
            return constructors != null && constructors.IsConstructor(entityId);
        }
        catch { return false; }
    }

    /// <summary>A worker: a builder that can also repair (Datasmith, Gretchin, Mekboy). Ork infantry such as Shoota
    /// Boyz can construct too, but they are army: SelectAllArmy and box select leave out workers only.</summary>
    internal static bool IsWorker(int entityId) => IsBuilder(entityId) && CanRepair(entityId);

    /// <summary>True when the entity has an aid ability that repairs (not a reinforcement or heal).</summary>
    internal static bool CanRepair(int entityId)
    {
        try
        {
            var abilities = Abilities(entityId);
            if (abilities == null) return false;
            for (var i = 0; i < abilities.Count; i++)
                if (RepairAbility(abilities[i])) return true;
        }
        catch (Exception e) { Plugin.Dbg($"Repair check #{entityId}: {e.GetType().Name} ({e.Message})."); }
        return false;
    }

    /// <summary>Idle for the builder hotkey: a real builder not constructing, using an ability or executing a repair.</summary>
    internal static bool IsIdleBuilder(int entityId) => IsBuilder(entityId) && !IsBusy(entityId);

    private static bool IsBusy(int entityId)
    {
        try
        {
            var orders = Battle.OrderSystem;
            if (orders != null && (orders.HasOrderOfType(entityId, GivenOrderType.Construct) ||
                                   orders.HasOrderOfType(entityId, GivenOrderType.UseAbility))) return true;
        }
        catch { /* order system not ready */ }
        try
        {
            var abilities = Abilities(entityId);
            if (abilities != null)
                for (var i = 0; i < abilities.Count; i++)
                {
                    var a = abilities[i];
                    if (!RepairAbility(a)) continue;
                    if (a.IsActive() || a.IsPending() || a.IsExecuting()) return true;
                }
        }
        catch { /* ability actors gone */ }
        return false;
    }

    private static Il2CppSystem.Collections.Generic.List<IAbilityActor> Abilities(int entityId)
    {
        var sys = GameState.BattleView?.AbilitySystemActor;
        if (sys == null) return null;
        var abilities = new Il2CppSystem.Collections.Generic.List<IAbilityActor>();
        sys.GetAbilities(entityId, abilities);
        return abilities;
    }

    private static bool RepairAbility(IAbilityActor a)
    {
        if (a == null || a.AbilityType != AbilityType.Aid) return false;
        var aid = a.TryCast<AidAbilityActor>();
        return aid != null && aid.OnlyTargetRepairable;
    }
}
