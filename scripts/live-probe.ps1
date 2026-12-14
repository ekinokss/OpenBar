[CmdletBinding()]
param(
    [string]$CliPath = '',
    [switch]$Json,
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$probe = Join-Path $root 'tools\AgentPulse.Probe\AgentPulse.Probe.csproj'

$probeArgs = @('--live')
if ($CliPath) {
    $probeArgs += @('--cli', $CliPath)
}
if ($Json) {
    $probeArgs += '--json'
}

dotnet run --project $probe -c $Configuration -- @probeArgs
exit $LASTEXITCODE
