# Stick and key bindings

How StarMaster handles Star Citizen control bindings, and the rules learned the hard way. Why each bind is where it
is: [bindings-history.md](bindings-history.md). Working on the editor page itself: [HANDOVER-bindings.md](../HANDOVER-bindings.md).

## What lives where

| Thing | Where |
|---|---|
| Code: editor hosting, Save, Deploy, device photos, the check before Deploy | StarMaster: `BindsServer.cs`, `BindsCheck.cs`, `/binds/` and `/api/binds/*` in `LiveTelemetry.cs`, the Bindings tab in `GameSettingsUi.cs` |
| Code: StarMaster's own editor (v202, **Try the new editor**) | `BindsEdit.cs`, `web/editor.html`, `/editor/` and `/api/editor/*`. Written from scratch: never copy anything from the old page into it |
| The profile `layout_ShadowHound.xml` (**source of truth**), the chart, the editor's `web\` files, `photos\` (old editor only) | StarMaster's own folder on the owner's PC: `Documents\StarMaster\Bindings` |
| Reference files, the editor's build tools, the profile's history up to v198 | The private **StarBinding** repo. StarMaster never reads it, and its old profile is archived: never edit or deploy that one |
| Rules, troubleshooting, history | Here |

**Asking Claude about binds, and having it change them (v201, v206):** `StarMasterMcp.exe` is an MCP server that works from
the game's own files, for every player, with or without the editor. It reads the binds the game is using
(`actionmaps.xml`). Its `change_binds` tool goes through the same code as Save to game: preview, the player agrees, backup,
profile first (if there is one), then the game, only while the game is closed. Its stick numbers are the game file's, which
may differ from the profile's. Connect it from the Bindings tab.

**What changed, and when (v206):** `bind-changes.log` in the bindings folder has one row per changed bind: when, version,
action, before -> after, who (the editor, Claude, StarMaster, a restored backup, or in the game itself), and the action's
id. Read it first when the owner asks what a button used to do. Never edit it by hand.

**Do not copy StarBinding's `web/`, `tools/` or `reference/` into this repo.** StarMaster is public and GPL-3.0,
and those folders hold third-party material we have no licence to publish. They stay private until the authors agree or
the parts are rewritten.
For the same reason the editor is not in public installers (owner decision, 2026-12-23): never release a build made with
`build-installer.ps1 -WithEditor` until the authors have licensed it. On a PC without those files the Bindings tab says so.

## Changing a bind

1. Close Star Citizen. In the new editor (Bindings tab > **Try the new editor**), pick the version at the top
   and change the bind.
2. **Save to game.** It saves the profile, then merges it into that version's live `actionmaps.xml`, ready for the next
   start. No Load in the game's menu. The profile wins; binds only the game has stay; anything else that would change is
   listed first. With the game open it saves the profile only: press it again after closing the game.
3. Do the same for the other version (LIVE, HOTFIX) if you play it. The profile itself is copied to every channel and iCloud
   each time, which is the only copy off this PC.
4. Update the chart in the bindings folder, and add a line to the history when the reason matters.

Editing the profile by hand: copy it first (the folder is not a git repo), then press Save to game.

The old editor's **Save** and **Deploy** still only copy the profile, which the game then has to **Load** (Options >
Keybindings > Advanced Controls Customization > Control Profiles > **ShadowHound**). Load wipes in-game binds the profile
doesn't list; Save to game doesn't.

**Backups**: every file is copied before it is changed, into `Documents\StarMaster\Backups\Bindings` or the folder chosen
on the Bindings tab. The newest 50 of each kind are kept, and older ones for at least 30 days while there is room (then one a day). **Restore** there puts one back.

There are two files per channel, and mixing them up causes most false alarms:

- `user\client\0\controls\mappings\layout_ShadowHound.xml`: the saved profile. A copy only; the game doesn't read it until Load.
- `user\client\0\Profiles\default\actionmaps.xml`: what the game actually uses, and what Save to game writes. Binds made in
  game land here and never flow back to the profile. The game rewrites it on exit, so it is only changed while closed.

The two sticks can have different numbers in each version (HOTFIX has them the other way round). Save to game matches them
by their USB ids.

## Rules

- **Never guess an action name.** The game ignores unknown actions without an error. Look the name up in the editor's
  action list or the game's `global.ini`.
- **Check the section as well as the name.** An action in the wrong `<actionmap>` does nothing. 5.0 moved every door and
  port action from `spaceship_general` / `vehicle_general` to `seat_general`, and the old binds died.
- **Unlisted actions use the game's default, which lands on `js1`.** Before renumbering the sticks, write out every
  defaulted joystick action. Skipping this took pitch, yaw and roll off the right stick on 2026-12-22.
- **Compare in both directions.** Check a changed profile against a known-good `actionmaps.xml`, including actions the
  profile does *not* have. Checking only what it has is how the pitch, yaw and roll loss was missed.
- **One action, one button.** The import keeps only the last `<rebind>` for an action.
- **No modifier combos.** Use bare buttons, `tap` or `hold`.
- **At most two `v_set_*_mode` actions on a button.** More turns it into a two-way toggle. Use
  `v_operator_mode_cycle_forward` instead.
- **Watch actions that work in every mode.** `v_ads_toggle` fires in all operator modes, so mining or salvage actions on
  the same button fire along with it.
- **Some real actions do nothing.** In 4.8, `v_lock_all_doors`, `v_unlock_all_doors`, `v_invoke_docking` and
  `v_toggle_docking_mode` had no effect. Use `v_lock_all_ports` / `v_unlock_all_ports` to secure the ship. Look for a HUD
  message or a visible effect before trusting an action.
- **Save to every channel you play**, not only one.

## The check before Deploy

The editor asks `/api/binds/check` first, and lets you cancel or deploy anyway when:

- pitch, yaw, roll or a strafe axis (`v_strafe_lateral`, `v_strafe_vertical`, `v_strafe_longitudinal`) has no stick axis
  in `spaceship_movement`. A blank rebind such as `js2_ ` doesn't count as bound;
- a bound action is in a section where an installed channel doesn't have it, and it isn't also bound in a section where
  that channel does. So old door and port entries kept for HOTFIX give no warning;
- something could not be checked. That is always said, never passed over.

The section list comes from each channel's own `defaultProfile.xml`, inside its `Data.p4k`, so it follows every patch and
each channel is judged by its own version. An action that only a newer channel has is not reported for an older one.
Don't use the editor's `catalog-sc.js` for this: it says 5.0, but still lists the door and port actions in their 4.8
sections. The check does not know about actions that exist but do nothing.

## The owner's sticks

Two VKB Gladiator EVO sticks and no throttle.

| Stick | Number | Flies |
|---|---|---|
| Left | `js1` | Strafe on all axes, speed limiter |
| Right | `js2` | Pitch, yaw, roll, trigger, weapons, mining |

Windows sets the order, and the game reads it at launch. `Game.log` shows it: `Connected joystick0` is `js1`. It was the
other way round until at least June 2026, so older backups use the opposite numbers.

## When something is wrong

| Symptom | Check first |
|---|---|
| A change did nothing | Was it saved to the version being played, with the game closed? |
| Left stick turns the ship | Stick order in `Game.log`. Quick fix in the console: `pp_resortdevices joystick 1 2` |
| Pitch, yaw or roll missing | Are `v_pitch`, `v_yaw` and `v_roll` listed on `js2` in both files? |
| A bind died after a patch | Did the action move section? Compare with the dated `actionmaps.*` files in the backup folder |
| An in-game bind vanished | It wasn't in the profile when the profile was loaded in the game's menu. Add it there |
| An axis is reversed | Invert it in the game's joystick settings |
| The ship barely responds | Speed limiter, freelook, or Right Shift (toggles pitch and yaw) |
| The menu won't capture a button | Unplug other controllers, then fully restart the game |

## After a game patch

Deploy's check names binds whose action moved or went away. It can't see binds made in game, so also:

1. Before loading anything, compare the live `actionmaps.xml` with the newest backup from before the patch. Missing
   binds usually mean actions that moved or were renamed.
2. Find the new section in a published bind comparison such as [Subliminal.gg](https://subliminal.gg/bindings/actions/compare).
3. Add the bind in its new section. Keep the old entry while another channel still runs the older version.
4. Save to game, then test while landed: sticks first, then the changed binds.
