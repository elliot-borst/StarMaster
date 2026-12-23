# Our own binding editor

Approved by the owner on 2026-12-23. Replaces the private editor page, which is mostly third-party work with no licence.

**Goal:** every StarMaster user can see and change their Star Citizen binds, on this PC or on a tablet or phone at home.
**Rule:** written from scratch. No code, data, layout tables or pictures from the old page (`StarBinding\web`, `tools`, `reference`).

## What it is
- One page, `web\editor.html`, embedded in `StarMaster.exe` and served at `/editor/`. "Open the editor" opens it in its own
  app-style browser window (Edge or Chrome `--app`), so it feels part of StarMaster; the plain address works on other devices.
- One screen, the page never scrolls: action list | sticks (pan and zoom) | details. Phones show one of the three at a time.
- StarMaster's theme, followed live.
- Rebind: pick an action, then press the stick button or click it in the picture. Press, tap, hold or double tap. Undo / redo.
- Clashes in plain words while editing.

## Where the truth lives
- **The server does all the thinking.** The page sends its list of changes; StarMaster answers with the resulting binds and
  clashes. One set of rules (`BindRules`) for the page, the MCP server and the tests.
- **With a profile** (`layout_ShadowHound.xml` in the bindings folder): Save writes the profile, Deploy copies it, as before. The
  game keeps only the last rebind of an action, so setting one replaces the action's other rebinds.
- **Without one:** Save writes the game's `actionmaps.xml`, only while the game is closed, after a backup. One rebind per device type.
- A save is refused when the file changed since the page read it.

## Stick pictures
- A device = a picture + a spot per input, matched by USB vendor and product id.
- Built in: our own drawing of the VKB Gladiator EVO (left and right), button numbers from the owner's notes.
- *(Changed in v205: Save and Deploy are one **Save to game** button, photos are gone, and undrawn sticks show a plain list until we draw them.)*
- Any other stick: the player's photo and "press a button, click where it is"; a plain grid until then.
- Spots can be moved on any device. Saved in `editor-devices.json` in the bindings folder.

## Approaches considered
1. **A page StarMaster serves (picked).** Works on tablets and phones, and reuses the server.
2. Inside the WPF window: no tablet or phone use. The app-style window gives most of the feel.
3. Replacing the old page piece by piece: never clearly ours.

## Not in the first version
Compare & Inherit, printing, other games, editing curves and deadzones.

## Rollout
Beside the old page until the owner is happy, then it takes over and every player gets the button.
