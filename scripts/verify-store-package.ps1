<#
.SYNOPSIS
    Verifies package identity/content of a built contributor .msix or a
    Store .msixupload/.msixbundle, preventing cross-mode emission.

.DESCRIPTION
    -Mode Contributor expects the sideload identity
      Name=Ekin.AgentPulse.Widget, Publisher=CN=AgentPulse Development,
      PublisherDisplayName=AgentPulse (architecture x64).
    -Mode Store expects the reserved Store identity
      Name=ekinoks.OpenBar,
      Publisher=CN=E8B8A6B8-AEB4-48D6-8107-61B30E367A21,
      PublisherDisplayName=ekinoks (architectures x64 and ARM64).

    For every .msix inside the artifact (the upload/bundle is unzipped
    read-only under D:\Temp, then each inner .msix is unzipped; split
    scale-* resource packages in the bundle get identity checks only)
    this asserts: identity name/publisher/publisher-display-
    name for the mode, version 0.2.0.0, executable path
    OpenBar.Widget\OpenBar.Widget.exe, FullTrust entry point,
    AppExtension com.widbar.widget Id=agentpulse, plugin.json
    id=com.ekin.agentpulse, runFullTrust capability, and presence of
    LICENSE.txt / ThirdPartyNotices.md / the Notices\*.txt texts.

    Factual REPORT lines (not pass/fail): whether a PackageDependency
    on Microsoft.WindowsAppRuntime.2 is present in each architecture
    manifest (with its attributes, plus any other PackageDependency
    entries), whether .pdb symbol files are included in the upload /
    bundle / each .msix, and the Authenticode/AppxSignature signing
    status observed.

    Usage:
      scripts\verify-store-package.ps1 -Mode Store [-PackagePath <path>]
      scripts\verify-store-package.ps1 -Mode Contributor -PackagePath <path.msix>
    Without -PackagePath the newest matching artifact under
    packaging\OpenBar.Package\AppPackages is used.
#>
[CmdletBinding()]
param(
    [ValidateSet('Contributor', 'Store')]
    [string]$Mode = 'Store',
    [string]$PackagePath,
    [switch]$KeepUnpacked
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$failures = [System.Collections.Generic.List[string]]::new()

function Check {
    param([bool]$Condition, [string]$Message)
    if ($Condition) { Write-Host "PASS  $Message" -ForegroundColor Green }
    else { Write-Host "FAIL  $Message" -ForegroundColor Red; $failures.Add($Message) }
}
function Report {
    param([string]$Message)
    Write-Host "REPORT $Message" -ForegroundColor Yellow
}
function Expand-ZipTo {
    param([string]$Source, [string]$Destination)
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    [System.IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path $Source).Path, $Destination)
}

$expected = if ($Mode -eq 'Store') {
    @{ Name = 'ekinoks.OpenBar'; Publisher = 'CN=E8B8A6B8-AEB4-48D6-8107-61B30E367A21'; PublisherDisplayName = 'ekinoks'; Architectures = @('x64', 'arm64'); Extensions = @('.msixupload', '.msixbundle') }
} else {
    @{ Name = 'Ekin.AgentPulse.Widget'; Publisher = 'CN=AgentPulse Development'; PublisherDisplayName = 'AgentPulse'; Architectures = @('x64'); Extensions = @('.msix') }
}
$otherName = if ($Mode -eq 'Store') { 'Ekin.AgentPulse.Widget' } else { 'ekinoks.OpenBar' }

if (-not $PackagePath) {
    throw 'PackagePath is required: verification must bind to an exact artifact, never newest-by-time selection (a failed build followed by verify must not PASS on a stale bundle).'
}
if (-not (Test-Path $PackagePath)) { throw "Package not found: $PackagePath" }
$PackagePath = (Resolve-Path $PackagePath).Path
Write-Host "Verifying ($Mode): $PackagePath"
$sig = Get-AuthenticodeSignature $PackagePath
Report "outer file Authenticode status = $($sig.Status)"

Add-Type -AssemblyName System.IO.Compression.FileSystem
$workRoot = Join-Path ([IO.Path]::GetTempPath()) ("openbar-verify-" + $Mode.ToLowerInvariant() + "-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $workRoot -Force | Out-Null

try {
    # --- Resolve architecture .msix files inside the artifact ---
    $archMsix = @()          # @{ Path; ArchLabel }
    $outerPdbs = @()
    $ext = [System.IO.Path]::GetExtension($PackagePath).ToLowerInvariant()
    if ($ext -eq '.msix') {
        $archMsix += @{ Path = $PackagePath }
    } else {
        $outer = Join-Path $workRoot 'outer'
        Expand-ZipTo $PackagePath $outer
        $outerPdbs = @(Get-ChildItem $outer -Recurse -Filter *.pdb -File)
        $bundles = @(Get-ChildItem $outer -Recurse -Filter *.msixbundle -File | Sort-Object FullName)
        if ($bundles.Count -gt 0) {
            foreach ($bundle in $bundles) {
                Report "bundle in upload: $($bundle.FullName.Substring($outer.Length)) ($($bundle.Length) bytes)"
                $bundleDir = Join-Path $workRoot ("bundle-" + $bundle.BaseName)
                Expand-ZipTo $bundle.FullName $bundleDir
                foreach ($inner in (Get-ChildItem $bundleDir -Recurse -Filter *.msix -File | Sort-Object FullName)) {
                    $archMsix += @{ Path = $inner.FullName }
                }
            }
        }
        if ($archMsix.Count -eq 0) {
            foreach ($inner in (Get-ChildItem $outer -Recurse -Filter *.msix -File | Sort-Object FullName)) {
                $archMsix += @{ Path = $inner.FullName }
            }
        }
        # Report every file at the upload level (bundle + symbol packages).
        foreach ($outerFile in (Get-ChildItem $outer -File | Sort-Object Name)) {
            Report "upload contains: $($outerFile.Name) ($($outerFile.Length) bytes)"
        }
        $script:symPkgCount = 0
        $script:symPdbTotal = 0
        foreach ($sym in (Get-ChildItem $outer -Recurse -Filter *.appxsym -File | Sort-Object FullName)) {
            $symDir = Join-Path $workRoot ("sym-" + $sym.BaseName)
            Expand-ZipTo $sym.FullName $symDir
            $symPdbs = @(Get-ChildItem $symDir -Recurse -Filter *.pdb -File)
            $script:symPkgCount++
            $script:symPdbTotal += $symPdbs.Count
            Report "symbol package $($sym.Name): $($symPdbs.Count) .pdb file(s): $(($symPdbs | ForEach-Object { $_.Name }) -join ', ')"
        }
    }
    if ($Mode -eq 'Store') {
        Check ($script:symPkgCount -eq 2) "exactly 2 symbol packages in upload (x64+arm64; actual: $script:symPkgCount)"
        Check ($script:symPdbTotal -ge 2) "symbol packages contain .pdb files (actual total: $script:symPdbTotal)"
    }
    Check ($archMsix.Count -gt 0) 'at least one architecture .msix found inside artifact'
    Report "loose .pdb files at upload/bundle level: $($outerPdbs.Count)"
    $outerPdbs | ForEach-Object { Report "  pdb (outer): $($_.Name)" }

    $seenArch = @()
    foreach ($entry in $archMsix) {
        $msixPath = $entry.Path
        $label = [System.IO.Path]::GetFileName($msixPath)
        Write-Host ''
        Write-Host "--- package: $label ---" -ForegroundColor Cyan
        $unpack = Join-Path $workRoot ("unpack-" + [guid]::NewGuid().ToString('N'))
        Expand-ZipTo $msixPath $unpack

        $manifestPath = Join-Path $unpack 'AppxManifest.xml'
        Check (Test-Path $manifestPath) "[$label] AppxManifest.xml present"
        if (-not (Test-Path $manifestPath)) { continue }
        [xml]$manifest = Get-Content $manifestPath -Raw
        $identity = $manifest.Package.Identity
        $publisherDisplayName = $manifest.Package.Properties.PublisherDisplayName
        # Bundles also carry split scale-* resource packages (ResourcePackage=true,
        # no Application). They must carry the mode identity, but the executable /
        # plugin / notices checks apply only to architecture packages.
        $isResource = ($manifest.Package.Properties.ResourcePackage -eq 'true') -or ($identity.GetAttribute('ResourceId') -ne '')
        if ($isResource) { Write-Host "[$label] classified as resource (scale) package" -ForegroundColor DarkYellow }

        $pluginFile = Join-Path $unpack 'Public\plugin.json'
        if (-not $isResource) { Check (Test-Path $pluginFile) "[$label] Public\plugin.json present" }
        $plugin = if (Test-Path $pluginFile) { Get-Content $pluginFile -Raw | ConvertFrom-Json } else { $null }

        $arch = $identity.ProcessorArchitecture
        if ($arch -and -not $isResource) { $seenArch += $arch.ToLowerInvariant() }
        $application = $manifest.Package.Applications.Application
        $extension = $manifest.SelectSingleNode('//*[local-name()="AppExtension"]')
        $fullTrust = $manifest.SelectSingleNode('//*[local-name()="Capability" and @Name="runFullTrust"]')

        Check ($identity.Name -eq $expected.Name) "[$label] Identity Name is $($expected.Name) (actual: $($identity.Name))"
        Check ($identity.Name -ne $otherName) "[$label] Identity Name is NOT the other mode's ($otherName)"
        Check ($identity.Publisher -eq $expected.Publisher) "[$label] Publisher is $($expected.Publisher) (actual: $($identity.Publisher))"
        Check ($publisherDisplayName -eq $expected.PublisherDisplayName) "[$label] PublisherDisplayName is $($expected.PublisherDisplayName) (actual: $publisherDisplayName)"
        Check ($identity.Version -eq '0.2.0.0') "[$label] version is 0.2.0.0 (actual: $($identity.Version))"
        if (-not $isResource) {
            Check ($application.Executable -eq 'OpenBar.Widget\OpenBar.Widget.exe') "[$label] executable is OpenBar.Widget\OpenBar.Widget.exe (actual: $($application.Executable))"
            Check ($application.EntryPoint -eq 'Windows.FullTrustApplication') "[$label] entry point is Windows.FullTrustApplication"
            Check ($null -ne $fullTrust) "[$label] runFullTrust capability present"
            Check ($extension -ne $null -and $extension.GetAttribute('Name') -eq 'com.widbar.widget') "[$label] AppExtension Name is com.widbar.widget"
            Check ($extension -ne $null -and $extension.GetAttribute('Id') -eq 'agentpulse') "[$label] AppExtension Id is agentpulse"
            Check ($extension -ne $null -and $extension.GetAttribute('PublicFolder') -eq 'Public') "[$label] AppExtension PublicFolder is Public"
            $pluginIdNode = if ($extension) { $extension.SelectSingleNode('.//*[local-name()="WidBarPluginId"]') } else { $null }
            Check ($null -ne $pluginIdNode -and $pluginIdNode.InnerText -eq 'com.ekin.agentpulse') "[$label] manifest WidBarPluginId is com.ekin.agentpulse"
            Check ($null -ne $plugin) "[$label] plugin.json parsed"
            if ($plugin) {
                Check ($plugin.id -eq 'com.ekin.agentpulse') "[$label] plugin.json id is com.ekin.agentpulse (actual: $($plugin.id))"
                Check ($plugin.version -eq '0.2.0') "[$label] plugin.json version is 0.2.0 (actual: $($plugin.version))"
                Check ($plugin.executable -eq 'OpenBar.Widget.exe') "[$label] plugin.json executable is OpenBar.Widget.exe"
            }

            $depNodes = @($manifest.SelectNodes('//*[local-name()="PackageDependency"]'))
            $wasdkDep = @($depNodes | Where-Object { $_.GetAttribute('Name') -eq 'Microsoft.WindowsAppRuntime.2' })
            Check ($wasdkDep.Count -eq 1) "[$label] exactly one Microsoft.WindowsAppRuntime.2 PackageDependency (actual: $($wasdkDep.Count))"
            if ($wasdkDep.Count -eq 1) {
                $minVer = $wasdkDep[0].GetAttribute('MinVersion')
                $verOk = $false
                try { $verOk = ([version]$minVer -ge [version]'2.6.4.0') } catch { }
                Check $verOk "[$label] WindowsAppRuntime.2 MinVersion >= 2.6.4.0 (actual: $minVer)"
                Check ($wasdkDep[0].GetAttribute('Publisher') -like 'CN=Microsoft Corporation*') "[$label] WindowsAppRuntime.2 Publisher is Microsoft (actual: $($wasdkDep[0].GetAttribute('Publisher')))"
            }
            Check (@(Get-ChildItem $unpack -Recurse -Filter *.pdb -File).Count -eq 0) "[$label] no loose .pdb inside package"

            foreach ($relative in @(
                'LICENSE.txt', 'ThirdPartyNotices.md',
                'Notices\Microsoft.WindowsAppSDK.license.txt',
                'Notices\Microsoft.WindowsAppSDK.ML.license.txt',
                'Notices\Microsoft.WindowsAppSDK.NOTICE.txt',
                'Notices\Microsoft.Windows.AI.MachineLearning.ThirdPartyNotices.txt',
                'Notices\Microsoft.Web.WebView2.LICENSE.txt',
                'Notices\Microsoft.Web.WebView2.NOTICE.txt',
                'Notices\Microsoft.NETCore.App.LICENSE.TXT',
                'Notices\Microsoft.NETCore.App.ThirdPartyNotices.TXT',
                'Public\plugin.json', 'OpenBar.Widget\OpenBar.Widget.exe')) {
                Check (Test-Path (Join-Path $unpack $relative)) "[$label] contains $relative"
            }
        }

        # --- Factual reports (no speculation, not pass/fail) ---
        $deps = @($manifest.SelectNodes('//*[local-name()="PackageDependency"]'))
        $wasdk = @($deps | Where-Object { $_.GetAttribute('Name') -eq 'Microsoft.WindowsAppRuntime.2' })
        if ($wasdk.Count -gt 0) {
            foreach ($d in $wasdk) {
                $attrs = @(); foreach ($a in $d.Attributes) { $attrs += "$($a.Name)=$($a.Value)" }
                Report "[$label] PackageDependency Microsoft.WindowsAppRuntime.2 PRESENT: $($attrs -join ' ')"
            }
        } else {
            Report "[$label] PackageDependency Microsoft.WindowsAppRuntime.2 ABSENT (all PackageDependency names: $(($deps | ForEach-Object { $_.GetAttribute('Name') }) -join ', '))"
        }
        foreach ($d in $deps) {
            if ($d.GetAttribute('Name') -ne 'Microsoft.WindowsAppRuntime.2') {
                Report "[$label] PackageDependency present: Name=$($d.GetAttribute('Name')) MinVersion=$($d.GetAttribute('MinVersion')) Publisher=$($d.GetAttribute('Publisher'))"
            }
        }
        $pdbs = @(Get-ChildItem $unpack -Recurse -Filter *.pdb -File)
        Report "[$label] .pdb files inside .msix: $($pdbs.Count)"
        $pdbs | ForEach-Object { Report "  pdb: $($_.FullName.Substring($unpack.Length + 1))" }
        $hasSig = Test-Path (Join-Path $unpack 'AppxSignature.p7x')
        Report "[$label] AppxSignature.p7x present: $hasSig"
    }

    foreach ($requiredArch in $expected.Architectures) {
        Check ($seenArch -contains $requiredArch) "architecture '$requiredArch' present in artifact (found: $($seenArch -join ', '))"
    }
}
finally {
    if (-not $KeepUnpacked -and (Test-Path $workRoot)) {
        Remove-Item $workRoot -Recurse -Force -ErrorAction SilentlyContinue
    } else {
        Write-Host "Unpacked inspection kept at: $workRoot"
    }
}

Write-Host ''
if ($failures.Count -eq 0) {
    Write-Host "Package verification ($Mode): PASS" -ForegroundColor Green
    return
}
throw ("Package verification ({0}): FAIL ({1} checks)" -f $Mode, $failures.Count)
