[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ExePath,

    [ValidateRange(1, 3600)]
    [int]$TimeoutSeconds = 30,

    [string[]]$AutomationIds = @(),

    [switch]$ReleaseGate,

    <#
    Runs against the CURRENT user's real Windows known folders.
    Use only on a disposable profile or VM.
    #>
    [switch]$DisposableProfileAcknowledged
)

$ErrorActionPreference = "Stop"
$startedAt = [DateTimeOffset]::UtcNow
$process = $null
$profileRoot = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
$profileIsolation = "none (disposable profile required)"

function Get-SmokeResult {
    param(
        [bool]$Success,
        [string]$Status,
        [string]$Title = "",
        [string]$ErrorMessage = "",
        [int]$ProcessId = 0,
        [bool]$TimedOut = $false,
        [object]$AutomationIds = @()
    )

    [PSCustomObject]@{
        success = $Success
        status = $Status
        title = $Title
        processId = $ProcessId
        timedOut = $TimedOut
        automationIds = $AutomationIds
        profile = $script:profileRoot
        profileIsolation = $script:profileIsolation
        elapsedSeconds = [math]::Round(([DateTimeOffset]::UtcNow - $script:startedAt).TotalSeconds, 3)
        error = $ErrorMessage
    }
}

function Find-ByAutomationId {
    param(
        [System.Windows.Automation.AutomationElement]$Root,
        [string]$AutomationId
    )

    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
        $AutomationId)
    return $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Wait-ForAutomationId {
    param(
        [System.Windows.Automation.AutomationElement]$Root,
        [string]$AutomationId,
        [DateTimeOffset]$Deadline
    )

    do {
        $element = Find-ByAutomationId -Root $Root -AutomationId $AutomationId
        if ($null -ne $element) {
            return $element
        }

        Start-Sleep -Milliseconds 100
    }
    while ([DateTimeOffset]::UtcNow -lt $Deadline)

    throw "AutomationId '$AutomationId' did not appear before the deadline."
}

function Select-NavigationItem {
    param(
        [System.Windows.Automation.AutomationElement]$Element
    )

    $selectionPattern = $null
    $invokePattern = $null
    if ($Element.TryGetCurrentPattern(
        [System.Windows.Automation.SelectionItemPatternIdentifiers]::Pattern,
        [ref]$selectionPattern)) {
        ([System.Windows.Automation.SelectionItemPattern]$selectionPattern).Select()
        return
    }

    if ($Element.TryGetCurrentPattern(
        [System.Windows.Automation.InvokePatternIdentifiers]::Pattern,
        [ref]$invokePattern)) {
        ([System.Windows.Automation.InvokePattern]$invokePattern).Invoke()
        return
    }

    throw "Navigation item '$($Element.Current.AutomationId)' exposes neither SelectionItemPattern nor InvokePattern."
}

try {
    $runningInWindowsSandbox = [string]::Equals(
        $env:USERNAME,
        "WDAGUtilityAccount",
        [StringComparison]::OrdinalIgnoreCase)

    if (-not $runningInWindowsSandbox -and -not $DisposableProfileAcknowledged) {
        $result = Get-SmokeResult -Success $false -Status "refused" `
            -ErrorMessage "Refusing to launch outside Windows Sandbox. Pass -DisposableProfileAcknowledged only on a disposable profile or VM; that mode runs against the current user's real Windows known folders."
        $result | ConvertTo-Json -Depth 5
        exit 3
    }

    $ExePath = (Resolve-Path -LiteralPath $ExePath -ErrorAction Stop).Path
    if (-not [System.IO.Path]::GetExtension($ExePath).Equals(".exe", [StringComparison]::OrdinalIgnoreCase)) {
        throw "The resolved payload is not an executable: $ExePath"
    }

    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    Add-Type -AssemblyName System.Windows.Forms

    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = $ExePath
    $startInfo.UseShellExecute = $false
    $startInfo.WorkingDirectory = [System.IO.Path]::GetDirectoryName($ExePath)
    $process = [System.Diagnostics.Process]::Start($startInfo)
    if ($null -eq $process) {
        throw "Process.Start returned no process handle."
    }

    $deadline = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds)
    $window = $null
    $windowTitle = ""

    while ([DateTimeOffset]::UtcNow -lt $deadline) {
        if ($process.HasExited) {
            throw "The process exited before a top-level window appeared. ExitCode=$($process.ExitCode)"
        }

        $condition = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ProcessIdProperty,
            $process.Id)
        $windowMatches = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
            [System.Windows.Automation.TreeScope]::Children,
            $condition)

        foreach ($candidate in $windowMatches) {
            if ($candidate.Current.IsControlElement) {
                $candidateTitle = [string]$candidate.Current.Name
                if ($candidateTitle.Equals("Media Match", [StringComparison]::Ordinal)) {
                    $window = $candidate
                    $windowTitle = $candidateTitle
                    break
                }
            }
        }

        if ($null -ne $window) {
            break
        }

        Start-Sleep -Milliseconds 250
    }

    if ($null -eq $window) {
        if (-not $process.HasExited) {
            $process.Kill()
            $process.WaitForExit(5000)
        }
        $result = Get-SmokeResult -Success $false -Status "timeout" -ProcessId $process.Id `
            -TimedOut $true -ErrorMessage "Timed out waiting for a top-level MediaMatch window owned by PID $($process.Id)." `
            -AutomationIds $AutomationIds
        $result | ConvertTo-Json -Depth 5
        exit 2
    }

    $automationResults = @()
    $idsToCheck = @($AutomationIds)
    if ($ReleaseGate) {
        $idsToCheck = @(
            "MainNavigationHome",
            "MainNavigationSettings",
            "MainNavigationHistory",
            "AddFilesButton",
            "MatchPreviewButton",
            "RenameActionSelector",
            "PairedReviewDropArea",
            "EmptyStateArea",
            "RenameApplyButton",
            "RevertSessionButton",
            "RevertCheckedFilesButton",
            "ClearHistoryButton",
            "SettingsTmdbApiKey",
            "SettingsSaveTmdbApiKey"
        )
    }

    $pageIds = if ($ReleaseGate) {
        @{
            Home = @(
                "MainNavigationHome",
                "MainNavigationSettings",
                "MainNavigationHistory",
                "AddFilesButton",
                "MatchPreviewButton",
                "RenameActionSelector",
                "PairedReviewDropArea",
                "EmptyStateArea",
                "RenameApplyButton"
            )
            History = @(
                "RevertSessionButton",
                "RevertCheckedFilesButton",
                "ClearHistoryButton"
            )
            Settings = @("SettingsTmdbApiKey", "SettingsSaveTmdbApiKey")
        }
    }
    else {
        $null
    }

    if ($ReleaseGate) {
        $navigationDeadline = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds)
        $windowPattern = $null
        if ($window.TryGetCurrentPattern(
            [System.Windows.Automation.WindowPatternIdentifiers]::Pattern,
            [ref]$windowPattern)) {
            $windowPattern = [System.Windows.Automation.WindowPattern]$windowPattern
            if ($windowPattern.Current.CanMaximize) {
                $windowPattern.SetWindowVisualState(
                    [System.Windows.Automation.WindowVisualState]::Maximized)
            }
        }

        $homeItem = Wait-ForAutomationId -Root $window -AutomationId "MainNavigationHome" -Deadline $navigationDeadline
        Select-NavigationItem -Element $homeItem
        foreach ($automationId in $pageIds.Home) {
            [void](Wait-ForAutomationId -Root $window -AutomationId $automationId -Deadline $navigationDeadline)
            $automationResults += [PSCustomObject]@{
                automationId = $automationId
                found = $true
            }
        }

        $applyButton = Find-ByAutomationId -Root $window -AutomationId "RenameApplyButton"
        if ($applyButton.Current.IsEnabled) {
            throw "RenameApplyButton must be disabled when no reviewed rows exist."
        }

        $historyItem = Wait-ForAutomationId -Root $window -AutomationId "MainNavigationHistory" -Deadline $navigationDeadline
        Select-NavigationItem -Element $historyItem
        foreach ($automationId in $pageIds.History) {
            [void](Wait-ForAutomationId -Root $window -AutomationId $automationId -Deadline $navigationDeadline)
            $automationResults += [PSCustomObject]@{
                automationId = $automationId
                found = $true
            }
        }

        $settingsItem = Wait-ForAutomationId -Root $window -AutomationId "MainNavigationSettings" -Deadline $navigationDeadline
        Select-NavigationItem -Element $settingsItem
        foreach ($automationId in $pageIds.Settings) {
            [void](Wait-ForAutomationId -Root $window -AutomationId $automationId -Deadline $navigationDeadline)
            $automationResults += [PSCustomObject]@{
                automationId = $automationId
                found = $true
            }
        }
    }

    if (-not $ReleaseGate) {
        foreach ($automationId in $idsToCheck) {
            $element = Find-ByAutomationId -Root $window -AutomationId $automationId
            $automationResults += [PSCustomObject]@{
                automationId = $automationId
                found = $null -ne $element
            }
        }
    }

    $missingIds = @($automationResults | Where-Object { -not $_.found })
    if ($missingIds.Count -gt 0) {
        throw "Missing AutomationId element(s): $($missingIds.automationId -join ', ')"
    }

    try {
        $windowPattern = [System.Windows.Automation.WindowPattern]$window.GetCurrentPattern(
            [System.Windows.Automation.WindowPattern]::Pattern)
        $windowPattern.Close()
    }
    catch {
        throw "Could not close the top-level window gracefully: $($_.Exception.Message)"
    }

    $closeDeadline = [DateTimeOffset]::UtcNow.AddSeconds([Math]::Min($TimeoutSeconds, 10))
    while (-not $process.HasExited -and [DateTimeOffset]::UtcNow -lt $closeDeadline) {
        Start-Sleep -Milliseconds 100
    }

    $result = Get-SmokeResult -Success $true -Status "passed" -Title $windowTitle -ProcessId $process.Id `
        -AutomationIds $automationResults
    $result | ConvertTo-Json -Depth 5
    exit 0
}
catch {
    if ($null -ne $window) {
        try {
            $windowPattern = [System.Windows.Automation.WindowPattern]$window.GetCurrentPattern(
                [System.Windows.Automation.WindowPattern]::Pattern)
            $windowPattern.Close()
            if ($null -ne $process -and -not $process.HasExited) {
                $process.WaitForExit(5000)
            }
        }
        catch {
            Write-Verbose `
                "Unable to close the MediaMatch window gracefully: $($_.Exception.Message)"
        }
    }

    $result = Get-SmokeResult -Success $false -Status "failed" `
        -ProcessId $(if ($process) { $process.Id } else { 0 }) `
        -ErrorMessage $_.Exception.Message -AutomationIds $AutomationIds
    $result | ConvertTo-Json -Depth 5
    exit 1
}
finally {
    if ($null -ne $process) {
        $process.Dispose()
    }
}
