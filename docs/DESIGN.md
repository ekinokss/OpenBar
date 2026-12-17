# OpenBar design system

Companion to `docs/IDENTITY.md` (logo/brand). This spec covers the in-app
visual language shared by the taskbar preview, flyout and settings.
Implementation tokens live in `src/OpenBar.Core/Presentation/DesignTokens.cs`;
status colors in `ThemeColors.cs` / `StatusVisualPolicy.cs`.

## Principles

- Cohesive Windows 11 utility, not a dashboard. Flat surfaces, hairline
  dividers, native WinUI controls and theme brushes. No gradients, no
  decorative animation, no third-party UI dependencies.
- Status is never color-alone: shape (spinner/clock/check/dot) + label +
  pill/meta carry meaning with color.
- Uncertainty is summarized, never hidden and never merged into confirmed
  counts. Diagnostics are one activation away (connection/diagnostics pill),
  not a permanent footer.
- Motion is limited to the existing mechanisms: the shared 80 ms braille
  spinner (glyph text only) and the finite 620 ms preview alert pulse.
  Reduced-motion (OS client-area animation off) freezes both to static
  indicators. No new timers or continuous animation were added for this layout.

## Typography

Font: Segoe UI (WinUI default). Sizes in DIP.

| Role | Size / line | Weight | Use |
|---|---|---|---|
| Flyout title | 18 / 22 (`TitleFontSize`) | Semibold | "OpenBar" header |
| Settings title | 20 | Semibold | Settings page heading |
| Subtitle | 11 | Regular | "OpenCode activity · updated …" |
| Summary value | 20 / 24 | Semibold | Active / Needs you / Finished counts |
| Summary label | 11 | Regular (secondary) | Category names |
| Row title | 13 / 16 | Semibold | Root session title |
| Child title | 12 / 15 | Regular | Subagent title |
| Meta | 10.5 / 13 | Regular (secondary) | Project · status · unread · subagents |
| Caption | 10 | Regular | Unverified indicator, timestamps |
| Section header | 12 | Semibold (secondary) | Settings group headers |

Rules: nothing below 10px in the flyout. Titles ellipsise to one line with a
full-title tooltip; meta is a single secondary-colored line whose status
word is never the ellipsised tail in practice because unread/subagent
suffixes follow it and the automation name always carries the full state.
Long titles remain fully available via tooltip and automation name.

## Spacing and geometry

| Token | Value | Use |
|---|---|---|
| `PageHorizontalMargin` | 20 | Flyout page inset |
| `HeaderTopMargin` / `SummaryTopMargin` | 14 / 12 | Header and summary offsets |
| `SectionSpacing` / `ControlSpacing` | 12 / 8 | Block and inline gaps |
| `GroupPadding` | 10 × 8 | Session row padding |
| `GroupSpacing` | 2 | Between flat group rows (hairline joins them) |
| `ChildIndent` / `ChildDepthIndent` | 18 / 14 | Subagent indent + per-depth step |
| `RadiusCard` / `RadiusSmall` / `RadiusPill` | 8 / 6 / 9 | Cards, controls, pills |
| `HairlineThickness` | 1 | Row dividers |

Session rows are flat: transparent surface, 1px bottom hairline
(`CardStrokeColorDefaultBrush`). Confirmed-waiting roots add a 3px amber
left accent; unread roots a 3px green left accent. Ordinary running/idle
rows have no card chrome. Subagent rows indent with a branch glyph and sit
directly under their root.

## Color and status semantics

| State | Shape | Color (dark / light) |
|---|---|---|
| Active | Braille spinner (animated unless reduced motion/stale) | Cyan `#4CC2FF` / `#003E92` |
| Needs you (confirmed) | Clock glyph | Amber `#FCE100` / `#9D5D00` |
| Finished / unread | Check glyph | Green `#6CCB5F` / `#0F7B0F` |
| Idle / unknown | Muted dot | Tertiary / disabled greys (non-text dot only) |

Informational small text uses `TextFillColorSecondaryBrush` (≥4.5:1 in both
themes). Tertiary is reserved for decorative glyphs/separators; disabled
grey never carries text. Status brushes vs theme surfaces are ≥3:1
(large/graphic) and covered by contrast unit tests. Windows high-contrast
themes are not yet covered by this palette (see README “Known limitations”).

## Summary strip

Three flat cells (glyph + value, label below). No card backgrounds or
borders. The Needs-you cell carries a secondary line `N unverified` when
coverage is incomplete — a count of distinct sessions that could not be
verified (visible retained requests ∪ form-only-unknown ∪ failed, floored
by the coverage candidate count), never added to the confirmed count.
Unknown attention (total check failure) renders as `?`, never a verified 0.
Truncated/missing-active windows append `+` to Active/Finished as lower
bounds.

## Coverage communication

- **Visible:** confirmed count, `N unverified` indicator, connection pill
  (Live/Mock/Stale/Offline), row pills (`waiting`, `waiting + unverified`,
  `unverified`), meta `unread` suffix.
- **One activation away:** the connection pill is a real button toggling a
  diagnostics panel (checked/total, failed/skipped/form-only breakdown,
  retained-unverified sessions, mixed count, expired retentions, session
  window truncation, projects). The same text is the pill's tooltip and
  help text, and the Needs-you cell's help text — reachable by keyboard and
  screen reader, not hover-only. Background refreshes are not proactively
  announced; status is available on demand through the UI tree.
- **Banner:** reserved for genuine health states only — offline (error),
  stale, live-status unavailable, attention checks unavailable, active
  sessions outside the window. Unverified/partial/expired conditions do not
  raise a paragraph banner.
- **No persistent footer.** Transient action status (mark-read progress,
  cancellation, results) appears in a collapsed-unless-active row; the
  permanent viewed-state disclaimer lives in button help text, the bulk
  confirmation dialog and settings diagnostics.

## Controls and targets

- Icon buttons 40×40; action buttons minimum height 40
  (`ButtonMinHeight`), mark-read minimum width 88, mark-all-read 104.
- Individual **Mark read** is always visible on eligible unread rows
  (never hover-revealed), 11pt, with title-bearing automation name
  (`Mark {title} read`) and help text stating it only updates viewed state.
- **Hide** is a discreet per-row text button (10.5pt, transparent, 24px high)
  with `Opacity=0` until pointer hover or keyboard focus; it stays in tab
  order, has AutomationId `hide-session-{id}` and name `Hide {title}`. Each
  row also has a right-click `ContextFlyout` with **Hide session** (available
  to keyboard via the context-menu key). Rows are not removed until the store
  updates and the state rebuilds synchronously.
- **Hide idle sessions** sits beside **Mark all read** in the persistent bulk
  row, 11pt with 40px minimum height, AutomationId
  `hide-idle-sessions`; disabled when no visible idle non-attention rows exist
  or while a read operation runs.
- **Hidden sessions** settings card lists each hidden item (title, project,
  reason, "OpenBar only") with a **Restore** button (AutomationId
  `restore-hidden-{id}`) and a header **Restore all** button
  (`restore-all-hidden-sessions`). Empty state says no hidden sessions.
- Hidden rows are excluded from the summary strip, list counts and mark-read;
  the flyout empty state explains when all sessions are hidden, and the
  diagnostics text includes the hidden count.
- **Mark all read** sits in the unread review header with semibold styling;
  confirmation dialog is safe-default (Cancel), wraps all safety text, and
  preserves progress/cancellation/partial-coverage reporting verbatim.
- Focus: initial flyout focus is Refresh (non-destructive). List rebuilds
  preserve focused control (by AutomationId) and scroll offset; a vanished
  target falls back to Refresh. Escape during a running bulk operation
  cancels after the current session operation. Buttons are not disabled
  while focused (guards make repeat activation a no-op instead).

## Settings

Grouped sections (General / OpenCode / Hidden sessions / Advanced-expander)
with short labels and one-line hints; hints double as control help text. Mock
scenario is visible only for the Mock source; CLI path only for OpenCode CLI.
The unimplemented event-preference control is removed while the serialized
`PreferEventStream` property is preserved for compatibility. Hidden sessions
restores persist immediately (sidecar + settings mirror) while other controls
keep the existing save-on-change lifecycle; schema v2 migrates v1 defaults
without changing existing values.

## Session visibility semantics

Hiding is local to one taskbar instance and never changes OpenCode. Hidden
records use stable session ids. Hidden sessions are excluded from all
counters, list rows, preview counts, alert priority and mark-read; polling,
tracking and transport continue unchanged. Hidden-while-idle records
auto-reappear when the session becomes active or requires confirmed or
unverified attention. Hiding a parent conceals its non-exempt descendants but
keeps active subagents and outstanding attention requests visible as orphan
roots (hidden ancestors are not shown). Hiding a child leaves its parent
visible. Restoring from Settings makes the row reappear across flyout and
preview immediately.

## Preview

Compact (136 DIP): status glyph + primary line (+ secondary when useful).
Comfortable (176 DIP): two lines. Confirmed attention wins, then unread,
then active; unverified-only attention shows `N unverified` explicitly
instead of falling through to idle. Partial coverage keeps the `*`
qualifier in the compact preview (the flyout replaces it with the visible
unverified indicator). Secondary text uses secondary brush; status color
stays on the glyph/dot. Pulse border and reduced-motion behavior are
unchanged.
