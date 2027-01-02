// Commands for squads the player has not selected, sent the way a player would send them.
//
// The simulation runs in lockstep on every player's machine and only player commands are shared. The mod must never
// write to the simulation itself (ability system, order system): that changes the local copy only and desyncs a
// multiplayer game. A command that acts on the synced selection (Battle.RequestToggleAutoAbility,
// Battle.RequestUseAbility) is sent like a player who clicks the squad, gives the order, then re-selects the group:
//   RequestSelect(Replace, [entity]) -> the command -> RequestSelect(Replace, selection)
// The local selection (what you see) is not changed.
using System;
using System.Collections.Generic;
using KingArt.BattleLib;
using KingArt.BattleLib.Control.Commands;

namespace BetterHotkeys;

internal static class PlayerCommands
{
    /// <summary>For each entity: select it, run <paramref name="act"/> (which sends Battle.Request* commands),
    /// then restore the selection once. Returns the entities whose commands were sent.</summary>
    internal static List<int> AsSelected(IEnumerable<int> entities, Action<Battle, int> act, string what)
    {
        var sent = new List<int>();
        var battle = Battle.Instance;
        if (battle == null || GameState.BattleManager == null) return sent;
        var slot = GameState.BattleManager.LocalPlayerBattleSlotId;
        var selected = MultiCast.MainLast(MultiCast.Selected(), GameState.Selection?.MainSelection ?? -1);
        var any = false;
        MultiCast.Inside = true; // our own RequestUseAbility must not be redistributed by multicast
        try
        {
            foreach (var entity in entities)
            {
                try
                {
                    battle.RequestSelect(SelectMode.Replace, MultiCast.IntList(entity), slot);
                    any = true;
                    act(battle, entity);
                    sent.Add(entity);
                }
                catch (Exception e)
                {
                    Plugin.Dbg($"{what}: command for #{entity} failed: {e.GetType().Name} ({e.Message}).");
                }
            }
        }
        finally
        {
            if (any)
            {
                try { battle.RequestSelect(SelectMode.Replace, MultiCast.IntList(selected.ToArray()), slot); }
                catch (Exception e) { Plugin.L.LogError(e); }
            }
            MultiCast.Inside = false;
        }
        return sent;
    }
}
