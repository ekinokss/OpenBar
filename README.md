# OpenBar

<p align="center">
  <img src="packaging/OpenBar.Package/Images/StoreLogo.scale-200.png" width="96" alt="OpenBar logo">
</p>

**OpenBar — OpenCode activity, at a glance.** OpenBar brings your
OpenCode sessions and
subagent activity directly to the Windows taskbar: a small preview for
at-a-glance status, and a flyout that lists active, waiting and recently
finished sessions across projects. It is a read-only monitoring companion —
it never sends prompts, answers permissions or questions, or changes
OpenCode configuration.

> OpenBar for OpenCode — a WidBar taskbar widget. Not affiliated with or
> endorsed by OpenCode or WidBar.

> **Status:** The source code is publicly available in this repository.
> There is no downloadable binary release yet, and no Microsoft Store
> release is currently available (a Store release is planned). Build from
> source and sign the package locally with your own certificate if you
> want to install it (see [Installation](#installation)). This source
> snapshot is package version `0.2.1.0` (WidBar plugin version `0.2.1`).

Repository: <https://github.com/ekinokss/OpenBar>

## Screenshots

All screenshots use deterministic Mock data (no real sessions). They were
recaptured for the OpenBar rebrand (0.2.0.0) in an isolated test VM after
in-place upgrade from Agent Pulse 0.1.8.1:

| | |
|---|---|
| ![Active sessions](docs/screenshots/mock/flyout-active-dark.png) | ![Root with subagents](docs/screenshots/mock/flyout-subagents-dark.png) |
| ![Question waiting](docs/screenshots/mock/flyout-question-dark.png) | ![Permission waiting (stale feed)](docs/screenshots/mock/flyout-permission-dark.png) |
| ![Finished sessions](docs/screenshots/mock/flyout-unread-dark.png) | ![Light theme](docs/screenshots/mock/flyout-active-light.png) |

The earlier unverified-only and mixed confirmed+unverified captures are not
restored: the Mock provider marks all of its attention as verified by
construction, so those states cannot be synthesized with deterministic Mock
data. See [docs/DESIGN.md](docs/DESIGN.md) for the design.

## Features

- **Taskbar preview** — active count, needs-you count and unread completions
  at a glance, in Compact or Comfortable density, with the authentic OpenCode
  spinner for running work.
- **Passive attention monitoring** — sessions waiting on a permission,
  question or form are detected without booting dormant OpenCode locations or
  starting MCP servers. Permission queries are issued only for sessions in the
  fresh active-session map; inactive sessions are checked with the
  non-booting form endpoint only.
- **Honest uncertainty** — confirmed waiting sessions are counted separately
  from unverified observations. An empty form response from an unloaded
  location is never treated as proof that a question resolved; retained
  requests stay unverified for up to 30 minutes instead of disappearing or
  being falsely confirmed.
- **Parent/subagent hierarchy** — subagents render indented under their root
  session with their own status and timestamps.
- **Native mark read** — verified, per-session and bulk acknowledgement of
  unread successful completions through OpenCode's `session.view` watermark,
  with confirmation, progress, cancellation and partial-coverage reporting.
  Mark read never answers a form or replies to a permission.
- **Per-instance settings** — each taskbar copy has its own data source,
  refresh interval, density, project filter and stale threshold.

Status colors are consistent everywhere: **cyan** = active, **amber** =
needs you, **green** = finished, **muted** = idle or unknown.

## How attention monitoring works

OpenBar follows a passive-monitoring design (details in
[docs/OPENCODE-INTEGRATION.md](docs/OPENCODE-INTEGRATION.md)):

- **Candidate discovery** — sessions are enumerated globally (newest 300),
  merged with the active-session map, previously pending sessions and direct
  parent/child context, then bounded to 24 candidates per refresh.
- **Permission admission** — the permission endpoint boots a dormant
  OpenCode location, so it is queried only for sessions admitted by a fresh,
  successful active-session map. There is no historical permission polling.
- **Form authority** — the form endpoint does not boot locations, so every
  candidate is form-checked. An empty form-only response is ambiguous and
  never clears a known question/form on its own; it is retained unverified
  until positive evidence, a 404, authoritative absence, a terminal outcome,
  or the 30-minute unverified horizon.
- **Per-request verification** — verification is tracked per request, not
  per session, and only currently confirmed request identities drive the
  Needs-you count and notification pulses.
- **No location initialization for monitoring** — passive refreshes do not
  initialize dormant locations or start MCP servers.

The flyout summary always separates the confirmed Needs-you count from a
secondary unverified indicator. Full coverage breakdowns (checked/total,
failed, skipped, form-only, expired) live in the diagnostics tooltip/panel
behind the connection pill, not in a permanent footer.

## Architecture

```text
src/OpenBar.Core/          models, settings, state builder, providers,
                              attention monitor, mark-read services, presentation
src/OpenBar.Widget/        WinUI 3 WidBar plugin: preview, flyout, settings
packaging/OpenBar.Package/ MSIX packaging project and tile artwork
assets/brand/                 logo vector sources (see docs/IDENTITY.md)
tools/OpenBar.Probe/       read-only provider smoke test
tools/brand/                  brand asset generator (Python; see docs/IDENTITY.md)
scripts/                      build, test, verification and probe helpers
docs/                         architecture, integration, testing, deployment
```

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for the full design.

## Requirements

**To run OpenBar:**

- Windows 11 (build 22621 or newer)
- [WidBar](https://apps.microsoft.com/detail/9PKLDNM83TP9) — the widget targets
  the WidBar SDK 2 host generation (built against WidBar.SDK 2.3.0; minimum
  host assembly version 1.0.0)
- Microsoft Windows App Runtime 2.6.x
- [OpenCode](https://opencode.ai) CLI on PATH (or set its path in settings)
  for live data; Mock mode needs no OpenCode install

**To build from source:** see [CONTRIBUTING.md](CONTRIBUTING.md) - .NET SDK
10.0.405 (pinned in `global.json`; later 10.0.4xx patches roll forward) and
Windows SDK 10.0.26100 (`makeappx.exe`, `makepri.exe`, `signtool.exe`). The
Store bundle is built source-only with `scripts/build-store-package.ps1`
using those official Windows SDK tools: the Store manifest is generated from
the tracked canonical manifest, `resources.pri` is generated from the tracked
resources and compiled XAML, and PDB symbol packages are generated alongside
the bundle (no prior OpenBar package or private archive is needed, and no
developer certificate is applied). Visual Studio 2022 with the Universal
Windows Platform Build Tools workload is only needed for the optional
contributor `.wapproj` sideload build.

### WidBar dependency

OpenBar is a WidBar widget: WidBar hosts its taskbar preview and flyout
inside a free space you choose in WidBar's Layout view. The widget ships as
an MSIX AppExtension (`com.widbar.widget`) with plugin id
`com.ekin.agentpulse`, and runs as its own process beside WidBar. Without
WidBar installed, the package still installs but nothing renders.

## Installation

1. Clone the repository, build an unsigned MSIX, then sign it with a personal
   certificate and install it (full procedure in
   [Deployment](docs/DEPLOYMENT.md)):

   ```powershell
   git clone https://github.com/ekinokss/OpenBar.git
   cd OpenBar
   .\scripts\build.ps1 -Configuration Release -TryPackage
   # packaging\OpenBar.Package\AppPackages\<version>_x64_Test\*.msix
   signtool sign /fd SHA256 /sha1 <your-cert-thumbprint> <path-to-msix>
   Add-AppxPackage -Path <path-to-msix>
   ```

   Signing needs a code-signing certificate whose subject matches the
   manifest publisher (`CN=AgentPulse Development` by default), trusted on
   your machine; DEPLOYMENT.md gives the exact `New-SelfSignedCertificate`
   recipe. Never commit certificates or keys.

2. Start WidBar, open **Layout**, refresh free spaces, and add
   **OpenBar** (Developer category) to a free taskbar space.
3. The widget starts in Mock mode. Switch **Data source** to
   **OpenCode CLI** in the widget settings when you are ready for live data.

Package identity is `Ekin.AgentPulse.Widget` with publisher
`CN=AgentPulse Development` (a placeholder that must match your signing
certificate; see Deployment docs before changing it). Upgrades preserve
identity, publisher, WidBar plugin id and the settings schema, so existing
taskbar placements and settings carry over.

## Configuration

Settings are stored per taskbar instance by WidBar:

| Setting | Default | Notes |
|---|---|---|
| Data source | Mock data | Mock is credential-free demo data; OpenCode CLI is read-only monitoring |
| OpenCode CLI path | _(auto-detect)_ | Leave empty to auto-detect `opencode` from PATH |
| Refresh interval | 30 s (10–300) | Read-only polling interval |
| Show idle sessions | On | Idle sessions below current activity |
| Display density | Compact | Compact = one preview line; Comfortable adds detail |
| Project filter | _(all)_ | Substring match on project name/path |
| Stale threshold | 90 s (30–900) | Advanced: feed marked stale after this long without a successful refresh |
| Mock scenario | Parent + subagent | Advanced, Mock source only |

## Privacy, security and performance

- Read-only monitoring: monitoring uses the official OpenCode CLI
  (`opencode api GET ...`) against the background service through a
  cache-warmed, bounded-concurrency transport. The widget never reads or
  stores OpenCode service credentials, transcripts, prompts or permission
  payloads — only session metadata, request ids/kinds and timestamps.
- `GET` requests only, plus the single authorized `session.view` write used
  by mark read after re-verification. No prompts sent, no permissions
  answered, no questions replied to, no sessions created, interrupted,
  archived or deleted.
- No autostart task, Windows service, scheduled task or shell extension is
  created by the package. The package declares only `runFullTrust`.
- Polling defaults to 30 seconds, pauses when no surface is visible, and
  bounds work per refresh (300 newest sessions, 24 attention candidates,
  bounded CLI concurrency), so passive monitoring does not initialize
  dormant OpenCode locations or start MCP servers. Existing locations may
  remain resident until OpenCode evicts them; no memory saving is promised.
- Screenshots in this repository use Mock data only.

## Known limitations

- **Bounded coverage** — only the newest 300 sessions are enumerated and at
  most 24 candidates are attention-checked per refresh. Only sessions in the
  fresh active map receive permission queries; inactive candidates are
  form-checked only. Older sessions (including parents) may be missing; the
  UI marks the list as truncated.
- **Unverified is not resolved** — an empty form response from an unloaded
  location is ambiguous, so known requests may remain “unverified” for up
  to 30 minutes rather than disappearing or being falsely confirmed. The
  diagnostics panel breaks down checked/total, failed, skipped, form-only,
  and unverified counts.
- **Polling, process-local state** — live data depends on the OpenCode CLI
  and background service; active/pending state is process-local to that
  service, which is why the CLI transport is required. There is no SSE
  consumption. The experimental private `serve --stdio` transport is a
  diagnostic/benchmark mode only, not a supported live mode.
- **Availability** — the source is publicly available in this
  repository; there is no downloadable binary release yet and no
  Microsoft Store release is currently available (a Store release is
  planned). Contributor and personal builds use the documented unsigned
  or personal-signing procedure.
- **Accessibility limits** — light and dark themes are the tested paths.
  Windows high-contrast themes are not yet fully verified, and the custom
  status colors do not yet adapt to every high-contrast palette. Names and
  help text are provided for screen readers, but background refreshes and
  action-status updates are not proactively announced; they are available
  through the UI tree for browse-mode reading.

## Development

```powershell
git clone https://github.com/ekinokss/OpenBar.git
cd OpenBar
dotnet restore OpenBar.sln
dotnet build OpenBar.sln -c Release
dotnet test tests\OpenBar.Core.Tests\OpenBar.Core.Tests.csproj -c Release
```

`OpenBar.Core.Tests` is the project's single (complete) test project.
See [CONTRIBUTING.md](CONTRIBUTING.md) for prerequisites, the pipeline
script, and conventions.

## Troubleshooting

- **OpenBar does not appear in WidBar's catalog** — build the widget
  first (so `obj\widbar\plugin.json` exists), rebuild the package, then
  refresh free spaces in WidBar's Layout view.
- **Signature / publisher errors on install** — the signing certificate's
  subject must exactly match the manifest publisher, and the certificate
  must be trusted on the machine before `Add-AppxPackage` (see Deployment).
- **OpenCode CLI not found (live mode)** — OpenBar auto-detects
  `opencode` from `PATH` with a standard npm-global-install fallback; set
  the CLI path explicitly in the widget settings if your install lives
  elsewhere.
- **Stale feed** — check the connection pill in the flyout, then the
  stale-threshold setting (advanced); a successful refresh clears it.
- **“Unverified” instead of confirmed attention** — see
  [Known limitations](#known-limitations).

## Contributing

Contributions are welcome — build/test instructions, conventions, and the
pull-request checklist are in [CONTRIBUTING.md](CONTRIBUTING.md). Please
report vulnerabilities per the [security policy](SECURITY.md) — never
include exploit details in a public issue.
Screenshots must use Mock data only.

## License

Project-authored code is released under the MIT License — see
[LICENSE](LICENSE). Third-party components carry their own licenses (WidBar
template and SDK, Microsoft Windows App Runtime, WebView2, .NET runtime);
see [ThirdPartyNotices.md](ThirdPartyNotices.md) for the full list.
Built packages carry `LICENSE.txt` (the repository `LICENSE`),
`ThirdPartyNotices.md`, and the dependency
license texts inside the MSIX. OpenBar is an independent project and is
not affiliated with or endorsed by OpenCode, WidBar, or Microsoft.

## Documentation

- [Identity and brand](docs/IDENTITY.md) ·
  [Design](docs/DESIGN.md) ·
  [Architecture](docs/ARCHITECTURE.md) ·
  [OpenCode integration](docs/OPENCODE-INTEGRATION.md) ·
  [Testing](docs/TESTING.md) ·
  [Deployment](docs/DEPLOYMENT.md)
- [Changelog](CHANGELOG.md) · [Third-party notices](ThirdPartyNotices.md)
