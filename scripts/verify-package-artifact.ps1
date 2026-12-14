[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$PackagePath,
    [switch]$KeepUnpacked,
    [switch]$ExpectSigned
)

$ErrorActionPreference = 'Stop'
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

if (-not (Test-Path $PackagePath)) {
    throw "Package not found: $PackagePath"
}

$makeappx = Get-ChildItem (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin') -Recurse -Filter makeappx.exe |
    Where-Object { $_.FullName -match '\\x64\\makeappx\.exe$' } |
    Sort-Object FullName -Descending |
    Select-Object -First 1 -ExpandProperty FullName

if (-not $makeappx) {
    throw 'makeappx.exe was not found in the Windows SDK.'
}

$unpack = Join-Path $env:TEMP ("agentpulse-package-inspect-" + [guid]::NewGuid().ToString('N'))
try {
    & $makeappx unpack /p $PackagePath /d $unpack /o | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "makeappx unpack failed with exit code $LASTEXITCODE"
    }

    [xml]$manifest = Get-Content (Join-Path $unpack 'AppxManifest.xml') -Raw
    $plugin = Get-Content (Join-Path $unpack 'Public\plugin.json') -Raw | ConvertFrom-Json
    $identity = $manifest.Package.Identity
    $application = $manifest.Package.Applications.Application
    $extension = $manifest.SelectSingleNode('//*[local-name()="AppExtension"]')
    $extensionPluginId = $extension.SelectSingleNode('.//*[local-name()="WidBarPluginId"]').InnerText
    $extensionSdk = $extension.SelectSingleNode('.//*[local-name()="WidBarSdkVersion"]').InnerText
    $fullTrust = $manifest.SelectSingleNode('//*[local-name()="Capability" and @Name="runFullTrust"]')

    $signature = Get-AuthenticodeSignature $PackagePath
    if ($ExpectSigned) {
        Check ($signature.Status -eq 'Valid') "package signature is valid ($($signature.Status))"
        Check ($signature.SignerCertificate.Subject -eq 'CN=AgentPulse Development') 'signer is AgentPulse Development'
        Check (Test-Path (Join-Path $unpack 'AppxSignature.p7x')) 'AppxSignature.p7x is present'
    }
    else {
        Check ($signature.Status -eq 'NotSigned') 'package is unsigned, as expected'
        Check (-not (Test-Path (Join-Path $unpack 'AppxSignature.p7x'))) 'no AppxSignature.p7x is present'
    }
    Check ($identity.Name -eq 'Ekin.AgentPulse.Widget') 'identity name is Ekin.AgentPulse.Widget'
    Check ($identity.Publisher -eq 'CN=AgentPulse Development') 'publisher placeholder is present'
    Check ($identity.Version -eq '0.1.8.1') 'version is 0.1.8.1'
    Check ($identity.ProcessorArchitecture -eq 'x64') 'architecture is x64'
    Check ($application.Executable -eq 'AgentPulse.Widget\AgentPulse.Widget.exe') 'application executable path is correct'
    Check ($application.EntryPoint -eq 'Windows.FullTrustApplication') 'entry point is Windows.FullTrustApplication'
    Check ($null -ne $fullTrust) 'runFullTrust capability is present'
    Check ($extension.GetAttribute('Name') -eq 'com.widbar.widget') 'AppExtension name is com.widbar.widget'
    Check ($extension.GetAttribute('Id') -eq 'agentpulse') 'AppExtension id is agentpulse'
    Check ($extension.GetAttribute('PublicFolder') -eq 'Public') 'AppExtension public folder is Public'
    Check ($extensionPluginId -eq 'com.ekin.agentpulse') 'manifest plugin id is com.ekin.agentpulse'
    Check ($extensionSdk -eq '2') 'manifest WidBar SDK generation is 2'
    Check ($plugin.id -eq 'com.ekin.agentpulse') 'plugin.json id matches'
    Check ($plugin.name -eq 'Agent Pulse') 'plugin.json name matches'
    Check ($plugin.version -eq '0.1.8') 'plugin.json version matches'
    Check ($plugin.executable -eq 'AgentPulse.Widget.exe') 'plugin.json executable matches assembly name'

    foreach ($relative in @(
        'Public\plugin.json',
        'AgentPulse.Widget\AgentPulse.Widget.exe',
        'AgentPulse.Widget\AgentPulse.Core.dll',
        'AgentPulse.Widget\WidBar.SDK.dll',
        'AgentPulse.Widget\AgentPulse.Widget.deps.json',
        'resources.pri',
        'Images\StoreLogo.scale-100.png',
        'Images\AppIcon.scale-100.png')) {
        Check (Test-Path (Join-Path $unpack $relative)) "package contains $relative"
    }
}
finally {
    if (-not $KeepUnpacked -and (Test-Path $unpack)) {
        Remove-Item $unpack -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ''
if ($failures.Count -eq 0) {
    Write-Host 'Package artifact verification: PASS' -ForegroundColor Green
    exit 0
}

Write-Host ("Package artifact verification: FAIL ({0} checks)" -f $failures.Count) -ForegroundColor Red
exit 1

