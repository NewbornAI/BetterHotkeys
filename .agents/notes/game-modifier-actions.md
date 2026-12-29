# The game's modifier actions

*The Gameplay map has four modifier actions; only two are in the game's Controls menu, and its names for them are misleading.*

| Action | Binding | Controls menu name | Use, tested in game |
|---|---|---|---|
| `Gameplay/Shift` | either Shift | "Left Shift" | Add to group: held with a group key, the game calls `AssignSelectedEntitiesToGroup(n, append: true)` |
| `Gameplay/Control` | either Ctrl | (not shown) | Create group: held with a group key, `AssignSelectedEntitiesToGroup(n, append: false)` |
| `Gameplay/LeftShift` | left Shift | (not shown) | none found: moving `Gameplay/Shift` away, Shift + group key appends nothing |
| `Gameplay/LeftControl` | left Ctrl | "Control" | none found: moved to another key, it + group key creates no group |

Measured with a probe spec (2026-12-20): move one action to a free key with `GameActionKeys`, then press that key or the old one with a group key and read the group. `KingArt.Input.InputModes.UnitSelectionGroupInputMode` (Shift, Control handlers; `CreateQuickSelectGroup(..., append)`) and `UnitSelectionInputMode` (Shift, Control) are the game's handlers, so these keys also drive the selection's own modifiers.

The editor's Global tab lists `Gameplay/Control` (named with the game's "Control" text) and `Gameplay/Shift` on a "Control group modifiers" line, captioned Create group / Add to group, and leaves `Gameplay/LeftControl` out (`GameKeys.Unlisted`, `GameKeys.Extra`, `Editor.GroupModifiers`). The `group_modifiers` spec checks both rebinds. Test traps: groups 5-9 share their digit with the structure select keys (HQ, research, production), and in the game's one-group-per-unit mode putting a unit in a new group takes it out of its old one.

`UI/Enter` (Enter, keypad Enter) is named "Enter" in the Controls menu; it opens the match chat (`InGameChatViewModel.EnterInput`; multiplayer only, which is why pressing it in a skirmish does nothing). The editor doesn't list it.

`Camera/Boost` (Shift) is named "Shift Modifier" in the Controls menu; the name suggests a faster camera while held (not tested). The editor doesn't list it: the cell read "Shift / Shift" (hidden at the owner's request, 2026-12-23).
