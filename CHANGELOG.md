# Changelog

Notable releases of OpenBar. Versions are package versions
(`Package.appxmanifest`); the WidBar plugin version is the three-part prefix
of the package version.

## [Unreleased]

- Initial open-source publication of the Agent Pulse source (this
  repository). `0.1.8.1` below is the first source version published here;
  earlier entries summarize the pre-publication release history.

## [0.2.2.0]

- Local **session hiding and restoration**. Each session row has a discreet
  **Hide** action that appears on pointer hover or keyboard focus, plus a
  right-click **Hide session** menu item. **Hide idle sessions** hides visible
  idle rows without outstanding attention. Hidden rows disappear from the
  flyout and preview immediately without a refresh or reopen.
- **Hidden sessions** settings section lists hidden sessions (title, project,
  and why/when hidden) with per-item **Restore** and **Restore all** actions.
  Hiding is strictly local to OpenBar for the taskbar instance: no OpenCode
  session is modified, stopped, archived, or deleted.
- Hidden sessions are excluded from flyout/preview counters, alert priority,
  and both individual and bulk mark-read actions. Passive monitoring,
  notification tracking, and transport behavior continue unchanged so restored
  or auto-reappearing rows show current state.
- Hidden-while-idle records auto-reappear (and are removed from the store) when
  the session becomes active or requires confirmed/unverified attention.
  Hiding a parent never conceals active subagents or outstanding attention
  requests: exempt descendants remain visible as orphan roots; non-exempt
  descendants are concealed with the hidden parent.
- Per-instance hidden state persists immediately in
  `hidden-sessions.json` under the WidBar instance data directory and is
  mirrored in settings JSON schema v2 (`HiddenSessions`). Existing schema v1
  settings load and migrate without losing values (empty hidden list);
  missing sidecar storage is seeded from the settings mirror.
- Focused visibility regression tests cover individual/bulk hide,
  persistence across restart, individual/bulk restore, auto-reappearance,
  counters, parent/subagent edge cases, mark-read/discovery filtering, and
  settings migration. Package/plugin versions advance to `0.2.2.0` / `0.2.2`;
  runtime dependencies, publishing architecture, and identity are unchanged.

## [0.2.1.0]

- Supported runtime migration: self-contained .NET 10.0.16 LTS (pinned
  .NET SDK 10.0.405) in place of the out-of-support .NET 8 runtime.
- Lean distribution payload: targeted `Microsoft.WindowsAppSDK.WinUI` and
  `Microsoft.WindowsAppSDK.Runtime` 2.6.4 references replace the umbrella
  `Microsoft.WindowsAppSDK` meta-package. Unused AI, ML, Search, Widgets,
  DWrite, Windows ML (`Microsoft.Windows.AI.MachineLearning`), ONNX Runtime,
  DirectML and `System.Numerics.Tensors` assets are excluded via
  `ExcludeAssets="all"`, with publish-time and package-verifier positive and
  negative content assertions for x64 and ARM64. WinUI, Windows SDK/WinRT
  projections, WidBar.SDK 2.3.0 and WebView2 components are retained.
- Packaging: source-only deterministic MakeAppx/MakePri Store bundle
  assembly for the .NET 10 SDK toolchain (standard Windows SDK tooling; no
  dependency on any previously built or privately archived OpenBar package).
  Each architecture's Store manifest is generated from the tracked canonical
  `Package.appxmanifest` with the reserved Store identity, framework
  dependencies and plugin metadata preserved; `resources.pri` is generated
  from the tracked images/notices/plugin/LICENSE and the compiled `App.xbf`
  with all scale, target-size and alternate-form qualifiers. PDBs are built
  and packed into per-architecture `.appxsym` symbol packages alongside the
  `.msixbundle` in the `.msixupload`; PDBs are not placed inside the MSIX.
- Notices updated for the .NET 10.0.16 runtime (MIT + .NET Library License +
  third-party notices), the Windows SDK projection, and a distinct C#/WinRT
  MIT attribution (`Notices\CsWinRT.LICENSE.txt`, verified against upstream
  commit `8649ee3eeb2445ca2a36d80d878ef60b96a6c65d`). The WebView2 notice
  mapping correctly lists only `Core.dll`, `Core.Projection.dll` and
  `WebView2Loader.dll` (no `.winmd` ships); Windows ML/ONNX/DirectML binaries
  are no longer shipped, with the ML license/third-party notices retained for
  completeness only. Package version `0.2.1.0` (WidBar plugin version
  `0.2.1`); reserved Store identity and contributor identity values are
  unchanged.
- No aggressive trimming or Native AOT (PublishTrimmed=false). No functional
  or behavioral source, settings schema or runtime-cache changes (version
  metadata bump only); UI behavior and settings schema v1 are unchanged.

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
