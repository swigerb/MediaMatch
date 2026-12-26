[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ManifestPath,
    [int]$TimeoutSeconds = 900,
    [switch]$WhatIf
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
. (Join-Path $PSScriptRoot 'ux-audit-core.ps1')
$env:MEDIAMATCH_UX_AUDIT_WORKER = '1'
$manifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
$stateDirectory = Split-Path -Parent $ManifestPath
$logPath = Join-Path $stateDirectory 'worker.log'
$resultPath = Join-Path $stateDirectory 'result.json'
$lockPath = Join-Path (Split-Path -Parent $stateDirectory) '.reviewer.lock'
$lockCreated = $false
$reviewProcess = $null

function Write-WorkerLog {
    param([string]$Message)
    Add-Content -LiteralPath $logPath -Value "[$([DateTimeOffset]::UtcNow.ToString('O'))] $Message" -Encoding utf8
}

function Stop-ProcessTree {
    param([Parameter(Mandatory)][int]$ProcessId)
    $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$ProcessId" -ErrorAction SilentlyContinue)
    foreach ($child in $children) { Stop-ProcessTree -ProcessId ([int]$child.ProcessId) }
    Stop-Process -Id $ProcessId -Force -ErrorAction SilentlyContinue
}

try {
    Write-WorkerLog 'Worker started.'
    if ($WhatIf) {
        Write-WorkerLog 'Dry run complete; reviewer was not started.'
        return
    }

    $createdLock = New-Item -ItemType Directory -Path $lockPath -ErrorAction SilentlyContinue
    if ($null -eq $createdLock) {
        $lastWrite = (Get-Item -LiteralPath $lockPath).LastWriteTimeUtc
        if ([DateTimeOffset]::UtcNow - $lastWrite -gt [TimeSpan]::FromMinutes(20)) {
            Remove-Item -LiteralPath $lockPath -Recurse -Force
            $createdLock = New-Item -ItemType Directory -Path $lockPath -ErrorAction SilentlyContinue
        }
    }
    if ($null -eq $createdLock) {
        $result = [ordered]@{
            schemaVersion = 1
            verdict = 'BLOCKED'
            reason = 'Another UX reviewer pass holds the single-instance lock.'
            deterministic = $null
            reviewer = [ordered]@{ status = 'BLOCKED'; exitCode = $null; detail = 'not run: lock held' }
            changedFiles = @($manifest.changedFiles)
        }
        $result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $resultPath -Encoding utf8
        Write-WorkerLog $result.reason
        exit 0
    }
    $lockCreated = $true
    $deterministic = Invoke-UxStaticAudit -Root $manifest.root -Files @($manifest.changedFiles)
    $target = if ($env:MEDIAMATCH_UX_TARGET) { [string]$env:MEDIAMATCH_UX_TARGET } else { 'none' }
    $targetApproved = $target -ceq 'sandbox'
    # Copilot CLI matches shell allow-tool rules by command name, not by WinApp verb.
    # The interactive worker therefore has no WinApp shell access under -p;
    # do not broaden this to shell(winapp:*).
    $allowToolArguments = [Collections.Generic.List[string]]::new()
    $reviewer = [ordered]@{
        status = 'BLOCKED'
        exitCode = $null
        detail = 'not run: model-backed review requires MEDIAMATCH_UX_REVIEWER=1'
        output = ''
        target = $target
        liveUi = if ($targetApproved) { 'AUTHORIZED' } else { 'BLOCKED' }
        blockedChecks = if ($targetApproved) { @() } else {
            @('Live WinApp UI checks require MEDIAMATCH_UX_TARGET=sandbox.')
        }
        allowedToolArguments = @($allowToolArguments)
    }
    $verdict = if ($deterministic.verdict -eq 'NOT_SIGNED_OFF') {
        'NOT_SIGNED_OFF'
    } elseif ($deterministic.verdict -eq 'NOT_APPLICABLE') {
        'NOT_APPLICABLE'
    } else {
        'BLOCKED'
    }

    # Model-backed review is an explicit opt-in; deterministic results are always recorded.
    $optedIn = $env:MEDIAMATCH_UX_REVIEWER -ceq '1'
    $override = $env:MEDIAMATCH_UX_REVIEWER_COMMAND
    $copilotCommand = if ($override) { $override } elseif (Get-Command copilot -ErrorAction SilentlyContinue) { 'copilot' } else { $null }
    if ($deterministic.verdict -eq 'NOT_APPLICABLE') {
        $reviewer.status = 'NOT_APPLICABLE'
        $reviewer.detail = 'No existing UX path remains to audit; reviewer evidence is not applicable.'
        $verdict = 'NOT_APPLICABLE'
    } elseif ($optedIn -and $copilotCommand) {
        $prompt = @"
Review the MediaMatch UI changes in manifest: $ManifestPath.
Read the manifest and changed files. Emit the documented machine-readable UX findings contract.
Deterministic findings are already present. You must not edit source.
Authorized live target: $target. If it is not 'sandbox',
mark every live WinApp CLI check BLOCKED and do not launch MediaMatch.
"@
        $start = [Diagnostics.ProcessStartInfo]::new()
        $overridePowerShell = $override -and $override.EndsWith('.ps1', [StringComparison]::OrdinalIgnoreCase)
        if ($overridePowerShell) {
            $powershellCommand = Get-Command pwsh -ErrorAction SilentlyContinue
            if ($null -eq $powershellCommand) { $powershellCommand = Get-Command powershell -ErrorAction Stop }
            $start.FileName = $powershellCommand.Source
            $start.ArgumentList.Add('-NoProfile')
            $start.ArgumentList.Add('-NonInteractive')
            $start.ArgumentList.Add('-File')
            $start.ArgumentList.Add($copilotCommand)
            $start.ArgumentList.Add('-ManifestPath')
            $start.ArgumentList.Add($ManifestPath)
        } else {
            $start.FileName = $copilotCommand
        }
        $start.UseShellExecute = $false
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $start.CreateNoWindow = $true
        $start.WorkingDirectory = $manifest.root
        if (-not $overridePowerShell) {
            $start.ArgumentList.Add('-p')
            $start.ArgumentList.Add($prompt)
            $start.ArgumentList.Add('--agent')
            $start.ArgumentList.Add('ux-designer-reviewer')
            $start.ArgumentList.Add('--silent')
            $start.ArgumentList.Add('--deny-tool')
            $start.ArgumentList.Add('write')
            if (-not $targetApproved) {
                $start.ArgumentList.Add('--deny-tool')
                $start.ArgumentList.Add('shell')
            }
            foreach ($argument in $allowToolArguments) { $start.ArgumentList.Add($argument) }
        }
        if ($env:MEDIAMATCH_UX_REVIEWER_ARGUMENTS_PATH) {
            [ordered]@{
                arguments = @($start.ArgumentList)
                allowedToolArguments = @($allowToolArguments)
                liveUi = $reviewer.liveUi
                target = $target
            } | ConvertTo-Json -Depth 5 |
                Set-Content -LiteralPath $env:MEDIAMATCH_UX_REVIEWER_ARGUMENTS_PATH -Encoding utf8
        }
        $reviewProcess = [Diagnostics.Process]::Start($start)
        $outputTask = $reviewProcess.StandardOutput.ReadToEndAsync()
        $errorTask = $reviewProcess.StandardError.ReadToEndAsync()
        if (-not $reviewProcess.WaitForExit($TimeoutSeconds * 1000)) {
            Stop-ProcessTree -ProcessId $reviewProcess.Id
            $reviewProcess.WaitForExit()
            $reviewer.status = 'BLOCKED'
            $reviewer.detail = "reviewer timed out after $TimeoutSeconds seconds"
            $verdict = 'BLOCKED'
        } else {
            $stdout = $outputTask.GetAwaiter().GetResult()
            $stderr = $errorTask.GetAwaiter().GetResult()
            $reviewer.exitCode = $reviewProcess.ExitCode
            $reviewer.output = $stdout
            if ($reviewProcess.ExitCode -ne 0) {
                $reviewer.status = 'FAILED'
                $reviewer.detail = "reviewer exited $($reviewProcess.ExitCode)"
                $verdict = 'BLOCKED'
            } else {
                $parsedReviewer = $null
                try { $parsedReviewer = $stdout | ConvertFrom-Json -ErrorAction Stop } catch { }
                if ($null -ne $parsedReviewer -and
                    $parsedReviewer.schemaVersion -eq 1 -and
                    $parsedReviewer.scope -in @('windows-preview', 'cross-platform') -and
                    $parsedReviewer.verdict -in @('SIGNED_OFF', 'NOT_SIGNED_OFF', 'BLOCKED') -and
                    $parsedReviewer.reviewer.verdict -in @('SIGNED_OFF', 'NOT_SIGNED_OFF', 'BLOCKED') -and
                    $parsedReviewer.reviewer.findings -is [array] -and
                    $parsedReviewer.reviewer.blockedChecks -is [array]) {
                    $reviewer.status = 'RUN'
                    $reviewer.detail = 'machine-readable reviewer result received'
                    $reviewer.verdict = $parsedReviewer.reviewer.verdict
                    $reviewer.scope = $parsedReviewer.scope
                    $reviewer.findings = @($parsedReviewer.reviewer.findings)
                    $reviewer.blockedChecks = @($reviewer.blockedChecks) +
                        @($parsedReviewer.reviewer.blockedChecks)
                    $hasBlocker = @($reviewer.findings | Where-Object { $_.severity -eq 'blocker' }).Count -gt 0
                    $verdict = if ($deterministic.verdict -eq 'NOT_SIGNED_OFF' -or
                        $parsedReviewer.verdict -eq 'NOT_SIGNED_OFF' -or
                        $reviewer.verdict -eq 'NOT_SIGNED_OFF' -or $hasBlocker) {
                        'NOT_SIGNED_OFF'
                    } elseif (-not $targetApproved -or $reviewer.blockedChecks.Count -gt 0 -or
                        $parsedReviewer.verdict -eq 'BLOCKED' -or $reviewer.verdict -eq 'BLOCKED') {
                        'BLOCKED'
                    } else {
                        $parsedReviewer.verdict
                    }
                } else {
                    $reviewer.status = 'BLOCKED'
                    $reviewer.detail = 'reviewer output did not contain the required machine-readable contract'
                    $verdict = 'BLOCKED'
                }
            }
            if ($stderr) { Write-WorkerLog "Reviewer stderr: $stderr" }
        }
    } elseif ($optedIn) {
        $reviewer.detail = 'not run: copilot command was not found'
    }

    $result = [ordered]@{
        schemaVersion = 1
        verdict = $verdict
        changedFiles = @($manifest.changedFiles)
        deterministic = $deterministic
        reviewer = $reviewer
    }
    $result | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $resultPath -Encoding utf8
    Write-WorkerLog "Completed with verdict $verdict."
} catch {
    Write-WorkerLog "Worker failed: $($_.Exception.Message)"
    $failure = [ordered]@{
        schemaVersion = 1
        verdict = 'BLOCKED'
        reason = $_.Exception.Message
        changedFiles = @($manifest.changedFiles)
        deterministic = $null
        reviewer = [ordered]@{
            status = 'FAILED'
            exitCode = $null
            detail = $_.Exception.Message
            liveUi = 'BLOCKED'
            blockedChecks = @($_.Exception.Message)
        }
    }
    $failure | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $resultPath -Encoding utf8
} finally {
    if ($null -ne $reviewProcess) { $reviewProcess.Dispose() }
    if ($lockCreated -and (Test-Path -LiteralPath $lockPath)) {
        Remove-Item -LiteralPath $lockPath -Recurse -Force -ErrorAction SilentlyContinue
    }
    $env:MEDIAMATCH_UX_AUDIT_WORKER = $null
}
exit 0
