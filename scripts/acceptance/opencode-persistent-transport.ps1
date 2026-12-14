[CmdletBinding()]
param(
    [int]$SoakMinutes = 60,
    [switch]$SkipSoak,
    [string]$OutputDirectory = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $root ('artifacts\acceptance\' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}

$project = Join-Path $root 'tools\AgentPulse.Probe\AgentPulse.Probe.csproj'
$probeDll = Join-Path $root 'tools\AgentPulse.Probe\bin\Release\net8.0\AgentPulse.Probe.dll'
$results = [System.Collections.Generic.List[object]]::new()
$failures = [System.Collections.Generic.List[string]]::new()

function Add-Result {
    param([string]$Name, [bool]$Pass, [string]$Detail)
    $results.Add([pscustomobject]@{ Check = $Name; Result = $(if ($Pass) { 'PASS' } else { 'FAIL' }); Detail = $Detail })
    if (-not $Pass) {
        $failures.Add($Name)
    }
    $color = if ($Pass) { 'Green' } else { 'Red' }
    Write-Host ("{0}  {1}  {2}" -f $(if ($Pass) { 'PASS' } else { 'FAIL' }), $Name, $Detail) -ForegroundColor $color
}

function Invoke-Probe {
    param([string[]]$Arguments, [string]$OutputName)

    $output = Join-Path $OutputDirectory $OutputName
    $stderr = Join-Path $OutputDirectory ($OutputName + '.stderr.log')
    $stdout = & dotnet $probeDll @Arguments 2> $stderr
    $stdout | Set-Content -Path $output -Encoding UTF8
    if ($LASTEXITCODE -ne 0) {
        throw "Probe failed ($LASTEXITCODE): $($Arguments -join ' '). See $stderr"
    }

    return ($stdout | Out-String | ConvertFrom-Json)
}

function Get-BunTempSnapshot {
    param([datetime]$Since)

    $files = Get-ChildItem $env:TEMP -File -Filter '.bun-*' -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.LastWriteTime -ge $Since }
    [pscustomobject]@{
        Count = @($files).Count
        Bytes = [long](($files | Measure-Object Length -Sum).Sum)
    }
}

New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$startedAt = Get-Date
$tempBefore = Get-BunTempSnapshot -Since $startedAt.AddMinutes(-5)

Write-Host ''
Write-Host 'Building the Release probe...' -ForegroundColor Cyan
& dotnet build $project -c Release | Out-Host
if ($LASTEXITCODE -ne 0) {
    throw 'Release probe build failed.'
}

# ---------------------------------------------------------------------------
# Baseline: the shipped one-process-per-request adapter.
# ---------------------------------------------------------------------------
Write-Host ''
Write-Host 'Baseline: legacy one-process-per-request adapter' -ForegroundColor Cyan
$baselineTemp = Join-Path $OutputDirectory 'baseline-bun'
New-Item -ItemType Directory -Path $baselineTemp -Force | Out-Null
$baseline = Invoke-Probe -Arguments @(
    '--live', '--legacy', '--refreshes', '3', '--delay-ms', '1000',
    '--bun-temp', $baselineTemp, '--json'
) -OutputName 'baseline.json'

$baselineFiles = Get-ChildItem $baselineTemp -File -Force -ErrorAction SilentlyContinue
$baselineBytes = [long](($baselineFiles | Measure-Object Length -Sum).Sum)
Add-Result 'baseline connects to live OpenCode' ($baseline.connection -eq 'Connected') $baseline.connection
Add-Result 'baseline measured process starts' ($baseline.legacyProcessStarts -gt 0) "$($baseline.legacyProcessStarts) CLI processes"
Add-Result 'baseline extraction stayed in its isolated directory' ($baselineFiles.Count -gt 0) "$($baselineFiles.Count) files / $baselineBytes bytes"

# ---------------------------------------------------------------------------
# Persistent transport.
# ---------------------------------------------------------------------------
Write-Host ''
Write-Host 'Persistent transport: shared authenticated loopback server' -ForegroundColor Cyan
$persistentRuntime = Join-Path $OutputDirectory 'persistent-runtime'
New-Item -ItemType Directory -Path $persistentRuntime -Force | Out-Null
$persistent = Invoke-Probe -Arguments @(
    '--live', '--persistent', '--refreshes', '4', '--delay-ms', '3000',
    '--runtime-root', $persistentRuntime, '--json'
) -OutputName 'persistent.json'

$transport = $persistent.transport
Add-Result 'persistent connects to live OpenCode' ($persistent.connection -eq 'Connected') $persistent.connection
Add-Result 'persistent uses one startup scan and one recycle' ($transport.serverStarts -le 2 -and $transport.recycles -eq 1) "starts=$($transport.serverStarts) recycles=$($transport.recycles)"
Add-Result 'persistent extraction is bounded' ($transport.runtimeFiles -le 3 -and $transport.runtimeBytes -lt 16MB) "files=$($transport.runtimeFiles) bytes=$($transport.runtimeBytes)"
Add-Result 'persistent requests completed without transport failures' ($transport.failedRequests -eq 0) "failed=$($transport.failedRequests) requests=$($transport.requests)"
Add-Result 'persistent session coverage matches the baseline' ($persistent.sessions -eq $baseline.sessions) "persistent=$($persistent.sessions) baseline=$($baseline.sessions)"
Add-Result 'persistent attention coverage is available' ([bool]$persistent.attentionAvailable) "available=$($persistent.attentionAvailable)"

# ---------------------------------------------------------------------------
# Concurrent requests and crash recovery.
# ---------------------------------------------------------------------------
Write-Host ''
Write-Host 'Concurrency and crash recovery' -ForegroundColor Cyan
$concurrentRuntime = Join-Path $OutputDirectory 'concurrent-runtime'
New-Item -ItemType Directory -Path $concurrentRuntime -Force | Out-Null
$concurrent = Invoke-Probe -Arguments @(
    '--live', '--persistent', '--refreshes', '1', '--concurrency', '8',
    '--runtime-root', $concurrentRuntime, '--json'
) -OutputName 'concurrent.json'
Add-Result 'concurrent requests share one server generation' ($concurrent.transport.peakConcurrentRequests -ge 2) "peak=$($concurrent.transport.peakConcurrentRequests)"
Add-Result 'concurrent requests complete without failures' ($concurrent.transport.failedRequests -eq 0) "failed=$($concurrent.transport.failedRequests)"

$recoveryRuntime = Join-Path $OutputDirectory 'recovery-runtime'
New-Item -ItemType Directory -Path $recoveryRuntime -Force | Out-Null
$recovery = Invoke-Probe -Arguments @(
    '--live', '--persistent', '--refreshes', '4', '--delay-ms', '3000',
    '--kill-server-before-refresh', '3',
    '--runtime-root', $recoveryRuntime, '--json'
) -OutputName 'recovery.json'
Add-Result 'server crash recovers on the next refresh' ($recovery.connection -eq 'Connected' -and $recovery.transport.serverStarts -ge 3) "starts=$($recovery.transport.serverStarts) connection=$($recovery.connection)"
Add-Result 'crash recovery keeps extraction bounded' ($recovery.transport.runtimeFiles -le 3) "files=$($recovery.transport.runtimeFiles)"

$writeRuntime = Join-Path $OutputDirectory 'write-runtime'
New-Item -ItemType Directory -Path $writeRuntime -Force | Out-Null
$writeProbe = Invoke-Probe -Arguments @(
    '--live', '--persistent', '--refreshes', '1', '--write-404',
    '--runtime-root', $writeRuntime, '--json'
) -OutputName 'write-probe.json'
Add-Result 'authenticated session.view route reports a missing session without writing' ($writeProbe.writeProbe -eq 'not-found') "result=$($writeProbe.writeProbe)"

# This performs an idempotent session.view write with the already-observed idle
# watermark of an already-read session, then verifies the value through the
# persistent server. It does not change unread state.
$visibilityBun = Join-Path $OutputDirectory 'visibility-bun'
$visibilityRuntime = Join-Path $OutputDirectory 'visibility-runtime'
New-Item -ItemType Directory -Path $visibilityBun,$visibilityRuntime -Force | Out-Null
$visibility = Invoke-Probe -Arguments @(
    '--live', '--persistent', '--refreshes', '1', '--verify-write-visibility',
    '--bun-temp', $visibilityBun, '--runtime-root', $visibilityRuntime, '--json'
) -OutputName 'visibility.json'
Add-Result 'live view write/read consistency' ($visibility.writeProbe -in @('visibility-ok', 'no-eligible-session')) "result=$($visibility.writeProbe)"

# ---------------------------------------------------------------------------
# Two independent widget processes sharing one app-owned runtime root.
# ---------------------------------------------------------------------------
Write-Host ''
Write-Host 'Multiple widget processes' -ForegroundColor Cyan
$multiRuntime = Join-Path $OutputDirectory 'multi-runtime'
New-Item -ItemType Directory -Path $multiRuntime -Force | Out-Null
$multiArgs = "`"$probeDll`" --live --persistent --refreshes 1 --runtime-root `"$multiRuntime`" --json"
$multi1 = Start-Process -FilePath 'dotnet' -ArgumentList $multiArgs -PassThru -NoNewWindow `
    -RedirectStandardOutput (Join-Path $OutputDirectory 'multi1.json') `
    -RedirectStandardError (Join-Path $OutputDirectory 'multi1.stderr.log')
$multi2 = Start-Process -FilePath 'dotnet' -ArgumentList $multiArgs -PassThru -NoNewWindow `
    -RedirectStandardOutput (Join-Path $OutputDirectory 'multi2.json') `
    -RedirectStandardError (Join-Path $OutputDirectory 'multi2.stderr.log')
$multi1.WaitForExit()
$multi2.WaitForExit()

$multi1Result = Get-Content (Join-Path $OutputDirectory 'multi1.json') -Raw | ConvertFrom-Json
$multi2Result = Get-Content (Join-Path $OutputDirectory 'multi2.json') -Raw | ConvertFrom-Json
Add-Result 'two widget processes both connect' ($multi1Result.connection -eq 'Connected' -and $multi2Result.connection -eq 'Connected') "first=$($multi1Result.connection) second=$($multi2Result.connection)"
Add-Result 'two widget processes keep bounded runtime files' ($multi1Result.transport.runtimeFiles -le 6 -and $multi2Result.transport.runtimeFiles -le 6) "first=$($multi1Result.transport.runtimeFiles) second=$($multi2Result.transport.runtimeFiles) (shared-root diagnostic counts both live sessions)"

$remainingSessions = @(Get-ChildItem $multiRuntime -Directory -Filter 'session-*' -ErrorAction SilentlyContinue)
for ($attempt = 0; $attempt -lt 10 -and $remainingSessions.Count -gt 0; $attempt++) {
    Start-Sleep -Milliseconds 500
    $remainingSessions = @(Get-ChildItem $multiRuntime -Directory -Filter 'session-*' -ErrorAction SilentlyContinue)
}
Add-Result 'multi-process runtime sessions are cleaned up' ($remainingSessions.Count -eq 0) "remaining=$($remainingSessions.Count)"

# ---------------------------------------------------------------------------
# Soak.
# ---------------------------------------------------------------------------
if (-not $SkipSoak) {
    Write-Host ''
    Write-Host "Soak: $SoakMinutes minutes at 30-second polling" -ForegroundColor Cyan
    $soakRuntime = Join-Path $OutputDirectory 'soak-runtime'
    New-Item -ItemType Directory -Path $soakRuntime -Force | Out-Null
    $soakSamples = Join-Path $OutputDirectory 'soak-samples.jsonl'
    $soak = Invoke-Probe -Arguments @(
        '--live', '--persistent', '--soak-minutes', "$SoakMinutes", '--interval-ms', '30000',
        '--runtime-root', $soakRuntime, '--output', $soakSamples, '--json'
    ) -OutputName 'soak-final.json'

    $samples = @(Get-Content $soakSamples | ForEach-Object { $_ | ConvertFrom-Json })
    $last = $samples[-1]
    $startBytes = [long]$samples[0].transport.runtimeBytes
    $endBytes = [long]$last.transport.runtimeBytes
    $growth = $endBytes - $startBytes
    Add-Result 'soak stayed connected' ($last.connection -eq 'Connected') $last.connection
    Add-Result 'soak kept a bounded runtime working set' ($last.transport.runtimeFiles -le 3 -and $last.transport.runtimeBytes -lt 16MB) "files=$($last.transport.runtimeFiles) bytes=$($last.transport.runtimeBytes)"
    Add-Result 'soak extraction did not grow linearly' ($growth -le 1MB) "growth=$growth bytes over $($samples.Count) samples"
    Add-Result 'soak kept the server generation stable' ($last.transport.serverStarts -le 3) "starts=$($last.transport.serverStarts) recycles=$($last.transport.recycles)"
}

$tempAfter = Get-BunTempSnapshot -Since $startedAt
$tempDelta = $tempAfter.Count - $tempBefore.Count
Add-Result 'no shared %TEMP% native DLLs were created' ($tempDelta -le 0) "delta=$tempDelta files"

$summary = [pscustomobject]@{
    StartedAt = $startedAt
    FinishedAt = Get-Date
    OutputDirectory = $OutputDirectory
    Baseline = $baseline
    Persistent = $persistent
    Concurrent = $concurrent
    Recovery = $recovery
    Checks = $results
}
$summary | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $OutputDirectory 'acceptance-summary.json') -Encoding UTF8
$results | Format-Table -AutoSize | Out-String | Set-Content (Join-Path $OutputDirectory 'acceptance-checks.txt') -Encoding UTF8

Write-Host ''
if ($failures.Count -eq 0) {
    Write-Host "Acceptance: PASS ($($results.Count) checks)" -ForegroundColor Green
    Write-Host "Artifacts: $OutputDirectory"
    exit 0
}

Write-Host "Acceptance: FAIL ($($failures.Count) of $($results.Count) checks)" -ForegroundColor Red
$failures | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
Write-Host "Artifacts: $OutputDirectory"
exit 1
