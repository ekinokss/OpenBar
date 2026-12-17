# Testing

## Automated tests

```powershell
dotnet test tests\OpenBar.Core.Tests\OpenBar.Core.Tests.csproj -c Debug
```

The suite covers:

| Area | Cases |
| --- | --- |
| Settings | defaults, malformed JSON, round-trip, clamping, enum fallback |
| State builder | active/running/subagent/attention/failed/idle/completed/unknown counts, grouping, depth cap, orphan and duplicate rows |
| Visibility | hide idle while keeping active parents, archived filtering, project filtering, local session hide/restore persistence, auto-reappearance, parent/subagent hide edges, bulk mark-read exclusion |
| Health | stale threshold from last success, disconnected last-known rows, attention availability/partial scope |
| Mapping | session metadata, parent/child, completed/unknown states, pagination cursor, coverage, malformed JSON |
| Provider | bounded cursor pages, active detail fetch, session/active/permission/info failures, cancellation, independent instances, startup recycle |
| Cache-warmed CLI | serialized warm-up, stable cache reuse, bounded concurrency, timeout retry, cancellation, exact view write, cache survival, cache pruning, locked-file preservation |
| Persistent experiment | one process for concurrent requests, exit recovery, restart backoff, exact view write, recycle, runtime cleanup, cumulative metrics |
| Runtime directory | owner lock, stale unlocked pruning, size cap, unexpected-file preservation, app-owned measurement |
| Process environment | child-only `BUN_TMPDIR`/password/config, parent immutability, unique passwords, launcher quoting |
| Lifecycle | exponential backoff, serialized refreshes, manual refresh bursts, pause/resume, disposal |
| Presentation | preview counts, completed/status-limited states, partial attention banners and diagnostics notes |
| Formatting | relative time boundaries |
| Diagnostics | bearer/API-key/query redaction, safe exception text |

Run the suite with the command above; all tests must pass before submitting
changes (see [CONTRIBUTING.md](../CONTRIBUTING.md)). CI runs the same suite
on every push and pull request.

## Build verification

```powershell
dotnet build src\OpenBar.Widget\OpenBar.Widget.csproj -c Debug -p:Platform=x64
```

The build must complete with 0 warnings and 0 errors on the pinned SDK
(see `global.json`) with WindowsAppSDK 2.6.4 and WidBar.SDK 2.3.0.

The build generates `src\OpenBar.Widget\obj\widbar\plugin.json`:

```json
{
  "id": "com.ekin.agentpulse",
  "name": "OpenBar",
  "description": "OpenCode activity, at a glance.",
  "category": "Developer",
  "version": "0.2.2",
  "minHostVersion": "1.0.0",
  "executable": "OpenBar.Widget.exe",
  "previewWidth": 136,
  "configurable": true
}
```

`SessionVisibilityTests` covers focused session-hiding regressions:

- individual hide removes rows and counters immediately;
- bulk hide idle selection excludes active/attention/hidden rows;
- hidden-while-idle auto-reappearance on active or attention transitions;
- records hidden while active stay hidden until restored;
- hiding a parent keeps active/attention subagents visible as orphan roots and
  hides non-exempt descendants; hiding a child leaves the parent visible;
- hidden unread/unverified counts and preview presentation exclude hidden
  sessions;
- `HiddenSessionStore` persistence across restart, individual/bulk restore,
  corrupt-file safety, and missing-file seeding from settings;
- schema v1 settings migration and schema v2 hidden-session round-trip;
- unread discovery filtering excludes hidden candidates before bulk mark-read.

## Live adapter smoke test

```powershell
dotnet run --project tools\OpenBar.Probe -- --mock --json
dotnet run --project tools\OpenBar.Probe -- --live --json
dotnet run --project tools\OpenBar.Probe -- --live --persistent --json
dotnet run --project tools\OpenBar.Probe -- --live --legacy --bun-temp <scratch-dir>\legacy --json
```

`--live` uses the cache-warmed CLI default and prints `transport` diagnostics:
process starts, requests/failures, peak concurrency, cache file count/bytes,
cleanup failures and peak per-process CPU/memory. `--persistent` selects the
experimental private server; it can read shared session metadata but not the
background service's active map or permission/form queues. `--legacy` is the
old unguarded one-process-per-request baseline used only for comparison.

The benchmark and parity harnesses are:

```powershell
.\scripts\acceptance\opencode-transport-benchmark.ps1
.\scripts\acceptance\opencode-persistent-transport.ps1 -SkipSoak
.\scripts\acceptance\opencode-persistent-transport.ps1 -SoakMinutes 60
```

The benchmark creates disposable pending sessions, runs identical CLI and
persistent workloads, saves raw JSON and deletes only those sessions. The
persistent acceptance harness remains for the retained experimental transport.

Artifacts are written under the harness's `-OutputDirectory` parameter
(default: `artifacts\acceptance\<timestamp>` inside the clone, which is
git-ignored).
The harnesses never modify the installed widget or OpenCode settings.

The CLI transport supports the common `opencode` launcher variants via
`--cli`: the npm package executable
(`%APPDATA%\npm\node_modules\@opencode\cli\bin\opencode.exe`), `opencode.cmd`,
`opencode.ps1` (which prefers a sibling `.cmd`), and a standalone Windows
binary. The legacy write path can be verified with `--legacy-write-404` on a
nonexistent session, which must return `SessionNotFoundError` and write no
data for every launcher type.

## Source-level package verification

```powershell
.\scripts\verify-package.ps1
```

Checks project/plugin metadata, manifest and generated `plugin.json` consistency, the excluded/required package dependencies, publish-time lean-payload positive and negative assertions, the source-only Store build script (no baseline/private package dependency, MakeAppx/MakePri manifest and PRI generation, PDB symbol packaging), the tracked MakePri qualifier template, and the authoritative CsWinRT MIT notice bytes. This is not a substitute for an MSIX build.

## Package artifact verification

```powershell
.\scripts\verify-package-artifact.ps1 -PackagePath <path-to-msix>
.\scripts\verify-store-package.ps1 -Mode Store -PackagePath <path-to-msixupload>
```

The contributor artifact checks cover:

- identity, publisher, version and x64 architecture
- `Windows.FullTrustApplication` and `runFullTrust`
- AppExtension `com.widbar.widget`, Id `agentpulse`, Public folder
- plugin id `com.ekin.agentpulse`, SDK generation 2, plugin version/executable
- `Public/plugin.json`, widget exe, Core DLL, WidBar.SDK.dll, resources.pri, notices (including `CsWinRT.LICENSE.txt`), qualified images, WebView2 Core/Projection/loader
- no `AppxSignature.p7x`, no loose PDB inside the package
- absence of excluded AI/ML/ONNX/DirectML/Search/Widgets/DWrite/Tensors payloads, every `Microsoft.Windows.AI.*.Projection.dll`, duplicate root WebView2 payloads and any `.winmd`

The Store verifier additionally checks both x64 and ARM64 packages, exact 11-file `Notices\` set, three framework `PackageDependency` entries, EN-US manifest resource declaration, and the upload's two `.appxsym` symbol packages (each containing `OpenBar.Core.pdb` and `OpenBar.Widget.pdb`). `-PackagePath` is required in both modes.

For a locally signed package, pass `-ExpectSigned` to verify the
Authenticode signature, signer and `AppxSignature.p7x` instead of the unsigned
checks.

## Known limitations of the automated suite

- **Packaged-widget UI paths** (first-run rendering inside a running WidBar
  host, clicking Mark read / Hide / Restore in the flyout and settings) are
  verified manually and with Mock screenshots; automated tests cover the
  underlying services, the exact `session.view` write path, hidden-session
  persistence/filtering, and the presentation model. Probe-based live checks exercise the same Core
  adapter the widget uses.
- **In-place OpenCode executable update** while the widget is running is not
  hot-swapped: the serialized warm-up detects a changed CLI on the next
  widget start.
- **Real model tool-call permissions** during a live run are not generated by
  the suite; controlled pending permission/form queues are created through
  the official service API instead.
- **SSE event consumption** is not exercised: the event endpoint has no
  documented reconnect contract, so polling remains the transport.
- **Long-duration soak** runs (60 minutes against a live service) are manual
  probe exercises, not part of CI.

## Safety assertions checked

- Polling sends only `/api/` GET requests; the only write is the exact
  `session.view` POST with a positive idle watermark.
- No prompt/command/permission-reply/form-answer call exists.
- No credential, token or transcript content is read; titles are capped and
  sanitized, permission payloads are reduced to session ids.
- Session reads are bounded to 300 newest rows; active-session details are capped at 10 extra GETs.
- CLI child `BUN_TMPDIR` is confined to the application-owned cache; the user's
  shared temporary directory is never swept. The experimental private server
  password is generated per child and never logged.
- Provider diagnostics redact tokens, keys, queries and stderr.
- Cancellation disposes timers and process trees.
- Generated artifacts (`bin`, `obj`, `AppPackages`, `artifacts`, logs) are ignored by Git.
