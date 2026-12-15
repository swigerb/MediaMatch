[Diagnostics.CodeAnalysis.SuppressMessageAttribute(
    'PSReviewUnusedParameter', '',
    Justification = 'Top-level parameters are consumed by nested lifecycle and preflight functions.')]
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)][int]$PrNumber,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$HeadSha,
    [PSCredential]$GuestCredential,
    [string]$VmName = 'MediaMatch-UX-Review',
    [string]$CheckpointName = 'Clean-Golden',
    [ValidateRange(5, 180)][int]$TimeoutMinutes = 30,
    [string]$Repository = 'swigerb/MediaMatch',
    [string]$InteractiveUser = 'uxrunner'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

function Test-UxAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { return }
    $groups = @($identity.Groups | ForEach-Object {
        try { $_.Translate([Security.Principal.NTAccount]).Value } catch { '' }
    })
    if ($groups -notcontains 'BUILTIN\Hyper-V Administrators') {
        throw 'Run elevated or as a member of BUILTIN\Hyper-V Administrators.'
    }
}

function Invoke-UxGhJson {
    param([Parameter(Mandatory)][string[]]$Arguments)
    $output = @(& gh @Arguments 2>&1)
    if ($LASTEXITCODE -ne 0) {
        throw "gh $($Arguments -join ' ') failed with exit ${LASTEXITCODE}: $($output -join "`n")"
    }
    if ($output.Count -eq 0) { return $null }
    return ($output -join "`n") | ConvertFrom-Json -ErrorAction Stop
}

function Get-UxDefaultBranch {
    [string](Invoke-UxGhJson -Arguments @('api', "repos/$Repository")).default_branch
}

function New-UxCorrelationId {
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute(
        'PSUseShouldProcessForStateChangingFunctions', '',
        Justification = 'This function returns a GUID without external state changes.')]
    param()
    [guid]::NewGuid().ToString()
}

function Assert-UxReviewPreflight {
    param([Parameter(Mandatory)][string]$DefaultBranch)
    Test-UxAdministrator
    & gh auth status
    if ($LASTEXITCODE -ne 0) { throw 'gh auth status failed. Authenticate the maintainer account first.' }
    $pr = Invoke-UxGhJson -Arguments @('api', "repos/$Repository/pulls/$PrNumber")
    if ([string]$pr.state -ne 'open') { throw "PR #$PrNumber is not open." }
    if ([string]$pr.head.sha -ne $HeadSha) {
        throw "PR #$PrNumber moved from $HeadSha to $($pr.head.sha)."
    }
    $vm = Get-VM -Name $VmName -ErrorAction Stop
    if (-not (Get-VMSnapshot -VMName $VmName -Name $CheckpointName -ErrorAction SilentlyContinue)) {
        throw "Checkpoint '$CheckpointName' is missing from VM '$VmName'."
    }
    $passThroughDisks = @(
        Get-VMHardDiskDrive -VMName $VmName | Where-Object {
            $null -ne $_.DiskNumber -or
            ([string]$_.Path -match '(?i)^\\\\\.\\PHYSICALDRIVE')
        }
    )
    if ($passThroughDisks.Count -gt 0) {
        throw "VM '$VmName' has a host pass-through disk."
    }
    $physicalDvd = @(
        Get-VMDvdDrive -VMName $VmName | Where-Object {
            -not [string]::IsNullOrWhiteSpace([string]$_.Path) -and
            [string]$_.Path -notmatch '(?i)\.iso$'
        }
    )
    if ($physicalDvd.Count -gt 0) { throw "VM '$VmName' has a host physical DVD device attached." }
    $guestServices = @(
        Get-VMIntegrationService -VMName $VmName -Name 'Guest Service Interface' |
            Where-Object Enabled -eq $true
    )
    if ($guestServices.Count -gt 0) {
        throw "VM '$VmName' has the Guest Service Interface enabled; host sharing must remain disabled."
    }
    $video = Get-VMVideo -VMName $VmName
    if ([int]$video.HorizontalResolution -ne 1920 -or [int]$video.VerticalResolution -ne 1080) {
        throw "VM '$VmName' display must be 1920x1080; run Set-VMVideo first."
    }
    $hostSettings = Get-VMHost
    if ([bool]$hostSettings.EnableEnhancedSessionMode) {
        Write-Warning 'Enhanced Session Mode is enabled on the host. Use PowerShell Direct and an isolated VM switch.'
    }
    foreach ($status in @('queued', 'waiting', 'pending', 'requested')) {
        $runs = Invoke-UxGhJson -Arguments @(
            'api',
            "repos/$Repository/actions/runs?status=$status&per_page=100"
        )
        if (@($runs.workflow_runs).Count -gt 0) {
            $offenders = @(
                $runs.workflow_runs | ForEach-Object {
                    "$($_.id) ($($_.html_url))"
                }
            ) -join ', '
            throw "Repository has existing '$status' workflow run(s): $offenders. Refusing to expose the self-hosted JIT runner."
        }
    }
    return $vm
}

function Wait-UxPowerShellDirect {
    param([int]$TimeoutSeconds = 180)
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        try {
            $version = Invoke-Command -VMName $VmName -Credential $GuestCredential `
                -ScriptBlock { $PSVersionTable.PSVersion.ToString() }
            if (-not [string]::IsNullOrWhiteSpace([string]$version)) { return }
        } catch {
            $null = $_.Exception
        }
        Start-Sleep -Seconds 5
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    throw "PowerShell Direct did not become ready on '$VmName' within $TimeoutSeconds seconds."
}

function Assert-UxInteractiveGuest {
    param([int]$TimeoutSeconds = 180)
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        try {
            Invoke-Command -VMName $VmName -Credential $GuestCredential `
                -ArgumentList $InteractiveUser -ScriptBlock {
                param([string]$UserName)
                Set-StrictMode -Version Latest
                $ErrorActionPreference = 'Stop'
                $session = quser 2>$null |
                    Select-String -Pattern "^\s*>?$([regex]::Escape($UserName))\s"
                if ($null -eq $session -or $session -notmatch '\bActive\b') {
                    throw "Interactive user '$UserName' does not have an active desktop session."
                }
                if ($env:MEDIAMATCH_DISPOSABLE_TARGET -ne '1' -or
                    $env:MEDIAMATCH_ISOLATION_MODE -ne 'hyperv-checkpoint-ephemeral') {
                    throw 'Golden VM target environment markers are missing.'
                }
            }
            return
        } catch {
            $lastFailure = $_.Exception
        }
        Start-Sleep -Seconds 5
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    throw "Interactive desktop did not become ready for '$InteractiveUser' within $TimeoutSeconds seconds: $($lastFailure.Message)"
}

function Write-UxJitConfiguration {
    param([Parameter(Mandatory)][string]$Configuration)
    Invoke-Command -VMName $VmName -Credential $GuestCredential `
        -ArgumentList $Configuration, $InteractiveUser -ScriptBlock {
        param([string]$JitConfiguration, [string]$UserName)
        Set-StrictMode -Version Latest
        $ErrorActionPreference = 'Stop'
        $directory = 'C:\ProgramData\MediaMatchUxRunner'
        $path = Join-Path $directory 'jitconfig.txt'
        New-Item -ItemType Directory -Force -Path $directory | Out-Null
        [IO.File]::WriteAllText($path, $JitConfiguration, [Text.UTF8Encoding]::new($false))
        $acl = Get-Acl -LiteralPath $directory
        $acl.SetAccessRuleProtection($true, $false)
        $acl.Access | ForEach-Object { [void]$acl.RemoveAccessRule($_) }
        foreach ($identity in @('SYSTEM', 'BUILTIN\Administrators', $UserName)) {
            $rule = [Security.AccessControl.FileSystemAccessRule]::new(
                $identity,
                [Security.AccessControl.FileSystemRights]::FullControl,
                [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit',
                [Security.AccessControl.PropagationFlags]::None,
                [Security.AccessControl.AccessControlType]::Allow)
            $acl.AddAccessRule($rule)
        }
        Set-Acl -LiteralPath $directory -AclObject $acl
    }
}

function Start-UxInteractiveRunner {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)][string]$TaskName,
        [ValidateRange(1, 240)][int]$ExecutionTimeoutMinutes
    )
    if (-not $PSCmdlet.ShouldProcess($TaskName, 'Start the interactive one-shot Actions runner task')) {
        return
    }
    Invoke-Command -VMName $VmName -Credential $GuestCredential `
        -ArgumentList $TaskName, $InteractiveUser, $ExecutionTimeoutMinutes -ScriptBlock {
        param([string]$Name, [string]$UserName, [int]$TimeoutMinutes)
        Set-StrictMode -Version Latest
        $ErrorActionPreference = 'Stop'
        Unregister-ScheduledTask -TaskName $Name -Confirm:$false -ErrorAction SilentlyContinue
        $action = New-ScheduledTaskAction `
            -Execute 'pwsh.exe' `
            -Argument '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "C:\actions-runner\Start-UxEphemeralRunner.ps1"'
        $trigger = New-ScheduledTaskTrigger -Once -At ([DateTime]::Now.AddSeconds(2))
        $principal = New-ScheduledTaskPrincipal `
            -UserId $UserName -LogonType Interactive -RunLevel LeastPrivilege
        $executionLimit = [TimeSpan]::FromMinutes($TimeoutMinutes)
        $task = New-ScheduledTask -Action $action -Trigger $trigger -Principal $principal `
            -Settings (New-ScheduledTaskSettingsSet -ExecutionTimeLimit $executionLimit)
        Register-ScheduledTask -TaskName $Name -InputObject $task
        Start-ScheduledTask -TaskName $Name
    }
}

function Remove-UxJitRunnerRegistration {
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)][string]$RunnerName)
    if (-not $PSCmdlet.ShouldProcess($RunnerName, 'Remove a stranded JIT runner registration')) {
        return
    }
    $runners = Invoke-UxGhJson -Arguments @('api', "repos/$Repository/actions/runners?per_page=100")
    $runner = @($runners.runners | Where-Object name -eq $RunnerName) | Select-Object -First 1
    if ($null -eq $runner) { return }
    & gh api --method DELETE "repos/$Repository/actions/runners/$($runner.id)"
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "Runner deletion returned exit $LASTEXITCODE; verifying whether it is gone."
    }
    $remaining = Invoke-UxGhJson -Arguments @('api', "repos/$Repository/actions/runners?per_page=100")
    if (@($remaining.runners | Where-Object name -eq $RunnerName).Count -gt 0) {
        throw "JIT runner registration '$RunnerName' remains after cleanup."
    }
}

function Stop-UxDispatchedRun {
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Low')]
    param([Parameter(Mandatory)][long]$RunId)
    if (-not $PSCmdlet.ShouldProcess("workflow run $RunId", 'Cancel an incomplete dispatched UX review')) {
        return
    }
    $run = Invoke-UxGhJson -Arguments @('api', "repos/$Repository/actions/runs/$RunId")
    if ([string]$run.status -eq 'completed') { return }
    & gh run cancel $RunId
    if ($LASTEXITCODE -ne 0) {
        throw "Could not cancel active workflow run $RunId."
    }
    $deadline = [DateTimeOffset]::UtcNow.AddMinutes(1)
    do {
        Start-Sleep -Seconds 2
        $run = Invoke-UxGhJson -Arguments @('api', "repos/$Repository/actions/runs/$RunId")
        if ([string]$run.status -eq 'completed') {
            return
        }
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    throw "Workflow run $RunId did not complete after cancellation."
}

function Invoke-UxReviewLifecycle {
    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
    param([Parameter(Mandatory)][string]$DefaultBranch)
    $runnerName = "mediamatch-ux-$PrNumber-$($HeadSha.Substring(0, 8))-$(
        [DateTimeOffset]::UtcNow.ToUnixTimeSeconds())"
    $taskName = "MediaMatch-Ux-Runner-$($HeadSha.Substring(0, 8))"
    $correlationId = New-UxCorrelationId
    $runnerLabel = "ux-$($correlationId.Replace('-', ''))"
    $expectedDisplayTitle = "PR #$PrNumber @ $HeadSha [$correlationId]"
    $jitConfiguration = $null
    $runId = 0L
    $lifecycleMutationAttempted = $false
    try {
        if (-not $PSCmdlet.ShouldProcess(
                "PR #$PrNumber at $HeadSha",
                'Dispatch the trusted UX designer review workflow')) {
            return
        }
        $existingRuns = Invoke-UxGhJson -Arguments @(
            'run', 'list',
            '--workflow', 'ux-designer-review.yml',
            '--event', 'workflow_dispatch',
            '--branch', $DefaultBranch,
            '--limit', '50',
            '--json', 'databaseId,displayTitle,createdAt'
        )
        $knownRunIds = [Collections.Generic.HashSet[long]]::new()
        foreach ($existingRun in @($existingRuns)) {
            [void]$knownRunIds.Add([long]$existingRun.databaseId)
        }
        & gh workflow run ux-designer-review.yml --ref $DefaultBranch `
            -f "pr_number=$PrNumber" -f "head_sha=$HeadSha" `
            -f "correlation_id=$correlationId" `
            -f "runner_label=$runnerLabel"
        if ($LASTEXITCODE -ne 0) { throw 'Workflow dispatch failed.' }
        $deadline = [DateTimeOffset]::UtcNow.AddMinutes(2)
        do {
            $runs = Invoke-UxGhJson -Arguments @(
                'run', 'list',
                '--workflow', 'ux-designer-review.yml',
                '--event', 'workflow_dispatch',
                '--branch', $DefaultBranch,
                '--limit', '20',
                '--json', 'databaseId,displayTitle,createdAt'
            )
            $run = @(
                $runs | Where-Object {
                    $_.displayTitle -eq $expectedDisplayTitle -and
                    -not $knownRunIds.Contains([long]$_.databaseId)
                }
            ) |
                Sort-Object createdAt -Descending | Select-Object -First 1
            if ($null -ne $run) {
                $runId = [long]$run.databaseId
                break
            }
            Start-Sleep -Seconds 3
        } while ([DateTimeOffset]::UtcNow -lt $deadline)
        if ($runId -le 0) { throw 'Dispatched workflow run could not be identified.' }

        $serverUrl = if ([string]::IsNullOrWhiteSpace($env:GITHUB_SERVER_URL)) {
            'https://github.com'
        } else {
            $env:GITHUB_SERVER_URL.TrimEnd('/')
        }
        $runUrl = "$serverUrl/$Repository/actions/runs/$runId"
        Write-Information "Approve the 'ux-designer-review' deployment at $runUrl." `
            -InformationAction Continue
        $approvalDeadline = [DateTimeOffset]::UtcNow.AddMinutes($TimeoutMinutes)
        $approved = $false
        do {
            $jobs = Invoke-UxGhJson -Arguments @(
                'api',
                "repos/$Repository/actions/runs/$runId/jobs?per_page=100"
            )
            $reviewJob = @($jobs.jobs | Where-Object name -eq `
                'Native Windows 11 independent review') | Select-Object -First 1
            if ($null -ne $reviewJob -and [string]$reviewJob.status -eq 'queued') {
                $approved = $true
                break
            }
            if ($null -ne $reviewJob -and [string]$reviewJob.status -eq 'completed') {
                throw "Review job completed before the disposable runner could start."
            }
            Start-Sleep -Seconds 5
        } while ([DateTimeOffset]::UtcNow -lt $approvalDeadline)
        if (-not $approved) {
            throw "The ux-designer-review deployment was not approved within $TimeoutMinutes minutes."
        }

        $request = [ordered]@{
            name = $runnerName
            runner_group_id = 1
            labels = @('self-hosted', 'windows-11', 'hyperv-ephemeral', $runnerLabel)
            work_folder = '_work'
        } | ConvertTo-Json -Compress
        $jitResponse = $request | & gh api --method POST `
            "repos/$Repository/actions/runners/generate-jitconfig" --input -
        if ($LASTEXITCODE -ne 0) { throw 'JIT runner configuration generation failed.' }
        $jitConfiguration = [string](($jitResponse -join "`n" |
            ConvertFrom-Json -ErrorAction Stop).encoded_jit_config)
        if ([string]::IsNullOrWhiteSpace($jitConfiguration)) {
            throw 'GitHub did not return an encoded JIT runner configuration.'
        }

        if (-not $PSCmdlet.ShouldProcess($VmName, 'Restore golden checkpoint and start disposable guest')) {
            return
        }
        $lifecycleMutationAttempted = $true
        Stop-VM -Name $VmName -TurnOff -Force -ErrorAction Stop
        Restore-VMSnapshot -VMName $VmName -Name $CheckpointName -Confirm:$false
        Start-VM -Name $VmName
        Wait-UxPowerShellDirect
        Assert-UxInteractiveGuest
        Write-UxJitConfiguration -Configuration $jitConfiguration
        $jitConfiguration = $null
        Start-UxInteractiveRunner -TaskName $taskName `
            -ExecutionTimeoutMinutes ($TimeoutMinutes + 5)

        $assignmentDeadline = [DateTimeOffset]::UtcNow.AddMinutes(3)
        $assigned = $false
        do {
            $jobs = Invoke-UxGhJson -Arguments @('api', "repos/$Repository/actions/runs/$runId/jobs")
            foreach ($job in @($jobs.jobs)) {
                if ([string]$job.runner_name -eq $runnerName) {
                    $assigned = $true
                    break
                }
            }
            if (-not $assigned) { Start-Sleep -Seconds 5 }
        } while (-not $assigned -and [DateTimeOffset]::UtcNow -lt $assignmentDeadline)
        if (-not $assigned) {
            throw "Run $runId was not assigned to the dedicated runner '$runnerName'."
        }

        $timeoutDeadline = [DateTimeOffset]::UtcNow.AddMinutes($TimeoutMinutes)
        $vmEvidenceCompleted = $false
        do {
            if (-not $vmEvidenceCompleted) {
                $jobs = Invoke-UxGhJson -Arguments @(
                    'api',
                    "repos/$Repository/actions/runs/$runId/jobs?per_page=100"
                )
                $vmJob = @($jobs.jobs | Where-Object name -eq `
                    'Native Windows 11 independent review') | Select-Object -First 1
                if ($null -ne $vmJob -and [string]$vmJob.status -eq 'completed') {
                    Stop-VM -Name $VmName -TurnOff -Force -ErrorAction Stop
                    Restore-VMSnapshot -VMName $VmName -Name $CheckpointName -Confirm:$false
                    $vmEvidenceCompleted = $true
                    Write-Information 'VM evidence job completed; disposable VM has been reverted.' `
                        -InformationAction Continue
                }
            }
            $run = Invoke-UxGhJson -Arguments @('api', "repos/$Repository/actions/runs/$runId")
            if ([string]$run.status -eq 'completed') {
                if ([string]$run.conclusion -ne 'success') {
                    throw "Designer review run $runId completed with '$($run.conclusion)'."
                }
                Write-Output "Designer review succeeded: $($run.html_url)"
                return
            }
            Write-Information "Run $runId is $($run.status)..." -InformationAction Continue
            Start-Sleep -Seconds 10
        } while ([DateTimeOffset]::UtcNow -lt $timeoutDeadline)
        throw "Designer review run $runId exceeded $TimeoutMinutes minutes."
    } finally {
        $jitConfiguration = $null
        [GC]::Collect()
        $cleanupErrors = [Collections.Generic.List[string]]::new()
        try {
            if ($runId -gt 0) {
                Stop-UxDispatchedRun -RunId $runId
            }
        } catch {
            $cleanupErrors.Add($_.Exception.Message)
        }
        try {
            Remove-UxJitRunnerRegistration -RunnerName $runnerName
        } catch {
            $cleanupErrors.Add($_.Exception.Message)
        }
        if ($lifecycleMutationAttempted) {
            try {
                Stop-VM -Name $VmName -TurnOff -Force -ErrorAction Stop
            } catch {
                $cleanupErrors.Add("VM stop failed: $($_.Exception.Message)")
            }
            try {
                Restore-VMSnapshot -VMName $VmName -Name $CheckpointName -Confirm:$false
            } catch {
                $cleanupErrors.Add("Checkpoint restore failed: $($_.Exception.Message)")
            }
        }
        if ($cleanupErrors.Count -gt 0) {
            throw "Cleanup did not complete: $($cleanupErrors -join '; ')"
        }
    }
}

if ($MyInvocation.InvocationName -ne '.') {
    if ($null -eq $GuestCredential) {
        $GuestCredential = Get-Credential -Message `
            "Hyper-V PowerShell Direct credential for '$VmName' (administrator-capable)."
    }
    $defaultBranch = Get-UxDefaultBranch
    $null = Assert-UxReviewPreflight -DefaultBranch $DefaultBranch
    if ($WhatIfPreference) {
        Write-Output "Preflight passed. -WhatIf would review PR #$PrNumber at $HeadSha on '$VmName'."
        return
    }
    $hostMutex = [Threading.Mutex]::new($false, 'Global\MediaMatch-HyperVUxReview')
    if (-not $hostMutex.WaitOne(0)) {
        $hostMutex.Dispose()
        throw 'Another Hyper-V UX review is already active on this host.'
    }
    try {
        Invoke-UxReviewLifecycle -DefaultBranch $DefaultBranch
    } finally {
        $hostMutex.ReleaseMutex()
        $hostMutex.Dispose()
    }
}
