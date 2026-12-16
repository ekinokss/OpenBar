# Deployment

This document is the single current procedure for producing and installing
an OpenBar MSIX from source. It applies to maintainers and to
contributors sideloading a personal build. OpenBar is not distributed
through the Microsoft Store and no downloadable binary is published in this
repository; a Store release is planned but not currently available, and
there is no Store identity today.

## Package identity (read first)

The package is defined by `packaging/OpenBar.Package/Package.appxmanifest`:

- Identity: `Ekin.AgentPulse.Widget`
- Publisher: `CN=AgentPulse Development`
- WidBar plugin id: `com.ekin.agentpulse`
- Display name: `OpenBar` (renamed in 0.2.0.0; display-only — identity,
  publisher, and plugin id above are unchanged)
- Capabilities: `runFullTrust` only

The publisher is a **placeholder that must match your signing certificate**.
If you fork and rebrand, change the identity/publisher in the manifest, the
expected values in `scripts/verify-package.ps1`, and your certificate subject
*together* — Windows rejects installs whose signer does not match the
manifest publisher. Upgrades preserve identity/publisher, plugin id, and the
settings schema, so an installed copy keeps its WidBar placement and
per-instance settings when you install a newer build signed with the same
certificate subject.

## Prerequisites

To build and package:

- .NET SDK 10.0.405 (see `global.json`)
- Windows SDK 10.0.26100
- Visual Studio 2022 (Build Tools edition suffices) with the **Universal
  Windows Platform Build Tools** workload — provides MSBuild and the
  DesktopBridge targets the `.wapproj` needs

To run:

- Windows 11 build 22621 or newer
- WidBar (SDK 2 host generation; developed against WidBar.SDK 2.3.0)
- Microsoft Windows App Runtime 2.6.x
- OpenCode CLI for live mode (Mock mode needs nothing)

## Build the source

```powershell
cd <path-to-clone>
dotnet restore OpenBar.sln
dotnet test tests\OpenBar.Core.Tests\OpenBar.Core.Tests.csproj -c Release
dotnet build src\OpenBar.Widget\OpenBar.Widget.csproj -c Release -p:Platform=x64
```

Building the widget generates `src\OpenBar.Widget\obj\widbar\plugin.json`,
which the packaging project links into the package — packaging before a
widget build will fail or produce a stale package. `scripts/verify-package.ps1`
checks this ordering prerequisite.

## Build an unsigned MSIX

Easiest path (restore + build + test + verify + package):

```powershell
.\scripts\build.ps1 -Configuration Release -TryPackage
```

The script locates MSBuild/DesktopBridge via `vswhere` (any Visual Studio
2022 edition, any install drive) with a fallback to the classic BuildTools
path, and warns — without failing the earlier steps — if no packaging
toolchain is found. To run the steps manually:

```powershell
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vsInstall = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
$msbuild = Join-Path $vsInstall 'MSBuild\Current\Bin\MSBuild.exe'
if (-not (Test-Path $msbuild)) {  # fallback: classic BuildTools layout
  $msbuild = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe'
}
& $msbuild packaging\OpenBar.Package\OpenBar.Package.wapproj -t:Restore `
  -p:Configuration=Release -p:Platform=x64 -p:AppxPackageSigningEnabled=false
& $msbuild packaging\OpenBar.Package\OpenBar.Package.wapproj -t:Build `
  -p:Configuration=Release -p:Platform=x64 -p:AppxBundle=Never `
  -p:AppxPackageSigningEnabled=false -p:UapAppxPackageBuildMode=SideloadOnly
```

Output (unsigned):

```text
packaging\OpenBar.Package\AppPackages\<version>_x64_Test\<package>.msix
```

An unsigned MSIX cannot be installed directly; sign it (next section) or use
Developer Mode loose-layout registration (below).

## Create and trust a personal signing certificate

Certificates and keys are personal machine state: never commit them (the
repo ignores `*.pfx`, `*.p12`, `*.cer`). Create one whose subject exactly
matches the manifest publisher:

```powershell
$cert = New-SelfSignedCertificate -Type Custom `
  -Subject 'CN=AgentPulse Development' `
  -KeyUsage DigitalSignature `
  -FriendlyName 'OpenBar (local development)' `
  -CertStoreLocation Cert:\CurrentUser\My `
  -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
Export-Certificate -Cert $cert -FilePath .\OpenBar.Dev.cer
$cert.Thumbprint
```

Trust the exported certificate on your machine (an elevated shell for the
machine store), then sign and install:

```powershell
Import-Certificate -FilePath .\OpenBar.Dev.cer `
  -CertStoreLocation Cert:\LocalMachine\TrustedPeople
$signtool = (Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" |
  Sort-Object FullName -Descending | Select-Object -First 1).FullName
& $signtool sign /fd SHA256 /sha1 $cert.Thumbprint <path-to-msix>
Add-AppxPackage -Path <path-to-signed-msix>
```

If you changed the manifest publisher for a fork, use that subject above
instead — signer and manifest must agree exactly.

## Developer Mode alternative

With Windows Developer Mode enabled you can register a loose layout without
signing, after a Debug package build:

```powershell
Add-AppxPackage -Register "packaging\OpenBar.Package\bin\x64\Debug\AppxManifest.xml"
```

This registers the `com.widbar.widget` AppExtension and the full-trust
package. The signed-Msix route above is the recommended path for testing
exactly what ships.

## Add the widget to WidBar

1. Start WidBar normally.
2. Open **Layout** and press **Refresh free spaces** / **Refresh**.
3. OpenBar appears in the catalog under **Developer**.
4. Add it to a free taskbar space.
5. Keep **Mock data** selected for the first run; verify preview, flyout,
   settings, both monitors, and light/dark.
6. Switch to **OpenCode CLI** only after the mock path works.

The widget creates no autostart entries, services, or scheduled tasks;
whether WidBar itself autostarts is your own preference.

## Upgrade and rollback

- **Upgrade:** build, sign with the same-subject certificate, and install
  over the existing package with `Add-AppxPackage -Path <new-msix>`. Same
  identity/publisher preserves WidBar placements and settings.
- **Rollback:** install the previous signed MSIX with
  `Add-AppxPackage -Path <previous-msix> -ForceUpdateFromAnyVersion`
  (Windows otherwise refuses to install an older version over a newer one);
  the previous package must be signed with the same publisher certificate
  subject. Settings written by a newer build remain schema-compatible with
  older builds of this series; if you need a clean slate, remove the widget
  from the WidBar layout and delete its per-instance settings via WidBar.
- **Uninstall completely:** remove the widget from the WidBar layout, then
  `Get-AppxPackage -Name Ekin.AgentPulse.Widget | Remove-AppxPackage`.
  The app-owned runtime cache under
  `%LOCALAPPDATA%\AgentPulse\opencode-runtime\cli-cache` is bounded and
  recreated on demand; delete it only if you are removing all traces.

## Safety notes

- No autostart task, Windows service, scheduled task, Run key, or shell
  extension is created by this project.
- The package declares only `runFullTrust`.
- The widget process runs separately from WidBar; it does not inject into
  Explorer, and you never need to restart Explorer for install/upgrade.
- The default adapter sends only `/api/` GET requests plus the exact
  `session.view` write (explicit Mark read only) through the official CLI
  against the background service. The experimental private `serve --stdio`
  mode is not the product default.
- No OpenCode installation, background service, or session database is
  modified by installing the package.
