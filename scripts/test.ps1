[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

dotnet test (Join-Path $root 'tests\OpenBar.Core.Tests\OpenBar.Core.Tests.csproj') `
    -c $Configuration `
    --nologo `
    --logger 'console;verbosity=normal'

exit $LASTEXITCODE
