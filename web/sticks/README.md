# Stick line art

Line drawings of joysticks for the binding editor, supplied by the project owner. Licence: GPL-3.0, like the rest of StarMaster.

| File | Stick |
|---|---|
| `vkb-gladiator-nxt-evo-space-combat-edition-premium-left.svg` | VKB Gladiator NXT EVO "Space Combat Edition" - Premium Left Hand |
| `vkb-gladiator-nxt-evo-space-combat-edition-premium-right.svg` | VKB Gladiator NXT EVO "Space Combat Edition" - Premium Right Hand |
| `virpil-constellation-alpha-prime-left.svg` | Virpil VPC Constellation ALPHA Prime, left hand |
| `virpil-constellation-alpha-prime-right.svg` | Virpil VPC Constellation ALPHA Prime, right hand |

The lines are a mask over one rectangle, so the `fill` of `#line-colour` at the end of the file sets the colour of the whole
drawing, and `#background` what is behind it. StarMaster puts all the files in the editor page (`BindsEdit.Page`), which draws the lines itself in the theme's colour or the one
the player picks. Where each button sits is in `GLAD` (VKB) and `alpha` (Virpil) in `web/editor.html`: when a drawing changes, check it there.
