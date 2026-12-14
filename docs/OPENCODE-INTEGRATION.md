# OpenCode integration

## Installed service

- OpenCode CLI versions tested with: `2.2.7` and `2.4.2`
  (Agent Pulse uses whatever `opencode` CLI it finds on `PATH`)
- Background service: `opencode.exe serve --service`, listening on a
  loopback port assigned by OpenCode (Agent Pulse discovers it through the
  CLI; it does not hardcode a port)
- Agent Pulse uses the official CLI as a **cache-warmed, bounded one-shot
  client** against the background service. This is required because active
  execution and pending permission/form queues are process-local to the
  background service.
- A private `opencode serve --stdio` transport is retained as an experimental
  benchmark/diagnostic mode. It can read shared session metadata but cannot see
  the background service's active map or pending permission/form queues.

## Verified routes

The following routes are read through the official CLI against the background
service:

| Route | Used for | State scope |
| --- | --- | --- |
| `GET /api/info` | service version/warm-up | process-local info |
| `GET /api/session?limit=100` | session metadata, newest page | shared persistence |
| `GET /api/session?limit=100&cursor=...` | next page | shared persistence |
| `GET /api/session/active` | running session ids | **background-service process-local** |
| `GET /api/session/{id}` | detail for an active session outside the window | shared persistence |
| `GET /api/session/{id}/permission` | per-session pending permission | **background-service process-local** |
| `GET /api/session/{id}/form` | per-session pending question/form | **background-service process-local** |
| `GET /api/permission/request` | location-scoped audit only | service-process-global |
| `GET /api/form` | location-scoped audit only | service-process-global |
| `GET /api/event` | SSE stream | audited; not adopted |

The mapper reads only these fields:

- `id`, `parentID`
- `title` (display metadata, sanitized to one line, capped at 120 characters)
- `projectID`
- `location.directory`
- `time.created`, `time.updated`, `time.busy`, `time.idle`, `time.viewed`, `time.archived`
- `outcome`
- permission `sessionID`; the permission response `location.directory` is used as the coverage scope

It never reads `messages`, `parts`, prompt text, tool output, credentials, models, costs, permission metadata or full permission payloads.

## Why the CLI default

Direct calls to the local V2 API return **401 Unauthorized**; reading the
service token would break the authentication boundary. The official CLI is
already authenticated.

A private `serve --stdio` server was implemented and benchmarked. It
reduces process churn and bounds extraction, but benchmarking showed that
the following state is **process-local to the serving process**:

- `/api/session/active`
- `/api/session/{id}/permission`
- `/api/session/{id}/form`
- prompt/interrupt execution ownership

A second private server sees shared session metadata and `time.busy/idle/viewed`
but returns empty active and permission/form queues for sessions running in the
background service. That would silently break the widget's Running and
Needs-you states. The private transport therefore remains experimental only.

The CLI default still avoids the cold-cache extraction race:

1. One serialized warm-up invocation (`/api/info`) before any concurrency.
2. A stable application-owned `BUN_TMPDIR` at
   `%LOCALAPPDATA%\AgentPulse\opencode-runtime\cli-cache`.
3. Reuse of the warm content-addressed native DLL by later processes.
4. A bounded process gate (default 4) and bounded cache pruning.

OpenCode normally reuses the content-addressed cache; residue problems are
associated with cold-cache concurrent creation races and exclusive locking
of the canonical DLL, not with every invocation necessarily leaking.

## Provider behavior

One refresh performs the following against the background service:

1. Up to **3** session pages of **100** rows each (newest 300), following `cursor.next`.
2. `GET /api/session/active`.
3. For active ids outside the fetched window: up to **10** `GET /api/session/{id}` detail requests.
4. `GET /api/info` until the version is known, then cached.
5. A bounded per-session permission/form pass for active, recent, unfinished,
   previously pending and relevant parent/child sessions (up to 24 candidates,
   two requests each, bounded concurrency).

The first refresh also performs a bounded newest-20 recovery scan for older
pending forms. Each request is one short-lived CLI process; the transport
serializes the first warm-up, then allows up to four concurrent processes. The
cache stays warm across polling and widget restarts.

Failure handling:

- **Sessions page 1 fails** -> `Disconnected`; previous rows remain with an offline banner.
- **A later session page fails** -> keep the pages already read; mark `SessionsComplete=false` and `SessionsTruncated=true`.
- **Active status fails** -> keep sessions; mark `LiveStatusAvailable=false`; sessions with no terminal outcome become `Unknown`.
- **Permission/form request fails** -> keep sessions; mark attention unavailable/partial and retain the last verified pending state.
- **Info fails** -> optional; retry on the next refresh.
- **CLI process timeout** -> one bounded retry for timeouts/process-start failures; HTTP 404 and auth failures are not retried.
- **Active detail fails** -> mark `ActiveSessionsMissing` and show a warning; active counts remain lower bounds.

Status precedence:

1. pending permission for the session -> `AwaitingAttention`
2. active session id (when live status is available) -> `Running`
3. `outcome` `succeeded`/`success` -> `Completed`
4. `outcome` `failed`/`failure`/`interrupted`/`cancelled` -> `Failed`
5. no outcome and live status available -> `Idle`
6. otherwise -> `Unknown`

## Coverage semantics

Coverage is explicit and machine-readable:

- **Sessions**: `SessionScope=Global`; `SessionsComplete` is true only when the cursor ended before the page cap; `SessionsTruncated` is true when the cap was reached with a cursor still present.
- **Attention**: permission admission is per-session — only sessions in the fresh active-session map are permission-queried (the permission endpoint boots dormant locations), while every candidate is form-checked (that endpoint does not boot locations). Coverage reporting distinguishes confirmed waiting sessions from unverified observations, and the UI must never claim that zero sessions need attention globally when coverage is partial.
- **Live status**: `LiveStatusAvailable` is false when the active map could not be read.
- **Active detail**: `ActiveSessionsOutsideWindow`, `ActiveSessionDetailsFetched`, and `ActiveSessionsMissing` describe the bounded recovery.

The flyout shows an explicit banner for limited attention coverage, unavailable attention, limited live status, missing active sessions, and truncated session lists. Full coverage breakdowns (checked/total, failed, skipped, form-only, expired) live in the diagnostics tooltip/panel behind the connection pill, not in a permanent footer.

## Live evidence

The probe is a separate console tool that uses the same Core adapter:

```powershell
dotnet run --project tools\AgentPulse.Probe -- --live --json
```

Illustrative output shape (synthetic values, using the cache-warmed CLI
default):

```json
{
  "mode": "live",
  "source": "OpenCode CLI",
  "connection": "Connected",
  "attentionAvailable": true,
  "sessions": 300,
  "active": 0,
  "attention": 0,
  "unread": 0,
  "sessionsComplete": false,
  "sessionsTruncated": true,
  "sessionPages": 3,
  "sessionsFetched": 300,
  "attentionScope": "PerSession",
  "attentionPartial": false,
  "liveStatusAvailable": true,
  "serviceVersion": "2.x",
  "transport": {
    "mode": "cli",
    "serverStarts": 0,
    "requests": 0,
    "failedRequests": 0,
    "runtimeFiles": 1,
    "runtimeBytes": 0,
    "cleanupFailures": 0
  }
}
```

The CLI default is one process per request plus one serialized warm-up; the
bounded gate is 4. The cache is one content-addressed DLL and stayed constant.
The `.exe`, `.cmd` and `.ps1` launchers were all exercised successfully. The
locator prefers the real executable, then the npm package executable, then the
batch/PowerShell shims; `.ps1` prefers a sibling `.cmd` for the rare write path.

The persistent experimental transport saw **0 active and 0 pending** where
the CLI saw live state, and used substantially more memory per process. It
is retained for benchmark and future event-stream work, not as the default.

## Limitations and future work

1. **Process churn**: the CLI default starts one process per request (bounded
   four concurrent). The warm cache bounds extraction to one DLL, but CPU and
   process creation are higher than the persistent server, especially for
   startup recovery and multiple attention candidates. A supported event stream
   could reduce this in future work.
2. **Process-local state**: active sessions and pending permission/form queues
   exist only in the background service process. This is why the CLI is
   required; a second server cannot supply them.
3. **300 newest sessions**: the widget fetches at most 300 rows. Older sessions, including parents, may be missing; the UI marks the list as truncated. Active sessions outside the window are recovered by bounded detail reads.
4. **No SSE consumption**: `GET /api/event` keeps a streaming connection open but produced no observable line in repeated probes, and there is no documented reconnect/event contract. Polling remains the transport; `PreferEventStream` is reserved and defaults off.
5. **No permission replies**: Agent Pulse never calls
   `POST /api/session/{id}/permission/{requestID}`, any prompt route, any command
   route, or any config route.
6. **Private server is experimental**: it is not wired as a user-selectable
   provider default. It exists for diagnostics and comparison; using it as the
   sole transport would silently lose Running and Needs-you state.

## Safety checks

- Polling sends only `/api/` GET requests. Mark-read and bulk mark-read submit
  exactly one `session.view` write per session through the official CLI with the
  stable application-owned cache.
- `BUN_TMPDIR` is applied only to child processes; the parent environment and
  unrelated processes are unchanged. The application never sweeps the user's
  shared temporary directory.
- The cache is app-owned, bounded by age/size, and prunes only `.bun-*` files;
  locked files are skipped.
- The widget does not read `%USERPROFILE%\.local\share\opencode` or any token file.
- Titles are capped/sanitized; no host path is included in transport diagnostics.
- Diagnostics never include prompts, transcripts, permission payloads or raw
  stderr.
