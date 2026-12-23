# Bindings history

Why each ShadowHound bind is where it is. The profile started from the **Buzzkiller Dual VKB 4.8** layout and is now
maintained on its own. This is background, not a script to re-apply: the current binds are always in
`layout_ShadowHound.xml` in StarMaster's bindings folder. How to change them: [bindings.md](bindings.md).

**Stick numbers:** left = `js1`, right = `js2` throughout. Entries from before 2026-12-22 were written with the opposite
numbers and have been converted.

Moved here from StarBinding's `CHANGELOG.md` on 2026-12-23. Add new entries here.

## Button reference

- Right stick = `js2`. A2 red = `js2_button3`; pinky D1 = `js2_button5`; mode-select = `js2_button22`; A4 button-hat up/right/down/left = `js2_button11/12/13/14`; POV hat = `js2_hat1`. Trigger S1 (half) = `js2_button1`, S2 (full) = `js2_button2`.
- Left stick = `js1`. A3 hat up/right/down/left/click = `js1_button6/7/8/9/10`; A4 hat up/right/down/left/click = `js1_button11/12/13/14/15`; F1/F2/F3 = `js1_button27/28/29`. Strafe Z axis = `js1_z`.

## SC 5.0: door/port binds wiped + sticks renumbered (2026-12-22)
- **5.0 moved all door and port actions** from `spaceship_general` / `vehicle_general` to **`seat_general`** (in-game: *Vehicles - Seats and Operator Modes*), which dropped the old binds. Re-added there on the same physical buttons: close/open all doors = left B25/B26, lock/unlock all ports = right B23/B24. The old-section entries stay for HOTFIX, which is still on 4.8. Source: subliminal.gg 4.10.3 -> 5.0.0 bind comparison, plus the LIVE `actionmaps.xml` backups of 8 and 19 December.
- **Left stick is now `js1`, right stick is `js2`** (LIVE `Game.log` and `actionmaps.xml`). Every bind in the profile was renumbered to match; no physical button changed.

## Keyboard shortcuts saved in the profile (2026-12-23)
Delete = `v_flight_advanced_hud_toggle`, Insert = `v_toggle_all_doors` (in `seat_general`, its 5.0 section), Left Arrow = `hmd_lens_display_toggle`. The owner set these in game, and loading the profile wiped them because it didn't list them.

## Right-stick defaults made explicit (2026-12-23)
The renumbering above broke pitch, yaw and roll. The profile never listed them: it relied on the game's joystick defaults, which always land on `js1`, now the LEFT stick. All 27 such actions (pitch/yaw/roll, view and turret aim, missile launch, quantum engage, mining and salvage fire, menu controls) are now written out on `js2`, copied from the known-good LIVE config of 19 December.

## Docking request and all-doors in their current sections (2026-12-23)
The check before Deploy found two dead binds. Both were added in the section the game uses; the old entries stay.
- `v_toggle_docking_request` (left A3 hat right, `js1_button7`): 5.0 has it in `spaceship_docking`, not `spaceship_movement`.
- `v_toggle_all_doors` (Insert): 4.8 (HOTFIX) has it in `spaceship_general` and `vehicle_general`, not `seat_general`.

## 1. Landing/docking/VTOL cluster on the LEFT A3 hat (no modifiers)
`js1_button6/7/8/9/10` = up/right/down/left/click. **up=VTOL** (`v_vtol_toggle`), **down=landing gear** (`v_toggle_landing_system`), **left=auto-land** (`v_autoland`, alone — was sharing with docking and got hogged), **click=freelook** (`v_view_freelook_mode`), **right=free**. All FPS/EVA + head-tracking stripped off this hat (M+KB on foot; no TrackIR). Docking is keyboard Alt+N (the dead `v_invoke_docking`/`v_toggle_docking_mode` were unbound).

## 2. Red button A2 (`js2_button3`): tap = ADS toggle, hold = max zoom
`v_ads_toggle` → tap; `v_ads_stable_max_zoom_hold` → hold. WG3 fire (`v_weapon_preset_fire_guns2`, chart's "WG3", 0-indexed `guns2`) unbound. **Gotcha:** ADS lives in `spaceship_view`, which is NOT operator-mode-gated → it fires in every mode, so don't pile mode-gated actions here (see deltas #5 and the mining move).

## 3. Decouple stays on pinky D1 (`js2_button5`)
`v_ifcs_vector_decoupling_toggle` = Buzzkiller default, kept. Documentation only (earlier iterations shuffled it).

## 4. Swap trigger stages + scan on both
Half-pull (`js2_button1`) = **WG1** (`v_weapon_preset_fire_guns0`, all weapons); full-pull (`js2_button2`) = **WG2** (`v_weapon_preset_fire_guns1`). (Buzzkiller had these reversed.) Scan (`v_scanning_trigger_scan`) was bound to both stages — but per the dual-rebind limit it effectively only fires on the full pull. The unused half-pull bind was removed 2026-12-22.

## Activate Jump Point on the trigger (added 2026-05-31)
`v_toggle_jump_request` (in-game *Jump Drive – Request Jump*) moved from `js1_button4` → **`js2_button1`** (the trigger). This is separate from quantum (QT uses SC's built-in hold-primary-fire). Trigger now hosts fire + scan + jump, all context-gated (matches Buzzkiller 4.8).

## Ship lock = PORTS, not "doors" (resolved 2026-06-03)
`v_lock_all_doors`/`v_unlock_all_doors` are **DEAD in 4.8** (no HUD message, no effect — a friend opened a "locked" door). The functional lock = **`v_lock_all_ports`/`v_unlock_all_ports`** on right **B23/B24** (gives "Ship Ports Locked/Unlocked"). Right **B25/B26 are free** (former gravity-comp + the dead door-lock attempt, both unbound). Physical open/shut doors = `v_open_all_doors`/`v_close_all_doors` on left B26/B25.

## Right-stick cleanup (2026-06-03)
- Bombing HUD range removed from left B23/B24 → those now do **scan focus** only (`v_inc/dec_scan_focus_level`). (Step actions can't go on an axis, so the free `js1_z` couldn't host them — `js1_z` = mining throttle / salvage spacing.)
- Gunnery PIP toggles removed from right B27/B28/B29 (`v_weapon_pip_prec_line_toggle`, `v_weapon_pip_toggle_lead_lag`, `v_weapon_ui_scale_toggle`).
- **Master power** (`v_flightready` ×2) moved off left A4-click (B15) → **right B27**. `v_power_set_on` was removed (it re-asserted power and fought flightready's toggle-off → "powers on but not off"). B27 = `v_flightready` only, toggles cleanly.
- **ATC call** moved from left B4 → **right B28**: `v_atc_request` (single) + `v_atc_loading_area_request` (`multiTap="2"` double-tap).
- **Staggered fire toggle** added to **right B29**: `v_weapon_staggered_fire_toggle` (new to `spaceship_weapons`; Buzzkiller had it on a modifier — we use a bare button).
- **Mining fracture/extract** (`v_toggle_mining_laser_type`) moved off A2 → **right B4** (A2's ADS double-fired with it). B4's push-to-talk was unbound (user doesn't use stick PTT). **Confirmed 2026-06-16: binding one action to two buttons does NOT import — SC keeps only the last `<rebind>`.**

## 5. Missile-cycle off A2 → hat-up (`js2_button11`)
`v_weapon_cycle_missile_fwd` moved to hat-up so A2 is pure ADS/zoom (it was double-firing with ADS in Missile mode). `v_weapon_preset_attack` unbound off `js2_button11`. Forward-cycle only (no `_back` action exists; don't guess one).

## 6. Rename profile to "ShadowHound"
Filename `layout_ShadowHound.xml`; `profileName="ShadowHound"` (no spaces, for `pp_rebindkeys` console safety); in-game label "ShadowHound"; description notes "Diverged from Buzzkiller Dual VKB base". The JoyToKey config was likewise renamed `ShadowHound.cfg` — everything in the setup is consistently "ShadowHound".

## 7. Operator-mode CYCLE on B22 (`v_operator_mode_cycle_forward`)
Single tap of `js2_button22` cycles operator modes (incl. scan) via the real cycle action in `seat_general`; hold = master-mode switch (`v_master_mode_cycle_long`). **Lesson:** stacking 3+ `v_set_*_mode` on a bare button makes it a 2-way toggle and breaks hold-detection — Buzzkiller deliberately kept ≤2. Found the cycle action via `global.ini` `~action(seat_general|v_operator_mode_cycle_forward)`.

## 8. Left A4 hat → lights cluster, no modifiers
`js1_button11/12/13/14/15`. **up=LAMP** (`v_light_amplification_toggle`), **left=headlights** (`v_lights`, moved off a modifier). down/right/click = **free** (the power-allocation triangle moved to F1/F2/F3; master power moved to right B27). **Lesson:** the `v_engineering_assignment_*_max` actions don't fire alone in 4.8 — `_increase` is what works (keep `_increase` on tap, `_max` on hold) — though these allocation binds were ultimately removed here.

## 9 + 10. F1/F2/F3 = per-system power toggle (simplified)
`js1_button27/28/29` = **single press** = power on/off for **thrusters / weapons / shields** (`v_power_toggle_thrusters` / `_weapons` / `_shields`, in `spaceship_power`). Increase + max are **unbound** — one button, one press, one toggle. (History: tap-raise/hold-toggle and hold-set-max both fought SC's short hold-threshold and "kept screwing out"; the single-press setup is what stuck. Self-repair-on-hold was dropped.)

> **KEY LESSON — profile vs in-game drift:** ShadowHound is 4.6-derived but the user runs 4.8, so the in-game menu shows 4.8 *defaults* for any action not set in the profile. When the user describes a binding that isn't in the XML, suspect a 4.8 default rather than editing blind. **And always tell the user to LOAD the profile after an edit before testing** — the live config doesn't update until Load (this masquerading as "hold never worked" wasted real time).
