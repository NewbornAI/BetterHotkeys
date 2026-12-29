# Closest idle builder

*The idle-builder hotkey orders candidates by screen distance to the mouse pointer.*

GlobalHotkeys.SelectClosestIdleBuilder in [GlobalHotkeys.cs](../../mod/BetterHotkeys/GlobalHotkeys.cs) takes the game's builder source, keeps the real builders that BuilderDuty.IsIdleBuilder accepts, and orders the rest by squared screen distance from Mouse.current to Camera.main.WorldToScreenPoint(spatialService.TryGetFloorPosition(entityId)). A press takes the first when the main selection is not a candidate; repeated presses move to the next nearest. Screen-space distance matches what the player sees and needs no ground picking. If the camera, pointer or SpatialService is missing, it falls back to entity id order.

Idle is not movement. BuilderDuty.IsIdleBuilder owns the idle definition: its busy check uses OrderSystem.HasOrderOfType for Construct or UseAbility, checks the unit's Aid/OnlyTargetRepairable ability actors for Active, Pending or Executing. The default IdleBuilderFilter Repairers now selects only repair-capable builders: on Orks that is Gretchin and Mekboy, never construct-only Boyz, with no fallback when no repairer is idle. The Builders filter includes construct-only builders. The editor label is repair-capable only; the profile key stays IdleBuilderFilter.

Verified in idle_builder_cycle for the pointer order and the repair-capable selection. The label is Select closest idle builder in the editor, GlobalHotkeys.Label and I18n; the profile key stays SelectIdleBuilders.
