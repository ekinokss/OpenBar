# OpenBar Privacy Policy

Effective date: December 17, 2026

This page explains how OpenBar, a WidBar taskbar widget for checking local
OpenCode session activity, handles information. OpenBar is an independent
project. It is not affiliated with or endorsed by OpenCode, WidBar, or
Microsoft.

## Summary

OpenBar does not collect, use, sell, or transmit your personal information to
the OpenBar developer. It has no accounts, and it contains no analytics,
advertising, or telemetry by OpenBar. Everything OpenBar reads stays on your
device, apart from any communication the separate software you choose to run
on your device (such as OpenCode itself, WidBar, or Microsoft platform
services) may make under its own practices.

## What OpenBar accesses

In **Mock data** mode (the default), OpenBar shows deterministic demo data
only and does not access your OpenCode sessions.

In **OpenCode CLI** (live) mode, which you enable yourself in the widget
settings, OpenBar asks your locally installed OpenCode CLI for session
*metadata* so it can show activity in the taskbar preview and flyout. This
is limited to information such as session identifiers, titles, project name
and path, status (for example running, idle, completed, or waiting), parent
session relationships for subagents, timestamps, and identifiers and kinds
of pending permission, question, or form requests.

OpenBar does not parse transcripts, message bodies, prompts, or permission
payloads. It does not read credential files itself, and it never stores or
logs OpenCode service tokens.

## How OpenBar communicates

OpenBar makes no external network calls of its own.

- The default live transport launches your local OpenCode CLI as a child
  process and reads its output on your device.
- An experimental persistent transport, when used, spawns a private local
  OpenCode server bound to the loopback address (`127.0.0.1`) and accepts
  only a loopback HTTP address from it; its HTTP handler disables proxies
  and automatic redirects.

This describes communication **by OpenBar only**. It is not a claim about
OpenCode itself: the OpenCode CLI and service you have installed operate
under OpenCode's own practices, and may communicate externally for their own
purposes. Review OpenCode's documentation for how it handles your data.

## Marking a session read

The only write OpenBar ever makes to OpenCode is the user-initiated
mark-read action:
when *you* choose to mark a single completion, or all discovered unread
completions, as read, OpenBar sends the `session.view` watermark for that
session (identified by its session id and the completion time you saw) to
your local OpenCode service through your local OpenCode CLI. OpenBar never
sends prompts, answers permissions or questions, creates or deletes
sessions, or changes OpenCode configuration. Sessions you hide locally in
OpenBar are skipped by individual and bulk mark-read actions until restored.

## Local storage and diagnostics

- **Settings.** Each placed taskbar copy has its own settings (data source,
  refresh interval, density, project filter, and similar preferences).
  WidBar, the host app, stores that settings JSON for each copy on your
  device; OpenBar does not send it anywhere.
- **Hidden sessions.** When you hide a session in OpenBar, the widget stores
  the session's stable OpenCode session id, title, project name, whether it
  was hidden while idle, and the hidden timestamp for that taskbar copy. This
  metadata stays on your device in the instance's local plugin data folder
  (`hidden-sessions.json`) and as a mirror in that copy's settings JSON, so
  hidden rows and restore controls survive restarts. It is never transmitted
  by OpenBar and never changes the OpenCode session. The authoritative
  per-instance copy is removed when you restore the session, restore all
  hidden sessions, or when an idle-hidden session reappears automatically; the
  settings JSON mirror is refreshed on the next saved settings change or
  restore through the settings dialog.
- **OpenCode CLI cache.** The local OpenCode CLI child may create its
  content-addressed runtime cache on your device (under your local AppData).
  That cache stays on your device.
- **Diagnostics.** OpenBar produces trace-only diagnostic messages. They are
  redacted before output (credentials, tokens, query strings, and API keys
  are removed), surfaced locally through WidBar's developer console, and
  retained by WidBar in local log files on your device (under the widget
  package's local data folder; observed as `widbar-sdk` logs). OpenBar does
  not transmit diagnostic messages to its developer.

## What OpenBar does not do

- No developer-side collection, sale, or sharing of your information.
- No accounts, sign-in, or user profiles in OpenBar.
- No analytics, advertising, or telemetry by OpenBar.
- No external network calls by OpenBar itself, as described above.

## Microsoft, WidBar, and OpenCode

OpenBar is planned to be distributed through the Microsoft Store and
runs inside the WidBar host. If you obtain OpenBar through the Microsoft
Store, Microsoft may collect, monitor, or analyze information according
to its own privacy policies, and WidBar and OpenCode handle information
under their own practices. Please review the privacy information for
Microsoft, WidBar, and OpenCode as applicable. OpenBar's author is not
responsible for information handled by those separate products, or by
any other third-party widget you install.

## External links and contact

Links to the Microsoft Store, GitHub, and other external services open those
services under their own terms. If you contact OpenBar, the information you
choose to send is used only to respond to your message or support request.
Please do not include credentials, tokens, or sensitive session content in a
support request.

Contact: [GitHub repository issues](https://github.com/ekinokss/OpenBar/issues)

## Changes to this policy

This Privacy Policy may be updated over time, for example when OpenBar's
data practices change. The effective date above will be updated when this
page changes. You should check this page periodically for changes.
