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
    read-only under the OS temp directory, then each inner .msix is
    unzipped; split scale-* resource packages in the bundle get identity
    checks only) this asserts: identity name/publisher/publisher-display-
    name for the mode, version 0.2.1.0, executable path
    OpenBar.Widget\OpenBar.Widget.exe, FullTrust entry point,
    AppExtension com.widbar.widget Id=agentpulse, plugin.json
    id=com.ekin.agentpulse, runFullTrust capability, the three framework
    PackageDependency entries, EN-US manifest resource declaration, presence
    of resources.pri, LICENSE.txt / ThirdPartyNotices.md / the exact Notices\*
    set (11 files, including the distinct CsWinRT MIT notice), self-contained
    .NET 10 runtime config, required WinUI/WinRT/WidBar.SDK/WebView2
    components, and absence of excluded AI/ML/ONNX/DirectML/Search/Widgets/
    DWrite/Tensors payloads, every Microsoft.Windows.AI.*.Projection.dll,
    and any .winmd file (positive and negative assertions run for both x64
    and ARM64 packages).

    For Store mode the upload must contain the .msixbundle and both
    per-architecture .appxsym symbol packages (x64 and arm64), each holding
    OpenBar.Widget.pdb and OpenBar.Core.pdb; no loose .pdb file may be in the
    upload or inside either MSIX.

    Factual REPORT lines (not pass/fail): whether a PackageDependency
    on Microsoft.WindowsAppRuntime.2 is present in each architecture
    manifest (with its attributes, plus any other PackageDependency
    entries), .pdb/symbol package contents, and the Authenticode/
    AppxSignature signing status observed.

    Usage:
      scripts\verify-store-package.ps1 -Mode Store -PackagePath <path.msixupload>
      scripts\verify-store-package.ps1 -Mode Contributor -PackagePath <path.msix>
    -PackagePath is required: verification must bind to an explicit artifact.
#>
[CmdletBinding()]
param(
    [ValidateSet('Contributor', 'Store')]
    [string]$Mode = 'Store',
    [string]$PackagePath,
    [string]$ExpectedRuntimeVersion = '10.0.16',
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
    $script:symPkgCount = 0
    $script:symPdbTotal = 0
    $seenSymArch = @()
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
        foreach ($sym in @(Get-ChildItem $outer -Recurse -Filter *.appxsym -File | Sort-Object Name)) {
            $symDir = Join-Path $workRoot ("sym-" + [guid]::NewGuid().ToString('N'))
            Expand-ZipTo $sym.FullName $symDir
            $symPdbs = @(Get-ChildItem $symDir -Recurse -Filter *.pdb -File)
            $symNames = @($symPdbs | ForEach-Object { $_.Name } | Sort-Object)
            $script:symPkgCount++
            $script:symPdbTotal += $symPdbs.Count
            if ($sym.Name -match '_(x64|arm64)\.appxsym$') { $seenSymArch += $Matches[1] }
            if ($Mode -eq 'Store') {
                Check (($symNames -join ',') -eq 'OpenBar.Core.pdb,OpenBar.Widget.pdb') "[$($sym.Name)] holds exactly OpenBar.Core.pdb and OpenBar.Widget.pdb (actual: $($symNames -join ', '))"
                Check (@($symPdbs | Where-Object { $_.Length -le 0 }).Count -eq 0) "[$($sym.Name)] PDB files are non-empty"
            }
            Report "symbol package $($sym.Name): $($symPdbs.Count) .pdb file(s): $($symNames -join ', ')"
        }
        if ($Mode -eq 'Store') {
            Check ($script:symPkgCount -eq 2) "upload contains exactly two .appxsym symbol packages (actual: $script:symPkgCount)"
            Check ($seenSymArch -contains 'x64' -and $seenSymArch -contains 'arm64') "upload symbol packages cover x64 and arm64 (found: $($seenSymArch -join ', '))"
            foreach ($expectedSym in @('OpenBar.Package_0.2.1.0_x64.appxsym', 'OpenBar.Package_0.2.1.0_arm64.appxsym')) {
                Check (Test-Path (Join-Path $outer $expectedSym)) "upload contains root symbol package $expectedSym"
            }
        }
    }
    if ($Mode -eq 'Store') {
        Report "symbol packages in upload: $script:symPkgCount (.pdb files in symbol packages: $script:symPdbTotal)"
        Check ($outerPdbs.Count -eq 0) 'no loose .pdb files at upload/bundle level'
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
        Check ($identity.Version -eq '0.2.1.0') "[$label] version is 0.2.1.0 (actual: $($identity.Version))"
        if (-not $isResource) {
            Check ($application.Executable -eq 'OpenBar.Widget\OpenBar.Widget.exe') "[$label] executable is OpenBar.Widget\OpenBar.Widget.exe (actual: $($application.Executable))"
            Check ($application.EntryPoint -eq 'Windows.FullTrustApplication') "[$label] entry point is Windows.FullTrustApplication"
            Check ($null -ne $fullTrust) "[$label] runFullTrust capability present"
            Check ($extension -ne $null -and $extension.GetAttribute('Name') -eq 'com.widbar.widget') "[$label] AppExtension Name is com.widbar.widget"
            Check ($extension -ne $null -and $extension.GetAttribute('Id') -eq 'agentpulse') "[$label] AppExtension Id is agentpulse"
            Check ($extension -ne $null -and $extension.GetAttribute('PublicFolder') -eq 'Public') "[$label] AppExtension PublicFolder is Public"
            $pluginIdNode = if ($extension) { $extension.SelectSingleNode('.//*[local-name()="WidBarPluginId"]') } else { $null }
            Check ($null -ne $pluginIdNode -and $pluginIdNode.InnerText -eq 'com.ekin.agentpulse') "[$label] manifest WidBarPluginId is com.ekin.agentpulse"
            $sdkVersionNode = if ($extension) { $extension.SelectSingleNode('.//*[local-name()="WidBarSdkVersion"]') } else { $null }
            Check ($null -ne $sdkVersionNode -and $sdkVersionNode.InnerText -eq '2') "[$label] manifest WidBarSdkVersion is 2"
            $langNodes = @($manifest.SelectNodes("//*[local-name()='Resources']/*[local-name()='Resource']") | Where-Object { $_.GetAttribute('Language') -ieq 'en-US' })
            Check ($langNodes.Count -ge 1) "[$label] manifest declares en-US Resource language"
            Check ($null -ne $plugin) "[$label] plugin.json parsed"
            if ($plugin) {
                Check ($plugin.id -eq 'com.ekin.agentpulse') "[$label] plugin.json id is com.ekin.agentpulse (actual: $($plugin.id))"
                Check ($plugin.version -eq '0.2.1') "[$label] plugin.json version is 0.2.1 (actual: $($plugin.version))"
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
            foreach ($depExpect in @(
                @{ Name = 'Microsoft.VCLibs.140.00.UWPDesktop'; MinVersion = '14.0.33728.0' },
                @{ Name = 'Microsoft.VCLibs.140.00'; MinVersion = '14.0.33519.0' })) {
                $depMatches = @($depNodes | Where-Object { $_.GetAttribute('Name') -eq $depExpect.Name })
                Check ($depMatches.Count -eq 1) "[$label] exactly one $($depExpect.Name) PackageDependency (actual: $($depMatches.Count))"
                if ($depMatches.Count -eq 1) {
                    Check ($depMatches[0].GetAttribute('MinVersion') -eq $depExpect.MinVersion) "[$label] $($depExpect.Name) MinVersion is $($depExpect.MinVersion) (actual: $($depMatches[0].GetAttribute('MinVersion')))"
                    Check ($depMatches[0].GetAttribute('Publisher') -like 'CN=Microsoft Corporation*') "[$label] $($depExpect.Name) Publisher is Microsoft (actual: $($depMatches[0].GetAttribute('Publisher')))"
                }
            }
            Check ($depNodes.Count -eq 3) "[$label] manifest declares exactly three PackageDependency entries (actual: $($depNodes.Count))"
            Check (@(Get-ChildItem $unpack -Recurse -Filter *.pdb -File).Count -eq 0) "[$label] no loose .pdb inside package"

            foreach ($relative in @(
                'LICENSE.txt', 'ThirdPartyNotices.md', 'resources.pri',
                'Notices\CsWinRT.LICENSE.txt',
                'Notices\Microsoft.WindowsAppSDK.license.txt',
                'Notices\Microsoft.WindowsAppSDK.ML.license.txt',
                'Notices\Microsoft.WindowsAppSDK.NOTICE.txt',
                'Notices\Microsoft.Windows.AI.MachineLearning.ThirdPartyNotices.txt',
                'Notices\Microsoft.Web.WebView2.LICENSE.txt',
                'Notices\Microsoft.Web.WebView2.NOTICE.txt',
                'Notices\Microsoft.NETCore.App.LICENSE.TXT',
                'Notices\Microsoft.NETCore.App.ThirdPartyNotices.TXT',
                'Notices\Microsoft.NET.LibraryLicense.txt',
                'Notices\Microsoft.Windows.SDK.License.txt',
                'Public\plugin.json', 'OpenBar.Widget\OpenBar.Widget.exe')) {
                Check (Test-Path (Join-Path $unpack $relative)) "[$label] contains $relative"
            }
            $expectedNoticeFiles = @(
                'CsWinRT.LICENSE.txt',
                'Microsoft.NET.LibraryLicense.txt',
                'Microsoft.NETCore.App.LICENSE.TXT',
                'Microsoft.NETCore.App.ThirdPartyNotices.TXT',
                'Microsoft.Web.WebView2.LICENSE.txt',
                'Microsoft.Web.WebView2.NOTICE.txt',
                'Microsoft.Windows.AI.MachineLearning.ThirdPartyNotices.txt',
                'Microsoft.Windows.SDK.License.txt',
                'Microsoft.WindowsAppSDK.ML.license.txt',
                'Microsoft.WindowsAppSDK.NOTICE.txt',
                'Microsoft.WindowsAppSDK.license.txt'
            ) | Sort-Object
            $actualNoticeFiles = @(Get-ChildItem (Join-Path $unpack 'Notices') -File -ErrorAction SilentlyContinue | ForEach-Object { $_.Name } | Sort-Object)
            Check (($actualNoticeFiles -join '|') -eq ($expectedNoticeFiles -join '|')) "[$label] Notices\ set matches expected 11 files (actual count: $($actualNoticeFiles.Count))"
            $priItem = Get-Item (Join-Path $unpack 'resources.pri') -ErrorAction SilentlyContinue
            Check ($null -ne $priItem -and $priItem.Length -gt 0) "[$label] resources.pri is present and non-empty"
            $csWinRtText = if (Test-Path (Join-Path $unpack 'Notices\CsWinRT.LICENSE.txt')) { Get-Content (Join-Path $unpack 'Notices\CsWinRT.LICENSE.txt') -Raw } else { '' }
            Check ($csWinRtText -match 'MIT License' -and $csWinRtText -match 'Copyright \(c\) Microsoft Corporation') "[$label] CsWinRT.LICENSE.txt carries the distinct MIT attribution"

            # --- Lean payload content assertions (positive and negative, each architecture) ---
            foreach ($relative in @(
                'OpenBar.Widget\Microsoft.WinUI.dll',
                'OpenBar.Widget\Microsoft.Windows.SDK.NET.dll',
                'OpenBar.Widget\WinRT.Runtime.dll',
                'OpenBar.Widget\Microsoft.Web.WebView2.Core.dll',
                'OpenBar.Widget\Microsoft.Web.WebView2.Core.Projection.dll',
                'OpenBar.Widget\WebView2Loader.dll',
                'OpenBar.Widget\Microsoft.WindowsAppRuntime.Bootstrap.dll',
                'OpenBar.Widget\Microsoft.WindowsAppRuntime.Bootstrap.Net.dll',
                'OpenBar.Widget\WidBar.SDK.dll',
                'OpenBar.Widget\OpenBar.Core.dll',
                'OpenBar.Widget\coreclr.dll',
                'OpenBar.Widget\System.Private.CoreLib.dll',
                'OpenBar.Widget\hostfxr.dll',
                'OpenBar.Widget\hostpolicy.dll',
                'OpenBar.Widget\OpenBar.Widget.deps.json',
                'OpenBar.Widget\OpenBar.Widget.runtimeconfig.json')) {
                Check (Test-Path (Join-Path $unpack $relative)) "[$label] required component present: $relative"
            }
            foreach ($relative in @(
                'OpenBar.Widget\DirectML.dll',
                'OpenBar.Widget\onnxruntime.dll',
                'OpenBar.Widget\Microsoft.ML.OnnxRuntime.dll',
                'OpenBar.Widget\Microsoft.Windows.AI.MachineLearning.dll',
                'OpenBar.Widget\Microsoft.Windows.AI.MachineLearning.Projection.dll',
                'OpenBar.Widget\Microsoft.Windows.AI.ContentSafety.Projection.dll',
                'OpenBar.Widget\Microsoft.Windows.AI.Foundation.Projection.dll',
                'OpenBar.Widget\Microsoft.Windows.AI.Imaging.Projection.dll',
                'OpenBar.Widget\Microsoft.Windows.AI.Projection.dll',
                'OpenBar.Widget\Microsoft.Windows.AI.Text.Projection.dll',
                'OpenBar.Widget\Microsoft.Windows.AI.Video.Projection.dll',
                'OpenBar.Widget\System.Numerics.Tensors.dll',
                'OpenBar.Widget\Microsoft.Windows.Search.Projection.dll',
                'OpenBar.Widget\Microsoft.Windows.Widgets.Projection.dll',
                'OpenBar.Widget\DWriteCore.dll',
                'OpenBar.Widget\Microsoft.Graphics.Imaging.Projection.dll',
                'Microsoft.Web.WebView2.Core.dll',
                'Microsoft.Web.WebView2.Core.Projection.dll',
                'Microsoft.Web.WebView2.Core.winmd')) {
                Check (-not (Test-Path (Join-Path $unpack $relative))) "[$label] excluded or duplicate payload absent: $relative"
            }
            foreach ($forbiddenName in @(
                'DirectML.dll', 'onnxruntime.dll', 'Microsoft.ML.OnnxRuntime.dll',
                'Microsoft.Windows.AI.MachineLearning.dll', 'System.Numerics.Tensors.dll',
                'DWriteCore.dll', 'Microsoft.Windows.Search.Projection.dll',
                'Microsoft.Windows.Widgets.Projection.dll', 'Microsoft.Graphics.Imaging.Projection.dll')) {
                $hits = @(Get-ChildItem $unpack -Recurse -File -Filter $forbiddenName -ErrorAction SilentlyContinue)
                Check ($hits.Count -eq 0) "[$label] no $forbiddenName anywhere in package (actual: $($hits.Count))"
            }
            foreach ($pattern in @('Microsoft.Windows.AI.*.Projection.dll', '*.winmd')) {
                $hits = @(Get-ChildItem $unpack -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -like $pattern })
                Check ($hits.Count -eq 0) "[$label] no $pattern anywhere in package (actual: $($hits.Count))"
            }
            $oldRuntimeFiles = @(Get-ChildItem $unpack -Recurse -File -Filter '*_8.0.*' -ErrorAction SilentlyContinue)
            Check ($oldRuntimeFiles.Count -eq 0) "[$label] no .NET 8 runtime implementation files (actual: $($oldRuntimeFiles.Count))"

            $runtimeConfigPath = Join-Path $unpack 'OpenBar.Widget\OpenBar.Widget.runtimeconfig.json'
            if (Test-Path $runtimeConfigPath) {
                $runtimeConfig = Get-Content $runtimeConfigPath -Raw | ConvertFrom-Json
                $tfm = $runtimeConfig.runtimeOptions.tfm
                $included = @($runtimeConfig.runtimeOptions.includedFrameworks)
                $netCore = @($included | Where-Object { $_.name -eq 'Microsoft.NETCore.App' })
                Check ($tfm -eq 'net10.0') "[$label] runtimeconfig targets net10.0 (actual: $tfm)"
                Check ($netCore.Count -eq 1) "[$label] runtimeconfig declares included Microsoft.NETCore.App framework (actual: $($netCore.Count))"
                if ($netCore.Count -eq 1) {
                    Check ($netCore[0].version -eq $ExpectedRuntimeVersion) "[$label] self-contained .NET runtime version is $ExpectedRuntimeVersion (actual: $($netCore[0].version))"
                }
                Report "[$label] runtimeconfig: tfm=$tfm included=$(($included | ForEach-Object { "$($_.name)=$($_.version)" }) -join ', ')"
            }
            $fileCount = @(Get-ChildItem $unpack -Recurse -File).Count
            $totalBytes = (Get-ChildItem $unpack -Recurse -File | Measure-Object Length -Sum).Sum
            Report "[$label] unpacked inventory: $fileCount files, $totalBytes bytes"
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
