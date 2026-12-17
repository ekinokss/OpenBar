<#
.SYNOPSIS
    Builds the Microsoft Store (.msixupload, x64+ARM64 bundle) package
    from tracked source using the official Windows SDK MakeAppx/MakePri tools.

.DESCRIPTION
    The Windows Application Packaging Project (wapproj) remains the canonical
    contributor/sideload packaging project, but this host's Visual Studio 2022
    MSBuild 17 cannot resolve .NET SDK 10 while .NET 10 MSBuild cannot load the
    older Microsoft.DesktopBridge task set. The Store candidate is therefore
    assembled from tracked repository inputs only, with no dependency on any
    previously built or privately archived OpenBar package:

      1. `dotnet publish src\OpenBar.Widget\OpenBar.Widget.csproj` for
         win-x64 and win-arm64 (Release, self-contained .NET 10.0.16, no
         trimming). PDBs are generated for the symbol packages and are kept
         out of the MSIX payload.
      2. Generate each architecture's AppxManifest.xml from the tracked
         canonical packaging\OpenBar.Package\Package.appxmanifest by
         applying the reserved Store identity, PublisherDisplayName,
         ProcessorArchitecture, version, EN-US resource declaration, explicit
         FullTrustApplication executable/entry point, and the three framework
         PackageDependency entries. Plugin metadata and visual assets come
         from the tracked canonical manifest; the canonical manifest itself
         is hash-guarded and never modified.
      3. Generate resources.pri per architecture with Windows SDK
         makepri.exe from tracked Images/Notices/LICENSE/ThirdPartyNotices.md,
         the generated Public\plugin.json, and the compiled App.xbf from the
         current widget build, using the tracked
         packaging\OpenBar.Package\Store\priconfig.template.xml. No private
         package or prebuilt PRI is used.
      4. Stage each architecture layout (MSIX payload without .pdb files),
         pack with makeappx.exe, create per-architecture .appxsym symbol
         packages from the published PDBs, bundle x64+arm64, and zip the
         bundle plus both .appxsym files into the .msixupload.
      5. Print artifact paths/sizes/SHA-256 and run
         scripts\verify-store-package.ps1 -Mode Store on the exact upload.

    No certificate is applied: the Store re-signs the package at
    certification. Required build tools are .NET SDK 10.0.405 (pinned in
    global.json) and Windows SDK 10.0.26100 x64 makeappx.exe/makepri.exe.

.PARAMETER Configuration
    Must be Release (only Release is accepted for Store submissions).
.PARAMETER DotNetPath
    Path to a .NET SDK 10 `dotnet` executable (default: dotnet on PATH).
.PARAMETER MakeAppxPath
    Optional explicit path to Windows SDK makeappx.exe (default: newest SDK).
.PARAMETER MakePriPath
    Optional explicit path to Windows SDK makepri.exe (default: alongside
    makeappx.exe, else newest SDK).
.PARAMETER SkipVerify
    Skips the post-build verify-store-package.ps1 gate.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$DotNetPath = 'dotnet',
    [string]$MakeAppxPath = '',
    [string]$MakePriPath = '',
    [switch]$SkipVerify
)

$ErrorActionPreference = 'Stop'
if ($Configuration -ne 'Release') { throw 'Store submissions must be built in Release configuration.' }
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$packageVersion = '0.2.2.0'
$pluginVersion = '0.2.2'
$expectedRuntimeVersion = '10.0.16'
$expectedTargetFramework = 'net10.0-windows10.0.19041.0'
$storeIdentityName = 'ekinoks.OpenBar'
$storePublisher = 'CN=E8B8A6B8-AEB4-48D6-8107-61B30E367A21'
$storePublisherDisplayName = 'ekinoks'
$frameworkDependencies = @(
    @{ Name = 'Microsoft.WindowsAppRuntime.2'; MinVersion = '2.6.4.0'; Publisher = 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US' },
    @{ Name = 'Microsoft.VCLibs.140.00.UWPDesktop'; MinVersion = '14.0.33728.0'; Publisher = 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US' },
    @{ Name = 'Microsoft.VCLibs.140.00'; MinVersion = '14.0.33519.0'; Publisher = 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US' }
)

function Invoke-External {
    param([string]$Label, [string]$FilePath, [string[]]$Arguments)
    Write-Host "==> $Label" -ForegroundColor Cyan
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Label failed with exit code $LASTEXITCODE" }
}

function Show-Hash {
    param([string]$Path)
    $item = Get-Item $Path
    $hash = (Get-FileHash $Path -Algorithm SHA256).Hash
    Write-Host ("  {0} bytes  SHA256={1}  {2}" -f $item.Length, $hash, $item.FullName)
}

function Find-SdkTool {
    param([string]$ToolName, [string]$ExplicitPath)
    if ($ExplicitPath) {
        if (-not (Test-Path $ExplicitPath)) { throw "$ToolName not found at explicit path: $ExplicitPath" }
        return (Resolve-Path $ExplicitPath).Path
    }
    $kitsBin = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    if (Test-Path $kitsBin) {
        $candidate = Get-ChildItem $kitsBin -Directory |
            Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
            Sort-Object { [version]$_.Name } -Descending |
            ForEach-Object { Join-Path $_.FullName "x64\$ToolName" } |
            Where-Object { Test-Path $_ } |
            Select-Object -First 1
        if ($candidate) { return $candidate }
    }
    throw "$ToolName was not found in the Windows SDK ($kitsBin)."
}

function New-StoreManifest {
    param([string]$CanonicalPath, [string]$Architecture, [string]$OutputPath)
    [xml]$doc = Get-Content $CanonicalPath -Raw
    $ns = $doc.DocumentElement.NamespaceURI
    $identity = $doc.Package.Identity
    $identity.SetAttribute('Name', $storeIdentityName)
    $identity.SetAttribute('Publisher', $storePublisher)
    $identity.SetAttribute('Version', $packageVersion)
    $identity.SetAttribute('ProcessorArchitecture', $Architecture)
    $doc.Package.Properties.PublisherDisplayName = $storePublisherDisplayName

    $dependencies = $doc.Package.Dependencies
    foreach ($node in @($dependencies.SelectNodes("*[local-name()='PackageDependency']"))) {
        $dependencies.RemoveChild($node) | Out-Null
    }
    foreach ($dep in $frameworkDependencies) {
        $el = $doc.CreateElement('PackageDependency', $ns)
        $el.SetAttribute('Name', $dep.Name)
        $el.SetAttribute('MinVersion', $dep.MinVersion)
        $el.SetAttribute('Publisher', $dep.Publisher)
        $dependencies.AppendChild($el) | Out-Null
    }

    $resources = $doc.Package.Resources
    while ($resources.HasChildNodes) { $resources.RemoveChild($resources.FirstChild) | Out-Null }
    $resource = $doc.CreateElement('Resource', $ns)
    $resource.SetAttribute('Language', 'EN-US')
    $resources.AppendChild($resource) | Out-Null

    $application = $doc.Package.Applications.Application
    if ($application.GetAttribute('Executable') -ne '$targetnametoken$.exe') { throw 'Unexpected canonical manifest executable token.' }
    if ($application.GetAttribute('EntryPoint') -ne '$targetentrypoint$') { throw 'Unexpected canonical manifest entry-point token.' }
    $application.SetAttribute('Executable', 'OpenBar.Widget\OpenBar.Widget.exe')
    $application.SetAttribute('EntryPoint', 'Windows.FullTrustApplication')
    foreach ($node in @($doc.SelectNodes("//*[local-name()='Metadata']"))) { $node.ParentNode.RemoveChild($node) | Out-Null }

    $settings = [System.Xml.XmlWriterSettings]::new()
    $settings.Indent = $true
    $settings.Encoding = [System.Text.UTF8Encoding]::new($false)
    $settings.NewLineChars = "`n"
    $writer = [System.Xml.XmlWriter]::Create($OutputPath, $settings)
    try { $doc.Save($writer) } finally { $writer.Dispose() }

    [xml]$saved = Get-Content $OutputPath -Raw
    if ($saved.Package.Identity.Name -ne $storeIdentityName) { throw "Generated $Architecture Store manifest identity mismatch." }
    if ($saved.Package.Identity.Publisher -ne $storePublisher) { throw "Generated $Architecture Store manifest publisher mismatch." }
    if ($saved.Package.Identity.Version -ne $packageVersion) { throw "Generated $Architecture Store manifest version mismatch." }
    if ($saved.Package.Identity.ProcessorArchitecture -ne $Architecture) { throw "Generated $Architecture Store manifest architecture mismatch." }
    if ($saved.Package.Properties.PublisherDisplayName -ne $storePublisherDisplayName) { throw "Generated $Architecture Store manifest PublisherDisplayName mismatch." }
    $ext = $saved.SelectSingleNode('//*[local-name()="AppExtension"]')
    if ($null -eq $ext -or $ext.GetAttribute('Name') -ne 'com.widbar.widget' -or $ext.GetAttribute('Id') -ne 'agentpulse') { throw "Generated $Architecture Store manifest AppExtension mismatch." }
    $pluginIdNode = $saved.SelectSingleNode('//*[local-name()="WidBarPluginId"]')
    if ($null -eq $pluginIdNode -or $pluginIdNode.InnerText -ne 'com.ekin.agentpulse') { throw "Generated $Architecture Store manifest plugin id mismatch." }
}

# --- Locate tools and guard the tracked canonical manifest ---
$dotnetVersion = (& $DotNetPath --version 2>&1 | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $dotnetVersion -notmatch '^10\.0\.\d+$') {
    throw "A .NET SDK 10 toolchain is required (dotnet --version returned '$dotnetVersion' from '$DotNetPath')."
}
Write-Host "dotnet SDK: $dotnetVersion ($DotNetPath)"

$MakeAppxPath = Find-SdkTool -ToolName 'makeappx.exe' -ExplicitPath $MakeAppxPath
if (-not $MakePriPath) {
    $sibling = Join-Path (Split-Path -Parent $MakeAppxPath) 'makepri.exe'
    if (Test-Path $sibling) { $MakePriPath = $sibling }
}
$MakePriPath = Find-SdkTool -ToolName 'makepri.exe' -ExplicitPath $MakePriPath
Write-Host "MakeAppx: $MakeAppxPath"
Write-Host "MakePri:  $MakePriPath"

$canonical = Join-Path $root 'packaging\OpenBar.Package\Package.appxmanifest'
$canonicalHashBefore = (Get-FileHash $canonical -Algorithm SHA256).Hash
[xml]$canonXml = Get-Content $canonical -Raw
if ($canonXml.Package.Identity.Name -ne 'Ekin.AgentPulse.Widget') { throw 'Canonical manifest identity changed unexpectedly.' }
if ($canonXml.Package.Identity.Publisher -ne 'CN=AgentPulse Development') { throw 'Canonical manifest publisher changed unexpectedly.' }
if ($canonXml.Package.Properties.PublisherDisplayName -ne 'AgentPulse') { throw 'Canonical manifest PublisherDisplayName changed unexpectedly.' }
if ($canonXml.Package.Identity.Version -ne $packageVersion) { throw "Canonical manifest version must be $packageVersion." }
Write-Host "Canonical contributor manifest SHA256: $canonicalHashBefore"

$priTemplatePath = Join-Path $root 'packaging\OpenBar.Package\Store\priconfig.template.xml'
if (-not (Test-Path $priTemplatePath)) { throw "Tracked MakePri template missing: $priTemplatePath" }
$priTemplate = Get-Content $priTemplatePath -Raw

Add-Type -AssemblyName System.IO.Compression.FileSystem
$storeWork = Join-Path $root 'packaging\OpenBar.Package\obj\store'
if (Test-Path $storeWork) { Remove-Item $storeWork -Recurse -Force }
$resourcesStage = Join-Path $storeWork 'resources'
$publishRoot = Join-Path $storeWork 'publish'
$layoutRoot = Join-Path $storeWork 'layout'
$manifestRoot = Join-Path $storeWork 'manifest'
$priRoot = Join-Path $storeWork 'pri'
$embedRoot = Join-Path $storeWork 'embed'
$symbolRoot = Join-Path $storeWork 'symbols'
$artifactsDir = Join-Path $storeWork 'artifacts'
foreach ($dir in @($resourcesStage, $publishRoot, $layoutRoot, $manifestRoot, $priRoot, $embedRoot, $symbolRoot, $artifactsDir)) {
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
}

# --- Publish self-contained widget per architecture with PDBs ---
foreach ($arch in @('x64', 'arm64')) {
    $platform = if ($arch -eq 'x64') { 'x64' } else { 'ARM64' }
    $rid = "win-$arch"
    $pubDir = Join-Path $publishRoot $arch
    Invoke-External "Publish widget ($arch, self-contained .NET 10, Release, symbols)" $DotNetPath @(
        'publish', 'src\OpenBar.Widget\OpenBar.Widget.csproj', '-c', $Configuration,
        "-p:Platform=$platform", '-r', $rid, '--self-contained', 'true',
        '-p:PublishTrimmed=false', '-o', $pubDir, '--nologo'
    )
    $runtimeConfigPath = Join-Path $pubDir 'OpenBar.Widget.runtimeconfig.json'
    if (-not (Test-Path $runtimeConfigPath)) { throw "Publish output missing runtimeconfig.json ($arch)." }
    $rc = Get-Content $runtimeConfigPath -Raw | ConvertFrom-Json
    $netCore = @($rc.runtimeOptions.includedFrameworks | Where-Object { $_.name -eq 'Microsoft.NETCore.App' })
    if ($rc.runtimeOptions.tfm -ne 'net10.0' -or $netCore.Count -ne 1 -or $netCore[0].version -ne $expectedRuntimeVersion) {
        throw "Unexpected .NET runtime configuration ($arch): tfm=$($rc.runtimeOptions.tfm) included=$($netCore | ForEach-Object { $_.version })"
    }
    foreach ($required in @('OpenBar.Widget.exe', 'OpenBar.Widget.dll', 'OpenBar.Core.dll', 'WidBar.SDK.dll', 'Microsoft.WinUI.dll', 'Microsoft.Windows.SDK.NET.dll', 'WinRT.Runtime.dll', 'Microsoft.Web.WebView2.Core.dll', 'coreclr.dll')) {
        if (-not (Test-Path (Join-Path $pubDir $required))) { throw "Required published file missing ($arch): $required" }
    }
    $forbiddenPublished = @(
        'DirectML.dll', 'onnxruntime.dll', 'Microsoft.ML.OnnxRuntime.dll',
        'Microsoft.Windows.AI.MachineLearning.dll', 'Microsoft.Windows.AI.MachineLearning.Projection.dll',
        'Microsoft.Windows.AI.Projection.dll', 'Microsoft.Windows.AI.ContentSafety.Projection.dll',
        'Microsoft.Windows.AI.Foundation.Projection.dll', 'Microsoft.Windows.AI.Imaging.Projection.dll',
        'Microsoft.Windows.AI.Text.Projection.dll', 'Microsoft.Windows.AI.Video.Projection.dll',
        'Microsoft.Graphics.Imaging.Projection.dll', 'System.Numerics.Tensors.dll',
        'DWriteCore.dll', 'Microsoft.Windows.Search.Projection.dll', 'Microsoft.Windows.Widgets.Projection.dll'
    )
    foreach ($forbidden in $forbiddenPublished) {
        if (Test-Path (Join-Path $pubDir $forbidden)) { throw "Excluded payload present in publish output ($arch): $forbidden" }
    }
    $extraForbidden = @(Get-ChildItem $pubDir -File | Where-Object { $_.Name -like 'Microsoft.Windows.AI.*.Projection.dll' -or $_.Extension -eq '.winmd' })
    if ($extraForbidden.Count -gt 0) { throw "Excluded AI projection/WinMD payload present in publish output ($arch): $($extraForbidden.Name -join ', ')" }

    $pdbFiles = @(Get-ChildItem $pubDir -File -Filter *.pdb | Sort-Object Name)
    $expectedPdbs = @('OpenBar.Core.pdb', 'OpenBar.Widget.pdb')
    if (($pdbFiles.Name -join ',') -ne ($expectedPdbs -join ',')) {
        throw "Unexpected publish PDB set ($arch): $($pdbFiles.Name -join ', ')"
    }
    foreach ($pdb in $pdbFiles) {
        if ($pdb.Length -le 0) { throw "Empty published PDB ($arch): $($pdb.Name)" }
    }
    $xbfPath = Join-Path $root "src\OpenBar.Widget\obj\$platform\$Configuration\$expectedTargetFramework\$rid\App.xbf"
    if (-not (Test-Path $xbfPath)) {
        $xbfPath = Join-Path $root "src\OpenBar.Widget\obj\$platform\$Configuration\$expectedTargetFramework\$rid\embed\App.xbf"
    }
    if (-not (Test-Path $xbfPath)) { throw "Compiled App.xbf not found for $arch under src\OpenBar.Widget\obj." }
    $embedDir = Join-Path $embedRoot $arch
    New-Item -ItemType Directory -Path $embedDir -Force | Out-Null
    Copy-Item -Path $xbfPath -Destination (Join-Path $embedDir 'App.xbf') -Force
    'App.xbf' | Set-Content (Join-Path $embedDir 'embed.resfiles') -Encoding ASCII

    Write-Host "  publish $arch files=$(@(Get-ChildItem $pubDir -File).Count) bytes=$((Get-ChildItem $pubDir -File | Measure-Object Length -Sum).Sum) xbf=$(Get-FileHash $xbfPath -Algorithm SHA256 | Select-Object -ExpandProperty Hash)"
}

# --- Stage tracked resources (shared by MakePri and MSIX layouts) ---
$noticesSource = Join-Path $root 'packaging\OpenBar.Package\Notices'
$imagesSource = Join-Path $root 'packaging\OpenBar.Package\Images'
$pluginJson = Join-Path $root 'src\OpenBar.Widget\obj\widbar\plugin.json'
if (-not (Test-Path $pluginJson)) { throw "Generated plugin.json missing: $pluginJson" }
$plugin = Get-Content $pluginJson -Raw | ConvertFrom-Json
if ($plugin.id -ne 'com.ekin.agentpulse' -or $plugin.version -ne $pluginVersion -or $plugin.executable -ne 'OpenBar.Widget.exe') {
    throw "Generated plugin.json mismatch: id=$($plugin.id) version=$($plugin.version) executable=$($plugin.executable)"
}
Write-Host "plugin.json version: $($plugin.version)"
New-Item -ItemType Directory -Path (Join-Path $resourcesStage 'Notices'), (Join-Path $resourcesStage 'Public'), (Join-Path $resourcesStage 'Images') -Force | Out-Null
Copy-Item -Path (Join-Path $imagesSource '*') -Destination (Join-Path $resourcesStage 'Images') -Force
Get-ChildItem $noticesSource -File | ForEach-Object {
    $packagedName = if ($_.Name -eq 'Microsoft.NETCore.App.THIRD-PARTY-NOTICES.TXT') { 'Microsoft.NETCore.App.ThirdPartyNotices.TXT' } else { $_.Name }
    Copy-Item -Path $_.FullName -Destination (Join-Path $resourcesStage "Notices\$packagedName") -Force
}
Copy-Item -Path $pluginJson -Destination (Join-Path $resourcesStage 'Public\plugin.json') -Force
Copy-Item -Path (Join-Path $root 'LICENSE') -Destination (Join-Path $resourcesStage 'LICENSE.txt') -Force
Copy-Item -Path (Join-Path $root 'ThirdPartyNotices.md') -Destination (Join-Path $resourcesStage 'ThirdPartyNotices.md') -Force

# --- Generate manifests, PRI files, layouts, MSIXes and symbol packages ---
$msixPaths = @{}
$appxsymPaths = @{}
foreach ($arch in @('x64', 'arm64')) {
    $pubDir = Join-Path $publishRoot $arch
    $manifestPath = Join-Path $manifestRoot "AppxManifest-$arch.xml"
    New-StoreManifest -CanonicalPath $canonical -Architecture $arch -OutputPath $manifestPath

    $embedDir = Join-Path $embedRoot $arch
    $priDir = Join-Path $priRoot $arch
    New-Item -ItemType Directory -Path $priDir -Force | Out-Null
    $configPath = Join-Path $priDir 'priconfig.xml'
    $configText = $priTemplate.Replace('__RESOURCES_ROOT__', [System.Security.SecurityElement]::Escape($resourcesStage)).Replace('__EMBED_ROOT__', [System.Security.SecurityElement]::Escape($embedDir))
    if ($configText.Contains('__RESOURCES_ROOT__') -or $configText.Contains('__EMBED_ROOT__')) { throw 'Unreplaced placeholder in MakePri configuration.' }
    [System.IO.File]::WriteAllText($configPath, $configText, [System.Text.UTF8Encoding]::new($false))
    $priPath = Join-Path $priDir 'resources.pri'
    Invoke-External "Generate resources.pri ($arch, MakePri)" $MakePriPath @('new', '/pr', $resourcesStage, '/cf', $configPath, '/mn', $manifestPath, '/of', $priPath, '/in', $storeIdentityName, '/o')
    if (-not (Test-Path $priPath) -or (Get-Item $priPath).Length -le 0) { throw "resources.pri generation failed ($arch)." }
    $strayPri = @(Get-ChildItem $resourcesStage, $embedDir -Recurse -File -Filter *.pri)
    if ($strayPri.Count -gt 0) { throw "MakePri emitted unexpected split PRI file(s) ($arch): $($strayPri.Name -join ', ')" }
    $dumpPath = Join-Path $priDir 'resources.dump.xml'
    Invoke-External "Inspect resources.pri ($arch, MakePri dump)" $MakePriPath @('dump', '/if', $priPath, '/of', $dumpPath, '/o') | Out-Null
    $dumpText = Get-Content $dumpPath -Raw
    foreach ($needle in @("ResourceMap name=`"$storeIdentityName`"", 'name="App.xbf"', 'EmbeddedData', 'Scale-100', 'Scale-125', 'Scale-150', 'Scale-200', 'Scale-400', 'TargetSize-16', 'AlternateForm-UNPLATED', 'Images\StoreLogo.scale-400.png')) {
        if (-not $dumpText.Contains($needle)) { throw "resources.pri validation failed ($arch): missing '$needle'" }
    }
    Remove-Item $dumpPath -Force
    Write-Host "  resources.pri ${arch}: $((Get-Item $priPath).Length) bytes SHA256=$((Get-FileHash $priPath -Algorithm SHA256).Hash)"

    $layout = Join-Path $layoutRoot $arch
    New-Item -ItemType Directory -Path (Join-Path $layout 'OpenBar.Widget') -Force | Out-Null
    Copy-Item -Path (Join-Path $pubDir '*') -Destination (Join-Path $layout 'OpenBar.Widget') -Recurse -Force
    Get-ChildItem (Join-Path $layout 'OpenBar.Widget') -Recurse -File -Filter *.pdb | Remove-Item -Force
    Copy-Item -Path (Join-Path $resourcesStage 'Images') -Destination $layout -Recurse -Force
    Copy-Item -Path (Join-Path $resourcesStage 'Notices') -Destination $layout -Recurse -Force
    Copy-Item -Path (Join-Path $resourcesStage 'Public') -Destination $layout -Recurse -Force
    Copy-Item -Path (Join-Path $resourcesStage 'LICENSE.txt'), (Join-Path $resourcesStage 'ThirdPartyNotices.md') -Destination $layout -Force
    Copy-Item -Path $manifestPath -Destination (Join-Path $layout 'AppxManifest.xml') -Force
    Copy-Item -Path $priPath -Destination (Join-Path $layout 'resources.pri') -Force

    $strayPdb = @(Get-ChildItem $layout -Recurse -File -Filter *.pdb -ErrorAction SilentlyContinue)
    if ($strayPdb.Count -gt 0) { throw "Loose .pdb file(s) in $arch layout: $($strayPdb.Name -join ', ')" }

    $msixPath = Join-Path $artifactsDir "OpenBar.Package_${packageVersion}_${arch}.msix"
    Invoke-External "Pack $arch MSIX (MakeAppx)" $MakeAppxPath @('pack', '/d', $layout, '/p', $msixPath, '/o')
    $msixPaths[$arch] = $msixPath

    $symbolDir = Join-Path $symbolRoot $arch
    New-Item -ItemType Directory -Path $symbolDir -Force | Out-Null
    foreach ($pdb in @('OpenBar.Core.pdb', 'OpenBar.Widget.pdb')) {
        Copy-Item -Path (Join-Path $pubDir $pdb) -Destination (Join-Path $symbolDir $pdb) -Force
    }
    $appxsymPath = Join-Path $artifactsDir "OpenBar.Package_${packageVersion}_${arch}.appxsym"
    if (Test-Path $appxsymPath) { Remove-Item $appxsymPath -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($symbolDir, $appxsymPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    $appxsymPaths[$arch] = $appxsymPath
}

# --- Bundle both architectures and produce the Store upload ---
$bundleStaging = Join-Path $storeWork 'bundle'
New-Item -ItemType Directory -Path $bundleStaging -Force | Out-Null
foreach ($arch in @('x64', 'arm64')) {
    Copy-Item -Path $msixPaths[$arch] -Destination (Join-Path $bundleStaging (Split-Path $msixPaths[$arch] -Leaf)) -Force
}
$bundlePath = Join-Path $artifactsDir "OpenBar.Package_${packageVersion}_x64_arm64.msixbundle"
Invoke-External 'Bundle x64+arm64 MSIX (MakeAppx)' $MakeAppxPath @('bundle', '/d', $bundleStaging, '/p', $bundlePath, '/o')

$uploadStaging = Join-Path $storeWork 'upload'
New-Item -ItemType Directory -Path $uploadStaging -Force | Out-Null
Copy-Item -Path $bundlePath -Destination $uploadStaging -Force
foreach ($arch in @('x64', 'arm64')) {
    Copy-Item -Path $appxsymPaths[$arch] -Destination $uploadStaging -Force
}
$uploadPath = Join-Path $artifactsDir "OpenBar.Package_${packageVersion}_x64_arm64_bundle.msixupload"
if (Test-Path $uploadPath) { Remove-Item $uploadPath -Force }
[System.IO.Compression.ZipFile]::CreateFromDirectory($uploadStaging, $uploadPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

# --- Canonical manifest must stay byte-identical ---
if ((Get-FileHash $canonical -Algorithm SHA256).Hash -ne $canonicalHashBefore) {
    throw 'Canonical manifest changed during Store build! It must stay byte-identical at rest.'
}
Write-Host "Canonical manifest SHA256 unchanged: $canonicalHashBefore"

Write-Host '==> Store artifacts' -ForegroundColor Cyan
Show-Hash $uploadPath
Show-Hash $bundlePath
foreach ($arch in @('x64', 'arm64')) {
    Show-Hash $msixPaths[$arch]
    Show-Hash $appxsymPaths[$arch]
}

if (-not $SkipVerify) {
    Write-Host '==> Verify Store package (identity, version, lean payload, notices, symbols)' -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'verify-store-package.ps1') -Mode 'Store' -PackagePath $uploadPath
}

Write-Host 'Store build completed.' -ForegroundColor Green
