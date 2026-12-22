Handover: the Star Citizen keybinding editor, and what state it is in.

## What you are picking up

Two repos, both on `main`, both clean, both merged today (2026-12-22):

- **StarMaster** (`/opt/data/repos/StarMaster`, PR #124 merged as `d03e34f`) — the C# WPF app. It serves the editor at `http://astralhorizon:8420/binds/` from `C:\GitHub\StarBinding\web`, **off disk**, so editing the page needs no rebuild. `/api/binds/*` handles the profile and deploy targets. The Keybinds tab has a "Keybinding editor" section with "Open the editor" / "Open the folder" and a status line.
- **StarBinding** (`/opt/data/repos/StarBinding`, PR #6 merged as `f843066`) — the binding data and the web UI. A fork of Veanturverse's keybinding sheet, de-branded and re-badged as StarBinding v1.0.0. `web/index.html` is ~34 KB, down from upstream's 95 KB.

Live and verified at both 390x844 and 1600x1000: no console errors, no horizontal overflow, Fit works, 506 binds, 132 actions, both device outlines rendering.

## Read these first

- `StarBinding/CLAUDE.md` — the owner's git standard (feature branch → PR → `gh pr merge --squash --delete-branch`; nobody commits to `main`), and the ShadowHound profile identity.
- `StarMaster/CLAUDE.md` — the release process, and the file-by-file notes.
- `StarBinding/tools/build-veantur-bundle.py` — the builder. 27 steps that regenerate `web/` from the upstream mirror. **Read it before touching anything in `web/`**: almost all of it is generated, and hand edits there are lost on the next build.
- `StarBinding/tools/sb_skins.py` — the five colour palettes.
- `StarBinding/tools/sb-hardware.py` — fetches and converts the 136 device images.

## The things that will bite you

**`web/` is generated.** Change `tools/build-veantur-bundle.py`, rebuild, commit the result. The builder `rmtree`s its output directory every run — `hardware/` is stashed and restored for exactly that reason, because it is the one part of the bundle not sourced from the mirror.

**`wireEvents()` wires 109 controls.** They go through an `on()` helper that no-ops on a missing element. That helper exists because bare `el('id').addEventListener(...)` calls threw on the first removed element and silently abandoned every listener after it — the zoom buttons, Fit, Arrange Boxes and the slot dropdowns were all dead and nothing looked wrong, because rendering and wiring are separate passes. **If you remove markup, do not reintroduce bare `el().addEventListener`.**

**StarMaster is C# 5.** .NET Framework 4.0's `csc.exe`. No string interpolation, no `?.`, no `nameof`, no expression-bodied members, no `System.Text.Json` — JSON is hand-rolled. Grepping for `$"` gives false positives from verbatim strings ending in a regex `$`.

**`build-installer.ps1` has explicit file lists in two places** (app and tests). A new `.cs` must be added to both.

**StarMaster only binds 8420 when elevated**, via the `StarMaster (admin)` scheduled task. Starting the exe over SSH leaves the process alive with nothing listening.

**`gh` is not on this container's PATH.** Use claudecode's: `ssh unraid` then `docker exec claudecode /data/.home/.local/bin/gh`. The hermes `GITHUB_TOKEN` does create PRs now (used it for #6 and #124 today).

**Deploying to AstralHorizon** is a four-hop chain: commit and push from the container, write a PowerShell script, base64 it through `ssh unraid` → `docker exec claudecode` → `scp` to `astralhorizon`, then run it. Read the token from the `GITHUB_TOKEN` line in `/opt/data/.env` and never print it. The PC authenticates with `git -c credential.helper= -c "http.extraHeader=AUTHORIZATION: Basic <b64>"`.

## Test at a phone viewport

Owner rule, 2026-12-22: **browser verification happens at 390x844 as well as desktop before you call anything done.** Desktop-only checks missed real bugs here — thin line art that vanished, a `1fr` column that blew out and scrolled the page sideways, a 356px control bar that pushed the diagram below the fold, and a zoom floor that made Fit useless.

`/opt/data/cache/scratch` is pruned after 24h idle. Anything worth keeping belongs in a repo.

## Open threads

- **The import-status line still truncates** at the right edge on a phone.
- **Binding text is small at 0.177 zoom** — inherent to fitting a 1920px sheet on a 390px screen; you pinch to read it.
- **`kbGameSwitchModal` is dead code.** It was reachable only by dropping a file for a different game, which cannot happen now that the game hub is gone.
- **"Compare & Inherit" was removed** with the Transfer menu. It had residual value — it can compare the current profile against an old backup, not just cross-game. Restoring it means shipping `transfer.js` (69 KB, 89 X4 references) and reworking its copy.
- **Custom Photo is session-only.** Per-device photo uploads work but are not persisted, so they vanish on reload. Making them survive means storing them server-side next to the profile.
- **The default colour theme is still Amber.** Five are available; the choice persists in `localStorage` under `sb-skin`.

## What to do next

Ask Elliot what he wants. If he says "continue", the highest-value open thread is making Custom Photo persist, since it is the only way to get real photographs of his VKB sticks — upstream only ships blueprint line art for VKB, no photos.
