#requires -Version 7.0
<#
.SYNOPSIS
    Opt-in T9 step 10 keyboard replay against an already isolated MediaMatch window.
    Prepare Home with exactly two ambiguous disposable files in the indicated order,
    both in scope for Match and with distinct filenames. Requires an interactive desktop.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$AppPid,
    [Parameter(Mandatory)][string]$FirstFileName,
    [Parameter(Mandatory)][string]$SecondFileName
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or $FirstFileName -eq $SecondFileName) {
    throw 'Specify two distinct filenames in the prepared Windows fixture.'
}
$null = Get-Command winapp -ErrorAction Stop
$app = Get-Process -Id $AppPid
if ($app.ProcessName -ne 'MediaMatch.App') { throw 'Expected a MediaMatch.App PID.' }
$origin = "Select source file $FirstFileName"

function Uia([string[]]$Arguments) {
    if ($app.HasExited) { throw 'The prepared app exited.' }
    $json = (& winapp ui @Arguments -a $AppPid --json 2>&1) -join "`n"
    if ($LASTEXITCODE) { throw "UIA $($Arguments -join ' '): $json" }
    $result = $json | ConvertFrom-Json
    if ($result.timedOut) { throw "Timed out: $($Arguments -join ' ')" }
    $result
}
function Assert-FirstSourceFocus {
    $owner = (Uia @('get-focused')).element
    if ($owner.automationId -ne 'PairedSourceSelectionCheckBox' -or $owner.name -ne $origin -or
        $owner.isOffscreen -or !$owner.isEnabled -or $owner.width -le 0 -or $owner.height -le 0) {
        throw "Expected usable '$origin'; found $($owner.automationId) '$($owner.name)'"
    }
}

$previousWorkflowId = $env:WINAPP_UI_WORKFLOW_ID
$env:WINAPP_UI_WORKFLOW_ID = [guid]::NewGuid().ToString('N')
try {
    $null = Uia @('focus',$origin,'--type','CheckBox','--root','PairedReviewList')
    Assert-FirstSourceFocus
    $null = Uia @('send-keys','ctrl+m','--via','send-input')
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
    $null = Uia @('wait-for','MatchPreviewButton','--property','IsEnabled','--value','True','-t','5000')
    $null = Uia @('wait-for',$origin,'--type','CheckBox','--property','HasKeyboardFocus','--value','True','-t','3000')
    Start-Sleep -Milliseconds 500
    Assert-FirstSourceFocus
} finally {
    try {
        & winapp ui yield | Out-Null
        if ($LASTEXITCODE) { throw 'Could not release the UI workflow.' }
    } finally {
        $env:WINAPP_UI_WORKFLOW_ID = $previousWorkflowId
        $app.Dispose()
    }
}
'PASS: Ctrl+M and two Escapes preserved the first source checkbox.'
