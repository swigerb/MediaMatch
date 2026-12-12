[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ExePath,

    [ValidateRange(1, 3600)]
    [int]$TimeoutSeconds = 30,

    [string[]]$AutomationIds = @(),

    [switch]$ReleaseGate
)

$ErrorActionPreference = "Stop"
$startedAt = [DateTimeOffset]::UtcNow
$process = $null
$tempRoot = $null
$tempDirs = @{}
$oldEnvironment = @{}

function Set-IsolatedEnvironment {
    param([string]$Root)

    $script:tempDirs.LocalAppData = Join-Path $Root "LocalAppData"
    $script:tempDirs.AppData = Join-Path $Root "AppData"
    $script:tempDirs.Temp = Join-Path $Root "Temp"

    foreach ($dir in $script:tempDirs.Values) {
        [void][System.IO.Directory]::CreateDirectory($dir)
    }

    foreach ($name in @("LOCALAPPDATA", "APPDATA", "TEMP", "TMP")) {
        $script:oldEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, "Process")
    }

    [Environment]::SetEnvironmentVariable("LOCALAPPDATA", $script:tempDirs.LocalAppData, "Process")
    [Environment]::SetEnvironmentVariable("APPDATA", $script:tempDirs.AppData, "Process")
    [Environment]::SetEnvironmentVariable("TEMP", $script:tempDirs.Temp, "Process")
    [Environment]::SetEnvironmentVariable("TMP", $script:tempDirs.Temp, "Process")
}

function Restore-Environment {
    foreach ($name in $script:oldEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $script:oldEnvironment[$name], "Process")
    }
}

function New-JsonResult {
    param(
        [bool]$Success,
        [string]$Status,
        [string]$Title = "",
        [string]$Error = "",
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
        isolatedDirectories = $script:tempDirs
        elapsedSeconds = [math]::Round(([DateTimeOffset]::UtcNow - $script:startedAt).TotalSeconds, 3)
        error = $Error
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
    $ExePath = (Resolve-Path -LiteralPath $ExePath -ErrorAction Stop).Path
    if (-not [System.IO.Path]::GetExtension($ExePath).Equals(".exe", [StringComparison]::OrdinalIgnoreCase)) {
        throw "The resolved payload is not an executable: $ExePath"
    }

    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    Add-Type -AssemblyName System.Windows.Forms

    $tempRoot = [System.IO.Path]::Combine(
        [System.IO.Path]::GetTempPath(),
        "MediaMatch-Smoke-" + [guid]::NewGuid().ToString("N"))
    Set-IsolatedEnvironment -Root $tempRoot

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
        $matches = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
            [System.Windows.Automation.TreeScope]::Children,
            $condition)

        foreach ($candidate in $matches) {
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
        $result = New-JsonResult -Success $false -Status "timeout" -ProcessId $process.Id `
            -TimedOut $true -Error "Timed out waiting for a top-level MediaMatch window owned by PID $($process.Id)." `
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
            "RenamePreviewList",
            "RenameApplyButton",
            "UndoSelectedSessionButton",
            "ClearHistoryButton",
            "SettingsTmdbApiKey",
            "SettingsSaveButton"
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
                "RenamePreviewList",
                "RenameApplyButton"
            )
            History = @("UndoSelectedSessionButton", "ClearHistoryButton")
            Settings = @("SettingsTmdbApiKey", "SettingsSaveButton")
        }
    }
    else {
        $null
    }

    if ($ReleaseGate) {
        $navigationDeadline = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds)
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

    $result = New-JsonResult -Success $true -Status "passed" -Title $windowTitle -ProcessId $process.Id `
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
            # A timeout is the only condition for terminating the launched PID.
        }
    }

    $result = New-JsonResult -Success $false -Status "failed" -ProcessId $(if ($process) { $process.Id } else { 0 }) `
        -Error $_.Exception.Message -AutomationIds $AutomationIds
    $result | ConvertTo-Json -Depth 5
    exit 1
}
finally {
    Restore-Environment
    if ($null -ne $process) {
        $process.Dispose()
    }
    if ($null -ne $tempRoot -and [System.IO.Directory]::Exists($tempRoot)) {
        [System.IO.Directory]::Delete($tempRoot, $true)
    }
}
