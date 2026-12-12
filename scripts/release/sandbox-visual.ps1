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
        public static extern bool AllowSetForegroundWindow(int processId);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        public static extern IntPtr SetFocus(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern bool AttachThreadInput(
            uint attach,
            uint attachTo,
            bool attachState);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hwnd, int command);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern void keybd_event(
            byte virtualKey,
            byte scanCode,
            uint flags,
            UIntPtr extraInfo);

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
        [System.Windows.Automation.AutomationElement]$Window,

        [Parameter(Mandatory)]
        [int]$ProcessId,

        [Parameter(Mandatory)]
        [string]$EvidencePath,

        [Parameter(Mandatory)]
        [string]$Theme,

        [Parameter(Mandatory)]
        [string]$Dimensions,

        [switch]$CaptureFocusScreenshots
    )

    $handle = [IntPtr]$Window.Current.NativeWindowHandle
    [void][MediaMatch.SandboxVisualNativeMethods]::ShowWindow($handle, 9)
    [void][MediaMatch.SandboxVisualNativeMethods]::AllowSetForegroundWindow($ProcessId)
    $shell = New-Object -ComObject WScript.Shell
    if (-not $shell.AppActivate($ProcessId)) {
        throw "Could not activate MediaMatch PID $ProcessId for keyboard traversal."
    }
    $targetProcessId = [uint32]0
    $targetThreadId = [MediaMatch.SandboxVisualNativeMethods]::GetWindowThreadProcessId(
        $handle, [ref]$targetProcessId)
    $currentThreadId = [MediaMatch.SandboxVisualNativeMethods]::GetCurrentThreadId()
    $attached = $targetThreadId -ne $currentThreadId -and
        [MediaMatch.SandboxVisualNativeMethods]::AttachThreadInput(
            $currentThreadId, $targetThreadId, $true)
    try {
        if (-not [MediaMatch.SandboxVisualNativeMethods]::SetForegroundWindow($handle)) {
            throw 'SetForegroundWindow failed while activating MediaMatch for keyboard traversal.'
        }
        [void][MediaMatch.SandboxVisualNativeMethods]::SetFocus($handle)
    }
    finally {
        if ($attached) {
            [void][MediaMatch.SandboxVisualNativeMethods]::AttachThreadInput(
                $currentThreadId, $targetThreadId, $false)
        }
    }
    Start-Sleep -Milliseconds 300

    $items = [Collections.Generic.List[object]]::new()
    $firstRuntimeId = $null
    $focusScreenshots = [Collections.Generic.List[object]]::new()
    $focusLeftProcessId = $null
    $requiredFocusIds = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($requiredFocusId in @('AddFilesButton', 'RenameActionSelector')) {
        [void]$requiredFocusIds.Add($requiredFocusId)
    }
    $capturedFocusIds = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)

    for ($position = 0; $position -lt 128; $position++) {
        $inputAttached = $targetThreadId -ne $currentThreadId -and
            [MediaMatch.SandboxVisualNativeMethods]::AttachThreadInput(
                $currentThreadId, $targetThreadId, $true)
        try {
            [MediaMatch.SandboxVisualNativeMethods]::keybd_event(0x09, 0, 0, [UIntPtr]::Zero)
            [MediaMatch.SandboxVisualNativeMethods]::keybd_event(0x09, 0, 0x0002, [UIntPtr]::Zero)
            Start-Sleep -Milliseconds 180
            $element = [System.Windows.Automation.AutomationElement]::FocusedElement
        }
        finally {
            if ($inputAttached) {
                [void][MediaMatch.SandboxVisualNativeMethods]::AttachThreadInput(
                    $currentThreadId, $targetThreadId, $false)
            }
        }
        if ($null -eq $element) {
            throw "Keyboard Tab position $position did not expose a focused UI Automation element."
        }
        if ($element.Current.ProcessId -ne $ProcessId) {
            $focusLeftProcessId = [int]$element.Current.ProcessId
        }

        $runtimeId = [string]::Join(':', $element.GetRuntimeId())
        if ($position -eq 0) {
            $firstRuntimeId = $runtimeId
        }
        elseif ($runtimeId -eq $firstRuntimeId) {
            $position--
            break
        }

        $focusMetadata = if ($null -eq $focusLeftProcessId) {
            Resolve-KeyboardFocusMetadata -Element $element -Window $Window
        }
        else {
            [PSCustomObject]@{
                AutomationId = [string]$element.Current.AutomationId
                Name = [string]$element.Current.Name
                HelpText = [string]$element.Current.HelpText
                IsEnabled = [bool]$element.Current.IsEnabled
                ControlType = [string]$element.Current.ControlType.ProgrammaticName
            }
        }
        $automationId = $focusMetadata.AutomationId
        $name = $focusMetadata.Name
        $helpText = $focusMetadata.HelpText
        $items.Add([PSCustomObject]@{
            position = $position
            automationId = $automationId
            name = $name
            helpText = $helpText
            isEnabled = [bool]$focusMetadata.IsEnabled
            controlType = [string]$focusMetadata.ControlType
            runtimeId = $runtimeId
        })
        if ($null -ne $focusLeftProcessId) {
            break
        }

        if ($CaptureFocusScreenshots -and $position -gt 0 -and
            $requiredFocusIds.Contains($automationId) -and
            $capturedFocusIds.Add($automationId)) {
            $slug = $automationId.Replace('Button', '-button').Replace('Selector', '-selector').ToLowerInvariant()
            $screenshotName = '{0}-{1}-focus-{2}.png' -f $Theme, $Dimensions, $slug
            $rectangle = Get-WindowRectangle -Window $Window
            Save-WindowScreenshot -Rectangle $rectangle -Path (Join-Path $EvidencePath $screenshotName) `
                -Width ($rectangle.Right - $rectangle.Left) `
                -Height ($rectangle.Bottom - $rectangle.Top)
            $focusScreenshots.Add([PSCustomObject]@{
                automationId = $automationId
                screenshot = $screenshotName
                position = $position
            })
        }
    }

    if ($items.Count -eq 128) {
        throw 'Keyboard Tab traversal did not return to its first focus stop within 128 tabs.'
    }
    $focusCaptureError = $null
    if ($capturedFocusIds.Count -ne $requiredFocusIds.Count) {
        $missing = @($requiredFocusIds | Where-Object { -not $capturedFocusIds.Contains($_) })
        $observedIds = @($items | Where-Object { -not [string]::IsNullOrWhiteSpace($_.automationId) } |
            ForEach-Object { $_.automationId })
        $observedNames = @($items | Where-Object { -not [string]::IsNullOrWhiteSpace($_.name) } |
            ForEach-Object { $_.name })
        $focusCaptureError = "Keyboard traversal did not reach required focus target(s): $($missing -join ', '). " +
            "Observed AutomationIds: $($observedIds -join ', '). " +
            "Observed Names: $($observedNames -join ', ')."
    }
    if ($null -ne $focusLeftProcessId) {
        $focusCaptureError = "Keyboard focus left MediaMatch at PID $focusLeftProcessId. $focusCaptureError"
    }

    return [PSCustomObject]@{
        items = $items.ToArray()
        availableFocusableControls = @(Get-UiaFocusableOrder -Window $Window)
        focusScreenshots = $focusScreenshots.ToArray()
        captureMethod = 'actual keyboard Tab traversal via UI Automation FocusedElement'
        focusCaptureSucceeded = $capturedFocusIds.Count -eq $requiredFocusIds.Count
        focusCaptureError = $focusCaptureError
    }
}

function Get-UiaFocusableOrder {
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Window
    )

    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::IsKeyboardFocusableProperty,
        $true)
    $elements = $Window.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)
    $items = [Collections.Generic.List[object]]::new()
    for ($index = 0; $index -lt $elements.Count; $index++) {
        $element = $elements[$index]
        $metadata = Resolve-KeyboardFocusMetadata -Element $element -Window $Window
        $items.Add([PSCustomObject]@{
            position = $index
            automationId = $metadata.AutomationId
            name = $metadata.Name
            helpText = $metadata.HelpText
            isEnabled = [bool]$metadata.IsEnabled
            controlType = $metadata.ControlType
        })
    }
    return $items.ToArray()
}

function Resolve-KeyboardFocusMetadata {
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Element,

        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Window
    )

    $current = $Element
    $ancestorWithAutomationId = $null
    for ($depth = 0; $depth -lt 24; $depth++) {
        if ($null -eq $current) {
            break
        }
        if ($null -eq $ancestorWithAutomationId -and
            -not [string]::IsNullOrWhiteSpace([string]$current.Current.AutomationId)) {
            $ancestorWithAutomationId = $current
            break
        }
        if ($current.Equals($Window)) {
            break
        }
        $current = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($current)
    }

    $metadataElement = if ($null -ne $ancestorWithAutomationId) {
        $ancestorWithAutomationId
    }
    else {
        $Element
    }

    return [PSCustomObject]@{
        AutomationId = [string]$metadataElement.Current.AutomationId
        Name = if (-not [string]::IsNullOrWhiteSpace([string]$metadataElement.Current.Name)) {
            [string]$metadataElement.Current.Name
        }
        else {
            [string]$Element.Current.Name
        }
        HelpText = if (-not [string]::IsNullOrWhiteSpace([string]$metadataElement.Current.HelpText)) {
            [string]$metadataElement.Current.HelpText
        }
        else {
            [string]$Element.Current.HelpText
        }
        IsEnabled = [bool]$metadataElement.Current.IsEnabled
        ControlType = [string]$Element.Current.ControlType.ProgrammaticName
    }
}

function Find-ByAutomationId {
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Root,

        [Parameter(Mandatory)]
        [string]$AutomationId
    )

    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
        $AutomationId)
    return $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Find-ByAutomationName {
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Root,

        [Parameter(Mandatory)]
        [string]$Name
    )

    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty,
        $Name)
    return $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Get-EmptyStateReview {
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Window
    )

    $ids = @('MatchPreviewButton', 'RenameApplyButton', 'WorkflowGuidanceBar')
    $names = @{
        MatchPreviewButton = @('Match and preview files', 'Match')
        RenameApplyButton = @('Apply reviewed rename preview', 'Apply')
        WorkflowGuidanceBar = @('Step 1 of 4: Add files')
    }
    $elements = [ordered]@{}
    foreach ($automationId in $ids) {
        $element = Find-ByAutomationId -Root $Window -AutomationId $automationId
        if ($null -eq $element -and $names.ContainsKey($automationId)) {
            foreach ($candidateName in $names[$automationId]) {
                $element = Find-ByAutomationName -Root $Window -Name $candidateName
                if ($null -ne $element) {
                    break
                }
            }
        }
        if ($null -eq $element) {
            throw "Empty-state review could not find AutomationId '$automationId'."
        }

        $elements[$automationId] = [PSCustomObject]@{
            automationId = $automationId
            name = [string]$element.Current.Name
            helpText = [string]$element.Current.HelpText
            isEnabled = [bool]$element.Current.IsEnabled
        }
    }

    $guidanceElement = Find-ByAutomationId -Root $Window -AutomationId 'WorkflowGuidanceBar'
    $textCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $guidanceText = @($guidanceElement.FindAll(
        [System.Windows.Automation.TreeScope]::Subtree,
        $textCondition) | ForEach-Object { [string]$_.Current.Name } |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) })

    if ($guidanceText.Count -eq 0) {
        throw 'WorkflowGuidanceBar did not expose visible guidance text through UI Automation.'
    }

    return [PSCustomObject]@{
        match = $elements.MatchPreviewButton
        apply = $elements.RenameApplyButton
        workflowGuidance = $elements.WorkflowGuidanceBar
        visibleWorkflowGuidanceText = $guidanceText
    }
}

function Get-WindowRectangle {
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Window
    )

    $rectangle = [MediaMatch.SandboxVisualNativeMethods+RECT]::new()
    if (-not [MediaMatch.SandboxVisualNativeMethods]::GetWindowRect(
        [IntPtr]$Window.Current.NativeWindowHandle, [ref]$rectangle)) {
        throw 'GetWindowRect failed for MediaMatch.'
    }
    return $rectangle
}

function Set-WindowNormal {
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Window
    )

    $windowPattern = [System.Windows.Automation.WindowPattern]$Window.GetCurrentPattern(
        [System.Windows.Automation.WindowPattern]::Pattern)
    $windowPattern.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Normal)
    Start-Sleep -Milliseconds 500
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
    $focusRingCaptureCount = 0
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
            $startInfo.UseShellExecute = $true
            $process = [Diagnostics.Process]::Start($startInfo)
            if ($null -eq $process) {
                throw "Process.Start returned no process for theme '$($theme.Name)'."
            }

            $window = Wait-ForMainWindow -Process $process `
                -Deadline ([DateTimeOffset]::UtcNow.AddSeconds($Timeout))
            Start-Sleep -Milliseconds 2500

            $themeEmptyState = $null
            foreach ($size in $sizes) {
                $dimensions = '{0}x{1}' -f $size.Width, $size.Height
                $screenshotName = '{0}-{1}.png' -f $theme.Name, $dimensions
                $tabOrderName = '{0}-{1}-tab-order.json' -f $theme.Name, $dimensions
                $screenshotPath = Join-Path $EvidencePath $screenshotName
                $tabOrderPath = Join-Path $EvidencePath $tabOrderName

                $rectangle = Set-WindowSize -Window $window -Width $size.Width -Height $size.Height
                $keyboardCapture = Get-KeyboardTabOrder -Window $window -ProcessId $process.Id `
                    -EvidencePath $EvidencePath -Theme $theme.Name -Dimensions $dimensions `
                    -CaptureFocusScreenshots:($dimensions -eq '1366x768')
                if ($dimensions -eq '1366x768') {
                    $themeEmptyState = Get-EmptyStateReview -Window $window
                }
                elseif ($null -eq $themeEmptyState) {
                    throw 'The 1366x768 empty-state review did not run before the narrow capture.'
                }
                $emptyState = $themeEmptyState
                [void][MediaMatch.SandboxVisualNativeMethods]::SetForegroundWindow(
                    [IntPtr]$window.Current.NativeWindowHandle)
                Start-Sleep -Milliseconds 300
                Save-WindowScreenshot -Rectangle $rectangle -Path $screenshotPath `
                    -Width $size.Width -Height $size.Height
                Write-JsonFile -Value ([PSCustomObject]@{
                    theme = $theme.Name
                    width = $size.Width
                    height = $size.Height
                    captureMethod = $keyboardCapture.captureMethod
                    items = $keyboardCapture.items
                    availableFocusableControls = $keyboardCapture.availableFocusableControls
                    focusScreenshots = $keyboardCapture.focusScreenshots
                    focusCaptureSucceeded = $keyboardCapture.focusCaptureSucceeded
                    focusCaptureError = $keyboardCapture.focusCaptureError
                    emptyState = $emptyState
                    xamlBindingFailures = 'not captured'
                }) -Path $tabOrderPath

                $captureResults.Add([PSCustomObject]@{
                    theme = $theme.Name
                    width = $size.Width
                    height = $size.Height
                    screenshot = $screenshotName
                    tabOrder = $tabOrderName
                })

                foreach ($focusScreenshot in $keyboardCapture.focusScreenshots) {
                    $focusRingCaptureCount++
                    $captureResults.Add([PSCustomObject]@{
                        theme = $theme.Name
                        width = $size.Width
                        height = $size.Height
                        screenshot = $focusScreenshot.screenshot
                        tabOrder = $tabOrderName
                    })
                }
            }

            Set-WindowNormal -Window $window
            if (-not [MediaMatch.SandboxVisualNativeMethods]::MoveWindow(
                [IntPtr]$window.Current.NativeWindowHandle, 0, 0, 1, 1, $true)) {
                throw 'MoveWindow failed while measuring the minimum window size.'
            }
            Start-Sleep -Milliseconds 800
            $minimumRectangle = Get-WindowRectangle -Window $window
            $minimumWidth = $minimumRectangle.Right - $minimumRectangle.Left
            $minimumHeight = $minimumRectangle.Bottom - $minimumRectangle.Top
            $minimumScreenshotName = '{0}-minimum-{1}x{2}.png' -f `
                $theme.Name, $minimumWidth, $minimumHeight
            Save-WindowScreenshot -Rectangle $minimumRectangle `
                -Path (Join-Path $EvidencePath $minimumScreenshotName) `
                -Width $minimumWidth -Height $minimumHeight
            $captureResults.Add([PSCustomObject]@{
                theme = $theme.Name
                width = $minimumWidth
                height = $minimumHeight
                state = 'minimum'
                screenshot = $minimumScreenshotName
                tabOrder = $null
            })

            $windowPattern = [System.Windows.Automation.WindowPattern]$window.GetCurrentPattern(
                [System.Windows.Automation.WindowPattern]::Pattern)
            $windowPattern.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Maximized)
            Start-Sleep -Milliseconds 800
            $maximizedRectangle = Get-WindowRectangle -Window $window
            $maximizedWidth = $maximizedRectangle.Right - $maximizedRectangle.Left
            $maximizedHeight = $maximizedRectangle.Bottom - $maximizedRectangle.Top
            $maximizedScreenshotName = '{0}-maximized-{1}x{2}.png' -f `
                $theme.Name, $maximizedWidth, $maximizedHeight
            Save-WindowScreenshot -Rectangle $maximizedRectangle `
                -Path (Join-Path $EvidencePath $maximizedScreenshotName) `
                -Width $maximizedWidth -Height $maximizedHeight
            $captureResults.Add([PSCustomObject]@{
                theme = $theme.Name
                width = $maximizedWidth
                height = $maximizedHeight
                state = 'maximized'
                screenshot = $maximizedScreenshotName
                tabOrder = $null
            })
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
        keyboardFocusRingCaptureSucceeded = $focusRingCaptureCount -eq 6
        xamlBindingFailures = 'not captured'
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
                tabOrderPath = if ([string]::IsNullOrWhiteSpace([string]$capture.tabOrder)) {
                    $null
                }
                else {
                    Join-Path $EvidencePath $capture.tabOrder
                }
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
