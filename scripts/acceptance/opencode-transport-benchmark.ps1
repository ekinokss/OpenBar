[CmdletBinding()]
param(
    [string]$OutputDirectory = '',
    [int]$AttentionSessions = 6,
    [int]$Refreshes = 3,
    [int]$Burst = 5,
    [switch]$SkipCreate
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $root ('artifacts\acceptance\bench-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}

$project = Join-Path $root 'tools\AgentPulse.Probe\AgentPulse.Probe.csproj'
$probeDll = Join-Path $root 'tools\AgentPulse.Probe\bin\Release\net8.0\AgentPulse.Probe.dll'
$cliRoot = Join-Path $OutputDirectory 'cli-cache'
$persistentRoot = Join-Path $OutputDirectory 'persistent-runtime'
$workProject = Join-Path $OutputDirectory 'project'
New-Item -ItemType Directory -Path $OutputDirectory,$cliRoot,$persistentRoot,$workProject -Force | Out-Null

$created = [System.Collections.Generic.List[object]]::new()
$summary = [System.Collections.Generic.List[object]]::new()

function Invoke-Probe {
    param([string[]]$Arguments, [string]$Name)

    $output = Join-Path $OutputDirectory ($Name + '.json')
    $stderr = Join-Path $OutputDirectory ($Name + '.stderr.log')
    $stdout = & dotnet $probeDll @Arguments 2> $stderr
    $stdout | Set-Content $output -Encoding UTF8
    if ($LASTEXITCODE -ne 0) {
        throw "Probe $Name failed ($LASTEXITCODE). See $stderr"
    }

    return (Get-Content $output -Raw | ConvertFrom-Json)
}

function Add-Summary {
    param([string]$Name, [object]$Probe)

    $transport = $Probe.transport
    $summary.Add([pscustomobject]@{
        workload = $Name
        mode = $transport.mode
        connection = $Probe.connection
        active = $Probe.active
        attention = $Probe.attention
        pendingSessions = $Probe.pendingSessions
        candidates = $Probe.attentionCandidates
        checked = $Probe.attentionChecked
        attentionPending = $Probe.attentionPending
        sessions = $Probe.sessions
        unread = $Probe.unread
        processStarts = $transport.serverStarts
        requests = $transport.requests
        failedRequests = $transport.failedRequests
        runtimeFiles = $transport.runtimeFiles
        runtimeBytes = $transport.runtimeBytes
        serverWorkingSetMb = [math]::Round($transport.serverWorkingSetBytes / 1MB, 1)
        serverPrivateMb = [math]::Round($transport.serverPrivateBytes / 1MB, 1)
        serverCpuMs = [math]::Round($transport.serverCpuMilliseconds, 0)
        averageRequestMs = [math]::Round($transport.averageRequestMilliseconds, 0)
        maxRequestMs = [math]::Round($transport.maxRequestMilliseconds, 0)
        refreshElapsedMs = @($Probe.refreshElapsedMs)
        burstElapsedMs = $Probe.burstElapsedMs
        probeWorkingSetMb = $Probe.probeWorkingSetMb
        probePrivateMb = $Probe.probePrivateMb
        cleanupFailures = $transport.cleanupFailures
    })
}

function New-PendingSession {
    param([int]$Index)

    $title = "AgentPulse bench $([guid]::NewGuid().ToString('N').Substring(0, 8))-$Index"
    $createBody = @{
        title = $title
        location = @{ directory = $workProject }
        permissions = @(@{ action = 'bash'; resource = '*'; effect = 'ask' })
    } | ConvertTo-Json -Compress -Depth 10
    $create = opencode api POST /api/session --data $createBody 2>&1 | Out-String
    $session = ($create | ConvertFrom-Json).data
    if (-not $session.id) {
        throw "Session creation failed: $create"
    }

    $permissionBody = @{
        action = 'bash'
        resources = @("echo agentpulse-bench-$Index")
    } | ConvertTo-Json -Compress -Depth 10
    $permission = opencode api POST "/api/session/$($session.id)/permission" --data $permissionBody 2>&1 | Out-String

    $formBody = @{
        title = "AgentPulse bench form $Index"
        fields = @(@{
            key = 'choice'
            type = 'string'
            title = 'Choose'
            required = $true
            options = @(
                @{ value = 'a'; label = 'A' },
                @{ value = 'b'; label = 'B' }
            )
        })
    } | ConvertTo-Json -Compress -Depth 10
    $form = opencode api POST "/api/session/$($session.id)/form" --data $formBody 2>&1 | Out-String

    return [pscustomobject]@{
        sessionID = $session.id
        title = $title
        permissionID = ($permission | ConvertFrom-Json).data.id
        formID = ($form | ConvertFrom-Json).data.id
    }
}

try {
    Write-Host 'Building the Release probe...' -ForegroundColor Cyan
    & dotnet build $project -c Release | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw 'Release probe build failed.'
    }

    if (-not $SkipCreate) {
        Write-Host "Creating $AttentionSessions disposable pending sessions..." -ForegroundColor Cyan
        for ($index = 0; $index -lt $AttentionSessions; $index++) {
            $created.Add((New-PendingSession -Index $index))
        }

        $created | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $OutputDirectory 'created-sessions.json') -Encoding UTF8
    }

    $cliBase = @('--live', '--runtime-root', $cliRoot, '--json')
    $persistentBase = @('--live', '--persistent', '--runtime-root', $persistentRoot, '--json')

    Write-Host 'Workload: startup recovery (one refresh, newest-20 scan)' -ForegroundColor Cyan
    $startupCli = Invoke-Probe -Arguments ($cliBase + @('--refreshes', '1')) -Name 'startup-cli'
    $startupPersistent = Invoke-Probe -Arguments ($persistentBase + @('--refreshes', '1', '--no-startup-recycle')) -Name 'startup-persistent'
    Add-Summary 'startup-cli' $startupCli
    Add-Summary 'startup-persistent' $startupPersistent

    Write-Host "Workload: multiple attention candidates ($($created.Count) pending)" -ForegroundColor Cyan
    $attentionCli = Invoke-Probe -Arguments ($cliBase + @('--refreshes', "$Refreshes", '--delay-ms', '1000')) -Name 'attention-cli'
    $attentionPersistent = Invoke-Probe -Arguments ($persistentBase + @('--refreshes', "$Refreshes", '--delay-ms', '1000')) -Name 'attention-persistent'
    Add-Summary 'attention-cli' $attentionCli
    Add-Summary 'attention-persistent' $attentionPersistent

    Write-Host "Workload: manual refresh burst ($Burst refreshes)" -ForegroundColor Cyan
    $burstCli = Invoke-Probe -Arguments ($cliBase + @('--refreshes', '1', '--burst', "$Burst")) -Name 'burst-cli'
    $burstPersistent = Invoke-Probe -Arguments ($persistentBase + @('--refreshes', '1', '--burst', "$Burst")) -Name 'burst-persistent'
    Add-Summary 'burst-cli' $burstCli
    Add-Summary 'burst-persistent' $burstPersistent

    # Remove the disposable pending sessions before the idle workload.
    foreach ($session in $created) {
        & opencode session delete $session.sessionID 2>&1 | Out-Null
    }
    $created.Clear()

    Write-Host 'Workload: idle polling (no controlled pending sessions)' -ForegroundColor Cyan
    $idleCli = Invoke-Probe -Arguments ($cliBase + @('--refreshes', "$Refreshes", '--delay-ms', '1000')) -Name 'idle-cli'
    $idlePersistent = Invoke-Probe -Arguments ($persistentBase + @('--refreshes', "$Refreshes", '--delay-ms', '1000')) -Name 'idle-persistent'
    Add-Summary 'idle-cli' $idleCli
    Add-Summary 'idle-persistent' $idlePersistent

    $summary | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $OutputDirectory 'benchmark-summary.json') -Encoding UTF8
    $summary | Format-Table -Property workload,mode,active,attention,pendingSessions,processStarts,requests,serverCpuMs,serverWorkingSetMb,serverPrivateMb,refreshElapsedMs,burstElapsedMs -AutoSize | Out-Host

    Write-Host ''
    Write-Host "Benchmark artifacts: $OutputDirectory" -ForegroundColor Green
}
finally {
    foreach ($session in $created) {
        try {
            & opencode session delete $session.sessionID 2>&1 | Out-Null
        }
        catch {
        }
    }
}
