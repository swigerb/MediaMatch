#requires -Version 7.0
<#
.SYNOPSIS
    Opt-in T9 step 10 keyboard replay against an already isolated MediaMatch window.
    Requires an interactive desktop.
.DESCRIPTION
    For source focus, prepare Rename with two ambiguous disposable files in the
    indicated order, both checked and with distinct filenames. After cancellation
    the first row's inclusion checkbox is disabled; focus belongs on its Choose match.
    For companion focus, add only a disposable video with an adjacent subtitle,
    get a repeatable valid preview for both, and pass the subtitle review checkbox's
    full UIA name. The replay toggles the checked unit but never invokes Apply.
.EXAMPLE
    .\Test-MatchShortcutFocus.ps1 -AppPid 1234 -CompanionReviewName 'Select match Show.S01E01.en.srt to Show - S01E01.en.srt'
#>
[CmdletBinding(DefaultParameterSetName='Source')]
param(
    [Parameter(Mandatory)][int]$AppPid,
    [Parameter(Mandatory, ParameterSetName='Source')][string]$FirstFileName,
    [Parameter(Mandatory, ParameterSetName='Source')][string]$SecondFileName,
    [Parameter(Mandatory, ParameterSetName='Companion')]
    [ValidatePattern('^Select match .+\.(srt|sub|ssa|ass|idx|vtt) to .+$')]
    [string]$CompanionReviewName
)
$ErrorActionPreference = 'Stop'
$companion = $PSCmdlet.ParameterSetName -eq 'Companion'
if (!$IsWindows) { throw 'Requires Windows.' }
if (!$companion -and $FirstFileName -eq $SecondFileName) { throw 'Specify two distinct filenames.' }
$null = Get-Command winapp -ErrorAction Stop
$app = Get-Process -Id $AppPid
if ($app.ProcessName -ne 'MediaMatch.App') { throw 'Expected a MediaMatch.App PID.' }
$origin = if ($companion) { $CompanionReviewName } else { "Select source file $FirstFileName" }
$originId = 'PairedInclusionCheckBox'

function Uia([string[]]$Arguments) {
    if ($app.HasExited) { throw 'The prepared app exited.' }
    $json = (& winapp ui @Arguments -a $AppPid --json 2>&1) -join "`n"
    if ($LASTEXITCODE) { throw "UIA $($Arguments -join ' '): $json" }
    $result = $json | ConvertFrom-Json
    if ($result.timedOut) { throw "Timed out: $($Arguments -join ' ')" }
    $result
}
function Assert-Focus([string]$Id, [string]$ExpectedName) {
    $owner = (Uia @('get-focused')).element
    if ($owner.automationId -ne $Id -or $owner.name -ne $ExpectedName -or
        $owner.isOffscreen -or !$owner.isEnabled -or $owner.width -le 0 -or $owner.height -le 0) {
        throw "Expected usable $Id '$ExpectedName'; found $($owner.automationId) '$($owner.name)'"
    }
}
function Wait-PreviewSelection([int]$Count) {
    $metrics = "1 source file · Ready to $action $Count files"
    if (!$Count) { $metrics += ' · 2 valid unchecked' }
    $null = Uia @('wait-for','HomeStatusMetrics','--property','Name','--value',$metrics,'--contains','-t','30000')
}

$previousWorkflowId = $env:WINAPP_UI_WORKFLOW_ID
$env:WINAPP_UI_WORKFLOW_ID = [guid]::NewGuid().ToString('N')
try {
    $null = Uia @('focus',$origin,'--type','CheckBox','--root','PairedReviewList')
    Assert-Focus $originId $origin
    if ($companion) {
        # A fast cached Match can finish between polls. Change the unit's selection
        # so unchanged focus after a missed shortcut cannot pass as a new preview.
        $metrics = (Uia @('get-value','HomeStatusMetrics')).text
        # Narrow windows show only the Apply summary; wider ones prefix the source count.
        if ($metrics -notmatch '(?:^|: )(?:1 source file · )?Ready to (?<action>\w+) (?<count>[02]) files(?: · 2 valid unchecked)?$') {
            throw "Expected one input and a valid paired preview; found '$metrics'."
        }
        $action = $Matches.action
        $selected = [int]$Matches.count
        # The compact footer still exposes the complete counts in its UIA Name.
        Wait-PreviewSelection $selected
        $null = Uia @('send-keys','space','--via','send-input')
        Wait-PreviewSelection (2 - $selected)
        Assert-Focus $originId $origin
    }
    $null = Uia @('send-keys','ctrl+m','--via','send-input')
    if ($companion) {
        Wait-PreviewSelection $selected
        $targetId = $originId
        $targetName = $origin
        $targetType = 'CheckBox'
    } else {
        # The popup and its child group share an ID, so neither is a unique --root.
        # Only the dialog text includes the prefix; the source row also shows the bare filename.
        $popup = @('wait-for','MatchRecoveryDialog','--type','Window','--class-name','Popup','-t','3000')
        foreach ($file in $FirstFileName,$SecondFileName) {
            $caption = "Matches for: $file"
            $null = Uia @('wait-for',$caption,'--type','Text','--property','Name','--value',$caption,'-t','30000')
            $null = Uia $popup
            $null = Uia @('send-keys','esc','--via','send-input')
        }
        $null = Uia ($popup + '--gone')
        $null = Uia @('wait-for','HomeStatusMetrics','--property','Name','--value',
            '0 files · 2 files need review','--contains','-t','5000')
        $null = Uia @('wait-for',"Choose match for $SecondFileName",'--type','Button','--property','IsEnabled','--value','True','-t','3000')
        $targetId = 'ChooseMatchButton'
        $targetName = "Choose match for $FirstFileName"
        $targetType = 'Button'
    }
    $null = Uia @('wait-for','MatchPreviewButton','--property','IsEnabled','--value','True','-t','5000')
    $null = Uia @('wait-for',$targetName,'--type',$targetType,'--property','HasKeyboardFocus','--value','True','-t','3000')
    Start-Sleep -Milliseconds 500
    Assert-Focus $targetId $targetName
} finally {
    try {
        & winapp ui yield | Out-Null
        if ($LASTEXITCODE) { throw 'Could not release the UI workflow.' }
    } finally {
        $env:WINAPP_UI_WORKFLOW_ID = $previousWorkflowId
        $app.Dispose()
    }
}
if ($companion) { 'PASS: Ctrl+M restored the regenerated subtitle review checkbox.' }
else { 'PASS: Ctrl+M and two Escapes returned to Choose match for the first source.' }
