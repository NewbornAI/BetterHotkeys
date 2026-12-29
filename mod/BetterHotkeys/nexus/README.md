# Nexus Mods release kit

What to paste where on the Nexus "Upload a mod" form, game: Warhammer 40,000: Dawn of War IV.

## Before a release

1. Set the version to `<version>` in **both** `Plugin.cs` (`Plugin.Version`) and `BetterHotkeys.csproj` (`<Version>`).
2. Commit, then run the full test suite: `tools/run_tests.sh` (check that the game isn't running first).
3. Build the zip: `tools/package_release.sh` → `mod/BetterHotkeys/release/BetterHotkeys-<version>.zip`.
   It holds `BepInEx/plugins/BetterHotkeys.dll` and `LICENSE` and refuses to build if the two versions differ.
4. Tag the release commit `v<version>`. The maintainer handles the merge into `master` and the tag.
5. Confirm the BepInEx pack URL in `description.bbcode` is current.
6. Publish the same zip as a GitHub release `v<version>` on [NewbornAI/BetterHotkeys](https://github.com/NewbornAI/BetterHotkeys/releases),
   with the version's lines from `changelog.txt` as its notes.
7. Do not describe the mod as online-safe, multiplayer-safe, or allowed in ranked play.

## Form fields

| Field | Value |
|---|---|
| Mod name | Better Hotkeys |
| Version | same as the zip (`<version>`) |
| Category | User Interface (or Gameplay if the DoW4 section has no UI category) |
| Summary (max 350 chars) | `summary.txt` |
| Description | `description.bbcode` (Nexus uses BBCode, not Markdown) |
| Requirements → Nexus requirements | BepInEx Pack for Dawn of War 4 (note: "Required, install it first") |
| Requirements → Off-site | none |
| Mirrors / Patreon | none |
| Permissions | MIT. Credit is appreciated; the license requires the notice to travel with the code. |
| Tags | Hotkeys, Interface. Do not use an online-safety tag. |
| Images | in-game screenshots: the editor with a unit card, the conflict list, the Global tab. Screenshots of the game are fine; don't upload the design canvas. |

## Files tab

- **Main file**: `BetterHotkeys-<version>.zip`, version `<version>`, description: "Extract into the game folder (next to DawnOfWar4.exe). Includes LICENSE. Requires the BepInEx Pack for Dawn of War 4."
- Updates: upload the new zip as the main file with the higher version, move the old one to *Old versions*,
  and add the version's lines from `changelog.txt` to the page's Changelog.

## Publish

Save the page **hidden** first, check the description renders (lists, code block, links), then publish.
