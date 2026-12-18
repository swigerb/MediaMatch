[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PayloadDirectory,

    [Parameter(Mandatory)]
    [string]$OutputDirectory,

    [ValidateRange(60, 3600)]
    [int]$TimeoutSeconds = 900,

    [ValidateSet('Full', 'MinimumRegression')]
    [string]$CapturePlan = 'Full',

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

function Add-VisualNativeMethod {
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
        public static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern uint GetDpiForSystem();

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        public static extern void mouse_event(
            uint flags,
            uint dataX,
            uint dataY,
            uint data,
            UIntPtr extraInfo);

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

Add-VisualNativeMethod

function Set-GuestHighContrast {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param(
        [Parameter(Mandatory)]
        [bool]$Enabled
    )

    if (-not $PSCmdlet.ShouldProcess(
        'Windows High Contrast',
        "Set the guest theme to $Enabled")) {
        return
    }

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

function Get-WindowScalePercent {
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Window
    )

    $dpi = [MediaMatch.SandboxVisualNativeMethods]::GetDpiForWindow(
        [IntPtr]$Window.Current.NativeWindowHandle)
    if ($dpi -eq 0) {
        $dpi = [MediaMatch.SandboxVisualNativeMethods]::GetDpiForSystem()
    }
    if ($dpi -eq 0) {
        throw 'Windows returned zero DPI while measuring effective pixel scale.'
    }

    return [int][Math]::Round($dpi * 100.0 / 96.0)
}

function Set-WindowSize {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Window,

        [Parameter(Mandatory)]
        [int]$Width,

        [Parameter(Mandatory)]
        [int]$Height
    )

    if (-not $PSCmdlet.ShouldProcess(
        'MediaMatch window',
        "Resize the window to ${Width}x${Height}")) {
        return
    }

    $handle = [IntPtr]$Window.Current.NativeWindowHandle
    if ($handle -eq [IntPtr]::Zero) {
        throw 'The MediaMatch main window did not expose a native window handle.'
    }

    $scalePercent = Get-WindowScalePercent -Window $Window
    $physicalWidth = [int][Math]::Round($Width * $scalePercent / 100.0)
    $physicalHeight = [int][Math]::Round($Height * $scalePercent / 100.0)
    if ($physicalWidth -gt [System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Width -or
        $physicalHeight -gt [System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Height) {
        throw "Requested effective window size ${Width}x${Height} at $scalePercent% " +
            "produces ${physicalWidth}x${physicalHeight}, which exceeds the guest display bounds."
    }

    if (-not [MediaMatch.SandboxVisualNativeMethods]::MoveWindow(
        $handle, 0, 0, $physicalWidth, $physicalHeight, $true)) {
        throw "MoveWindow failed for ${Width}x${Height} effective pixels at $scalePercent%."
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
    if ($actualWidth -ne $physicalWidth -or $actualHeight -ne $physicalHeight) {
        throw "Requested effective window size ${Width}x${Height} at $scalePercent%, but " +
            "Windows produced ${actualWidth}x${actualHeight} physical pixels."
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

        [switch]$CaptureFocusScreenshots,

        [switch]$SkipKeyboardTraversal
    )

    if ($SkipKeyboardTraversal) {
        return [PSCustomObject]@{
            items = @()
            availableFocusableControls = @(Get-UiaFocusableOrder -Window $Window)
            focusScreenshots = @()
            captureMethod = 'UI Automation focusable-control inventory only; one keyboard attempt is reserved for light 1366x768'
            focusPreparation = 'not run'
            focusCaptureSucceeded = $false
            focusCaptureError = 'not attempted; the harness performs one keyboard focus attempt per run'
        }
    }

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

    $clientFocusTarget = Find-ByAutomationId -Root $Window -AutomationId 'WorkflowGuidanceBar'
    if ($null -eq $clientFocusTarget) {
        throw 'Keyboard focus preparation failed: WorkflowGuidanceBar was not available for the client-area click.'
    }
    $clientBounds = $clientFocusTarget.Current.BoundingRectangle
    if ($clientBounds.Width -le 0 -or $clientBounds.Height -le 0) {
        throw 'Keyboard focus preparation failed: WorkflowGuidanceBar had no clickable bounds.'
    }
    $clickX = [int]($clientBounds.X + ($clientBounds.Width / 2))
    $clickY = [int]($clientBounds.Y + ($clientBounds.Height / 2))
    if (-not [MediaMatch.SandboxVisualNativeMethods]::SetCursorPos($clickX, $clickY)) {
        throw 'Keyboard focus preparation failed at SetCursorPos for WorkflowGuidanceBar.'
    }
    [MediaMatch.SandboxVisualNativeMethods]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
    [MediaMatch.SandboxVisualNativeMethods]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 200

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
            Resolve-KeyboardFocusMetadataItem -Element $element -Window $Window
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

        if ($CaptureFocusScreenshots -and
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
        focusPreparation = 'AllowSetForegroundWindow + SetForegroundWindow + one client-area click on WorkflowGuidanceBar'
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
        $metadata = Resolve-KeyboardFocusMetadataItem -Element $element -Window $Window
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

function Resolve-KeyboardFocusMetadataItem {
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

function Wait-ForFilePicker {
    param(
        [Parameter(Mandatory)]
        [DateTimeOffset]$Deadline
    )

    while ([DateTimeOffset]::UtcNow -lt $Deadline) {
        $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
            [System.Windows.Automation.TreeScope]::Children,
            [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($candidate in $windows) {
            $name = [string]$candidate.Current.Name
            if ($candidate.Current.ControlType -eq [System.Windows.Automation.ControlType]::Window -and
                ($name -match '^(Open|Select|Add files)$')) {
                return $candidate
            }
        }
        Start-Sleep -Milliseconds 200
    }

    throw 'File picker did not expose an Open/Select/Add files top-level dialog within 10 seconds.'
}

function Add-DummyFilesOnce {
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Window,

        [Parameter(Mandatory)]
        [string]$EvidencePath,

        [Parameter(Mandatory)]
        [string]$Theme
    )

    $dummyDirectory = Join-Path $env:TEMP 'MediaMatchVisualDummyFiles'
    New-Item -ItemType Directory -Path $dummyDirectory -Force | Out-Null
    $fileNames = @(
        'Show.Name.S01E01.mkv',
        'Show.Name.S01E02.mkv',
        'Show.Name.S01E03.mkv'
    )
    $filePaths = foreach ($fileName in $fileNames) {
        $filePath = Join-Path $dummyDirectory $fileName
        [IO.File]::WriteAllBytes($filePath, [byte[]]@())
        $filePath
    }

    $addFilesButton = Find-ByAutomationId -Root $Window -AutomationId 'AddFilesButton'
    if ($null -eq $addFilesButton) {
        throw 'Dummy-file step failed: AddFilesButton was not found through UI Automation.'
    }
    $invokePattern = $null
    if (-not $addFilesButton.TryGetCurrentPattern(
        [System.Windows.Automation.InvokePatternIdentifiers]::Pattern,
        [ref]$invokePattern)) {
        throw 'Dummy-file step failed: AddFilesButton did not expose InvokePattern.'
    }
    ([System.Windows.Automation.InvokePattern]$invokePattern).Invoke()

    try {
        $dialog = Wait-ForFilePicker -Deadline ([DateTimeOffset]::UtcNow.AddSeconds(10))
    }
    catch {
        throw "Dummy-file step failed while locating the picker: $($_.Exception.Message)"
    }

    $fileNameField = Find-ByAutomationId -Root $dialog -AutomationId '1148'
    if ($null -eq $fileNameField) {
        $fileNameLabelCondition = [System.Windows.Automation.AndCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::NameProperty,
                'File name:'),
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::ComboBox))
        $fileNameCombo = $dialog.FindFirst(
            [System.Windows.Automation.TreeScope]::Descendants,
            $fileNameLabelCondition)
        if ($null -ne $fileNameCombo) {
            $fileNameField = $fileNameCombo.FindFirst(
                [System.Windows.Automation.TreeScope]::Descendants,
                [System.Windows.Automation.PropertyCondition]::new(
                    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                    [System.Windows.Automation.ControlType]::Edit))
        }
    }
    if ($null -eq $fileNameField) {
        throw 'Dummy-file step failed: the file picker did not expose a File name input.'
    }

    $valuePattern = $null
    if (-not $fileNameField.TryGetCurrentPattern(
        [System.Windows.Automation.ValuePatternIdentifiers]::Pattern,
        [ref]$valuePattern)) {
        throw 'Dummy-file step failed: the File name input did not expose ValuePattern.'
    }
    $pickerValue = ($filePaths | ForEach-Object { '"{0}"' -f $_ }) -join ' '
    ([System.Windows.Automation.ValuePattern]$valuePattern).SetValue($pickerValue)

    $openButton = Find-ByAutomationId -Root $dialog -AutomationId '1'
    if ($null -eq $openButton) {
        $openButton = Find-ByAutomationName -Root $dialog -Name 'Open'
    }
    if ($null -eq $openButton) {
        throw 'Dummy-file step failed: the file picker did not expose an Open button.'
    }
    $openInvoke = $null
    if (-not $openButton.TryGetCurrentPattern(
        [System.Windows.Automation.InvokePatternIdentifiers]::Pattern,
        [ref]$openInvoke)) {
        throw 'Dummy-file step failed: the Open button did not expose InvokePattern.'
    }
    ([System.Windows.Automation.InvokePattern]$openInvoke).Invoke()

    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(10)
    $loadedNames = @()
    do {
        $loadedNames = foreach ($fileName in $fileNames) {
            $descendants = $Window.FindAll(
                [System.Windows.Automation.TreeScope]::Descendants,
                [System.Windows.Automation.Condition]::TrueCondition)
            foreach ($descendant in $descendants) {
                if ([string]$descendant.Current.Name -like "*$fileName*") {
                    $fileName
                    break
                }
            }
        }
        if (@($loadedNames).Count -eq $fileNames.Count) {
            break
        }
        Start-Sleep -Milliseconds 250
    }
    while ([DateTimeOffset]::UtcNow -lt $Deadline)

    if (@($loadedNames).Count -ne $fileNames.Count) {
        throw "Dummy-file step failed after Open: UI Automation found $(@($loadedNames).Count) of $($fileNames.Count) file rows."
    }

    $rectangle = Get-WindowRectangle -Window $Window
    $screenshotName = '{0}-loaded-files.png' -f $Theme
    Save-WindowScreenshot -Rectangle $rectangle -Path (Join-Path $EvidencePath $screenshotName) `
        -Width ($rectangle.Right - $rectangle.Left) `
        -Height ($rectangle.Bottom - $rectangle.Top)
    $uiaName = '{0}-loaded-files-uia.json' -f $Theme
    $matchElement = Find-ByAutomationId -Root $Window -AutomationId 'MatchPreviewButton'
    if ($null -eq $matchElement) {
        throw 'Dummy-file step failed after Open: MatchPreviewButton was not found.'
    }
    Write-JsonFile -Value ([PSCustomObject]@{
        success = $true
        files = $fileNames
        filePaths = $filePaths
        loadedNames = $loadedNames
        matchDisabled = (-not $matchElement.Current.IsEnabled)
        workflowGuidance = (Get-EmptyStateReview -Window $Window).visibleWorkflowGuidanceText
        screenshot = $screenshotName
    }) -Path (Join-Path $EvidencePath $uiaName)

    return [PSCustomObject]@{
        success = $true
        screenshot = $screenshotName
        uia = $uiaName
        files = $fileNames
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
    [CmdletBinding(SupportsShouldProcess = $true)]
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Window
    )

    if (-not $PSCmdlet.ShouldProcess('MediaMatch window', 'Restore normal size')) {
        return
    }

    $windowPattern = [System.Windows.Automation.WindowPattern]$Window.GetCurrentPattern(
        [System.Windows.Automation.WindowPattern]::Pattern)
    $windowPattern.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Normal)
    Start-Sleep -Milliseconds 500
}

function Stop-VisualProcess {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([Diagnostics.Process]$Process)

    if ($null -eq $Process -or $Process.HasExited) {
        return
    }
    if (-not $PSCmdlet.ShouldProcess(
        "process $($Process.Id)",
        'Stop the disposable visual-capture process')) {
        return
    }

    try {
        $Process.CloseMainWindow() | Out-Null
        [void]$Process.WaitForExit(5000)
    }
    catch {
        Write-Verbose `
            "Unable to close visual-capture process $($Process.Id): $($_.Exception.Message)"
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
        [int]$Timeout,

        [Parameter(Mandatory)]
        [string]$Plan
    )

    if (-not (Test-WindowsSandbox)) {
        throw 'GuestMode is available only inside Windows Sandbox. Host execution is refused.'
    }

    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    Add-Type -AssemblyName System.Drawing
    Add-Type -AssemblyName System.Windows.Forms
    Add-VisualNativeMethod
    [void][MediaMatch.SandboxVisualNativeMethods]::SetProcessDPIAware()

    $executablePath = Join-Path $PayloadPath 'MediaMatch.App.exe'
    if (-not (Test-Path -LiteralPath $executablePath -PathType Leaf)) {
        throw "Published payload is missing the expected entry point: $executablePath"
    }

    $settingsDirectory = Join-Path $env:LOCALAPPDATA 'MediaMatch'
    New-Item -ItemType Directory -Path $settingsDirectory -Force | Out-Null
    $captureResults = [Collections.Generic.List[object]]::new()
    $focusRingCaptureCount = 0
    $displayScalePercent = $null
    $dummyFileCapture = $null
    $highContrastWorked = $false
    $themes = @(
        [PSCustomObject]@{ Name = 'light'; ThemeMode = 1; HighContrast = $false },
        [PSCustomObject]@{ Name = 'dark'; ThemeMode = 2; HighContrast = $false },
        [PSCustomObject]@{ Name = 'high-contrast'; ThemeMode = 0; HighContrast = $true }
    )
    $fullSizes = @(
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
            $sizes = if ($Plan -eq 'MinimumRegression') {
                if ($theme.Name -eq 'light') {
                    @(
                        [PSCustomObject]@{ Width = 1366; Height = 768 },
                        [PSCustomObject]@{ Width = 800; Height = 700 }
                    )
                }
                else {
                    @()
                }
            }
            else {
                $fullSizes
            }
            foreach ($size in $sizes) {
                $dimensions = '{0}x{1}' -f $size.Width, $size.Height
                $screenshotName = '{0}-{1}.png' -f $theme.Name, $dimensions
                $tabOrderName = '{0}-{1}-tab-order.json' -f $theme.Name, $dimensions
                $screenshotPath = Join-Path $EvidencePath $screenshotName
                $tabOrderPath = Join-Path $EvidencePath $tabOrderName

                $rectangle = Set-WindowSize -Window $window -Width $size.Width -Height $size.Height
                $scalePercent = Get-WindowScalePercent -Window $window
                if ($null -eq $displayScalePercent) {
                    $displayScalePercent = $scalePercent
                }
                elseif ($displayScalePercent -ne $scalePercent) {
                    throw "Guest display scale changed from $displayScalePercent% to $scalePercent% during capture."
                }
                $keyboardCapture = Get-KeyboardTabOrder -Window $window -ProcessId $process.Id `
                    -EvidencePath $EvidencePath -Theme $theme.Name -Dimensions $dimensions `
                    -CaptureFocusScreenshots:($theme.Name -eq 'light' -and $dimensions -eq '1366x768') `
                    -SkipKeyboardTraversal:(
                        $Plan -eq 'MinimumRegression' -or
                        $theme.Name -ne 'light' -or
                        $dimensions -ne '1366x768')
                if ($dimensions -eq '1366x768' -or $Plan -eq 'MinimumRegression') {
                    $themeEmptyState = Get-EmptyStateReview -Window $window
                }
                elseif ($null -eq $themeEmptyState) {
                    throw 'The 1366x768 empty-state review did not run before the narrow capture.'
                }
                $emptyState = $themeEmptyState
                [void][MediaMatch.SandboxVisualNativeMethods]::SetForegroundWindow(
                    [IntPtr]$window.Current.NativeWindowHandle)
                Start-Sleep -Milliseconds 300
                $physicalWidth = $rectangle.Right - $rectangle.Left
                $physicalHeight = $rectangle.Bottom - $rectangle.Top
                Save-WindowScreenshot -Rectangle $rectangle -Path $screenshotPath `
                    -Width $physicalWidth -Height $physicalHeight
                Write-JsonFile -Value ([PSCustomObject]@{
                    theme = $theme.Name
                    width = $size.Width
                    height = $size.Height
                    widthUnit = 'effective pixels'
                    physicalWidth = $physicalWidth
                    physicalHeight = $physicalHeight
                    scalePercent = $scalePercent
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
                    physicalWidth = $physicalWidth
                    physicalHeight = $physicalHeight
                    scalePercent = $scalePercent
                    sizeUnit = 'effective pixels'
                    state = $null
                    screenshot = $screenshotName
                    tabOrder = $tabOrderName
                    uia = $null
                })

                foreach ($focusScreenshot in $keyboardCapture.focusScreenshots) {
                    $focusRingCaptureCount++
                    $captureResults.Add([PSCustomObject]@{
                        theme = $theme.Name
                        width = $size.Width
                        height = $size.Height
                        physicalWidth = $physicalWidth
                        physicalHeight = $physicalHeight
                        scalePercent = $scalePercent
                        sizeUnit = 'effective pixels'
                        state = 'focus-ring'
                        screenshot = $focusScreenshot.screenshot
                        tabOrder = $tabOrderName
                        uia = $null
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
            $minimumScalePercent = Get-WindowScalePercent -Window $window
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
                physicalWidth = $minimumWidth
                physicalHeight = $minimumHeight
                scalePercent = $minimumScalePercent
                screenshot = $minimumScreenshotName
                tabOrder = $null
                uia = $null
            })

            if ($Plan -eq 'Full') {
                $windowPattern = [System.Windows.Automation.WindowPattern]$window.GetCurrentPattern(
                    [System.Windows.Automation.WindowPattern]::Pattern)
                $windowPattern.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Maximized)
                Start-Sleep -Milliseconds 800
                $maximizedRectangle = Get-WindowRectangle -Window $window
                $maximizedWidth = $maximizedRectangle.Right - $maximizedRectangle.Left
                $maximizedHeight = $maximizedRectangle.Bottom - $maximizedRectangle.Top
                $maximizedScalePercent = Get-WindowScalePercent -Window $window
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
                    physicalWidth = $maximizedWidth
                    physicalHeight = $maximizedHeight
                    scalePercent = $maximizedScalePercent
                    screenshot = $maximizedScreenshotName
                    tabOrder = $null
                    uia = $null
                })
            }

            if ($Plan -eq 'Full' -and $theme.Name -eq 'light') {
                Set-WindowNormal -Window $window
                [void](Set-WindowSize -Window $window -Width 1366 -Height 768)
                $loadedRectangle = Get-WindowRectangle -Window $window
                try {
                    $dummyFileCapture = Add-DummyFilesOnce -Window $window `
                        -EvidencePath $EvidencePath -Theme $theme.Name
                    $captureResults.Add([PSCustomObject]@{
                        theme = $theme.Name
                        width = 1366
                        height = 768
                        state = 'dummy-files-loaded'
                        scalePercent = (Get-WindowScalePercent -Window $window)
                        physicalWidth = ($loadedRectangle.Right - $loadedRectangle.Left)
                        physicalHeight = ($loadedRectangle.Bottom - $loadedRectangle.Top)
                        sizeUnit = 'effective pixels'
                        screenshot = $dummyFileCapture.screenshot
                        uia = $dummyFileCapture.uia
                        tabOrder = $null
                    })
                }
                catch {
                    $dummyFileCapture = [PSCustomObject]@{
                        success = $false
                        error = $_.Exception.Message
                    }
                }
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
        capturePlan = $Plan
        highContrastWorked = $highContrastWorked
        displayScalePercent = $displayScalePercent
        standardCaptureSizeUnit = 'effective pixels'
        captures = $captureResults.ToArray()
        keyboardFocusRingCaptureSucceeded = if ($Plan -eq 'Full') {
            $focusRingCaptureCount -eq 2
        }
        else {
            $null
        }
        dummyFileCapture = $dummyFileCapture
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
        [int]$Timeout,

        [Parameter(Mandatory)]
        [string]$Plan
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
    $configuration = $configuration.Replace('{{CAPTURE_PLAN}}', (& $escapeXml $Plan))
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
                state = $capture.state
                scalePercent = $capture.scalePercent
                screenshotPath = Join-Path $EvidencePath $capture.screenshot
                tabOrderPath = if ([string]::IsNullOrWhiteSpace([string]$capture.tabOrder)) {
                    $null
                }
                else {
                    Join-Path $EvidencePath $capture.tabOrder
                }
                uiaJsonPath = if ([string]::IsNullOrWhiteSpace([string]$capture.uia)) {
                    $null
                }
                else {
                    Join-Path $EvidencePath $capture.uia
                }
            }
        }

        [PSCustomObject]@{
            success = $true
            sandbox = $true
            outputDirectory = $EvidencePath
            capturePlan = [string]$result.capturePlan
            highContrastWorked = [bool]$result.highContrastWorked
            displayScalePercent = [int]$result.displayScalePercent
            standardCaptureSizeUnit = [string]$result.standardCaptureSizeUnit
            dummyFileCapture = $result.dummyFileCapture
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
                Write-Verbose `
                    "Windows Sandbox process $($ownedSandboxProcess.Id) exited before stop."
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
            -EvidencePath $OutputDirectory -Timeout $TimeoutSeconds -Plan $CapturePlan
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
            Write-Verbose `
                "Unable to write failure evidence to $OutputDirectory`: $($_.Exception.Message)"
        }
        exit 1
    }
    finally {
        if (Test-WindowsSandbox) {
            try {
                Add-VisualNativeMethod
                Set-GuestHighContrast -Enabled $false
            }
            catch {
                Write-Verbose `
                    "Unable to reset guest High Contrast during teardown: $($_.Exception.Message)"
            }
            Start-Process -FilePath (Join-Path $env:WINDIR 'System32\shutdown.exe') `
                -ArgumentList @('/s', '/t', '2', '/f') | Out-Null
        }
    }
}
else {
    Invoke-HostVisualCapture -PayloadPath $PayloadDirectory `
        -EvidencePath $OutputDirectory -Timeout $TimeoutSeconds -Plan $CapturePlan
}
