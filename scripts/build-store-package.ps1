<#
.SYNOPSIS
    Builds the Microsoft Store (.msixupload, x64+ARM64 bundle) package.

.DESCRIPTION
    Mechanism (canonical manifest is never modified at rest):
    1. Reads packaging\OpenBar.Package\Package.appxmanifest (contributor
       identity, tracked in git) and makes a byte-preserving copy with
       exactly three token replacements, written to the ignored path
       packaging\OpenBar.Package\obj\store\Package.store.appxmanifest:
         Identity Name        Ekin.AgentPulse.Widget      -> ekinoks.OpenBar
         Identity Publisher   CN=AgentPulse Development   -> CN=E8B8A6B8-AEB4-48D6-8107-61B30E367A21
         PublisherDisplayName AgentPulse                  -> ekinoks
       Every other byte is identical; Version stays 0.2.0.0.
    2. The wapproj AppxManifest item is $(StoreManifestPath), defaulting
       to the canonical Package.appxmanifest. This script passes
       -p:StoreManifestPath=<generated copy> as a global MSBuild property,
       so the contributor build (default) and the Store build (override)
       share one project file and the canonical file is never rewritten.
    3. Two separate MSBuild steps (WidBar template Store procedure):
       Restore, then Build with AppxBundle=Always,
       AppxBundlePlatforms=x64|arm64, UapAppxPackageBuildMode=StoreUpload,
       AppxAutoIncrementPackageRevision=false. Platform=x64 for the outer
       project; the bundle still contains both architectures.
    4. Signing: AppxPackageSigningEnabled=false (wapproj) plus
       StoreUpload mode produce an unsigned upload; the Store re-signs
       at certification. This differs from the contributor sideload
       package, which is signed with a personal certificate
       (CN=AgentPulse Development) matching the contributor publisher.
       The two identities are different package families (Name+Publisher
       define the family) and can coexist as separate installs.
    5. Prints artifact paths/sizes/SHA-256 (upload, bundle, each inner
       .msix) and runs scripts\verify-store-package.ps1 -Mode Store,
       which asserts the Store identity in every architecture manifest
       and fails the build on any cross-mode emission.

    Precondition: src\OpenBar.Widget\obj\widbar\plugin.json exists (the
    wapproj links it as Public\plugin.json). If missing, the widget is
    built once first, mirroring scripts\build.ps1 ordering.

.PARAMETER Configuration
    Debug or Release (default Release, as for a Store submission).
.PARAMETER SkipVerify
    Skips the post-build verify-store-package.ps1 gate.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SkipVerify
)

$ErrorActionPreference = 'Stop'
if ($Configuration -ne 'Release') { throw 'Store submissions must be built in Release configuration.' }
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$storeIdentityName = 'ekinoks.OpenBar'
$storePublisher = 'CN=E8B8A6B8-AEB4-48D6-8107-61B30E367A21'
$storePublisherDisplayName = 'ekinoks'

function Invoke-Step {
    param([string]$Label, [scriptblock]$Action)
    Write-Host "==> $Label" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) { throw "$Label failed with exit code $LASTEXITCODE" }
}

function Count-Occurrences {
    param([string]$Text, [string]$Token)
    $count = 0; $index = 0
    while (($index = $Text.IndexOf($Token, $index, [StringComparison]::Ordinal)) -ge 0) {
        $count++; $index += $Token.Length
    }
    return $count
}

function Show-Hash {
    param([string]$Path)
    $item = Get-Item $Path
    $hash = (Get-FileHash $Path -Algorithm SHA256).Hash
    Write-Host ("  {0} bytes  SHA256={1}  {2}" -f $item.Length, $hash, $item.FullName)
}

# --- Locate MSBuild with DesktopBridge targets (same logic as build.ps1) ---
$msbuild = $null
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (Test-Path $vswhere) {
    $vsInstall = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
    if ($vsInstall) {
        $candidate = Join-Path $vsInstall 'MSBuild\Current\Bin\MSBuild.exe'
        $bridge = Join-Path $vsInstall 'MSBuild\Microsoft\DesktopBridge\Microsoft.DesktopBridge.props'
        if ((Test-Path $candidate) -and (Test-Path $bridge)) { $msbuild = $candidate }
    }
}
if (-not $msbuild) {
    $msbuild = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe'
}
if (-not (Test-Path $msbuild)) { throw "MSBuild not found: $msbuild" }
Write-Host "MSBuild: $msbuild"

# --- Generate transformed Store manifest under ignored obj/ path ---
$canonical = Join-Path $root 'packaging\OpenBar.Package\Package.appxmanifest'
$wapproj = Join-Path $root 'packaging\OpenBar.Package\OpenBar.Package.wapproj'
$storeDir = Join-Path $root 'packaging\OpenBar.Package\obj\store'
$storeManifest = Join-Path $storeDir 'Package.store.appxmanifest'
$canonicalHashBefore = (Get-FileHash $canonical -Algorithm SHA256).Hash

$text = [System.IO.File]::ReadAllText($canonical, [System.Text.Encoding]::UTF8)
$replacements = @(
    @{ From = 'Name="Ekin.AgentPulse.Widget"';               To = "Name=`"$storeIdentityName`"" }
    @{ From = 'Publisher="CN=AgentPulse Development"';       To = "Publisher=`"$storePublisher`"" }
    @{ From = '<PublisherDisplayName>AgentPulse</PublisherDisplayName>'; To = "<PublisherDisplayName>$storePublisherDisplayName</PublisherDisplayName>" }
)
foreach ($r in $replacements) {
    $n = Count-Occurrences $text $r.From
    if ($n -ne 1) { throw "Expected exactly 1 occurrence of '$($r.From)' in canonical manifest, found $n. Aborting Store transform." }
    $text = $text.Replace($r.From, $r.To)
}
[xml]$storeXml = $text
if ($storeXml.Package.Identity.Name -ne $storeIdentityName) { throw 'Transformed identity name mismatch.' }
if ($storeXml.Package.Identity.Publisher -ne $storePublisher) { throw 'Transformed publisher mismatch.' }
if ($storeXml.Package.Properties.PublisherDisplayName -ne $storePublisherDisplayName) { throw 'Transformed publisher display name mismatch.' }
if ($storeXml.Package.Identity.Version -ne '0.2.0.0') { throw 'Transformed version must stay 0.2.0.0.' }

New-Item -ItemType Directory -Path $storeDir -Force | Out-Null
# No BOM, matching the canonical file (which has no BOM).
[System.IO.File]::WriteAllText($storeManifest, $text, [System.Text.UTF8Encoding]::new($false))
Write-Host "Generated Store manifest: $storeManifest"
if ((Get-FileHash $canonical -Algorithm SHA256).Hash -ne $canonicalHashBefore) { throw 'Canonical manifest changed during transform!' }

# --- Ensure generated plugin.json exists (wapproj links it) ---
$pluginJson = Join-Path $root 'src\OpenBar.Widget\obj\widbar\plugin.json'
Invoke-Step 'Build widget (fresh plugin.json)' {
    dotnet build (Join-Path $root 'src\OpenBar.Widget\OpenBar.Widget.csproj') -c $Configuration -p:Platform=x64 --nologo
}

# --- Two-step Restore / Build with Store bundle properties ---
$buildStart = Get-Date
$manifestProp = "-p:StoreManifestPath=$storeManifest"
Invoke-Step 'Restore package project (Store)' {
    & $msbuild $wapproj -t:Restore -p:Configuration=$Configuration -p:Platform=x64 $manifestProp -nologo -v:minimal
}
Invoke-Step 'Build package project (StoreUpload bundle x64|arm64)' {
    & $msbuild $wapproj -t:Build -p:Configuration=$Configuration -p:Platform=x64 `
        '-p:AppxBundle=Always' '-p:AppxBundlePlatforms=x64|arm64' '-p:UapAppxPackageBuildMode=StoreUpload' `
        '-p:AppxAutoIncrementPackageRevision=false' $manifestProp -nologo -v:minimal
}

if ((Get-FileHash $canonical -Algorithm SHA256).Hash -ne $canonicalHashBefore) {
    throw 'Canonical manifest changed during Store build! It must stay byte-identical at rest.'
}
Write-Host "Canonical manifest SHA256 unchanged: $canonicalHashBefore"

# --- Report artifacts + hashes ---
$appPackages = Join-Path $root 'packaging\OpenBar.Package\AppPackages'
$upload = Get-ChildItem $appPackages -Recurse -Filter *.msixupload | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $upload) { throw 'No .msixupload produced under AppPackages.' }
if ($upload.LastWriteTime -lt $buildStart.AddSeconds(-2)) { throw "Newest .msixupload ($($upload.FullName), $($upload.LastWriteTime.ToString('o'))) predates this build (started $($buildStart.ToString('o'))); refusing stale artifact." }
Write-Host '==> Store artifacts' -ForegroundColor Cyan
Show-Hash $upload.FullName

$inspect = Join-Path ([IO.Path]::GetTempPath()) ("openbar-store-build-" + [guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $inspect -Force | Out-Null
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::ExtractToDirectory($upload.FullName, $inspect)
    Write-Host '  upload contents:'
    Get-ChildItem $inspect -File | Sort-Object Name | ForEach-Object { Show-Hash $_.FullName }
    foreach ($bundle in (Get-ChildItem $inspect -Recurse -Filter *.msixbundle -File)) {
        $bundleDir = Join-Path $inspect ("bundle-" + $bundle.BaseName)
        [System.IO.Compression.ZipFile]::ExtractToDirectory($bundle.FullName, $bundleDir)
        Write-Host '  bundle contents (architecture + scale resource .msix):'
        Get-ChildItem $bundleDir -Recurse -Filter *.msix -File | Sort-Object Name | ForEach-Object { Show-Hash $_.FullName }
    }
    $pdbs = @(Get-ChildItem $inspect -Recurse -Filter *.pdb -File | Where-Object { $_.FullName -notmatch '\\bundle-' })
    Write-Host ("  loose .pdb files at upload level: {0}" -f $pdbs.Count)
    foreach ($sym in (Get-ChildItem $inspect -Filter *.appxsym -File)) {
        $symDir = Join-Path $inspect ("sym-" + $sym.BaseName)
        [System.IO.Compression.ZipFile]::ExtractToDirectory($sym.FullName, $symDir)
        $inside = @(Get-ChildItem $symDir -Recurse -Filter *.pdb -File)
        Write-Host ("  symbol package {0}: {1} .pdb file(s): {2}" -f $sym.Name, $inside.Count, (($inside | ForEach-Object { $_.Name }) -join ', '))
    }
}
finally {
    if (Test-Path $inspect) { Remove-Item $inspect -Recurse -Force -ErrorAction SilentlyContinue }
}

if (-not $SkipVerify) {
    Invoke-Step 'Verify Store package identity' {
        & (Join-Path $PSScriptRoot 'verify-store-package.ps1') -Mode Store -PackagePath $upload.FullName
    }
}

Write-Host 'Store build completed.' -ForegroundColor Green
