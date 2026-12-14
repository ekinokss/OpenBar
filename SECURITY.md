# Security policy

## Reporting a vulnerability

Please report security issues privately through GitHub's **private
vulnerability reporting** ("Report a vulnerability" under the repository's
Security tab) instead of opening a public issue. If private reporting is not
available to you, open a public issue titled "Security: request for a
private channel" that contains no exploit details or reproduction steps,
and ask for a private channel.

Include, if you can: affected version/commit, component (widget, core,
packaging, docs), a minimal reproduction, and the impact you observed.

## Scope notes for reporters

Agent Pulse is designed around a strict credential boundary:

- The default adapter talks to OpenCode only through the official OpenCode
  CLI (`opencode api GET ...`). It never reads the OpenCode service password
  or any credential store.
- Only session metadata, request ids/kinds, and timestamps are processed. No
  transcript text, prompt text, form fields, permission payloads, or
  credentials are read, stored, or logged.
- Monitoring is read-only (`GET` requests). The single write is the
  `session.view` watermark used by the explicit, confirmed **Mark read**
  actions after re-verification.
- The widget never answers permissions or questions, sends prompts, or
  changes OpenCode configuration.

Reports that a build requires credentials, logs payloads, or escapes this
boundary are exactly the kind of issue this policy exists for — please
report them privately.

## Supported versions

Security fixes are applied to the default branch (`main`) and to any
tagged source snapshot published in this repository. Older prerelease
builds are not separately maintained.

## Signing

There are no publicly distributed signed binaries yet. Contributor builds are
unsigned by design; to install a local build, sign it with your own
personal certificate as described in
[docs/DEPLOYMENT.md](docs/DEPLOYMENT.md). Signing certificates and keys are
never distributed or committed.
