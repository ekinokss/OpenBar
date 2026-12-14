# OpenBar identity

**OpenBar — OpenCode activity, at a glance.** OpenBar is an independent
OpenCode companion. The artwork contains no OpenCode logo,
wordmark or endorsement cues.

## Primary mark: stepped pulse

A bold pulse waveform on a parent baseline spikes, then steps *down* to a
lower child baseline ending in a cyan tip dot. The downward step is the
indented subagent row from the flyout drawn into the waveform; the tip is
the single brand accent ("activity, now"). It replaces the previous generic
dashboard artwork (chart/CPU/RAM/gauge).

Rejected alternatives (kept as records, never shipped): echo pulse
(parent + child spikes — busier at 16 px) and parent/child nodes (reads as a
generic share icon).

## Construction

256-unit master grid (shared by the SVG sources and the PNG generator):

```text
Polyline (stroke 24, round caps/joins):
  (26,128) (74,128) (100,72) (128,180) (150,128) (172,128) (188,162) (224,162)
Tip dot: centre (224,162), r = 17
Mark bbox incl. stroke + tip: x 14.241 (w 227), y 60.192 (h 132)
```

- Parent baseline `y=128`; peak `y=72`; trough `y=180`; child baseline
  `y=162` (single diagonal step + horizontal run into the tip).
- Stroke width `24` = 10.6% of mark width. Never redraw with a different
  weight; scale the whole mark.
- Clearspace: minimum `24` units (one stroke width) on every side; `48`
  preferred. Minimum size: 16 px unplated mark and 16 px plated tile.

## Colour

| Role | Hex | Use |
|---|---|---|
| Pulse Ink | `#0F1B2D` | Dark tile ground; mark on light grounds |
| Pulse Paper | `#F6F8FD` | Mark on ink tiles; light tile ground |
| Signal Cyan (dark) | `#4CC2FF` | Tip on ink/dark grounds (matches in-app dark Active) |
| Signal Cyan (light) | `#006FB8` | Tip on paper/light grounds (4.98:1 on paper) |
| Mono White | `#FFFFFF` | Monochrome variant |

Amber, green and red are reserved for live status inside the widget and must
never appear in the logo, tiles or lockup. The cyan tip is a static brand
accent — it never pulses or changes with session state.

Status semantics inside the app are unchanged: cyan active (braille spinner),
amber needs-you (clock), green finished (check), muted idle/unknown (dot).

## Variants

- **Plated tiles (default):** ink ground, paper mark, cyan tip — the set in
  `packaging/OpenBar.Package/Images/` (50 manifest files).
- **Light tiles:** paper ground, ink mark — alternate set, kept with the
  generator output.
- **Unplated:** transparent ground; paper mark on dark taskbars, ink mark
  on light taskbars. Never cross-pair.
- **Monochrome:** single-colour ink/white marks for tray/print contexts.
- **Lockup:** mark + "OpenBar" + tagline (live Segoe UI text in the SVG;
  outline text before print/external use). Not used in manifest assets.

Small-size compensation (plated target sizes only): mark width 64% at 256 px,
70% at 48 px, 74% at 32 px, 78% at 24 px, 82% at 16 px. Unplated marks always
use 88%.

## What not to do

- Do not recolour the tip amber/green/red, animate the logo, or add dashboard
  clichés, gradients, shadows, outlines or 3D effects.
- Do not use the OpenCode logo/name inside the artwork or imply endorsement.
- Do not stretch, rotate, flip, re-space the step, or change stroke weight.
- Do not place `unplated-light` on dark grounds or vice versa.
- Do not put text inside tile/icon PNGs, and do not mix rejected concepts
  into shipping assets.

## Name

Product name is **OpenBar**, tagline *"OpenCode activity, at a glance."*
The 0.2.0.0 rename from Agent Pulse is display- and project-level: MSIX
identity (`Ekin.AgentPulse.Widget`), publisher
(`CN=AgentPulse Development`), WidBar plugin id (`com.ekin.agentpulse`),
settings schema, and the `%LOCALAPPDATA%\AgentPulse\` runtime-cache
directory are compatibility identities deliberately unchanged so upgrades
preserve WidBar placements and settings. Changing them would be a breaking
identity migration, not a display rename.

## Reproduce

Prerequisites: Python 3.12 + Pillow. No Inkscape/ImageMagick needed.

```powershell
cd <path-to-clone>
python tools\brand\generate_exports.py   # writes assets/brand/exports/
python tools\brand\verify_exports.py     # dimensions, alpha, ICO/SVG, contrast
```

The generator emits the SVG sources in `assets/brand/source/` and every PNG
export from the same geometry constants (`PRIMARY_PTS`). Edit the geometry
there and re-run both scripts; never hand-edit exported PNGs. Copy the
`primary-tile-dark` set over `packaging/OpenBar.Package/Images/` and the
unplated sets over their `AppIcon.altform-*` files to refresh the package
artwork, then rebuild the MSIX.
