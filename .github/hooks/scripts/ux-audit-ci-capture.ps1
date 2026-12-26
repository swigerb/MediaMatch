[Diagnostics.CodeAnalysis.SuppressMessageAttribute(
    'PSReviewUnusedParameter', '',
    Justification = 'Top-level parameters are consumed in the script workflow body.')]
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppPath,
    [Parameter(Mandatory)][string]$ArtifactDirectory,
    [Parameter(Mandatory)][string]$StaticResult,
    [string]$WorkflowId = [guid]::NewGuid().ToString('N'),
    [string]$WinAppPath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$ProgressPreference = 'SilentlyContinue'
$ArtifactDirectory = [IO.Path]::GetFullPath($ArtifactDirectory)
New-Item -ItemType Directory -Force -Path $ArtifactDirectory | Out-Null
$resultPath = Join-Path $ArtifactDirectory 'result.json'
$findingsPath = Join-Path $ArtifactDirectory 'findings.md'
$captures = [Collections.Generic.List[object]]::new()
$blocked = [Collections.Generic.List[string]]::new()
$previousWorkflowId = $env:WINAPP_UI_WORKFLOW_ID
$env:WINAPP_UI_WORKFLOW_ID = $WorkflowId
$personalizeKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
$previousAppsUseLightTheme = $null

function Invoke-WinApp {
    param([Parameter(Mandatory)][string[]]$Arguments)
    $global:LASTEXITCODE = $null
    $output = @(& $WinAppPath @Arguments 2>&1)
    $exitCode = $global:LASTEXITCODE
    if ($exitCode -ne 0) {
        throw "winapp $($Arguments -join ' ') failed with exit $exitCode. $($output -join "`n")"
    }
    return $output
}

function Set-RunnerTheme {
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute(
        'PSUseShouldProcessForStateChangingFunctions', '',
        Justification = 'The script refuses to mutate outside GitHub Actions and restores the previous theme.')]
    param([ValidateSet('Light', 'Dark')][string]$Theme)
    if ($env:GITHUB_ACTIONS -ne 'true') {
        throw 'Refusing to change theme outside an ephemeral GitHub Actions runner.'
    }
    New-Item -Path $personalizeKey -Force | Out-Null
    $value = if ($Theme -eq 'Light') { 1 } else { 0 }
    Set-ItemProperty -Path $personalizeKey -Name AppsUseLightTheme -Type DWord -Value $value
    Set-ItemProperty -Path $personalizeKey -Name SystemUsesLightTheme -Type DWord -Value $value
}

function Get-UxOptionalProperty {
    param(
        [AllowNull()]$InputObject,
        [Parameter(Mandatory)][string]$Name,
        [AllowNull()]$Default = $null
    )
    if ($null -eq $InputObject) { return $Default }
    $property = $InputObject.PSObject.Properties[$Name]
    if ($null -eq $property) { return $Default }
    return $property.Value
}

function Get-UiAutomationElements {
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute(
        'PSUseSingularNouns', '',
        Justification = 'This function recursively returns all elements by design.')]
    param([AllowNull()]$Element)
    if ($null -eq $Element) { return }
    $Element
    foreach ($child in @(Get-UxOptionalProperty -InputObject $Element -Name 'children' -Default @())) {
        foreach ($nested in @(Get-UiAutomationElements -Element $child)) {
            $nested
        }
    }
}

function Test-UiElementUsable {
    param([Parameter(Mandatory)]$Element)
    (Get-UxOptionalProperty -InputObject $Element -Name 'isOffscreen') -eq $false -and
        (Get-UxOptionalProperty -InputObject $Element -Name 'isEnabled') -eq $true -and
        $null -ne (Get-UxOptionalProperty -InputObject $Element -Name 'width') -and
        [int](Get-UxOptionalProperty -InputObject $Element -Name 'width') -gt 0 -and
        $null -ne (Get-UxOptionalProperty -InputObject $Element -Name 'height') -and
        [int](Get-UxOptionalProperty -InputObject $Element -Name 'height') -gt 0
}

function Test-HomePageContentReady {
    param([AllowEmptyCollection()][object[]]$Elements = @())
    # Home is genuinely loaded only when the navigation frame hosts the File Matching page and its command bar is
    # usable. First-run starts on Settings, and below CompactModeThresholdWidth the Minimal pane hides the Home item,
    # so neither the navigation item nor the pane toggle proves the Home screen is on display.
    foreach ($frame in @($Elements | Where-Object {
        [string](Get-UxOptionalProperty -InputObject $_ -Name 'automationId') -eq 'NavFrame' -and
            (Test-UiElementUsable -Element $_)
    })) {
        foreach ($page in @((Get-UxOptionalProperty -InputObject $frame -Name 'children' -Default @()) |
            Where-Object {
            [string](Get-UxOptionalProperty -InputObject $_ -Name 'name') -eq 'File Matching' -and
                (Test-UiElementUsable -Element $_)
        })) {
            $commandBars = @(
                foreach ($element in @(Get-UiAutomationElements -Element $page)) {
                    if ([string](Get-UxOptionalProperty `
                            -InputObject $element -Name 'automationId') -eq 'FileMatchingCommandBar' -and
                        (Test-UiElementUsable -Element $element)) {
                        $element
                    }
                }
            )
            if ($commandBars.Count -gt 0) { return $true }
        }
    }
    return $false
}

function Get-CaptureReadiness {
    param(
        [Parameter(Mandatory)]$Inspection,
        [bool]$SplashWasObserved = $false,
        [bool]$RequireHomeNavigation = $true,
        [bool]$RequireHomeContent = $false
    )
    $windows = @(Get-UxOptionalProperty -InputObject $Inspection -Name 'windows' -Default @())
    if ($windows.Count -eq 0) {
        return [pscustomobject]@{
            ready = $false
            detail = 'No UIA window is available yet.'
            splashObserved = $SplashWasObserved
            homeNavigationReady = $false
            homeContentReady = $false
        }
    }

    $elements = @(
        foreach ($window in $windows) {
            foreach ($element in @(Get-UiAutomationElements -Element $window)) {
                $element
            }
            foreach ($element in @(Get-UxOptionalProperty `
                    -InputObject $window -Name 'elements' -Default @())) {
                foreach ($nested in @(Get-UiAutomationElements -Element $element)) {
                    $nested
                }
            }
        }
    )
    $splashElements = @(
        $elements | Where-Object {
            [string](Get-UxOptionalProperty -InputObject $_ -Name 'automationId') -eq 'SplashOverlay'
        }
    )
    $splashObserved = $SplashWasObserved -or $splashElements.Count -gt 0
    $occludingSplash = @(
        $splashElements | Where-Object {
            $width = Get-UxOptionalProperty -InputObject $_ -Name 'width'
            $height = Get-UxOptionalProperty -InputObject $_ -Name 'height'
            $hasExplicitlyNoArea =
                $null -ne $width -and $null -ne $height -and
                ([int]$width -le 0 -or [int]$height -le 0)
            $isCollapsed =
                (Get-UxOptionalProperty -InputObject $_ -Name 'visibility') -eq 'Collapsed' -or
                (Get-UxOptionalProperty -InputObject $_ -Name 'isVisible') -eq $false
            -not ((Get-UxOptionalProperty -InputObject $_ -Name 'isOffscreen') -eq $true -or
                $hasExplicitlyNoArea -or $isCollapsed)
        }
    )
    if ($occludingSplash.Count -gt 0) {
        return [pscustomobject]@{
            ready = $false
            detail = 'SplashOverlay still occludes the Home UI.'
            splashObserved = $splashObserved
            homeNavigationReady = $false
            homeContentReady = $false
        }
    }

    if (-not $splashObserved) {
        return [pscustomobject]@{
            ready = $false
            detail = 'SplashOverlay has not been observed; its dismissal cannot be established.'
            splashObserved = $false
            homeNavigationReady = $false
            homeContentReady = $false
        }
    }

    $visibleHomeLandmarks = @(
        $elements | Where-Object {
            [string](Get-UxOptionalProperty `
                -InputObject $_ -Name 'automationId') -eq 'MainNavigationHome' -and
            (Test-UiElementUsable -Element $_)
        }
    )
    $homeNavigationReady = $visibleHomeLandmarks.Count -gt 0
    $homeContentReady = Test-HomePageContentReady -Elements $elements
    if ($RequireHomeNavigation -and -not $homeNavigationReady) {
        return [pscustomobject]@{
            ready = $false
            detail = 'The Home landmark is not enabled and visible after the splash cleared.'
            splashObserved = $true
            homeNavigationReady = $false
            homeContentReady = $homeContentReady
        }
    }
    if ($RequireHomeContent -and -not $homeContentReady) {
        return [pscustomobject]@{
            ready = $false
            detail = 'The Home page (File Matching with its command bar) is not loaded, enabled and visible in the navigation frame.'
            splashObserved = $true
            homeNavigationReady = $homeNavigationReady
            homeContentReady = $false
        }
    }

    $detail = if ($RequireHomeContent) {
        'Splash dismissal was observed and the Home page content is enabled and visible.'
    } else {
        'Splash dismissal was observed and the Home landmark is enabled and visible.'
    }
    if ($RequireHomeContent -and $homeNavigationReady) {
        $detail = 'Splash dismissal was observed; the Home landmark and Home page content are enabled and visible.'
    }
    return [pscustomobject]@{
        ready = $true
        detail = $detail
        splashObserved = $true
        homeNavigationReady = $homeNavigationReady
        homeContentReady = $homeContentReady
    }
}

function Get-MediaMatchWindowHandle {
    param([Parameter(Mandatory)]$Inspection)

    $windowMatches = @(
        (Get-UxOptionalProperty -InputObject $Inspection -Name 'windows' -Default @()) |
            Where-Object {
            $windowElements = @(
                foreach ($windowElement in @(Get-UiAutomationElements -Element $_)) {
                    $windowElement
                }
                foreach ($element in @(Get-UxOptionalProperty `
                        -InputObject $_ -Name 'elements' -Default @())) {
                    foreach ($nested in @(Get-UiAutomationElements -Element $element)) {
                        $nested
                    }
                }
            )
            @(
                $windowElements | Where-Object {
                    [string](Get-UxOptionalProperty `
                        -InputObject $_ -Name 'automationId') -eq 'MainNavigationHome' -and
                    (Test-UiElementUsable -Element $_)
                }
            ).Count -gt 0
        }
    )
    if ($windowMatches.Count -ne 1) {
        throw "Expected exactly one ready MediaMatch window containing MainNavigationHome, found $($windowMatches.Count)."
    }
    return [long]$windowMatches[0].hwnd
}

function Set-UiWindowDimension {
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute(
        'PSUseShouldProcessForStateChangingFunctions', '',
        Justification = 'The function changes only a validated MediaMatch HWND in an ephemeral UI job.')]
    param(
        [Parameter(Mandatory)][long]$WindowHandle,
        [Parameter(Mandatory)][ValidateSet('minimum', 'maximized')][string]$Dimension
    )

    if (-not ('MediaMatchUxAudit.NativeWindow' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace MediaMatchUxAudit
{
    public static class NativeWindow
    {
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        public static bool ResizeToMinimum(IntPtr hWnd)
        {
            return SetWindowPos(
                hWnd, IntPtr.Zero, 0, 0, 1, 1,
                SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        }

        public static bool Maximize(IntPtr hWnd) => ShowWindow(hWnd, 3);

        public static bool IsMaximized(IntPtr hWnd) => IsZoomed(hWnd);
    }
}
'@
    }

    $handle = [IntPtr]$WindowHandle
    $changed = if ($Dimension -eq 'minimum') {
        [MediaMatchUxAudit.NativeWindow]::ResizeToMinimum($handle)
    } else {
        [MediaMatchUxAudit.NativeWindow]::Maximize($handle)
    }
    if (-not $changed) {
        throw "Failed to apply '$Dimension' window dimension to HWND $WindowHandle."
    }
}

function Get-UiWindowDimensionReadiness {
    param(
        [Parameter(Mandatory)]$Inspection,
        [Parameter(Mandatory)][long]$WindowHandle,
        [Parameter(Mandatory)][ValidateSet('default', 'minimum', 'maximized')][string]$Dimension
    )

    if ($Dimension -eq 'default') {
        return [pscustomobject]@{
            ready = $true
            detail = 'Default window dimension is available.'
        }
    }

    if ($Dimension -eq 'maximized') {
        $ready = [MediaMatchUxAudit.NativeWindow]::IsMaximized([IntPtr]$WindowHandle)
        return [pscustomobject]@{
            ready = $ready
            detail = if ($ready) {
                'The MediaMatch window is maximized.'
            } else {
                'The MediaMatch window has not reached the maximized state.'
            }
        }
    }

    $window = @(
        (Get-UxOptionalProperty -InputObject $Inspection -Name 'windows' -Default @()) |
            Where-Object { [long](Get-UxOptionalProperty -InputObject $_ -Name 'hwnd') -eq $WindowHandle }
    ) |
        Select-Object -First 1
    $root = if ($null -ne $window) {
        @(
            (Get-UxOptionalProperty -InputObject $window -Name 'elements' -Default @()) |
                Where-Object {
                    [string](Get-UxOptionalProperty -InputObject $_ -Name 'type') -eq 'Window'
                }
        ) |
            Select-Object -First 1
    } else {
        $null
    }
    $windowDpi = Get-UxOptionalProperty -InputObject $window -Name 'windowDpi'
    $rootWidth = Get-UxOptionalProperty -InputObject $root -Name 'width'
    $rootHeight = Get-UxOptionalProperty -InputObject $root -Name 'height'
    if ($null -eq $root -or $null -eq $windowDpi -or
        $null -eq $rootWidth -or $null -eq $rootHeight) {
        return [pscustomobject]@{
            ready = $false
            detail = 'Window bounds and DPI are unavailable after the minimum-size resize.'
        }
    }

    $scale = [double]$windowDpi / 96.0
    $expectedWidth = 520 * $scale
    $expectedHeight = 640 * $scale
    $tolerance = 16 * $scale
    $atMinimumWidth = [Math]::Abs([int]$rootWidth - $expectedWidth) -le $tolerance
    $atMinimumHeight = [Math]::Abs([int]$rootHeight - $expectedHeight) -le $tolerance
    return [pscustomobject]@{
        ready = $atMinimumWidth -and $atMinimumHeight
        detail = if ($atMinimumWidth -and $atMinimumHeight) {
            "Window reached its $([Math]::Round($expectedWidth))x$([Math]::Round($expectedHeight)) physical-pixel minimum."
        } else {
            "Window is ${rootWidth}x${rootHeight}, not the expected $([Math]::Round($expectedWidth))x$([Math]::Round($expectedHeight)) physical-pixel minimum."
        }
    }
}

function Get-CapturedDimensions {
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute(
        'PSUseSingularNouns', '',
        Justification = 'The return contract is the set of fully captured dimensions.')]
    param([Parameter()][AllowEmptyCollection()][object[]]$Captures = @())

    @('default', 'minimum', 'maximized') | Where-Object {
        $dimension = $_
        @(
            $Captures | Where-Object {
                $_.dimension -eq $dimension -and $_.status -eq 'CAPTURED'
            }
        ).Count -eq 2
    }
}

function Get-UnverifiedDimensions {
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute(
        'PSUseSingularNouns', '',
        Justification = 'The return contract is the set of incomplete dimensions.')]
    param([Parameter()][AllowEmptyCollection()][object[]]$Captures = @())

    @('default', 'minimum', 'maximized') | Where-Object {
        $dimension = $_
        @(
            $Captures | Where-Object {
                $_.dimension -eq $dimension -and $_.status -eq 'CAPTURED'
            }
        ).Count -lt 2
    }
}

function Get-UxCaptureVerdict {
    param(
        [Parameter(Mandatory)][string]$StaticVerdict,
        [Parameter()][AllowEmptyCollection()][string[]]$BlockedChecks = @()
    )

    if ($BlockedChecks.Count -gt 0) {
        return 'BLOCKED'
    }
    if ($StaticVerdict -eq 'NOT_APPLICABLE') {
        return 'NOT_APPLICABLE'
    }
    if ($StaticVerdict -ne 'SIGNED_OFF') {
        return 'NOT_SIGNED_OFF'
    }
    return 'NOT_SIGNED_OFF'
}

function Exit-UxCaptureVerdict {
    param([Parameter(Mandatory)][string]$Verdict)
    if ($Verdict -ne 'SIGNED_OFF') { exit 1 }
}

function Capture-Theme {
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute(
        'PSUseApprovedVerbs', '',
        Justification = 'The historical Capture-Theme name is covered by repository contract tests.')]
    param([ValidateSet('Light', 'Dark')][string]$Theme)
    $themeDirectory = Join-Path $ArtifactDirectory $Theme
    New-Item -ItemType Directory -Force -Path $themeDirectory | Out-Null
    $pidValue = 0
    $app = $null
    try {
        # AUMID activation does not inherit a private environment. Launch the unpackaged app directly.
        $start = [Diagnostics.ProcessStartInfo]::new((Resolve-Path -LiteralPath $AppPath).Path)
        $start.UseShellExecute = $false
        $configPath = [IO.Path]::ChangeExtension($start.FileName, 'runtimeconfig.json')
        $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
        $captureBuild = Get-UxOptionalProperty -InputObject $config.runtimeOptions.configProperties -Name 'MediaMatch.UxCapture'
        if (-not [object]::Equals($captureBuild, $true)) { throw 'An unpackaged UX capture build is required.' }
        $profileRoot = Join-Path (Split-Path -Parent $ArtifactDirectory) 'ux-profiles' ([guid]::NewGuid().ToString('N'))
        $start.WorkingDirectory = $profileRoot
        $start.Environment['MEDIAMATCH_SETTINGS_DIR'] = [IO.Directory]::CreateDirectory(
            (Join-Path $profileRoot 'settings')).FullName
        $start.Environment['MEDIAMATCH_LOG_DIR'] = [IO.Directory]::CreateDirectory(
            (Join-Path $profileRoot 'logs')).FullName
        Set-RunnerTheme -Theme $Theme
        $app = [Diagnostics.Process]::Start($start)
        $pidValue = $app.Id
        $confirmation = Join-Path $profileRoot "profile-ready-$pidValue"
        $deadline = [DateTimeOffset]::UtcNow.AddSeconds(10)
        while (-not [IO.File]::Exists($confirmation)) {
            if ($app.HasExited) { throw "MediaMatch PID $pidValue exited before confirming profile isolation." }
            if ([DateTimeOffset]::UtcNow -ge $deadline) { throw 'MediaMatch did not confirm profile isolation.' }
            Start-Sleep -Milliseconds 25
        }
        @{ ProcessId = $pidValue; profileConfirmed = $true } | ConvertTo-Json |
            Set-Content -LiteralPath (Join-Path $themeDirectory 'launch.json') -Encoding utf8

        $splashWasObserved = $false
        $windowHandle = 0L
        $homeNavigationRequested = $false
        foreach ($dimension in @('default', 'minimum', 'maximized')) {
            $entry = [ordered]@{
                theme = $Theme
                dimension = $dimension
                status = 'BLOCKED'
                inspect = $null
                screenshot = $null
                processId = $pidValue
                detail = $null
            }
            $inspectName = if ($dimension -eq 'default') {
                'inspect.json'
            } else {
                "$dimension-inspect.json"
            }
            $inspectPath = Join-Path $themeDirectory $inspectName
            $screenshotPath = Join-Path $themeDirectory "$dimension.png"
            try {
                if ($dimension -ne 'default') {
                    Set-UiWindowDimension -WindowHandle $windowHandle -Dimension $dimension
                }

                $deadline = [DateTimeOffset]::UtcNow.AddSeconds(30)
                $lastDetail = 'MediaMatch capture readiness has not been evaluated.'
                do {
                    if ($app.HasExited) {
                        throw "MediaMatch PID $pidValue exited before the $dimension capture."
                    }
                    $inspectOutput = @(Invoke-WinApp @(
                        'ui', 'inspect', '-a', "$pidValue", '--depth', '8', '--json'
                    )) -join "`n"
                    Set-Content -LiteralPath $inspectPath -Value $inspectOutput -Encoding utf8
                    $entry.inspect = $inspectPath
                    $inspection = $inspectOutput | ConvertFrom-Json
                    # The Minimal navigation pane hides the Home item below 720 DIP; Home content alone proves readiness there.
                    $captureReadiness = Get-CaptureReadiness `
                        -Inspection $inspection `
                        -SplashWasObserved $splashWasObserved `
                        -RequireHomeNavigation ($dimension -ne 'minimum') `
                        -RequireHomeContent $true
                    $splashWasObserved = $captureReadiness.splashObserved
                    if ($captureReadiness.homeNavigationReady -and $windowHandle -eq 0) {
                        $windowHandle = Get-MediaMatchWindowHandle -Inspection $inspection
                    }
                    if ($captureReadiness.homeNavigationReady -and
                        -not $captureReadiness.homeContentReady -and
                        -not $homeNavigationRequested -and
                        $windowHandle -ne 0) {
                        # Restore the Rename workspace if an alternate startup state was selected.
                        Invoke-WinApp @(
                            'ui', 'invoke', 'MainNavigationHome', '-w', "$windowHandle", '--action', 'select', '--json'
                        ) | Out-File -LiteralPath (Join-Path $themeDirectory 'home-navigation.json') -Encoding utf8
                        $homeNavigationRequested = $true
                    }
                    $dimensionReadiness = Get-UiWindowDimensionReadiness `
                        -Inspection $inspection `
                        -WindowHandle $windowHandle `
                        -Dimension $dimension
                    $lastDetail = "$($captureReadiness.detail) $($dimensionReadiness.detail)"
                    if ($captureReadiness.ready -and $dimensionReadiness.ready) { break }
                    if ([DateTimeOffset]::UtcNow -ge $deadline) {
                        throw "Timed out waiting for MediaMatch $dimension capture readiness for PID $pidValue. $lastDetail"
                    }
                    Start-Sleep -Milliseconds 250
                } while ($true)

                if ($windowHandle -eq 0) {
                    throw "No validated MediaMatch window handle is available for the $dimension screenshot."
                }
                # --capture-screen needs exactly one window; the process can own several top-level windows.
                Invoke-WinApp @(
                    'ui', 'screenshot', '-w', "$windowHandle", '--output', $screenshotPath,
                    '--capture-screen', '--json'
                ) | Out-File -LiteralPath (Join-Path $themeDirectory "$dimension-screenshot.json") -Encoding utf8
                if (-not (Test-Path -LiteralPath $screenshotPath -PathType Leaf) -or
                    (Get-Item -LiteralPath $screenshotPath).Length -eq 0) {
                    throw 'WinApp CLI reported success without delivering a non-empty screenshot.'
                }
                $entry.status = 'CAPTURED'
                $entry.screenshot = $screenshotPath
            } catch {
                $entry.detail = $_.Exception.Message
                $blocked.Add("$Theme/${dimension}: $($_.Exception.Message)")
            }
            $captures.Add([pscustomobject]$entry)
            if ($app.HasExited) { break }
        }
    } catch {
        $blocked.Add("${Theme}: $($_.Exception.Message)")
        $captures.Add([pscustomobject][ordered]@{
            theme = $Theme
            dimension = 'default'
            status = 'BLOCKED'
            inspect = $null
            screenshot = $null
            processId = $pidValue
            detail = $_.Exception.Message
        })
    } finally {
        if ($null -ne $app) {
            if (-not $app.HasExited) {
                Stop-Process -Id $pidValue -Force -ErrorAction SilentlyContinue
                if (-not $app.WaitForExit(5000)) { throw "MediaMatch PID $pidValue failed to stop." }
            }
            $app.Dispose()
        }
    }
}

try {
    if ([string]::IsNullOrWhiteSpace($WinAppPath)) {
        $WinAppPath = [string](Get-Command winapp -ErrorAction Stop).Source
    }
    if (-not (Test-Path -LiteralPath $WinAppPath -PathType Leaf)) {
        throw "WinApp CLI is unavailable at '$WinAppPath'."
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

    $static = Get-Content -LiteralPath $StaticResult -Raw | ConvertFrom-Json
    $staticVerdict = [string](Get-UxOptionalProperty `
        -InputObject $static -Name 'verdict' -Default 'BLOCKED')
    $staticSummary = [string](Get-UxOptionalProperty `
        -InputObject $static -Name 'summary' -Default 'Deterministic result summary is unavailable.')
    $staticFindings = @(Get-UxOptionalProperty `
        -InputObject $static -Name 'findings' -Default @())
    $verdict = Get-UxCaptureVerdict `
        -StaticVerdict $staticVerdict `
        -BlockedChecks @($blocked)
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
            status = 'NOT RUN in CI - requires authorized reviewer session'
            model = 'mai-code-2.1'
        }
        captures = @($captures)
        blockedChecks = @($blocked)
        capturedDimensions = @(Get-CapturedDimensions -Captures @($captures))
        unverifiedDimensions = @(Get-UnverifiedDimensions -Captures @($captures))
    }
    $markdown = @(
        '# UX audit evidence'
        ''
        '## Deterministic UX audit (no AI)'
        ''
        "**Verdict:** $staticVerdict"
        "**Summary:** $staticSummary"
        ''
        ($staticFindings | ForEach-Object {
            "- **$($_.rule)** - ``$($_.file):$($_.line)``: $($_.message)"
        })
        ''
        '## Live capture'
        ''
        ($captures | ForEach-Object {
            "- **$($_.theme)/$($_.dimension):** $($_.status)$(
                if ($_.detail) { " - $($_.detail)" } else { '' }
            )"
        })
        ''
        '## UX / Designer Reviewer (MAI Code 2.1)'
        ''
        'NOT RUN in CI - requires an authorized reviewer session and an explicitly disposable Windows 11 target.'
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
        "**Deterministic:** $staticVerdict ($staticSummary)"
        "**Reviewer:** NOT RUN in CI - requires authorized reviewer session"
        "**Blocked checks:** $($blocked.Count)"
        ''
        (($blocked | ForEach-Object { "- $_" }) -join "`n")
    ) -join "`n"
    if ($env:GITHUB_STEP_SUMMARY) { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $summary -Encoding utf8 }
    Exit-UxCaptureVerdict -Verdict $verdict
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
            status = 'NOT RUN in CI - requires authorized reviewer session'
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
    try { Invoke-WinApp @('ui', 'yield') | Out-Null } catch {
        $null = $_.Exception
    }
    if ($env:GITHUB_ACTIONS -eq 'true' -and $null -ne $previousAppsUseLightTheme) {
        Set-ItemProperty -Path $personalizeKey -Name AppsUseLightTheme -Type DWord -Value $previousAppsUseLightTheme
        Set-ItemProperty -Path $personalizeKey -Name SystemUsesLightTheme -Type DWord -Value $previousAppsUseLightTheme
    }
    $env:WINAPP_UI_WORKFLOW_ID = $previousWorkflowId
}
