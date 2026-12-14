[CmdletBinding()]
param(
    [string]$ExpectedPackageVersion = '0.1.8.1',
    [string]$ExpectedPluginVersion = '0.1.8'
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

$csprojPath = Join-Path $root 'src\AgentPulse.Widget\AgentPulse.Widget.csproj'
$manifestPath = Join-Path $root 'packaging\AgentPulse.Package\Package.appxmanifest'
$wapprojPath = Join-Path $root 'packaging\AgentPulse.Package\AgentPulse.Package.wapproj'
$pluginPath = Join-Path $root 'src\AgentPulse.Widget\obj\widbar\plugin.json'

Check (Test-Path $csprojPath) 'widget project exists'
Check (Test-Path $manifestPath) 'package manifest exists'
Check (Test-Path $wapprojPath) 'packaging project exists'
Check (Test-Path $pluginPath) 'generated plugin.json exists (build the widget first)'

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
Check ($properties['WidBarPluginName'] -eq 'Agent Pulse') 'project display name is Agent Pulse'
Check ($properties['WidBarPluginVersion'] -eq $ExpectedPluginVersion) "project plugin version is $ExpectedPluginVersion"
Check ($properties['WidBarPluginMinHostVersion'] -eq '1.0.0') 'minimum host version is 1.0.0 (WidBar host assembly version)'
Check ($properties['WidBarPluginCategory'] -eq 'Developer') 'catalog category is Developer'
Check ($properties['WidBarPluginConfigurable'] -eq 'true') 'widget is marked configurable'

Check ($plugin.id -eq $properties['WidBarPluginId']) 'plugin.json id matches project'
Check ($plugin.name -eq $properties['WidBarPluginName']) 'plugin.json name matches project'
Check ($plugin.version -eq $properties['WidBarPluginVersion']) 'plugin.json version matches project'
Check ($plugin.executable -eq 'AgentPulse.Widget.exe') 'plugin.json executable matches assembly'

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
Check ($wapproj -match '..\\..\\src\\AgentPulse.Widget\\AgentPulse.Widget.csproj') 'packaging project references the widget project'
Check ($wapproj -match '<TargetPlatformVersion>10.0.26100.0</TargetPlatformVersion>') 'packaging project targets Windows SDK 10.0.26100'
Check ($wapproj -match '<TargetPlatformMinVersion>10.0.22621.0</TargetPlatformMinVersion>') 'packaging project minimum is Windows 11 22621'

$images = @('StoreLogo.png', 'AppIcon.png', 'MediumTile.png', 'SmallTile.png', 'WideTile.png', 'LargeTile.png', 'SplashScreen.png')
$imageDirectory = Join-Path $root 'packaging\AgentPulse.Package\Images'
foreach ($image in $images) {
    $baseName = [System.IO.Path]::GetFileNameWithoutExtension($image)
    $variants = @(Get-ChildItem $imageDirectory -File | Where-Object { $_.Name -like "$baseName*" })
    Check ($variants.Count -gt 0) "manifest image variants exist: $baseName"
}

$sdkReference = Select-String -Path $csprojPath -Pattern '<PackageReference Include="WidBar.SDK" Version="2.3.0" />' -SimpleMatch
Check ($null -ne $sdkReference) 'WidBar.SDK 2.3.0 is referenced'

$winAppSdkReference = Select-String -Path $csprojPath -Pattern '<PackageReference Include="Microsoft.WindowsAppSDK" Version="2.6.4" />' -SimpleMatch
Check ($null -ne $winAppSdkReference) 'Microsoft.WindowsAppSDK 2.6.4 is referenced'

Write-Host ''
if ($failures.Count -eq 0) {
    Write-Host 'Package source verification: PASS' -ForegroundColor Green
    Write-Host 'This validates source and manifest consistency only; no MSIX was built or registered.'
    exit 0
}

Write-Host ("Package source verification: FAIL ({0} checks)" -f $failures.Count) -ForegroundColor Red
exit 1

