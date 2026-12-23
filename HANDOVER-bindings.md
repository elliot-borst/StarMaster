Handover: the Star Citizen keybinding editor, and what state it is in.

> **Changed in v198 (2026-12-23):** StarMaster now serves the editor from `Documents\StarMaster\Bindings`, not `C:\GitHub\StarBinding`. After rebuilding the page in StarBinding, copy its `web\` into that folder. Paths below describe the setup before v198.
>
> **Changed in v201 (2026-12-23):** the installer *can* bundle the page, but **public releases don't**: the owner decided on 2026-12-23 to leave it out until Veantur licences it. Only `build-installer.ps1 -WithEditor` adds it. How it works when bundled: the installer carries the page (`{app}\web-bundle`, synced from a StarBinding checkout by `build-installer.ps1`). A fresh install with no `Documents\StarMaster\Bindings\web` serves the bundle, so friends get `/binds/` too; the StarMaster folder still wins when it has a `web\`. With no web root at all, `/binds/` serves an explanatory page instead of a bare 404.

## What you are picking up

Two repos, both on `main`, both clean. The 2026-12-22 handover's six open threads are done — five were built, merged, deployed to AstralHorizon and verified live on 2026-12-23 (the sixth, tiny text at 0.177 zoom, is inherent, not fixable):

- **StarMaster** (`/opt/data/repos/StarMaster`, main, v201) — the C# WPF app. It serves the editor at `http://astralhorizon:8420/binds/` from `Documents\StarMaster\Bindings\web` — or the installer's bundled `{app}\web-bundle` when that folder has no `web\` (v201) — **off disk**, so editing the page needs no rebuild: `git fetch` + `git reset --hard origin/main` in the PC's `C:\GitHub\StarBinding`, then copy its `web\` into `Documents\StarMaster\Bindings`. `/api/binds/*` handles the profile, deploy targets and (v126) the custom photos. The Keybinds tab has a "Keybinding editor" section.
- **StarBinding** (`/opt/data/repos/StarBinding`, main `a680df8`) — the binding data and the web UI. A fork of Veanturverse's keybinding sheet, de-branded and re-badged as StarBinding v1.0.0. `web/index.html` is generated; never hand-edit it. Its `web/BUILD.md` carries the **licence ledger** (what ships, under what — the Veantur editor is a documented courtesy carry; the ask is in Open threads).

What shipped on 2026-12-23, in merge order:

1. **Custom Photo persists** (StarMaster #126 + #127, StarBinding #11) — uploads are stored server-side in `C:\GitHub\StarBinding\photos\` keyed by the device's VID/PID (`/api/binds/photo`, `/photo-delete`, `/photos`, served at `/binds/photos/<file>`; 12 MB cap, sanitised names, >2 MB downscaled in the browser). Reload keeps the photo; Reset deletes it server-side.
2. **The import-status line wraps on phones** (StarBinding #12) — `white-space: normal` in the 900px media query; desktop keeps its single line.
3. **The dead `kbGameSwitchModal` is gone** (StarBinding #13) — markup, guard, wiring and Escape branch removed via builder step 29; the game select switches straight through, undo is the safety net.
4. **Compare & Inherit is back** (StarBinding #14) — `transfer.js` ships again (builder KEEP list; its VV* globals rename via step 13), the modal is re-inserted with SC copy, and card B gained a **backup picker** fed from the vault (`addBackup` dedupes by content signature, so loading never bloats the vault). `compareProfiles` no longer rejects same-game comparisons (step 31) — that was the whole point: diff the current profile against a backup. Entry: export caret menu → Compare & Inherit. **Scope:** the comparison covers the canonical transfer actions (34 for ShadowHound); bindings without a canonical mapping are kept and the summary says "+N Star Citizen binds not covered by the comparison (not listed)". Full-coverage same-game diffing (synthetic canonicals for every action) is the natural follow-up thread — the engine rows are keyed by `canon.ACTIONS`, so it means synthesising canonical entries for unmapped SC actions and making `applyComparePlan` honour them.
5. **The colours are StarMaster's** (v200) — `GET /api/theme`, turned into the page's tokens by `tools/sbtheme.js`. No theme picker in the editor.
6. **The editor can ship inside the installer** (v201, only with `-WithEditor`; not in public releases, owner decision 2026-12-23) — `build-installer.ps1` syncs `C:\GitHub\StarBinding\web` → `web-bundle\` and the installer copies it to `{app}\web-bundle`. BindsServer serves `Documents\StarMaster\Bindings\web` when it has one, else the bundled copy; no web root at all → `/binds/` serves an explanatory page instead of a bare 404. A clean clone without a StarBinding checkout builds without the page (warning printed). Licence: the bundle is a documented **courtesy carry** — full ledger in StarBinding's `web/BUILD.md`.

The modal is also now scrollable with a sticky head/foot (`.kb-modal` overflow-y auto) — at 390x844 the compare modal's Apply button used to be clipped and unreachable.

All five were verified at 390x844 and 1600x1000 against a mock StarMaster, then live on `astralhorizon:8420`: 646 binds, zero console errors, "HOTFIX in sync LIVE in sync". The full compare cycle was exercised end to end: mutate a binding, import, compare against a backup, inherit, apply, undo, redo — the binding set matched the backup exactly.

## Read these first

- `StarBinding/CLAUDE.md` — the owner's git standard (feature branch → PR → `gh pr merge --squash --delete-branch`; nobody commits to `main`), and the ShadowHound profile identity.
- `StarMaster/CLAUDE.md` — the release process, and the file-by-file notes.
- `StarBinding/tools/build-veantur-bundle.py` — the builder. **32 steps** that regenerate `web/` from the upstream mirror. **Read it before touching anything in `web/`**: almost all of it is generated, and hand edits there are lost on the next build. Every patch step is strict: a missed anchor raises, it never skips silently.
- `StarBinding/tools/sb_skins.py` — the five colour palettes (Amber is still the CSS base; Violet is applied by the head script).
- `StarBinding/tools/starbridge.js` — the StarBridge layer: Save/Deploy and channel chips in the command bar, messages, theme polling, photo store. `starbridge.css` + `sb_layout.py` — the one-screen layout and wheel zoom (`python tools/sb_layout.py web` applies them without the full builder).
- `StarBinding/tools/sb-hardware.py` — fetches and converts the 136 device images.

## The things that will bite you

**`web/` is generated.** Change `tools/build-veantur-bundle.py`, rebuild, commit the result. The builder `rmtree`s its output directory every run — `hardware/` is stashed and restored for exactly that reason, because it is the one part of the bundle not sourced from the mirror.

**`wireEvents()` wires 109 controls.** They go through an `on()` helper that no-ops on a missing element. That helper exists because bare `el('id').addEventListener(...)` calls threw on the first removed element and silently abandoned every listener after it. **If you remove markup, do not reintroduce bare `el().addEventListener`.**

**StarMaster is C# 5.** .NET Framework 4.0's `csc.exe`. No string interpolation, no `?.`, no `nameof`, no expression-bodied members, no `System.Text.Json` — JSON is hand-rolled. Grepping for `$"` gives false positives from verbatim strings ending in a regex `$`.

**`build-installer.ps1` has explicit file lists in two places** (app and tests). A new `.cs` must be added to both.

**StarMaster only binds 8420 when elevated**, via the `StarMaster (admin)` scheduled task. Starting the exe over SSH leaves the process alive with nothing listening.

**`gh` is not on this container's PATH.** Use claudecode's: write the script, then `ssh unraid "docker exec -i claudecode bash -s" < script.sh` (the hermes `GITHUB_TOKEN` 403s on PR creation here). The PC's `gh` is logged in as elliot-borst (fine-grained PAT moved to it 2026-12-23; `gh auth git-credential` handles git). The PC's `ssh -T github` hangs — use HTTPS there.

**Deploying to AstralHorizon** is a four-hop chain: commit and push from the container, write a PowerShell script, base64 it through `ssh unraid` → `docker exec claudecode` → `scp` to `astralhorizon`, then run it (the `pcrun.sh` pattern in scratch). Web-only changes need no rebuild — just reset `C:\GitHub\StarBinding`.

**Testing the page in the harness browser has three traps**, all hit on 2026-12-23:
- The mock StarMaster (`/opt/data/cache/scratch/mock-star/master.py`, port 8421) re-copies `web/` **on every start** — but if you edit `web/` without restarting the mock, it serves the old copy.
- The real server sends `Cache-Control: no-store`; the mock sends nothing, so the harness browser caches `index.html` and even `Page.reload(ignoreCache=True)` may serve it stale. **Use a cache-busting query parameter (`?fresh=N`) after every rebuild.**
- The tab can silently end up on `about:blank` between calls — check `location.href` when a query suddenly returns nothing.

## Test at a phone viewport

Owner rule, 2026-12-22: **browser verification happens at 390x844 as well as desktop before you call anything done.** Desktop-only checks missed real bugs here — thin line art that vanished, a `1fr` column that blew out and scrolled the page sideways, a 356px control bar that pushed the diagram below the fold, a zoom floor that made Fit useless, and a modal whose Apply button was clipped out of reach.

`/opt/data/cache/scratch` is pruned after 24h idle. Anything worth keeping belongs in a repo.

## Open threads

- **The licence ask to Veantur is out there.** The editor page (code + hardware images) is (c) 2026 Veantur with **no licence file** — so public installers leave it out (owner decision 2026-12-23). The ask, drafted 2026-12-23: licence the keybinding tool's code and assets under MIT or Apache-2.0 (either is GPL-3.0-compatible). Veantur has no public email/GitHub/Discord — the channels are the site's contact form (veanturverse.com/contact.html), YouTube (@Veantur) and Ko-fi (ko-fi.com/veantur). If a licence lands: drop a `LICENSE` file in StarBinding, update the BUILD.md ledger, done. If it never does: the editor stays private, or we build our own.
- **Compare & Inherit covers only the canonical actions** (34 for ShadowHound). The engine rows are keyed by `canon.ACTIONS`; bindings without a canonical mapping (doors, MFD pages, visor…) are kept and disclosed in the summary, but cannot be diffed or inherited. Full-coverage same-game diffing needs synthetic canonicals for unmapped SC actions — see the scope note above.
- **Binding text is small at 0.177 zoom** — inherent to fitting a 1920px sheet on a 390px screen; you pinch to read it. Not a bug.
- **The X4 / Elite Dangerous / DCS adapters are still not bundled** — `parseAnySimFile` dispatches on the file shape, so an X4 file loaded into Compare would hit the undefined `SBAdapterX4`. SC-only is the design; if that ever changes, the adapters are the mirror's `adapter-*.js`.
- **Nothing here is verified in Elliot's own browser yet** — the live checks ran through the harness. His pass: open the editor, try a photo, a compare, the Violet default.

## What to do next

Ask Elliot what he wants. The highest-value open thread is full-coverage same-game comparison (synthetic canonicals) — it turns Compare & Inherit from "diff the 34 transferable actions" into "diff everything, restore anything", which is what the backup vault is for. Otherwise the repo's original job is available again: new bindings (edit `layout_ShadowHound.xml`, deploy, update the chart, mark custom changes with ★).