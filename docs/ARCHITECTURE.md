# Architecture

## Layers

```text
WidBar host
  └─ OpenBar.Widget (WinUI 3, one plugin object per taskbar copy)
       ├─ PreviewView        compact, static taskbar surface
       ├─ FlyoutView         read-only session tree, local hide entry points and health
       ├─ SettingsView       per-instance JSON settings + Hidden sessions restore
       └─ IActivityProvider  mock or OpenCode
            ├─ MockActivityProvider
            └─ OpenCodeCliProvider
                 └─ OpenCodeCliTransport (shared, reference-counted, default)
                      ├─ serialized warm-up
                      └─ opencode api GET/POST ... with stable BUN_TMPDIR
                           (bounded four concurrent processes, warm cache)

       Experimental/diagnostic only:
       OpenCodeServerTransport
         └─ opencode serve --stdio (shared private loopback server)
```

`OpenBar.Core` has no Windows UI dependency, so state transitions and presentation rules are testable with plain `dotnet test`. `Core/Presentation` turns the immutable `PulseViewState` into display strings, brush keys, banner content and footer text; the WinUI views remain renderers and map the neutral `BannerSeverity` to `InfoBarSeverity`.

## Data flow

1. WidBar creates one `OpenBarPlugin` per placed copy and calls `InitializeAsync`.
2. The plugin reads that copy's JSON settings and acquires a reference-counted lease on the shared cache-warmed CLI transport.
3. The provider performs an initial read-only refresh through the official background service, then polls at the configured interval. Active and permission/form state comes from the background service process, where it lives.
4. The first request is a serialized warm-up; later requests use a bounded process gate (default four) and a stable, warm `BUN_TMPDIR` cache. The first refresh includes a bounded recovery scan of older sessions.
5. A snapshot is published to the plugin on a background thread.
6. The plugin marshals to the WinUI dispatcher and calls the pure `OpenBarStateBuilder`.
7. The preview updates; the flyout updates only while visible.
8. Hide/restore actions update the per-instance `HiddenSessionStore` (persisted to `hidden-sessions.json` in WidBar's DataDirectory and mirrored in settings JSON) and immediately rebuild the preview/flyout state without a transport refresh. Auto-reappearance removes idle-hidden records when the next snapshot shows active or attention state.
9. `DisposeAsync` detaches events, cancels the lifetime token, releases the transport lease and disposes the provider. The warm cache is retained for the next widget start; stale cache files are pruned by age/size.

## State model

`AgentSession` contains only metadata:

- stable session id
- optional parent id
- title
- project name and path
- status: `Running`, `Idle`, `Completed`, `Failed`, `AwaitingAttention`, `Unknown`
- last activity timestamp
- archived flag

`AgentSnapshot` adds connection state, observation time, last successful update, source, a redacted detail, and `AgentSnapshotCoverage`. Coverage records the session scope, whether the cursor enumeration completed, the page window, whether live status and attention were available, the attention directories, and whether active sessions were recovered outside the window.

`OpenBarStateBuilder` applies per-instance settings:

- hides archived sessions
- applies the project filter to name or path
- hides idle rows when requested, while keeping active parents as context
- groups descendants beneath their visible root, with a depth cap and cycle guard
- deduplicates ids, preferring the newest observation
- counts active, running, subagents, attention, failed, idle, completed and unknown
- marks data stale when the last successful refresh exceeds the threshold
- keeps last-known rows when disconnected but marks the feed offline
- propagates coverage and tree-depth truncation to the presentation layer

`OpenBarSettings` schema v2 adds `HiddenSessions` (normalized `HiddenSession`
records: stable session id, bounded title/project metadata, `HiddenWhileIdle`
and `HiddenAt`). Schema v1 JSON migrates without losing any existing settings;
the hidden list starts empty.

`HiddenSessionStore` is the authoritative per-instance runtime store. It
persists immediately to `%DATA_DIRECTORY%\hidden-sessions.json` with
write-temp-then-move semantics; missing/corrupt files load safely as empty.
If the sidecar is missing, the plugin seeds it from the settings JSON mirror;
a corrupt existing sidecar is not reseeded from the mirror. The mirror is
updated whenever a settings change or restore is saved through the settings
dialog (immediate sidecar mutation plus pending settings draft update).
`HiddenSessionPolicy` centralizes pure visibility rules:

- **Excluded from attention:** hidden sessions and non-exempt descendants of a
  hidden ancestor are excluded before visibility, grouping, counters, unread
  state, alert priority, unverified coverage ids, and pulse relevance. Polling
  and notification tracking continue unchanged in the shared hub.
- **Parent/subagent rule:** descendants of a hidden ancestor that are active
  (running outside attention) or require attention (confirmed/unverified
  request or awaiting-attention status) remain visible and surface as orphan
  roots; all other descendants are concealed with the hidden parent. Hidden
  ancestors are never re-added as context rows.
- **Auto-reappearance:** a record with `HiddenWhileIdle=true` (status Idle
  with no attention at hide time) is lifted and removed from the store when
  the session is active or requires attention on a later build. Records hidden
  while active, waiting, finished or failed remain hidden until restored.
- **Mark-read isolation:** `UnreadDiscoveryResult.Candidates` are filtered
  against hidden ids before confirmation and bulk writes; individual mark-read
  guards against hidden sessions. Visible sessions keep existing behavior.
- **Bulk hide:** **Hide idle sessions** selects only visible rows with status
  Idle and no attention, recording `HiddenWhileIdle=true`.

## Threading and lifecycle

- `InitializeAsync`, `Create*Content`, `OnSettingsDraftChanged`, flyout show/hide and `DisposeAsync` run on the UI thread.
- Provider refreshes run off the UI thread.
- `SnapshotChanged` is marshalled with `DispatcherQueue.TryEnqueue`.
- `ActivityProviderBase` serializes refreshes with a semaphore, catches fetch failures into disconnected snapshots, preserves the last successful timestamp and coverage, and applies exponential failure backoff up to five minutes.
- `SetActive(false)` pauses polling when neither the preview nor the flyout is visible; `SetActive(true)` refreshes immediately. The loop re-checks visibility after each delay.
- The plugin also re-evaluates the flyout's last-success age when it opens, rather than trusting the last attempt timestamp.
- No static mutable state is used, so two taskbar copies keep independent settings and providers.

## Multi-instance behavior

Each copy has its own `OpenBarSettings` JSON, view objects and filters. Copies with compatible provider settings share one process-wide `OpenBarHub` and one `OpenCodeCliTransportRegistry` entry, so polling, notification tracking, the serialized warm-up and the bounded process gate run once. Copies with different CLI paths get separate transports. Separate widget processes share the same warm cache directory but have independent process gates; cache files are content-addressed and pruning skips locked files.

The default interval is 30 seconds. The provider pauses when no surface is visible.

## Theme

The custom surfaces use `ThemePalette`, a small Windows 11 light/dark palette for text, status dots and cards. Views re-apply their brushes on `ActualThemeChanged` and on `Loaded`. Standard WinUI controls (buttons, text boxes, number boxes, toggles) keep the framework theme.

The preview root is transparent and does not paint the taskbar background.

## Performance choices

- No animation, progress ring or storyboard in the compact preview beyond the shared spinner driver.
- No per-second timer; relative labels refresh only when a snapshot arrives.
- Flyout content is built once and reused; the list is rebuilt only on update while visible.
- At most 60 session rows are rendered; truncation is reported in the diagnostics panel (there is no permanent footer).
- Polling defaults to 30 seconds and pauses when no surface is visible.
- Live refresh fetches at most 300 sessions (three 100-row pages), one active map, one cached info call, up to 10 active-detail calls, and bounded per-session permission/form checks.
- Each API request is one short-lived official CLI process. The default process gate is four; the first invocation is serialized to warm a stable content-addressed native cache, then later processes reuse it. One process may be created per request, but extraction does not grow linearly: the cache stays at a single content-addressed DLL across workloads.
- Active sessions and pending permission/form queues are read from the background service process, where they are authoritative. A separate private server cannot provide them.
- The private `serve --stdio` transport is retained as an experimental benchmark/diagnostic mode, not the default.
- In controlled benchmarks, the cache-warmed CLI's per-process working set stayed modest and roughly constant across startup-recovery, multiple-attention, and idle workloads, while a persistent private server used substantially more memory per process and reported zero active/pending state (that state is process-local to the background service). The cache-warmed CLI is therefore the preferred correctness/memory trade-off; the private transport is retained only as an experimental benchmark/diagnostic mode.

## Security boundaries

- The default transport launches the official one-shot CLI against the existing
  background service. It inherits the service's existing authentication; Agent
  Pulse never reads, stores or logs a credential file or service token.
- The CLI child receives a stable, application-owned `BUN_TMPDIR` at
  `%LOCALAPPDATA%\AgentPulse\opencode-runtime\cli-cache`; the parent and
  unrelated processes are never modified.
- Polling sends only `/api/` GET requests. The only write is the exact
  `POST /api/session/{id}/view` operation, submitted through the official CLI so
  the background service remains the writer of record.
- The cache prunes only `.bun-*` extraction files, skips locked files, and never
  sweeps the user's shared temporary directory.
- The experimental private `serve --stdio` server, when used only by the
  benchmark/probe, is bound to `127.0.0.1`, uses a generated per-child password
  and a child-only minimal config (`plugin: []`). It is not the product default.
- Process output is capped at 4 MB; stderr is drained for diagnostics but never logged raw.
- No transcript, message body or permission payload is parsed; only session metadata, outcome and permission session ids.
- Hidden-session persistence stores only stable session id, bounded title/project text, the hidden-while-idle flag and timestamp; it never writes to OpenCode or sends hidden metadata anywhere.
- Session enumeration is bounded to 300 newest rows; active-detail reads are capped at 10 per refresh; attention scope is reported instead of assumed global.
