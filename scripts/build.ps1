[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [switch]$SkipTests,
    [switch]$TryPackage
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Invoke-Step {
    param([string]$Label, [scriptblock]$Action)

    Write-Host "==> $Label" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) {
        throw "$Label failed with exit code $LASTEXITCODE"
    }
}

Invoke-Step 'Restore solution' {
    dotnet restore (Join-Path $root 'AgentPulse.sln') --nologo
}

Invoke-Step 'Build AgentPulse.Core' {
    dotnet build (Join-Path $root 'src\AgentPulse.Core\AgentPulse.Core.csproj') -c $Configuration --no-restore --nologo
}

Invoke-Step 'Build tests' {
    dotnet build (Join-Path $root 'tests\AgentPulse.Core.Tests\AgentPulse.Core.Tests.csproj') -c $Configuration --no-restore --nologo
}

Invoke-Step 'Build WinUI widget' {
    dotnet build (Join-Path $root 'src\AgentPulse.Widget\AgentPulse.Widget.csproj') -c $Configuration -p:Platform=x64 --no-restore --nologo
}

if (-not $SkipTests) {
    Invoke-Step 'Run tests' {
        dotnet test (Join-Path $root 'tests\AgentPulse.Core.Tests\AgentPulse.Core.Tests.csproj') -c $Configuration --no-build --nologo --logger 'console;verbosity=minimal'
    }
}

Invoke-Step 'Verify package source' {
    & (Join-Path $PSScriptRoot 'verify-package.ps1')
}

if ($TryPackage) {
    # Locate a real VS install with MSBuild + DesktopBridge targets via
    # vswhere (works for BuildTools/Community/Pro/Enterprise on any drive);
    # fall back to the classic BuildTools path for VS2019/2022 layouts that
    # predate vswhere registration.
    $msbuild = $null
    $desktopBridge = $null
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vswhere) {
        $vsInstall = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
        if ($vsInstall) {
            $candidateMsbuild = Join-Path $vsInstall 'MSBuild\Current\Bin\MSBuild.exe'
            $candidateBridge = Join-Path $vsInstall 'MSBuild\Microsoft\DesktopBridge\Microsoft.DesktopBridge.props'
            if ((Test-Path $candidateMsbuild) -and (Test-Path $candidateBridge)) {
                $msbuild = $candidateMsbuild
                $desktopBridge = $candidateBridge
            }
        }
    }
    if (-not $msbuild) {
        $msbuild = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe'
        $desktopBridge = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\2022\BuildTools\MSBuild\Microsoft\DesktopBridge\Microsoft.DesktopBridge.props'
    }
    if (-not (Test-Path $msbuild) -or -not (Test-Path $desktopBridge)) {
        Write-Warning 'MSIX packaging skipped: MSBuild DesktopBridge targets are not installed on this host.'
        Write-Warning 'See docs/DEPLOYMENT.md. No package was produced.'
    }
    else {
        $wapproj = Join-Path $root 'packaging\AgentPulse.Package\AgentPulse.Package.wapproj'
        Invoke-Step 'Restore package project' {
            & $msbuild $wapproj -t:Restore -p:Configuration=$Configuration -p:Platform=x64 -nologo -v:minimal
        }
        Invoke-Step 'Build package project' {
            & $msbuild $wapproj -t:Build -p:Configuration=$Configuration -p:Platform=x64 -p:AppxBundle=Never -nologo -v:minimal
        }
    }
}

Write-Host 'Build pipeline completed.' -ForegroundColor Green
