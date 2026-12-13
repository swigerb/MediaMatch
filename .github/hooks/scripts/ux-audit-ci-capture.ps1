[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Project,
    [Parameter(Mandatory)][string]$ArtifactDirectory,
    [Parameter(Mandatory)][string]$StaticResult,
    [string]$WorkflowId = [guid]::NewGuid().ToString('N')
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$ArtifactDirectory = [IO.Path]::GetFullPath($ArtifactDirectory)
New-Item -ItemType Directory -Force -Path $ArtifactDirectory | Out-Null
$resultPath = Join-Path $ArtifactDirectory 'result.json'
$findingsPath = Join-Path $ArtifactDirectory 'findings.md'
$captures = [Collections.Generic.List[object]]::new()
$blocked = [Collections.Generic.List[string]]::new()
$processIds = [Collections.Generic.List[int]]::new()
$previousWorkflowId = $env:WINAPP_UI_WORKFLOW_ID
$env:WINAPP_UI_WORKFLOW_ID = $WorkflowId
$personalizeKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
$previousAppsUseLightTheme = $null

function Invoke-WinApp {
    param([Parameter(Mandatory)][string[]]$Arguments)
    $global:LASTEXITCODE = $null
    $output = @(& winapp @Arguments 2>&1)
    $exitCode = $global:LASTEXITCODE
    if ($exitCode -ne 0) {
        throw "winapp $($Arguments -join ' ') failed with exit $exitCode. $($output -join "`n")"
    }
    return $output
}

function Stop-UiProcess {
    param([int]$ProcessId)
    if ($ProcessId -gt 0) {
        Stop-Process -Id $ProcessId -Force -ErrorAction SilentlyContinue
    }
}

function Set-RunnerTheme {
    param([ValidateSet('Light', 'Dark')][string]$Theme)
    if ($env:GITHUB_ACTIONS -ne 'true') {
        throw 'Refusing to change theme outside an ephemeral GitHub Actions runner.'
    }
    New-Item -Path $personalizeKey -Force | Out-Null
    $value = if ($Theme -eq 'Light') { 1 } else { 0 }
    Set-ItemProperty -Path $personalizeKey -Name AppsUseLightTheme -Type DWord -Value $value
    Set-ItemProperty -Path $personalizeKey -Name SystemUsesLightTheme -Type DWord -Value $value
}

function Get-UiAutomationElements {
    param([AllowNull()]$Element)
    if ($null -eq $Element) { return }
    $Element
    foreach ($child in @($Element.children)) {
        foreach ($nested in @(Get-UiAutomationElements -Element $child)) {
            $nested
        }
    }
}

function Get-CaptureReadiness {
    param(
        [Parameter(Mandatory)]$Inspection,
        [bool]$SplashWasObserved = $false
    )
    $windows = @($Inspection.windows)
    if ($windows.Count -eq 0) {
        return [pscustomobject]@{
            ready = $false
            detail = 'No UIA window is available yet.'
            splashObserved = $SplashWasObserved
        }
    }

    $elements = @(
        foreach ($window in $windows) {
            foreach ($element in @(Get-UiAutomationElements -Element $window)) {
                $element
            }
            foreach ($element in @($window.elements)) {
                foreach ($nested in @(Get-UiAutomationElements -Element $element)) {
                    $nested
                }
            }
        }
    )
    $splashElements = @(
        $elements | Where-Object { [string]$_.automationId -eq 'SplashOverlay' }
    )
    $splashObserved = $SplashWasObserved -or $splashElements.Count -gt 0
    $occludingSplash = @(
        $splashElements | Where-Object {
            $hasExplicitlyNoArea =
                $null -ne $_.width -and $null -ne $_.height -and
                ([int]$_.width -le 0 -or [int]$_.height -le 0)
            $isCollapsed =
                $_.visibility -eq 'Collapsed' -or
                $_.isVisible -eq $false
            -not ($_.isOffscreen -eq $true -or $hasExplicitlyNoArea -or $isCollapsed)
        }
    )
    if ($occludingSplash.Count -gt 0) {
        return [pscustomobject]@{
            ready = $false
            detail = 'SplashOverlay still occludes the Home UI.'
            splashObserved = $splashObserved
        }
    }

    if (-not $splashObserved) {
        return [pscustomobject]@{
            ready = $false
            detail = 'SplashOverlay has not been observed; its dismissal cannot be established.'
            splashObserved = $false
        }
    }

    $visibleHomeLandmarks = @(
        $elements | Where-Object {
            [string]$_.automationId -eq 'MainNavigationHome' -and
            $_.isOffscreen -eq $false -and
            $_.isEnabled -eq $true -and
            $null -ne $_.width -and [int]$_.width -gt 0 -and
            $null -ne $_.height -and [int]$_.height -gt 0
        }
    )
    if ($visibleHomeLandmarks.Count -eq 0) {
        return [pscustomobject]@{
            ready = $false
            detail = 'The Home landmark is not enabled and visible after the splash cleared.'
            splashObserved = $true
        }
    }

    return [pscustomobject]@{
        ready = $true
        detail = 'Splash dismissal was observed and the Home landmark is enabled and visible.'
        splashObserved = $true
    }
}

function Capture-Theme {
    param([ValidateSet('Light', 'Dark')][string]$Theme)
    $themeDirectory = Join-Path $ArtifactDirectory $Theme
    New-Item -ItemType Directory -Force -Path $themeDirectory | Out-Null
    $entry = [ordered]@{
        theme = $Theme
        dimension = 'default'
        status = 'BLOCKED'
        inspect = $null
        screenshot = $null
        processId = $null
        detail = $null
    }
    $pidValue = 0
    try {
        Set-RunnerTheme -Theme $Theme
        $launchJson = @(Invoke-WinApp @(
            'run', $Project, '-c', 'Release', '--arch', 'x64', '-p', 'Platform=x64', '--no-restore',
            '--no-build', '--detach', '--json'
        )) -join "`n"
        Set-Content -LiteralPath (Join-Path $themeDirectory 'launch.json') -Value $launchJson -Encoding utf8
        $launch = $launchJson | ConvertFrom-Json
        $pidValue = [int]$launch.ProcessId
        if ($pidValue -le 0) { throw "WinApp CLI did not return a ProcessId: $launchJson" }
        $processIds.Add($pidValue)
        $entry.processId = $pidValue

        $inspectPath = Join-Path $themeDirectory 'inspect.json'
        $screenshotPath = Join-Path $themeDirectory 'default.png'
        $deadline = [DateTimeOffset]::UtcNow.AddSeconds(30)
        $lastReadiness = $null
        $splashWasObserved = $false
        do {
            if (-not (Get-Process -Id $pidValue -ErrorAction SilentlyContinue)) {
                throw "MediaMatch PID $pidValue exited before its UIA window appeared."
            }
            $inspectOutput = @(Invoke-WinApp @(
                'ui', 'inspect', '-a', "$pidValue", '--depth', '8', '--json'
            )) -join "`n"
            Set-Content -LiteralPath $inspectPath -Value $inspectOutput -Encoding utf8
            $entry.inspect = $inspectPath
            $inspection = $inspectOutput | ConvertFrom-Json
            $lastReadiness = Get-CaptureReadiness `
                -Inspection $inspection `
                -SplashWasObserved $splashWasObserved
            $splashWasObserved = $lastReadiness.splashObserved
            if ($lastReadiness.ready) { break }
            if ([DateTimeOffset]::UtcNow -ge $deadline) {
                throw "Timed out waiting for MediaMatch capture readiness for PID $pidValue. $($lastReadiness.detail)"
            }
            Start-Sleep -Milliseconds 250
        } while ($true)
        Invoke-WinApp @(
            'ui', 'screenshot', '-a', "$pidValue", '--output', $screenshotPath, '--capture-screen', '--json'
        ) | Out-File -LiteralPath (Join-Path $themeDirectory 'screenshot.json') -Encoding utf8
        if (-not (Test-Path -LiteralPath $screenshotPath -PathType Leaf) -or
            (Get-Item -LiteralPath $screenshotPath).Length -eq 0) {
            throw 'WinApp CLI reported success without delivering a non-empty screenshot.'
        }
        $entry.status = 'CAPTURED'
        $entry.inspect = $inspectPath
        $entry.screenshot = $screenshotPath
    } catch {
        $entry.detail = $_.Exception.Message
        $blocked.Add("$Theme/default: $($_.Exception.Message)")
    } finally {
        Stop-UiProcess -ProcessId $pidValue
    }
    $captures.Add([pscustomobject]$entry)
}

try {
    if (-not (Get-Command winapp -ErrorAction SilentlyContinue)) {
        throw 'WinApp CLI is unavailable on PATH.'
    }
    if ($env:GITHUB_ACTIONS -ne 'true') {
        throw 'This workflow helper refuses to mutate Windows theme state outside GitHub Actions.'
    }
    $os = Get-CimInstance Win32_OperatingSystem
    $isWindows11 = $os.Caption -match 'Windows 11' -and [int]$os.BuildNumber -ge 22000
    $hasInteractiveDesktop = $null -ne (Get-Process explorer -ErrorAction SilentlyContinue)
    if (-not $isWindows11) {
        $blocked.Add("Hosted OS is '$($os.Caption)' build $($os.BuildNumber), not native Windows 11.")
    }
    if (-not $hasInteractiveDesktop) {
        $blocked.Add('Hosted runner does not expose an interactive Explorer desktop.')
    }

    if (Test-Path -LiteralPath $personalizeKey) {
        $previousAppsUseLightTheme = (Get-ItemProperty -Path $personalizeKey -Name AppsUseLightTheme -ErrorAction SilentlyContinue).AppsUseLightTheme
    }

    Capture-Theme -Theme Light
    Capture-Theme -Theme Dark
    $blocked.Add('Minimum window size is BLOCKED: WinApp CLI 0.8.0 has no supported resize/maximize verb.')
    $blocked.Add('Maximized window size is BLOCKED: WinApp CLI 0.8.0 has no supported resize/maximize verb.')

    $static = Get-Content -LiteralPath $StaticResult -Raw | ConvertFrom-Json
    $verdict = if ($blocked.Count -gt 0) {
        'BLOCKED'
    } elseif ($static.verdict -eq 'NOT_APPLICABLE') {
        'NOT_APPLICABLE'
    } elseif ($static.verdict -ne 'SIGNED_OFF') {
        'NOT_SIGNED_OFF'
    } else {
        'NOT_SIGNED_OFF'
    }
    $result = [ordered]@{
        schemaVersion = 1
        verdict = $verdict
        scope = 'windows-preview'
        operatingSystem = [ordered]@{
            caption = $os.Caption
            build = $os.BuildNumber
            isWindows11 = $isWindows11
            interactiveDesktop = $hasInteractiveDesktop
        }
        deterministic = $static
        reviewer = [ordered]@{
            verdict = 'BLOCKED'
            status = 'NOT RUN in CI — requires authorized reviewer session'
            model = 'claude-opus-5.5'
        }
        captures = @($captures)
        blockedChecks = @($blocked)
        reviewedDimensions = @('default')
        unverifiedDimensions = @('minimum', 'maximized')
    }
    $markdown = @(
        '# UX audit evidence'
        ''
        '## Deterministic UX audit (no AI)'
        ''
        "**Verdict:** $($static.verdict)"
        "**Summary:** $($static.summary)"
        ''
        ($static.findings | ForEach-Object { "- **$($_.rule)** — ``$($_.file):$($_.line)``: $($_.message)" })
        ''
        '## Live capture'
        ''
        ($captures | ForEach-Object {
            "- **$($_.theme)/$($_.dimension):** $($_.status)$(
                if ($_.detail) { " — $($_.detail)" } else { '' }
            )"
        })
        ''
        '## UX / Designer Reviewer (Opus)'
        ''
        'NOT RUN in CI — requires an authorized reviewer session and an explicitly disposable Windows 11 target.'
        ''
        '## BLOCKED / not verified'
        ''
        ($blocked | ForEach-Object { "- $_" })
    ) -join "`n"
    $markdown | Set-Content -LiteralPath $findingsPath -Encoding utf8
    $result | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $resultPath -Encoding utf8
    $summary = @(
        '## UX audit'
        ''
        "**Overall:** $verdict"
        "**Deterministic:** $($static.verdict) ($($static.summary))"
        "**Reviewer:** NOT RUN in CI — requires authorized reviewer session"
        "**Blocked checks:** $($blocked.Count)"
        ''
        (($blocked | ForEach-Object { "- $_" }) -join "`n")
    ) -join "`n"
    if ($env:GITHUB_STEP_SUMMARY) { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $summary -Encoding utf8 }
    if ($verdict -ne 'SIGNED_OFF') { exit 1 }
} catch {
    $blocked.Add($_.Exception.Message)
    $failure = [ordered]@{
        schemaVersion = 1
        verdict = 'BLOCKED'
        scope = 'windows-preview'
        deterministic = if (Test-Path -LiteralPath $StaticResult -PathType Leaf) {
            Get-Content -LiteralPath $StaticResult -Raw | ConvertFrom-Json
        } else { $null }
        reviewer = [ordered]@{
            verdict = 'BLOCKED'
            status = 'NOT RUN in CI — requires authorized reviewer session'
        }
        captures = @($captures)
        blockedChecks = @($blocked)
    }
    $failure | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $resultPath -Encoding utf8
    @(
        '# UX audit evidence'
        ''
        'Evidence capture is **BLOCKED / not verified**.'
        ''
        ($blocked | ForEach-Object { "- $_" })
    ) -join "`n" | Set-Content -LiteralPath $findingsPath -Encoding utf8
    if ($env:GITHUB_STEP_SUMMARY) {
        Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value "## UX audit`n`n**BLOCKED:** $($_.Exception.Message)"
    }
    exit 1
} finally {
    foreach ($processId in $processIds) { Stop-UiProcess -ProcessId $processId }
    try { Invoke-WinApp @('ui', 'yield') | Out-Null } catch { }
    if ($env:GITHUB_ACTIONS -eq 'true' -and $null -ne $previousAppsUseLightTheme) {
        Set-ItemProperty -Path $personalizeKey -Name AppsUseLightTheme -Type DWord -Value $previousAppsUseLightTheme
        Set-ItemProperty -Path $personalizeKey -Name SystemUsesLightTheme -Type DWord -Value $previousAppsUseLightTheme
    }
    $env:WINAPP_UI_WORKFLOW_ID = $previousWorkflowId
}
