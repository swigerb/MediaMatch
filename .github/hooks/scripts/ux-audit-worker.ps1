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
    $reviewer = [ordered]@{
        status = 'BLOCKED'
        exitCode = $null
        detail = 'not run: MEDIAMATCH_UX_REVIEWER is not enabled'
        output = ''
    }
    $verdict = if ($deterministic.verdict -eq 'NOT_SIGNED_OFF') { 'NOT_SIGNED_OFF' } else { 'BLOCKED' }

    $optedIn = $env:MEDIAMATCH_UX_REVIEWER -eq '1'
    $override = $env:MEDIAMATCH_UX_REVIEWER_COMMAND
    $copilotCommand = if ($override) { $override } elseif (Get-Command copilot -ErrorAction SilentlyContinue) { 'copilot' } else { $null }
    if ($optedIn -and $copilotCommand) {
        $target = if ($env:MEDIAMATCH_UX_TARGET) { $env:MEDIAMATCH_UX_TARGET } else { 'none' }
        $prompt = @"
Review the MediaMatch UI changes in manifest: $ManifestPath.
Read the manifest and changed files. Emit the documented machine-readable UX findings contract.
Deterministic findings are already present. You must not edit source.
Authorized live target: $target. If it is not 'sandbox' or another explicitly disposable target,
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
        if ($override -and -not $overridePowerShell) {
            $start.ArgumentList.Add('-p')
            $start.ArgumentList.Add($prompt)
            $start.ArgumentList.Add('--agent')
            $start.ArgumentList.Add('UX / Designer Reviewer')
        } elseif (-not $override) {
            $start.ArgumentList.Add('-p')
            $start.ArgumentList.Add($prompt)
            $start.ArgumentList.Add('--agent')
            $start.ArgumentList.Add('UX / Designer Reviewer')
            $start.ArgumentList.Add('--available-tools')
            $start.ArgumentList.Add('read,search,skill,microsoft-learn/microsoft_docs_search,microsoft-learn/microsoft_docs_fetch,uno/uno_platform_docs_search,uno/uno_platform_docs_fetch')
            $start.ArgumentList.Add('--allow-tool')
            $start.ArgumentList.Add('shell(winapp run:*)')
            $start.ArgumentList.Add('--allow-tool')
            $start.ArgumentList.Add('shell(winapp ui inspect:*)')
            $start.ArgumentList.Add('--allow-tool')
            $start.ArgumentList.Add('shell(winapp ui screenshot:*)')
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
                    $parsedReviewer.verdict -in @('SIGNED_OFF', 'NOT_SIGNED_OFF', 'BLOCKED')) {
                    $reviewer.status = 'RUN'
                    $reviewer.detail = 'machine-readable reviewer result received'
                    $reviewer.verdict = $parsedReviewer.verdict
                    $reviewer.findings = @($parsedReviewer.findings)
                    $verdict = if ($deterministic.verdict -eq 'NOT_SIGNED_OFF') {
                        'NOT_SIGNED_OFF'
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
        reviewer = [ordered]@{ status = 'FAILED'; exitCode = $null; detail = $_.Exception.Message }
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
