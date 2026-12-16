# Contributing to OpenBar

Thanks for your interest in improving OpenBar. This document describes how
to build, test, and propose changes. For user-facing setup, see
[README.md](README.md); for packaging details, see
[docs/DEPLOYMENT.md](docs/DEPLOYMENT.md).

## Prerequisites

Runtime (to *use* the widget):

- Windows 11 (build 22621 or newer)
- [WidBar](https://apps.microsoft.com/detail/9PKLDNM83TP9) (the widget targets
  the WidBar SDK 2 generation; it is built against WidBar.SDK 2.3.0)
- Microsoft Windows App Runtime 2.6.x
- [OpenCode](https://opencode.ai) CLI on `PATH` (or set its path in the widget
  settings) for live data; Mock mode needs no OpenCode install

Building from source:

- .NET SDK 10.0.405 (see `global.json`; later 10.0.4xx patches roll forward)
- Windows SDK 10.0.26100 including the targeting pack - also provides the
  `makeappx.exe` / `makepri.exe` tools used by the source-only Store build
  (`scripts/build-store-package.ps1`); no private package or prior OpenBar
  build is required
- Visual Studio 2022 (Build Tools edition is sufficient) with the
  **Universal Windows Platform Build Tools** workload - optional, only for
  the contributor `.wapproj` sideload MSIX path; plain library/widget builds
  and the Store `.msixupload` build work without Visual Studio
- PowerShell 7 (`pwsh`) recommended for the scripts in `scripts/`
- Python 3.12 + Pillow - only for the optional brand-asset generator in
  `tools/brand/` (see `docs/IDENTITY.md`)

The WidBar.SDK package is consumed from nuget.org (see `nuget.config`); no
private feed or local cache is required.

## Build and test

```powershell
git clone https://github.com/ekinokss/OpenBar.git
cd OpenBar
dotnet restore OpenBar.sln
dotnet build OpenBar.sln -c Release
dotnet test tests\OpenBar.Core.Tests\OpenBar.Core.Tests.csproj -c Release
```

`OpenBar.Core.Tests` is the complete test suite. The whole pipeline also
runs through the helper script (restore, build, test, package-source
verification, and optionally MSIX packaging):

```powershell
.\scripts\build.ps1 -Configuration Release
.\scripts\build.ps1 -Configuration Release -TryPackage   # optional wapproj contributor MSIX
.\scripts\build-store-package.ps1 -Configuration Release -DotNetPath <dotnet-10.0.405>   # Store .msixupload (x64+ARM64 + .appxsym)
.\scripts\verify-package.ps1                              # source-only checks; build the widget first
```

Notes:

- Build outputs (`bin/`, `obj/`, `AppPackages/`) are git-ignored; please do
  not commit them.
- Package signing is a personal step, never part of the repo build: the
  packaging project builds unsigned (`AppxPackageSigningEnabled=false`). To
  sideload locally, create your own code-signing certificate whose subject
  matches the manifest publisher and trust it on your machine — see
  [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md). Never commit certificates or
  private keys (`*.pfx`, `*.p12`, `*.cer` are ignored for this reason).
- Screenshots in documentation must use Mock data only (see
  `docs/screenshots/mock/`); never commit captures containing real session
  names, IDs, or content.

## Pull requests

- Branch from `main`, keep changes focused, and describe the change and how
  you tested it.
- Run the full test suite and `scripts/verify-package.ps1` before submitting.
- Preserve the product name **OpenBar** and the compatibility identities:
  package identity/publisher (`Ekin.AgentPulse.Widget` /
  `CN=AgentPulse Development`), WidBar plugin id (`com.ekin.agentpulse`),
  settings schema, and the `%LOCALAPPDATA%\AgentPulse\` runtime-cache
  directory. Changing those is a breaking identity migration (see
  DEPLOYMENT), not a rename.
- Do not change monitoring semantics (permission admission, form authority,
  mark-read behavior) incidentally inside unrelated changes — those behaviors
  are documented in `docs/ARCHITECTURE.md` and `docs/OPENCODE-INTEGRATION.md`
  and covered by dedicated tests.

## Documentation

Architecture, OpenCode integration, testing, identity, and deployment are
documented under `docs/`. Please keep docs accurate when behavior changes,
and avoid absolute machine paths in docs and scripts (use clone-relative or
placeholder paths).
