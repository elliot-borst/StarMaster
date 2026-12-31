# Design

StarMaster follows the shared design guide in [DesignMaster](https://github.com/elliot-borst/DesignMaster/blob/main/DESIGN.md)
(private). Read that first.

## Differences for StarMaster

Add here only what is special to this project; everything else lives in DesignMaster.

- **Eight colour themes, Orchid by default** (owner decision 2026-12-30, StarMaster #219). StarMaster keeps its theme
  picker (Orchid, Ultraviolet, Hot Magenta, Rose Steel, Dusk, Quantum Amber, Polaris, Aurora) instead of the guide's
  single palette. Every theme must still meet the guide's contrast rules: its faint text is at least 4.5:1 on the
  background and on every card colour. Design sweeps keep the themes and apply their rules to each of them.
  So the Settings page's Appearance card holds this theme picker instead of the guide's "Follow Windows", "Light", "Dark" bar.
- **No light look** (owner decision 2026-12-31, StarMaster #219). StarMaster has no light theme, and none is added next
  to the eight dark ones. Under Windows high contrast, Windows' own colours replace the theme.
- **The second screen is a fitted cockpit display, not a scrolling page** (`web/second-screen.html`). It fills the
  screen with cards and never scrolls, so the guide's page rules (header and menu, columns, page edges, widths) don't
  apply: its screen picker is the menu. Its own minimum text size (`--minfs`) is 12 on the all-in-one screen and 13 on
  the split screens, and its fitting code shortens words before it shrinks figures.
  **Exception, phones only (owner, #228):** where the short side is under 500 px, All-in-one scrolls downwards
  instead. Its cards keep a readable height (one card under another when the phone is upright, the phone grid
  when it is on its side), and no text in them is under 12. Tablets, the split screens and the Screen Designer stay
  one screen without scrolling.
- **The binding editor is a desktop page** (`web/editor.html`), opened beside the app and used with a mouse: compact
  14 px rows, no phone layout.
- **Hover and press follow the theme:** Hover is the raised colour with 13 % of the theme's accent and Pressed with 6 %
  (in Aurora exactly the guide's #24304E and #1D263F); the gradient lightens by 14 % on hover and 28 % when pressed.
- **The second screen's trend widget is a sparkline, not a full chart:** one line, 2 wide, under the big value, with no
  axes, legend or tooltip, because it is read at a glance in the cockpit and nothing points at it; the value is the
  number above it. The line is the theme's second accent, as the eight themes have no chart colours of their own.
  A pause in the readings is a gap, as the guide says.
- Switches, sizes, type and everything else follow the guide.
