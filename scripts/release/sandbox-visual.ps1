[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PayloadDirectory,

    [Parameter(Mandatory)]
    [string]$OutputDirectory,

    [ValidateRange(60, 3600)]
    [int]$TimeoutSeconds = 900,

    [switch]$GuestMode
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Test-WindowsSandbox {
    return [string]::Equals(
        $env:USERNAME,
        'WDAGUtilityAccount',
        [StringComparison]::OrdinalIgnoreCase)
}

function Add-VisualNativeMethods {
    if ('MediaMatch.SandboxVisualNativeMethods' -as [type]) {
        return
    }

    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace MediaMatch
{
    public static class SandboxVisualNativeMethods
    {
        public const int SWP_SHOWWINDOW = 0x0040;
        public const uint SPI_GETHIGHCONTRAST = 0x0042;
        public const uint SPI_SETHIGHCONTRAST = 0x0043;
        public const uint SPIF_UPDATEINIFILE = 0x0001;
        public const uint SPIF_SENDCHANGE = 0x0002;
        public const uint HCF_HIGHCONTRASTON = 0x00000001;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct HIGHCONTRAST
        {
            public uint cbSize;
            public uint dwFlags;
            public IntPtr lpszDefaultScheme;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hwnd, out RECT rectangle);

        [DllImport("user32.dll")]
        public static extern bool MoveWindow(
            IntPtr hwnd,
            int x,
            int y,
            int width,
            int height,
            bool repaint);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hwnd, int command);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SystemParametersInfo(
            uint action,
            uint parameter,
            ref HIGHCONTRAST structure,
            uint initialization);
    }
}
'@
}

Add-VisualNativeMethods

function Set-GuestHighContrast {
    param(
        [Parameter(Mandatory)]
        [bool]$Enabled
    )

    $settings = [MediaMatch.SandboxVisualNativeMethods+HIGHCONTRAST]::new()
    $settings.cbSize = [Runtime.InteropServices.Marshal]::SizeOf($settings)
    $scheme = [IntPtr]::Zero

    try {
        if ($Enabled) {
            $scheme = [Runtime.InteropServices.Marshal]::StringToCoTaskMemUni(
                (Join-Path $env:WINDIR 'Resources\Ease of Access Themes\hcblack.theme'))
            $settings.dwFlags = [MediaMatch.SandboxVisualNativeMethods]::HCF_HIGHCONTRASTON
            $settings.lpszDefaultScheme = $scheme
        }

        $changed = [MediaMatch.SandboxVisualNativeMethods]::SystemParametersInfo(
            [MediaMatch.SandboxVisualNativeMethods]::SPI_SETHIGHCONTRAST,
            0,
            [ref]$settings,
            [MediaMatch.SandboxVisualNativeMethods]::SPIF_UPDATEINIFILE -bor
                [MediaMatch.SandboxVisualNativeMethods]::SPIF_SENDCHANGE)
        if (-not $changed) {
            throw "SystemParametersInfo failed to set High Contrast to $Enabled."
        }
    }
    finally {
        if ($scheme -ne [IntPtr]::Zero) {
            [Runtime.InteropServices.Marshal]::FreeCoTaskMem($scheme)
        }
    }

    Start-Sleep -Milliseconds 1500
    $actual = Get-GuestHighContrast
    if ($actual -ne $Enabled) {
        throw "High Contrast state is $actual after requesting $Enabled."
    }
}

function Get-GuestHighContrast {
    $settings = [MediaMatch.SandboxVisualNativeMethods+HIGHCONTRAST]::new()
    $settings.cbSize = [Runtime.InteropServices.Marshal]::SizeOf($settings)
    if (-not [MediaMatch.SandboxVisualNativeMethods]::SystemParametersInfo(
        [MediaMatch.SandboxVisualNativeMethods]::SPI_GETHIGHCONTRAST,
        0,
        [ref]$settings,
        0)) {
        throw 'SystemParametersInfo failed to query High Contrast state.'
    }

    return 0 -ne (
        $settings.dwFlags -band [MediaMatch.SandboxVisualNativeMethods]::HCF_HIGHCONTRASTON)
}

function Write-JsonFile {
    param(
        [Parameter(Mandatory)]
        [object]$Value,

        [Parameter(Mandatory)]
        [string]$Path
    )

    $Value | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $Path -Encoding UTF8
}

function Wait-ForMainWindow {
    param(
        [Parameter(Mandatory)]
        [Diagnostics.Process]$Process,

        [Parameter(Mandatory)]
        [DateTimeOffset]$Deadline
    )

    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty,
        $Process.Id)

    while ([DateTimeOffset]::UtcNow -lt $Deadline) {
        if ($Process.HasExited) {
            throw "MediaMatch exited with code $($Process.ExitCode) before its main window appeared."
        }

        $candidates = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
            [System.Windows.Automation.TreeScope]::Children,
            $condition)
        foreach ($candidate in $candidates) {
            if ($candidate.Current.IsControlElement -and
                [string]::Equals(
                    [string]$candidate.Current.Name,
                    'Media Match',
                    [StringComparison]::Ordinal)) {
                return $candidate
            }
        }

        Start-Sleep -Milliseconds 250
    }

    throw "Timed out waiting for the MediaMatch main window owned by PID $($Process.Id)."
}

function Set-WindowSize {
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Window,

        [Parameter(Mandatory)]
        [int]$Width,

        [Parameter(Mandatory)]
        [int]$Height
    )

    $handle = [IntPtr]$Window.Current.NativeWindowHandle
    if ($handle -eq [IntPtr]::Zero) {
        throw 'The MediaMatch main window did not expose a native window handle.'
    }

    if ($Width -gt [System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Width -or
        $Height -gt [System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Height) {
        throw "Requested window size ${Width}x${Height} exceeds the guest display bounds and will not be substituted."
    }

    if (-not [MediaMatch.SandboxVisualNativeMethods]::MoveWindow(
        $handle, 0, 0, $Width, $Height, $true)) {
        throw "MoveWindow failed for ${Width}x${Height}."
    }
    [void][MediaMatch.SandboxVisualNativeMethods]::ShowWindow($handle, 9)
    [void][MediaMatch.SandboxVisualNativeMethods]::SetForegroundWindow($handle)
    Start-Sleep -Milliseconds 1000

    $rectangle = [MediaMatch.SandboxVisualNativeMethods+RECT]::new()
    if (-not [MediaMatch.SandboxVisualNativeMethods]::GetWindowRect(
        $handle, [ref]$rectangle)) {
        throw 'GetWindowRect failed after resizing the MediaMatch main window.'
    }

    $actualWidth = $rectangle.Right - $rectangle.Left
    $actualHeight = $rectangle.Bottom - $rectangle.Top
    if ($actualWidth -ne $Width -or $actualHeight -ne $Height) {
        throw "Requested window size ${Width}x${Height}, but Windows produced ${actualWidth}x${actualHeight}."
    }

    return $rectangle
}

function Save-WindowScreenshot {
    param(
        [Parameter(Mandatory)]
        [MediaMatch.SandboxVisualNativeMethods+RECT]$Rectangle,

        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [int]$Width,

        [Parameter(Mandatory)]
        [int]$Height
    )

    $bitmap = [Drawing.Bitmap]::new($Width, $Height)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen(
            $Rectangle.Left,
            $Rectangle.Top,
            0,
            0,
            [Drawing.Size]::new($Width, $Height),
            [Drawing.CopyPixelOperation]::SourceCopy)
        $bitmap.Save($Path, [Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

function Get-KeyboardTabOrder {
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Window
    )

    $focusableCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::IsKeyboardFocusableProperty,
        $true)
    $focusableElements = $Window.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        $focusableCondition)
    if ($focusableElements.Count -eq 0) {
        throw 'The MediaMatch window did not expose a keyboard-focusable descendant.'
    }

    $items = [Collections.Generic.List[object]]::new()
    for ($index = 0; $index -lt $focusableElements.Count; $index++) {
        $element = $focusableElements[$index]
        $items.Add([PSCustomObject]@{
            position = $index
            automationId = [string]$element.Current.AutomationId
            name = [string]$element.Current.Name
            controlType = [string]$element.Current.ControlType.ProgrammaticName
        })
    }

    return $items.ToArray()
}

function Stop-VisualProcess {
    param([Diagnostics.Process]$Process)

    if ($null -eq $Process -or $Process.HasExited) {
        return
    }

    try {
        $Process.CloseMainWindow() | Out-Null
        [void]$Process.WaitForExit(5000)
    }
    catch {
        # The process is owned by this disposable run and is stopped below on close failure.
    }

    if (-not $Process.HasExited) {
        $Process.Kill()
        $Process.WaitForExit()
    }
}

function Invoke-GuestVisualCapture {
    param(
        [Parameter(Mandatory)]
        [string]$PayloadPath,

        [Parameter(Mandatory)]
        [string]$EvidencePath,

        [Parameter(Mandatory)]
        [int]$Timeout
    )

    if (-not (Test-WindowsSandbox)) {
        throw 'GuestMode is available only inside Windows Sandbox. Host execution is refused.'
    }

    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    Add-Type -AssemblyName System.Drawing
    Add-Type -AssemblyName System.Windows.Forms
    Add-VisualNativeMethods
    [void][MediaMatch.SandboxVisualNativeMethods]::SetProcessDPIAware()

    $executablePath = Join-Path $PayloadPath 'MediaMatch.App.exe'
    if (-not (Test-Path -LiteralPath $executablePath -PathType Leaf)) {
        throw "Published payload is missing the expected entry point: $executablePath"
    }

    $settingsDirectory = Join-Path $env:LOCALAPPDATA 'MediaMatch'
    New-Item -ItemType Directory -Path $settingsDirectory -Force | Out-Null
    $captureResults = [Collections.Generic.List[object]]::new()
    $highContrastWorked = $false
    $themes = @(
        [PSCustomObject]@{ Name = 'light'; ThemeMode = 1; HighContrast = $false },
        [PSCustomObject]@{ Name = 'dark'; ThemeMode = 2; HighContrast = $false },
        [PSCustomObject]@{ Name = 'high-contrast'; ThemeMode = 0; HighContrast = $true }
    )
    $sizes = @(
        [PSCustomObject]@{ Width = 1366; Height = 768 },
        [PSCustomObject]@{ Width = 800; Height = 700 }
    )

    foreach ($theme in $themes) {
        Set-GuestHighContrast -Enabled $theme.HighContrast
        if ($theme.HighContrast) {
            $highContrastWorked = $true
        }

        @{ themeMode = $theme.ThemeMode; fontScale = 1 } |
            ConvertTo-Json |
            Set-Content -LiteralPath (Join-Path $settingsDirectory 'settings.json') -Encoding UTF8

        $process = $null
        try {
            $startInfo = [Diagnostics.ProcessStartInfo]::new()
            $startInfo.FileName = $executablePath
            $startInfo.WorkingDirectory = $PayloadPath
            $startInfo.UseShellExecute = $false
            $process = [Diagnostics.Process]::Start($startInfo)
            if ($null -eq $process) {
                throw "Process.Start returned no process for theme '$($theme.Name)'."
            }

            $window = Wait-ForMainWindow -Process $process `
                -Deadline ([DateTimeOffset]::UtcNow.AddSeconds($Timeout))
            Start-Sleep -Milliseconds 1500

            foreach ($size in $sizes) {
                $dimensions = '{0}x{1}' -f $size.Width, $size.Height
                $screenshotName = '{0}-{1}.png' -f $theme.Name, $dimensions
                $tabOrderName = '{0}-{1}-tab-order.json' -f $theme.Name, $dimensions
                $screenshotPath = Join-Path $EvidencePath $screenshotName
                $tabOrderPath = Join-Path $EvidencePath $tabOrderName

                $rectangle = Set-WindowSize -Window $window -Width $size.Width -Height $size.Height
                $tabOrder = Get-KeyboardTabOrder -Window $window
                [void][MediaMatch.SandboxVisualNativeMethods]::SetForegroundWindow(
                    [IntPtr]$window.Current.NativeWindowHandle)
                Start-Sleep -Milliseconds 300
                Save-WindowScreenshot -Rectangle $rectangle -Path $screenshotPath `
                    -Width $size.Width -Height $size.Height
                Write-JsonFile -Value ([PSCustomObject]@{
                    theme = $theme.Name
                    width = $size.Width
                    height = $size.Height
                    captureMethod = 'UI Automation control-view keyboard-focusable sequence'
                    items = $tabOrder
                }) -Path $tabOrderPath

                $captureResults.Add([PSCustomObject]@{
                    theme = $theme.Name
                    width = $size.Width
                    height = $size.Height
                    screenshot = $screenshotName
                    tabOrder = $tabOrderName
                })
            }
        }
        finally {
            Stop-VisualProcess -Process $process
            if ($null -ne $process) {
                $process.Dispose()
            }
        }
    }

    Write-JsonFile -Value ([PSCustomObject]@{
        success = $true
        sandbox = $true
        highContrastWorked = $highContrastWorked
        captures = $captureResults.ToArray()
    }) -Path (Join-Path $EvidencePath 'completion.json')
}

function Invoke-HostVisualCapture {
    param(
        [Parameter(Mandatory)]
        [string]$PayloadPath,

        [Parameter(Mandatory)]
        [string]$EvidencePath,

        [Parameter(Mandatory)]
        [int]$Timeout
    )

    if (Test-WindowsSandbox) {
        throw 'Host mode cannot run inside Windows Sandbox. Omit -GuestMode only on the host.'
    }

    if (-not (Test-Path -LiteralPath $PayloadPath -PathType Container)) {
        throw "Payload directory not found: $PayloadPath"
    }
    $PayloadPath = (Resolve-Path -LiteralPath $PayloadPath).Path
    if (-not (Test-Path -LiteralPath (Join-Path $PayloadPath 'MediaMatch.App.exe') -PathType Leaf)) {
        throw "Payload directory does not contain MediaMatch.App.exe: $PayloadPath"
    }

    New-Item -ItemType Directory -Path $EvidencePath -Force | Out-Null
    $EvidencePath = (Resolve-Path -LiteralPath $EvidencePath).Path
    $existingEvidence = @(Get-ChildItem -LiteralPath $EvidencePath -Force)
    if ($existingEvidence.Count -ne 0) {
        throw "Output directory must be empty; refusing to overwrite evidence: $EvidencePath"
    }

    $sandboxProcesses = @(Get-Process `
        -Name WindowsSandbox, WindowsSandboxRemoteSession, WindowsSandboxServer `
        -ErrorAction SilentlyContinue)
    if ($sandboxProcesses.Count -ne 0) {
        throw 'A Windows Sandbox guest is already running. This harness starts only its own disposable guest.'
    }

    $sandboxExecutable = Join-Path $env:WINDIR 'System32\WindowsSandbox.exe'
    if (-not (Test-Path -LiteralPath $sandboxExecutable -PathType Leaf)) {
        throw "Windows Sandbox is unavailable at $sandboxExecutable."
    }

    $templatePath = Join-Path $PSScriptRoot 'sandbox-visual.wsb.template'
    if (-not (Test-Path -LiteralPath $templatePath -PathType Leaf)) {
        throw "Windows Sandbox template not found: $templatePath"
    }

    $escapeXml = { param($Value) [Security.SecurityElement]::Escape([string]$Value) }
    $configuration = Get-Content -LiteralPath $templatePath -Raw
    $configuration = $configuration.Replace('{{SCRIPTS_DIRECTORY}}', (& $escapeXml $PSScriptRoot))
    $configuration = $configuration.Replace('{{PAYLOAD_DIRECTORY}}', (& $escapeXml $PayloadPath))
    $configuration = $configuration.Replace('{{OUTPUT_DIRECTORY}}', (& $escapeXml $EvidencePath))
    $configurationPath = Join-Path $env:TEMP (
        'mediamatch-sandbox-visual-{0}.wsb' -f [Guid]::NewGuid().ToString('N'))
    $configuration | Set-Content -LiteralPath $configurationPath -Encoding UTF8

    $sandboxProcess = $null
    try {
        $sandboxProcess = Start-Process -FilePath $configurationPath -PassThru
        $deadline = [DateTimeOffset]::UtcNow.AddSeconds($Timeout)
        $completionPath = Join-Path $EvidencePath 'completion.json'
        $failurePath = Join-Path $EvidencePath 'failure.json'
        $guestStarted = $false
        $startupDeadline = [DateTimeOffset]::UtcNow.AddSeconds(60)

        while (-not (Test-Path -LiteralPath $completionPath) -and
            -not (Test-Path -LiteralPath $failurePath) -and
            [DateTimeOffset]::UtcNow -lt $deadline) {
            $activeGuestProcesses = @(Get-Process `
                -Name WindowsSandboxRemoteSession, WindowsSandboxServer, WindowsSandbox `
                -ErrorAction SilentlyContinue)
            if ($activeGuestProcesses.Count -gt 0) {
                $guestStarted = $true
            }
            elseif ($guestStarted -or [DateTimeOffset]::UtcNow -ge $startupDeadline) {
                throw 'Windows Sandbox exited before writing completion evidence.'
            }
            Start-Sleep -Milliseconds 500
        }

        if (Test-Path -LiteralPath $failurePath) {
            $failure = Get-Content -LiteralPath $failurePath -Raw | ConvertFrom-Json
            throw "Sandbox visual capture failed: $($failure.error)"
        }
        if (-not (Test-Path -LiteralPath $completionPath)) {
            throw "Timed out after $Timeout seconds waiting for Windows Sandbox visual evidence."
        }

        $result = Get-Content -LiteralPath $completionPath -Raw | ConvertFrom-Json
        if (-not $result.success) {
            throw 'Sandbox visual capture wrote an unsuccessful completion record.'
        }

        $captures = foreach ($capture in $result.captures) {
            [PSCustomObject]@{
                theme = $capture.theme
                width = $capture.width
                height = $capture.height
                screenshotPath = Join-Path $EvidencePath $capture.screenshot
                tabOrderPath = Join-Path $EvidencePath $capture.tabOrder
            }
        }

        [PSCustomObject]@{
            success = $true
            sandbox = $true
            outputDirectory = $EvidencePath
            highContrastWorked = [bool]$result.highContrastWorked
            captures = @($captures)
        } | ConvertTo-Json -Depth 8
    }
    finally {
        $ownedSandboxProcesses = @(Get-Process `
            -Name WindowsSandbox, WindowsSandboxRemoteSession, WindowsSandboxServer `
            -ErrorAction SilentlyContinue)
        foreach ($ownedSandboxProcess in $ownedSandboxProcesses) {
            try {
                Stop-Process -Id $ownedSandboxProcess.Id -Force -ErrorAction Stop
            }
            catch {
                # The guest may have completed its own shutdown between enumeration and stop.
            }
        }
        if ($null -ne $sandboxProcess) {
            $sandboxProcess.Refresh()
            if (-not $sandboxProcess.HasExited) {
                Stop-Process -Id $sandboxProcess.Id -Force
                $sandboxProcess.WaitForExit(15000) | Out-Null
            }
            $sandboxProcess.Dispose()
        }
        Remove-Item -LiteralPath $configurationPath -Force -ErrorAction SilentlyContinue
    }
}

if ($GuestMode) {
    try {
        Invoke-GuestVisualCapture -PayloadPath $PayloadDirectory `
            -EvidencePath $OutputDirectory -Timeout $TimeoutSeconds
    }
    catch {
        try {
            New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
            Write-JsonFile -Value ([PSCustomObject]@{
                success = $false
                sandbox = (Test-WindowsSandbox)
                error = $_.Exception.Message
                stack = $_.ScriptStackTrace
            }) -Path (Join-Path $OutputDirectory 'failure.json')
        }
        catch {
            # There is no safe alternate output target when the mapped output folder is unavailable.
        }
        exit 1
    }
    finally {
        if (Test-WindowsSandbox) {
            try {
                Add-VisualNativeMethods
                Set-GuestHighContrast -Enabled $false
            }
            catch {
                # Guest teardown must continue even if the guest rejects a final theme reset.
            }
            Start-Process -FilePath (Join-Path $env:WINDIR 'System32\shutdown.exe') `
                -ArgumentList @('/s', '/t', '2', '/f') | Out-Null
        }
    }
}
else {
    Invoke-HostVisualCapture -PayloadPath $PayloadDirectory `
        -EvidencePath $OutputDirectory -Timeout $TimeoutSeconds
}
