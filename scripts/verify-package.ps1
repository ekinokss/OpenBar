[CmdletBinding()]
param(
    [string]$ExpectedPackageVersion = '0.2.1.0',
    [string]$ExpectedPluginVersion = '0.2.1'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$failures = [System.Collections.Generic.List[string]]::new()

function Check {
    param([bool]$Condition, [string]$Message)

    if ($Condition) {
        Write-Host "PASS  $Message" -ForegroundColor Green
    }
    else {
        Write-Host "FAIL  $Message" -ForegroundColor Red
        $failures.Add($Message)
    }
}

$csprojPath = Join-Path $root 'src\OpenBar.Widget\OpenBar.Widget.csproj'
$manifestPath = Join-Path $root 'packaging\OpenBar.Package\Package.appxmanifest'
$wapprojPath = Join-Path $root 'packaging\OpenBar.Package\OpenBar.Package.wapproj'
$pluginPath = Join-Path $root 'src\OpenBar.Widget\obj\widbar\plugin.json'
$globalJsonPath = Join-Path $root 'global.json'
$coreCsprojPath = Join-Path $root 'src\OpenBar.Core\OpenBar.Core.csproj'
$testsCsprojPath = Join-Path $root 'tests\OpenBar.Core.Tests\OpenBar.Core.Tests.csproj'
$probeCsprojPath = Join-Path $root 'tools\OpenBar.Probe\OpenBar.Probe.csproj'

Check (Test-Path $csprojPath) 'widget project exists'
Check (Test-Path $manifestPath) 'package manifest exists'
Check (Test-Path $wapprojPath) 'packaging project exists'
Check (Test-Path $pluginPath) 'generated plugin.json exists (build the widget first)'
Check (Test-Path $globalJsonPath) 'global.json exists'
Check (Test-Path $coreCsprojPath) 'core project exists'
Check (Test-Path $testsCsprojPath) 'test project exists'
Check (Test-Path $probeCsprojPath) 'probe project exists'

if (-not (Test-Path $csprojPath) -or -not (Test-Path $manifestPath) -or -not (Test-Path $pluginPath)) {
    exit 1
}

[xml]$csproj = Get-Content $csprojPath -Raw
$properties = @{}
foreach ($group in $csproj.SelectNodes('//PropertyGroup')) {
    foreach ($node in $group.ChildNodes) {
        if ($node.NodeType -eq 'Element') {
            $properties[$node.Name] = $node.InnerText
        }
    }
}

[xml]$manifest = Get-Content $manifestPath -Raw
$identity = $manifest.Package.Identity
$extension = $manifest.SelectSingleNode('//*[local-name()="AppExtension"]')
$manifestPluginId = $extension.SelectSingleNode('.//*[local-name()="WidBarPluginId"]').InnerText
$manifestSdk = $extension.SelectSingleNode('.//*[local-name()="WidBarSdkVersion"]').InnerText

$plugin = Get-Content $pluginPath -Raw | ConvertFrom-Json

Check ($properties['WidBarPluginId'] -eq 'com.ekin.agentpulse') 'project plugin id is com.ekin.agentpulse'
Check ($properties['WidBarPluginName'] -eq 'OpenBar') 'project display name is OpenBar'
Check ($properties['WidBarPluginVersion'] -eq $ExpectedPluginVersion) "project plugin version is $ExpectedPluginVersion"
$pluginCode = Get-Content (Join-Path $root 'src\OpenBar.Widget\OpenBarPlugin.cs') -Raw
Check ($pluginCode -match ('override string Version => "' + [regex]::Escape($ExpectedPluginVersion) + '"')) "plugin code version override is $ExpectedPluginVersion"
Check ($properties['WidBarPluginMinHostVersion'] -eq '1.0.0') 'minimum host version is 1.0.0 (WidBar host assembly version)'
Check ($properties['WidBarPluginCategory'] -eq 'Developer') 'catalog category is Developer'
Check ($properties['WidBarPluginConfigurable'] -eq 'true') 'widget is marked configurable'

Check ($plugin.id -eq $properties['WidBarPluginId']) 'plugin.json id matches project'
Check ($plugin.name -eq $properties['WidBarPluginName']) 'plugin.json name matches project'
Check ($plugin.version -eq $properties['WidBarPluginVersion']) 'plugin.json version matches project'
Check ($plugin.executable -eq 'OpenBar.Widget.exe') 'plugin.json executable matches assembly'

Check ($extension.GetAttribute('Name') -eq 'com.widbar.widget') 'manifest extension name is com.widbar.widget'
Check ($extension.GetAttribute('PublicFolder') -eq 'Public') 'manifest public folder is Public'
Check ($manifestPluginId -eq 'com.ekin.agentpulse') 'manifest plugin id matches project'
Check ($manifestSdk -eq '2') 'manifest WidBar SDK generation is 2'
$packageShortVersion = ($identity.Version.Split('.')[0..2] -join '.')
Check ($identity.Name -eq 'Ekin.AgentPulse.Widget') 'package identity is Ekin.AgentPulse.Widget'
Check ($identity.Publisher -eq 'CN=AgentPulse Development') 'package publisher placeholder is documented as replaceable'
Check ($identity.Version -eq $ExpectedPackageVersion) "package version is $ExpectedPackageVersion"
Check ($packageShortVersion -eq $properties['WidBarPluginVersion']) 'package and plugin versions agree'

$wapproj = Get-Content $wapprojPath -Raw
Check ($wapproj -match 'obj\\widbar\\plugin.json') 'packaging project links generated plugin.json'
Check ($wapproj -match '<Link>Public\\plugin.json</Link>') 'plugin.json is linked into Public'
Check ($wapproj -match '..\\..\\src\\OpenBar.Widget\\OpenBar.Widget.csproj') 'packaging project references the widget project'
Check ($wapproj -match '<TargetPlatformVersion>10.0.26100.0</TargetPlatformVersion>') 'packaging project targets Windows SDK 10.0.26100'
Check ($wapproj -match '<TargetPlatformMinVersion>10.0.22621.0</TargetPlatformMinVersion>') 'packaging project minimum is Windows 11 22621'

$images = @('StoreLogo.png', 'AppIcon.png', 'MediumTile.png', 'SmallTile.png', 'WideTile.png', 'LargeTile.png', 'SplashScreen.png')
$imageDirectory = Join-Path $root 'packaging\OpenBar.Package\Images'
foreach ($image in $images) {
    $baseName = [System.IO.Path]::GetFileNameWithoutExtension($image)
    $variants = @(Get-ChildItem $imageDirectory -File | Where-Object { $_.Name -like "$baseName*" })
    Check ($variants.Count -gt 0) "manifest image variants exist: $baseName"
}

$sdkReference = Select-String -Path $csprojPath -Pattern '<PackageReference Include="WidBar.SDK" Version="2.3.0" />' -SimpleMatch
Check ($null -ne $sdkReference) 'WidBar.SDK 2.3.0 is referenced'

$csprojRaw = Get-Content $csprojPath -Raw
$globalJsonRaw = Get-Content $globalJsonPath -Raw
Check ($globalJsonRaw -match '"version"\s*:\s*"10\.0\.405"') 'global.json pins .NET SDK 10.0.405 (supported .NET 10 LTS band)'
Check ((Get-Content $coreCsprojPath -Raw) -match '<TargetFramework>net10\.0</TargetFramework>') 'OpenBar.Core targets net10.0'
Check ((Get-Content $testsCsprojPath -Raw) -match '<TargetFramework>net10\.0</TargetFramework>') 'OpenBar.Core.Tests targets net10.0'
Check ((Get-Content $probeCsprojPath -Raw) -match '<TargetFramework>net10\.0</TargetFramework>') 'OpenBar.Probe targets net10.0'
Check ($properties['TargetFramework'] -eq 'net10.0-windows10.0.19041.0') 'widget targets net10.0-windows10.0.19041.0'
Check ($properties['SelfContained'] -eq 'true') 'widget publish is self-contained (no external .NET prerequisite)'
Check ($properties['PublishTrimmed'] -eq 'false') 'trimming/AOT is disabled (no aggressive trimming)'
Check ($csprojRaw.Contains('<PackageReference Include="Microsoft.WindowsAppSDK" Version="2.6.4" />') -eq $false) 'umbrella Microsoft.WindowsAppSDK meta-package is not referenced directly'
Check ($csprojRaw.Contains('<PackageReference Include="Microsoft.WindowsAppSDK.WinUI" Version="2.6.4" />')) 'Microsoft.WindowsAppSDK.WinUI 2.6.4 is referenced'
Check ($csprojRaw.Contains('<PackageReference Include="Microsoft.WindowsAppSDK.Runtime" Version="2.6.4" />')) 'Microsoft.WindowsAppSDK.Runtime 2.6.4 is referenced'
foreach ($excluded in @(
    '<PackageReference Include="Microsoft.WindowsAppSDK.AI" Version="2.6.4" ExcludeAssets="all" />',
    '<PackageReference Include="Microsoft.WindowsAppSDK.ML" Version="2.6.4" ExcludeAssets="all" />',
    '<PackageReference Include="Microsoft.WindowsAppSDK.Search" Version="2.6.4" ExcludeAssets="all" />',
    '<PackageReference Include="Microsoft.WindowsAppSDK.Widgets" Version="2.6.4" ExcludeAssets="all" />',
    '<PackageReference Include="Microsoft.WindowsAppSDK.DWrite" Version="2.6.4" ExcludeAssets="all" />',
    '<PackageReference Include="Microsoft.Windows.AI.MachineLearning" Version="2.4.89" ExcludeAssets="all" />',
    '<PackageReference Include="System.Numerics.Tensors" Version="9.0.0" ExcludeAssets="all" />')) {
    $pkgName = [regex]::Match($excluded, 'Include="([^"]+)"').Groups[1].Value
    Check ($csprojRaw.Contains($excluded)) "$pkgName is excluded from assets"
}
Check ($csprojRaw.Contains('<Target Name="OpenBarAssertLeanPayload" AfterTargets="Publish">')) 'publish-time positive/negative lean payload assertions are present'
Check ($csprojRaw.Contains('Microsoft.Windows.AI.ContentSafety.Projection.dll')) 'publish-time assertion covers Windows AI content-safety projection'
Check ($csprojRaw.Contains('Microsoft.Windows.AI.Foundation.Projection.dll')) 'publish-time assertion covers Windows AI foundation projection'
Check ($csprojRaw.Contains('Microsoft.Windows.AI.Imaging.Projection.dll')) 'publish-time assertion covers Windows AI imaging projection'
Check ($csprojRaw.Contains('Microsoft.Windows.AI.Projection.dll')) 'publish-time assertion covers Windows AI projection'
Check ($csprojRaw.Contains('Microsoft.Windows.AI.Text.Projection.dll')) 'publish-time assertion covers Windows AI text projection'
Check ($csprojRaw.Contains('Microsoft.Windows.AI.Video.Projection.dll')) 'publish-time assertion covers Windows AI video projection'
Check ($csprojRaw.Contains('OpenBarForbiddenWinMd') -and $csprojRaw.Contains('OpenBarForbiddenAiProjection')) 'publish-time wildcard assertions cover WinMD and all Windows AI projections'

$storeBuildPath = Join-Path $root 'scripts\build-store-package.ps1'
Check (Test-Path $storeBuildPath) 'source-only Store build script exists'
if (Test-Path $storeBuildPath) {
    $storeBuildRaw = Get-Content $storeBuildPath -Raw
    Check ($storeBuildRaw -notmatch '(?i)BaselinePackagePath|M6-B-R1|baseline-upload') 'Store build script has no private baseline package dependency'
    Check ($storeBuildRaw -match 'Package\.appxmanifest' -and $storeBuildRaw -match 'PackageDependency' -and $storeBuildRaw -match 'ekinoks\.OpenBar') 'Store build script generates the Store manifest from tracked canonical source'
    Check ($storeBuildRaw -match 'makepri' -and $storeBuildRaw -match 'priconfig\.template\.xml') 'Store build script generates resources.pri with MakePri from tracked inputs'
    Check ($storeBuildRaw -match 'appxsym' -and $storeBuildRaw -notmatch 'DebugType=None|DebugSymbols=false') 'Store build script restores PDB/appxsym symbol generation'
    Check ($storeBuildRaw -match 'verify-store-package\.ps1') 'Store build script invokes the Store package verifier'
}
$priTemplate = Join-Path $root 'packaging\OpenBar.Package\Store\priconfig.template.xml'
Check (Test-Path $priTemplate) 'tracked MakePri configuration template exists'
if (Test-Path $priTemplate) {
    $priTemplateRaw = Get-Content $priTemplate -Raw
    Check ($priTemplateRaw -match 'Language" value="en-US"' -and $priTemplateRaw -match 'Scale' -and $priTemplateRaw -match 'TargetSize' -and $priTemplateRaw -match 'AlternateForm') 'MakePri template declares language, scale, target-size and alternate-form qualifiers'
    Check ($priTemplateRaw -match 'indexer-config type="folder"' -and $priTemplateRaw -match 'EMBEDFILES') 'MakePri template indexes source resources and embedded App.xbf'
    Check ($priTemplateRaw -notmatch '<packaging>|autoResourcePackage') 'MakePri template keeps a single resources.pri (no scale package split)'
}
$csWinRtNotice = Join-Path $root 'packaging\OpenBar.Package\Notices\CsWinRT.LICENSE.txt'
Check (Test-Path $csWinRtNotice) 'distinct CsWinRT MIT notice exists'
if (Test-Path $csWinRtNotice) {
    Check ((Get-FileHash $csWinRtNotice -Algorithm SHA256).Hash -eq '9906940F61B1F0B533FA7D99BAF55178B2808FBE113EA51DFBFAD8572CCD5F2B') 'CsWinRT notice matches authoritative upstream LICENSE bytes (commit 8649ee3e)'
}
Check ($wapproj -match 'Notices\\CsWinRT\.LICENSE\.txt') 'packaging project links CsWinRT.LICENSE.txt into Notices'
$thirdPartyNoticesRaw = Get-Content (Join-Path $root 'ThirdPartyNotices.md') -Raw
Check ($thirdPartyNoticesRaw -notmatch 'Core/projection/winmd') 'ThirdPartyNotices does not claim WebView2 winmd ships'
Check ($thirdPartyNoticesRaw -match 'CsWinRT\.LICENSE\.txt' -and $thirdPartyNoticesRaw -match '8649ee3eeb2445ca2a36d80d878ef60b96a6c65d') 'ThirdPartyNotices carries distinct C#/WinRT MIT attribution and source provenance'

Write-Host ''
if ($failures.Count -eq 0) {
    Write-Host 'Package source verification: PASS' -ForegroundColor Green
    Write-Host 'This validates source and manifest consistency only; no MSIX was built or registered.'
    exit 0
}

Write-Host ("Package source verification: FAIL ({0} checks)" -f $failures.Count) -ForegroundColor Red
exit 1

