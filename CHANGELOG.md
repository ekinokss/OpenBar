# Changelog

Notable releases of Agent Pulse. Versions are package versions
(`Package.appxmanifest`); the WidBar plugin version is the three-part prefix
of the package version.

## [Unreleased]

- Initial open-source publication of the Agent Pulse source (this
  repository). `0.1.8.1` below is the first source version published here;
  earlier entries summarize the pre-publication release history.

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
