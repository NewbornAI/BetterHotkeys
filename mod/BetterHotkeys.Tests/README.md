# Better Hotkeys in-game test harness

*Scripted in-game tests for hotkeys, mouse input and command behavior.*

A separate BepInEx plugin (`BetterHotkeys.Tests.dll`) that runs scripted test scenarios inside Dawn of War IV
and writes pass/fail results to a file. **It is never shipped with Better Hotkeys** and is never left installed:
the game loads it through the **test host** (`mod/BetterHotkeys.TestHost`, also never shipped), which
`tools/run_tests.sh` copies into `BepInEx/plugins` for a launch and deletes as soon as the game has loaded it.
Without a run request (`BepInEx/config/BetterHotkeys.Tests/run.json`) at start-up both do nothing.

**The test host** lets a rebuild go into the running game instead of a relaunch. BepInEx loads plugins only at
start-up, so the host loads `BetterHotkeys.dll` and `BetterHotkeys.Tests.dll` itself, as bytes from
`BepInEx/config/BetterHotkeys.Tests/host/`, into an `AssemblyLoadContext` per build (the same assembly names can
load again). When `host/generation` changes and the harness is idle, the host calls each plugin's `HostUnload`
(Harmony patches removed, the game's key bindings restored, the editor UI destroyed, injected keys released),
then loads the new builds. IL2CPP types register once per process, so hosted plugins add no MonoBehaviour: the
host's own `HostPump` calls their `HostTick` each frame. After each load the host checks that every Harmony
patch is applied once ("Patches: N methods, each patch once." in the log); run_tests.sh warns otherwise.

Better Hotkeys itself only gained these seams: `InternalsVisibleTo("BetterHotkeys.Tests")`, and
`Plugin.Hosted` / `HostTick` / `HostUnload`, which only the test host uses (BepInEx's normal load is unchanged).

## Usage

```sh
tools/run_tests.sh                       # every spec in specs/; the game stays running for the next call
tools/run_tests.sh smoke upgrade_plan    # some specs
tools/run_tests.sh --all                 # specs/ and specs/isolated/
tools/run_tests.sh --quit smoke          # close the game at the end of this call
tools/run_tests.sh --stop                # quit the harness game, restore everything
tools/run_tests.sh --headless smoke      # no window, no graphics, in a private copy of the game
```

Results: `mod/BetterHotkeys.Tests/results/<time>/summary.txt` (human), `results.json` (every step: expected,
observed, timing), `LogOutput.log` (the BepInEx log of the run). The summary is also printed. A call with several
missions has one folder per mission (`<nn>-<label>/summary.txt`, `results.json`, screenshots) and a top
`summary.txt` that totals them.

The game is launched once and then reused: a call leaves it running with the harness idle (`--keep` is accepted
and does nothing; it is the default). An idle harness game closes itself after `IDLE_QUIT` seconds (default 1800);
the next call then restores the session. `--quit` closes it at the end of a call, `--stop` at once. One caller
at a time: a second `run_tests.sh` waits for the first (`~/.cache/bh_tests_session.lock`), so several agents can
share the game.

The harness game is silent for as long as the harness runs in it, tests or idle: the harness sets Unity's
`AudioListener.volume` to 0 (a runtime value, never saved, so `config.dat` is untouched and the next normal launch
has its sound). Only the first seconds of a launch, before the harness loads, can be heard.

### Headless

`--headless` plays the specs without a window or graphics. It never takes the focus and doesn't use the installed
game: `tools/headless.sh` makes a private copy with its own `config.dat`, BepInEx folder and Proton prefix in
`~/.cache/bh_headless` (about 1 GB, large files are links) on the first use and again after a game update.
Steam has to be running. The game closes at the end; `--keep` leaves it open for the next headless call.

The full suite runs fastest as two games side by side, which needs 18 GB of free memory:

```sh
tools/run_tests.sh --headless --all --part 1/2 & tools/run_tests.sh --headless --all --part 2/2 & wait
```

- **Some specs need graphics.** They have `"needsGraphics": true`, and a headless run lists them as skipped. Run them
  without `--headless` before a release.
- **No screenshots.** Nothing is drawn, so the `screenshot` steps save nothing. To judge how something looks, use a normal run.
- **The screen is 1434 x 754** on a 1920 x 1080 desktop and can't be changed. Give cursor positions as `world`, or as shares of the screen.
- The test host adds the keyboard and the mouse, which the game doesn't have without graphics (`VirtualInput.cs`), and skips
  the drawing code that would crash (`NoGraphics.cs`, from the DoW-study test bench). After a game update it may refuse
  with "another build of UnityPlayer.dll"; normal runs still work then.
- A game that has grown past 10 GB is started again before the next mission.

### Profile guard

In every run, headless or not, the test host blocks what the game saves or sends at the end of a match: statistics,
achievements, the result and telemetry (`ProfileGuard.cs`). The end sequence and result screen still play. If the guard can't
be installed, no test runs. A match you start yourself in an idle harness game counts as usual.

### What the launcher does

1. Refuses to do anything while a `DawnOfWar4.exe` runs without a live harness heartbeat
   (`BetterHotkeys.Tests/status.json`, rewritten every 2 s): that is the player's game. It never kills a process
   it didn't launch.
2. Builds Better Hotkeys, the harness and the test host. If its own harness game is running with the same dlls,
   it just drops a new request. If the mod or the harness changed, it puts the new builds in `host/` and waits
   (up to 60 s, usually 4 s) for the heartbeat to report them loaded: no relaunch. Only a changed test host (or a
   game started before the host existed) means quitting that game and relaunching.
3. On a launch: backs up `BepInEx/config/BetterHotkeys/` (profile.json, cards.json, conflicts.txt),
   `dow4.betterhotkeys.cfg` and `LogOutput.log`, checksums `Config/config.dat`, puts the builds in `host/`,
   installs the test host alone (`BetterHotkeys.dll` is taken out of `BepInEx/plugins` so BepInEx doesn't load
   the mod too), writes the request, runs `steam -applaunch 2272360`. Once the host is loaded, it leaves
   `BepInEx/plugins` and the latest `BetterHotkeys.dll` goes back.
4. Splits the specs into missions (below), sends them one at a time (`run.json`, id `<run>-<nn>`), waits for
   each `summary-<id>.txt` and copies its results. With `--quit` or `--stop` it lets the harness quit the game,
   then restores the backed-up files byte for byte and checks profile.json, the cfg and config.dat.

Only the first call launches the game (about 3 minutes to the first test). After that a call needs no launch,
rebuilds included, and each mission is a fresh skirmish started from the running one: about 3 s of loading and
6 s of settling, then the tests. The full isolated suite (18 missions) took 7 minutes on 2026-12-20.

## How it works

- **Starting a match**: in the main menu the harness calls the game's own
  `ILoadingManager.StartSingleplayerScenario(scenario, BattleSetup, difficulty, …)` (services from
  `KingArt.GameCore.ServiceLocator`), the call the skirmish lobby ends with. The `BattleSetup` comes from the
  scenario's own slots (`BattleSetup.InitFromBattleSlotsConfig`); the player slot gets the chosen faction and
  hero and no AI, the enemy slot a skirmish AI (switched off by the arena). Purely local: no lobby, no network.
  The start-up "press any key" screen is skipped by pressing Space. A new request with a mission running calls
  `StartSingleplayerScenario` from inside it: the game replaces the battle (any factions, a new `Battle.Instance`)
  without going through the main menu. `MISSION_SWITCH=menu` (request `MissionSwitch: "menu"`) leaves through
  the main menu first (`ApplicationDebugCommandProvider.BacKToMainMenu`), about a minute slower.
- **The arena, in memory**: Harmony postfixes on `ConfigService.TryGetScenarioConfig` / `TryGetBattlePlan`
  patch the objects the game loads for the test scenario (default `HiveCity_HighStratum_mp_2p_01`, "Enduring
  Citadel"): fog off, enemy AI off (scenario flag + the slot's
  `AiConfig`), enemy starting army and hero disabled, optional player upgrades without research. New
  scripting actions (`SpawnUnitScriptingActionConfig`, `SetResourceAmountScriptingActionConfig`,
  `ToggleGatherResourcesScriptingActionConfig`, or any raw game JSON with a `$type`) are built by the game's own
  deserializer (Newtonsoft with `KingArt.GameCore.Utils.JsonUtility.SerializerSettings`) and appended to the
  battle plan's `InstantActions`. `config.dat` is never touched. The edits are undone and redone for each request.
- **Missions**: `run_tests.sh` groups the specs of a call by the settings the first spec of a mission decides
  (scenario, difficulty, seed, the arena's slots, factions, heroes, AI, fog, enemy army); each group is one
  mission, and each spec in `specs/isolated/` gets a mission of its own. So one call can mix factions: the
  `build_menu_*` specs and `isolated/build_menu_layout_*` each get the faction they ask for. Within a mission
  the arena is the union of the specs' arenas, so each spec spawns its own units at its own `spot` and only sees
  own units inside it (`select`, `units`, `autocast` with `unit`). Each spec gets its own in-memory profile.
- **Keys and mouse buttons**: Input System state events on the keyboard or mouse device (`StateEvent.From` +
  `InputSystem.QueueEvent`), so the game's input actions and the mod's `Keyboard.current` / `Mouse.current` polling
  both see them. The events are synthetic; mouse keybinds have not been tested with a physical mouse. The game's background behaviour is set to `IgnoreFocus`, so the test
  steps need no window focus once a mission has loaded. The start-up screen is different: if the harness keeps
  repeating `Start-up screen: pressing Space` after a crash relaunch, focus the `DawnOfWar4` window once. Key
  names in specs use the profile format (`Chord.Parse`: layout characters such as `A` / `²`
  on your layout, Unity key names which are US physical positions, or mouse buttons `Mouse1`..`Mouse5`);
  `{ability-id}` or `pressAbility` takes the key the mod's current command card has for that ability (whatever the
  binding is). The log line `Pressing … -> physical …` shows what was injected. A spec can also bind one of the
  game's own actions directly with `nativeGameAction`; this changes the Input System binding, not the mod's
  `GameActionKeys`, and is restored before the next test and at the end of the run.
- **Profile**: each spec's `profile` (profile.json format) replaces `Engine.Profile` in memory; no `profile` =
  the mod's defaults. The player's profile.json is never read for a test, never written. `Debug.DetailedLog` is forced
  on in memory (`SaveOnConfigSet` off, so the cfg isn't saved).
- **Resources during a test**: `setResource` uses the game's resource commands (`Game.AddResource` /
  `RemoveResource`) and waits until the value is exact. Income is switched off at the start with a
  `ToggleGatherResources` action (`arena.income`).
- **Structures during a test**: `spawnStructure` uses the game's `Game.SpawnStructure` (finished, `LastPhase`).
  (Structures added to the battle plan's start actions crashed the game while loading, once: hence at runtime.)

### Known prerequisite: faction-gated upgrades

Some upgrades are offered by the squad but only start when a faction condition holds; the game then ignores the
request silently. Adeptus Mechanicus: the Skitarii Vanguard's Plasma Caliver option needs **Noosphere network
level 4 achieved** (`HasNoosphereNetworkLevelBeenAchieved`, Level 4, on the unit's slot option, not on the upgrade).
The level comes from network points of connected structures (HQ 3 points, Large Shield Generator 3, range 40;
the HQ's `RequiredPointsPerLevel` is 6, 10, 14, 18, 22, 27, 30, ...: level 4 at 18 points). No scenario or
battle-slot setting gives a starting level (checked: scenario/battle-plan configs, scripting actions), so
`upgrade_plan` spawns 8 Large Shield Generators in a chain south of the HQ and checks the level with a
**setup** step (`"setup": true`): if the arena can't provide it, the test ends as `SETUP FAILED (the arena, not the
mod)` instead of reporting a mod failure. Do the same for any other faction-gated upgrade (check the unit's
`UpgradeSlotData` conditions).

## Spec format

```jsonc
{
  "name": "upgrade_plan",
  "description": "…",
  "spot": [-176, 12, 25],                // x, y, radius: this test's units
  "timeoutSeconds": 180,
  "needsGraphics": true,                 // skipped by --headless (exact layout or resolution); leave out otherwise
  "order": 50,                           // batch order (then name); tests that change slot-wide state go last
  "arena": {                             // merged with the other specs of the batch
    "playerFaction": "AdeptusMechanicus", "enemyFaction": "Necron",   // first spec decides
    "aiOff": true, "fogOff": true, "removeEnemyArmy": true, "removePlayerArmy": false,
    "ignoreUpgradeResearch": true,
    "spawns": [ { "unit": "unit_adm_skivanguard_radium_default", "slot": 1, "x": -176, "y": 12, "count": 2,
                  "spacing": 6, "stance": 2, "passive": false, "unaware": false } ],
    "resources": [ { "slot": 1, "type": "Requisition", "amount": 600, "adjust": "Set" } ],  // at mission start
    "income": [ { "slot": 1, "gather": false } ],
    "extraActions": [ { "$type": "KingArt.BattleLib.BattlePlan.…, KingArt.BattleLib.Public", … } ]
  },
  "profile": { "BuyUpgradePlan": "Ctrl+F8", "UpgradePlans": { … } },
  "steps": [ … ]
}
```

Known-walkable spots on Enduring Citadel: (2, 44), (-176, 12), (289, -156),
(166, 95), (-69, -86), (-152, -348), (147, -213). Player 1 HQ (22, 225), player 2 HQ (0, -265).

Steps (`"do"`):

| Step | Fields | |
|---|---|---|
| `wait` | `seconds` | |
| `note` | `text` | puts a message in the results |
| `buildMenuLayoutCheck` | `on` (default true) | switches on the mod's build menu layout check (it searches the scene once a second, so it is off for players and reset at each test start); the build_menu_layout_* specs use it |
| `multiplayer` | `on` (default true), `fair` | the mod takes the skirmish for a multiplayer match (Fair mode on by default); `fair` checks whether Fair mode is in effect; reset at each test start |
| `select` | `unit` (id prefix), `count` (-1 all), `skip`, `also` (id prefix, all of them after the others) | own units in the spot, by entity id, through the selection manager |
| `cursor` | `world` (`[x, y]` map coordinates) or `screen` (`[fx, fy]`), `focus`, `button` (`down`/`up`), `click`, `after` | moves the game's virtual pointer; with `click`, presses the left button there |
| `press` | `keys` (`"Ctrl+F8"`, `"Alt+{repair}"`, `"CapsLock+Digit1"`, `"Mouse4"`), `holdFrames`, `repeat`, `interval`, `after` | snapshots the state first (for `toggled`, `upgradePlan`, `log since press`); mouse buttons 1-5 are injected as Input System mouse states |
| `nativeGameAction` | `action` (full path, e.g. `InGameCommands/Order_Slot_2`; enabled in the current context), `keys` (one plain key or mouse button), `after` | rebinds the game's own action directly, as the Controls menu would, without touching profile.json; restored before the next test and at run end |
| `pressAbility` | `pressAbility` (ability id), `modifiers` | the card's current key for it |
| `keyDown` / `keyUp` | `keys`, `frames` | injects a press or a release without the usual press/release cycle |
| `alternativeExecute` | `ability` (id), `after` | calls the selected HUD ability button's own `AlternativeExecute` (the right-click handler), not a key |
| `setResource` | `type`, `amount` | exact, during the battle |
| `surrender` | `team` | the player's team gives up: the match ends as in play |
| `uiSize` | `value`: `small`, `medium`, `large` | the game's UI size setting, applied as its settings window does; nothing is written to the player's settings file. Put `small` (or the first value) back at the end |
| `gameSetting` | `key`, `value`, `after` | any of the game's settings, applied as its settings window does; not saved |
| `language` | `value`: a language id (`zh-TW`), `after` | the game's text language, for real (its own fonts and texts); not saved. Put `en-GB` back at the end |
| `galleryLine` | `text` | another text on the gallery card's line, as a longer translation would be |
| `resolution` | `size`: [w, h] | the game in a window of that size; without `size`, back to the player's own screen mode. After `uiSize`, which puts that mode back. Unity remembers the window size in the registry, so these specs are in `specs/resolution`, not in `--all` |
| `barPlace` | `minScale`, `screen`: [w, h] | checks that the buildings bar sits on the unit bar's frame, past the decoration at its left end, and has the HUD's scale, measured on screen |
| `barFade` | `keys` (Escape), `seconds` | presses the key that opens the pause menu, and watches from that frame on: the buildings bar fades out without moving while the unit bar slides away |
| `spawnStructure` | `structure`, `at` ([[x, y], ...]), `slot`, `phase`, `direction` | finished structures, during the battle |
| `attack` | `unit` (enemy prefix), `target` (own structure prefix) | gives those enemies an explicit attack order on that structure |
| `construct` | `option` (start of the construction option's id), `at` [x, y], `queued` | a build order for the selected builders, as the build menu sends it |
| `setHealth` | `unit` (own structure prefix), `percent` | sets an own structure's health; the manual arenas use it to damage the HQ with the warriors passive |
| `move` | `unit` (own prefix), `to` `[x, y]`, `queued` | issues a real player move request through `Battle.RequestMove`, after selecting the units; the mod's manual-order hook is exercised |
| `snapshot` | `name` | remembers the selection and the log position (for `group sameAs`, `selectionIs`, `log since <name>`) |
| `profile` | `set` | merges keys into the in-memory profile |
| `profileFile` | `set` | writes `profile.json` on disk (the test profile plus these keys), for live reload |
| `dump` | `unit`, `max` | abilities (auto-cast) and upgrade slots (costs, availability) into the results |
| `editor` | `unit`, `slot`, `tab`, `faction`, `capture`, `click`, `setField`, `value`, `openKey`, `close`, `reopen`, `settle`, `contains`, `lacks` | drives the in-game editor without a mouse |
| `chat` | `after` | switches the match chat on in the skirmish (the game gives it to multiplayer matches only); Enter then opens it, Escape closes it |
| `reserve` | `unit`, `from` (`production`, the default, or `field`), `enter`, `at` [x, y], `timeout`, `hold`, `after` | brings a unit out of the reserve (Space Marines, Necrons) and waits until it is selectable: produced into it, or an own unit sent in and deployed again (same entity). Necrons must go in through a structure (`enter`: `bdg_nec_hq`; the plain action leaves them stuck in deployment) and come out beside their first teleport exit, not at `at` |
| `stats` | `kind`, `id`, `contains` | checks the editor's computed stats for an item |
| `screenshot` | `name` | writes `shot-<name>.png` into the test result folder |
| `assert` / `waitUntil` | `what` + fields below, `timeout`, `optional` | |

Any step can carry `"setup": true`: if it fails, the test stops there and is reported as a setup failure.

Checks (`"what"`): `uiText` (`contains`, `lacks`: the editor's currently drawn texts), `repairers` (every selected unit has a repair ability), `units` (`unit`, `min`/`equals`, `structures`: count own structures instead of units), `positions` (`unit` prefix: world x/y of own and enemy entities, `min` count), `order` (`unit` prefix, `equals`/`notEquals` current `UnitOrderType`), `health` (`unit`, `type`, `min`/`max` health ratio), `resource` (`type`, `equals`/`min`/`max`, `tolerance`),
`income` (`gather`, `maxNetIncome`), `selection` (`count`, `include`, `exclude`, `allOwn`: every own unit with
that prefix, minus `exclude`, is selected; `notNear`: `[x, y, radius]`, no selected unit within that map circle), `selectionIs` (`snapshot`), `autocast` (`ability` text, `on` or
`toggled`, `unit` or the selection), `upgrades` (`upgrade`, `perSquad` in selection order main first, `total`,
`state` any/installed/upgrading), `upgradePlan` (`unit`, `upgrade`, `plan`: the plan rule computed from the costs
and resources captured just before the last key press, compared with the new upgrades per squad and the
resources spent), `noosphere` (`min`, `max`, `slot`: Noosphere level achieved), `card` (`contains`, `lacks`: the engine's current card entries, with kind, slot, order, chord, blocked, owned, passive and the HUD badge's shown key), `log` (`contains`, `since` press/start (this mission)/launch (the game's whole log)/snapshot, `absent`), `group` (`group`, `count`, `sameAs`), `stance` (`equals`), `camera` (`centered`: the main selected entity in the middle of the screen or not), `attackMoveMode` (`active`: the game's `UnitAttackMoveInputMode.IsAttackMoveActive()`), `appState` (`equals`/`notEquals`: the game's application state, `Paused` with its pause menu open), `chat` (`contains`/`lacks`: the chat's state, `chat open, box selected, layer on, ... focus ..., text '...'`), `gameAction` (`action`, `keys`, `absent`: the key chords an enabled game action has now), `research` (`research`, `state` started/locked/not started), `file` (`name` in the mod's config folder, `contains`). `autocast` also takes
`unchanged`; `log` takes `count` (at least that many lines). Key tokens: `{ability}` is the card's key for it, `{slot:Order_Slot_5}` the
game's own key for that slot. A test that starts with the game paused first closes the pause menu.

## Specs

The isolated specs live under `specs/isolated/` (the default run only reads `specs/*.json`): they spawn
builders, heroes or extra units that would change other specs' shared arena (`select_all_army`,
`box_select_builders`, ...). They are the stable gate. The default suite shares one arena and is flaky; rerun
a default failure alone before treating it as a regression.
Run them explicitly:

```sh
tools/run_tests.sh mod/BetterHotkeys.Tests/specs/isolated/*.json
```

Each isolated spec runs in a mission of its own, in the same game. On 2026-12-20 the suite passed 17/18 in
7 minutes; `auto_group_type` lost a `setResource` race with income (5023.6 for 5000) and passed on a rerun. Rerun a
failure alone before treating it as a regression.

`specs/patch_failure/` checks the mod after a game update breaks some of its patches. It needs the failures asked
for, gets a launch of its own, and closes the game at the end:

```sh
FAIL_PATCHES=Patch_AllHotkeyHandlers,Patch_SaveBindingOverrides,Patch_StanceModule \
    tools/run_tests.sh mod/BetterHotkeys.Tests/specs/patch_failure/patches_missing.json
```

The table below highlights selected specs. Every `specs/*.json` is also run by default and carries its own `description`.

| Spec | Covers |
|---|---|
| `arena_default` | the default batch starts on Adeptus Mechanicus with the player's HQ (order 1 anchor) |
| `smoke` | match starts, a spawned Datasmith is selectable, Alt + its Repair key toggles Repair auto-cast |
| `upgrade_plan` | Noosphere level 4 (setup), 2 Vanguard squads, 90 requisition, no income, plan 3x Plasma Caliver (20 req + 2 power each): exactly 4 calivers, squad 1's 3 before squad 2's 1, nothing more without money, the rest once money is back |
| `upgrade_plan_unavailable` | without the Noosphere network (order 10, before `upgrade_plan`): the mod logs the Plasma Caliver as unavailable ("Requires Network Strength 4"), requests nothing, spends nothing |
| `select_all_army` | every own unit and hero selected, no Datasmith (builder) |
| `editor_escape` | Escape closes the editor without the game also opening its pause menu (`appState` not `Paused`) |
| `select_all_army_tchnoarch` | the Technoarcheologist is army: SelectAllArmy selects it without the Datasmith, and the idle-builder key set to every builder picks the Datasmith, never it |
| `control_groups` | `Several` keeps B in group 1 when it joins group 2; group keys select the groups; `CapsLock` + 1 takes B out of group 1 |
| `slot_keys` | generic layout: Repair's slot on Ctrl+F9 fires it, the old key doesn't, Shift + key still fires |
| `ability_unit_overrides` | ability override, then a unit override that wins over it |
| `several_units` | `Single`: two Technoarcheologists, one servo-skull cast per press, the second press uses the other, selection kept |
| `multicast_off` | multicast off by default, also with a 1.3 profile holding the old default `All` or a global `All`: the mod leaves the ability command alone, the game makes both squads cast |
| `multicast_off_repair`, `multicast_all_repair` | two Datasmiths, Repair on a damaged building: off, the game sends one; `All` on the ability sends both |
| `shared_keys_conflicts` | a Shared key on Tab fires silently and switches the game's Tab off; unshared it warns; two buttons on one key go to `conflicts.txt` |
| `building_keys` | a building key selects the HQ |
| `deploy_reserve_key` | the deploy-reserve key reaches the mod (the default arena is Adeptus Mechanicus, which has no reserve: this spec checks the key path only) |
| `retreat_key` | the game's own retreat key retreats a squad (game-owned) |
| `buy_plan_key_on_game_key` | the plan key on U takes U from the game's wargear-menu action, reported |
| `live_reload` | `profile.json` edited on disk mid-battle is reloaded, its new key works (last: order 99) |
| `build_menu_key_context` | Necron: a build menu item's own key does nothing with the HQ or a unit selected, before and after the menu was open; with the menu open it places the structure |
| `building_plan_number` | a power node plan that keeps another faction's generator numbers its own as #1 and #2; a Global key you changed has Revert to game key in its rebind popup, which puts the game's key back (none on a game key) |
| `isolated/build_menu_layout_<faction>` | one per faction (`adeptusmechanicus`, `necron`, `spacemarine`, `ork`), each run on its own: the HUD's build menu (its cards on screen, row by row, each with its slot key) is the editor's, cell by cell (`Editor build menu layout matches the HUD`); screenshots of the HUD menu and the editor's. Faction menus (Necron, Space Marine) are drawn by DisplayOrder, not slot order; their specs press B and click the Build Menu bar's arrow (B leaves the panel folded), the builder specs select a builder and press B |
| `isolated/building_upgrade_keys` | a building's upgrades: the key set for one building, the place's key, and keys for the Power Node's second and third generator |
| `isolated/log_false_warnings` | no warning for what is fine: upgrades on Alt + a key, a building under construction (nor is its Cancel card saved), the game's own actions, an action set to no key; Repair on Alt + a key and a name no action has are still reported |
| `isolated/double_tap_camera` | Quick double tap on the idle builder key, and on a building key that selects all: the camera goes to the main one; slower presses go on to the next |
| `isolated/buildings_bar_hides` | The buildings bar is hidden while the pause menu is open, back after it, and hidden once the match ends |
| `isolated/box_select_many` | A box over 9 squads and a builder: builder left out, in one command, the main unit still the game's choice |
| `isolated/select_all_army_many` | Select all army with 32 squads: all selected, in one command |
| `isolated/game_keys_next_battle` | a profile reload applies its game keys and takes the old ones back; run another isolated spec after it to see the rebinds kept across a battle change |
| `isolated/gretchin_autocast` | Ork Gretchin's pre-installed Repair gets Auto-cast at spawn (selected for the check) |
| `isolated/autocast_late` | enabling Auto-cast at spawn mid-battle reaches an unselected Ork Mekboy's Repair (periodic pass) without changing the selection, and Alt + its key turns it off; off by hand sticks |
| `isolated/autocast_right_click` | Auto-cast at spawn applied once; right-clicking the Mekboy's Repair button turns it off and the default does not turn it back on |
| `isolated/idle_builder_cycle` | the closest-idle-builder hotkey selects the repair-capable builder nearest the mouse pointer, then the next nearest, never the construct-only Shootaboy |
| `isolated/select_all_army_ork` | Orks: the SelectAllArmy key selects the Shootaboy (a constructor, but army) and leaves out the workers, Gretchin and Mekboy (builders that repair) |
| `isolated/modifier_game_chord` | a game action rebound to Alt+Q cycles the selection without also firing the plain-Q Attack-Move (modifier guard) |
| `isolated/build_menu_after_ctrl` | the game's build menu slot keys still open the placement after Ctrl was held, after Ctrl + a group key, and after the editor was opened with its Ctrl+Shift key (`PlacementProbe` logs `Construction placement opened`) |
| `isolated/build_menu_item_after_pause` | a build menu item's own key goes to the item of the menu on screen, also after the pause menu made the game build its HUD again (`BuildMenuItemProbe` logs which menu got the key) |
| `isolated/mouse_keys` | Mouse 1/2/3 set stances, Mouse 4 selects the closest idle builder, Mouse 5 retreats through a card ability; the game's Gameplay left/right/middle mouse actions are reported in `conflicts.txt` |
| `isolated/chat_typing` | with the chat box selected, a build menu item's key, a stance key and a chord do nothing and the box stays selected; they work again after Escape |
| `isolated/auto_group_reserve_nec`, `isolated/auto_group_reserve_spm` | a unit of an auto-add type joins its group again when it comes back from the reserve; Space Marines also: one produced into the reserve joins once deployed |
| `isolated/mouse_game_action` | Gameplay/SelectHq rebound to Mouse 4 selects the HQ |
| `isolated/mouse_editor_capture` | the editor's key capture records a mouse button (Mouse 4) |
| `isolated/mouse_attack_move` | the game's own Attack Move hotkey (`InGameCommands/Order_Slot_2`) already on Mouse 4: the card stays game-owned, the editor shows Mouse 4, and the game receives the key |
| `isolated/auto_group_type` | Ctrl+Shift + 1 puts every Vanguard in group 1 and saves the type; Shift + 1 appends the Datasmith and keeps it; produced Vanguards join group 1; Ctrl + 2 takes the old ones out and they are not put back; Ctrl+Shift + 2 on them moves the type to group 2 (every Vanguard there, group 1 keeps the Datasmith) |
| `isolated/auto_group_new_game` | run alone: an auto group saved in the profile fills itself in a new battle; the editor shows the Ctrl+Shift modifier |
| `isolated/wargear_menu_keys` | Chronomancer and Wraiths with shared card/wargear keys: Wraiths' 7 `Wargear_Slot` buttons (repeated options included), no cross-map blocking, the HUD badges showing the engine's key, and the editor's matching menu grid |
| `locale_zh_hant` | with the game really in zh-TW, every setting of the Global tab is in Traditional Chinese, with no language setting and none of the mod's own wording where the game has a term |
| `locale_ko_kr` | with the game really in ko-KR, every setting of the Global tab is in Korean, matching the game's own vocabulary and updating the Close button on language switch |
| `locale_fr_fr` | with the game really in fr-FR, every setting of the Global tab is in French, matching the game's own vocabulary and updating the Close button on language switch |
| `isolated/reset_confirm` | clicking Reset opens a confirmation dialog ("Resets all settings to default. Are you sure ?") with Yes / No; No preserves settings, Yes resets all profile settings, overrides, plans and game key rebinds to defaults |

Not covered by the harness: deploying a reserve unit (only the key path is; deployment was tested by hand in
skirmish). In skirmish only Space Marines and Necrons have reserves: Space Marines press the reserve key, then
one of the produce-from-reserve keys, and the unit can be deployed anywhere in vision once it is built; Necrons
move a unit into their HQ, and it can be deployed around the HQ after a timer. No spec builds that up yet. Online and ranked sessions are
not tested and are not supported; the harness starts a local mission. Windows-run harnesses are not covered.
