# Read-only check of a winapp UI tree JSON capture (include disabled and offscreen controls).
# Capture Top before any interaction, then Bottom after scrolling to the end. At increased
# Windows text size, pass the same state's normal-text capture to distinguish it from DPI.
param(
    [Parameter(Mandatory)] [string] $Capture,
    [Parameter(Mandatory)] [ValidateSet('Top', 'Shortcut', 'Bottom')] [string] $Position,
    [string] $NormalTextCapture
)

$ErrorActionPreference = 'Stop'

function Get-Tree($Nodes) {
    foreach ($node in $Nodes) {
        $node
        Get-Tree $node.children
    }
}

function Test-Capture($Path) {
    $windows = (Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json).windows
    if ($windows.Count -ne 1 -or $windows[0].scale -le 0) { throw "$Path`: expected one DPI-aware window" }
    $window = $windows[0]
    $popup = @(Get-Tree $window.elements | Where-Object {
        $_.className -eq 'Popup' -and $_.automationId -in 'NewPresetDialog', 'EditPresetDialog'
    })
    if ($popup.Count -ne 1) { throw "$Path`: expected one preset editor" }
    $items = Get-Tree $popup[0].children

    function Get-Visible($Name, [switch] $Text) {
        $nodes = @($items | Where-Object {
            if ($Text) { $_.type -eq 'Text' -and $_.name -eq $Name } else { $_.automationId -eq $Name }
        })
        if ($nodes.Count -ne 1 -or $nodes[0].isOffscreen -or $nodes[0].height -le 0 -or $nodes[0].width -le 0) {
            throw "$Path`: expected one visible $Name"
        }
        $nodes[0]
    }

    $title = Get-Visible $popup[0].name -Text
    $view = Get-Visible PresetEditorScrollViewer
    $end = $view.y + $view.height
    if ($title.y -lt $popup[0].y -or $title.y + $title.height -gt $view.y) {
        throw "$Path`: expected the visible title above the form"
    }
    $gaps = foreach ($id in 'PrimaryButton', 'CloseButton') {
        $button = Get-Visible $id
        $gap = $button.y - $end
        if ($gap -le 0 -or $button.y + $button.height -gt $popup[0].y + $popup[0].height) {
            throw "$Path`: $id outside dialog or behind form (clearance $gap px)"
        }
        $gap
    }
    foreach ($combo in $items | Where-Object { $_.type -eq 'ComboBox' -and !$_.isOffscreen }) {
        if ($combo.y -lt $view.y -or $combo.y + $combo.height -gt $end) {
            throw "$Path`: $($combo.automationId) reported visible outside the scroll viewport"
        }
    }
    $label, $fields = switch ($Position) {
        Top      { 'Name'; 'PresetName' }
        Shortcut { 'Keyboard Shortcut'; 'PresetKeyboardShortcut' }
        Bottom   { 'Output Folder'; 'PresetOutputFolder'; 'BrowsePresetOutputFolder' }
    }
    $caption = Get-Visible $label -Text
    foreach ($id in $fields) {
        $field = Get-Visible $id
        # Focus can align the shortcut with the edge. At the scroll limit the
        # trailing form margin must also be visible below the final controls.
        $bottom = $field.y + $field.height
        if ($field.y -le $view.y -or $bottom -gt $end -or ($Position -eq 'Bottom' -and $bottom -eq $end) -or
            $field.x -lt $view.x -or $field.x + $field.width -gt $view.x + $view.width) {
            throw "$Path`: $id must fit completely inside the viewport"
        }
    }
    [pscustomobject]@{
        Position = $Position
        DisplayScale = $window.scale
        CaptionHeightDip = $caption.height / $window.scale
        ViewportPx = $view.height
        ClearancePx = ($gaps | Measure-Object -Minimum).Minimum
    }
}

$actual = Test-Capture $Capture
if ($NormalTextCapture) {
    $normal = Test-Capture $NormalTextCapture
    if ($actual.DisplayScale -ne $normal.DisplayScale -or $actual.CaptionHeightDip -le $normal.CaptionHeightDip) {
        throw "$Capture`: expected larger form text at the same display scale"
    }
}
$actual
