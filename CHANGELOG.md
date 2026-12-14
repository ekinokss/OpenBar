# Changelog

Notable releases of OpenBar. Versions are package versions
(`Package.appxmanifest`); the WidBar plugin version is the three-part prefix
of the package version.

## [Unreleased]

- Initial open-source publication of the Agent Pulse source (this
  repository). `0.1.8.1` below is the first source version published here;
  earlier entries summarize the pre-publication release history.

## [0.2.0.0]

- Product renamed from Agent Pulse to **OpenBar** ("OpenCode activity, at
  a glance."): WidBar plugin/display names (plugin.json, MSIX DisplayName
  and AppExtension), flyout/settings/preview text and automation names,
  projects/namespaces/assemblies (`AgentPulse.*` → `OpenBar.*`, executable
  `OpenBar.Widget.exe`), and documentation. The stepped-pulse mark and
  status colors are unchanged.
- Compatibility identities are unchanged: package identity
  (`Ekin.AgentPulse.Widget`), publisher (`CN=AgentPulse Development`),
  WidBar plugin id (`com.ekin.agentpulse`), and settings schema, so
  upgrades preserve taskbar placements and per-instance settings. Package
  version `0.2.0.0` (plugin version `0.2.0`).

## [0.1.8.1]

- Persistent **Mark all read** row in the flyout, visible at zero unread
  completions (`No unread completions.` state).
- Already-read sessions retain their acknowledged state across refreshes
  (watermark-based acknowledgement retention).
- Accessibility pass: larger hit targets, theme application on flyout load,
  improved informational text contrast.

## [0.1.8.0]

- Minimalist "stepped pulse" identity, flat flyout, compact unverified
  indicator, diagnostics pill/panel, grouped settings.

## [0.1.7.2]

- Passive attention monitoring hardening: empty form-only responses no
  longer clear known question/form identities.

## [0.1.7.1]

- Per-request attention verification with a bounded unverified horizon.

## [0.1.6.1]

- Production transport and UI baseline for the 0.1.7 line (cache-warmed,
  bounded-concurrency OpenCode CLI transport).
