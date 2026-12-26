#requires -Version 7.0
<#
.SYNOPSIS
    Opt-in, PID-scoped Windows smoke for the scoped History toolbar, keyboard path and UIA result.
    Requires an interactive desktop. Checks the accessible result text, not Narrator speech.
.EXAMPLE
    .\scripts\validation\Test-HistoryRevertFocus.ps1 -AppPath .\src\MediaMatch.App\bin\x64\Release\net11.0-windows10.0.26100.0\win-x64\MediaMatch.App.exe
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$AppPath)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $AppPath).Path
if (!$IsWindows -or [IO.Path]::GetFileName($exe) -ne 'MediaMatch.App.exe') {
    throw 'Specify an unpackaged Windows MediaMatch.App.exe build.'
}
$null = Get-Command winapp -ErrorAction Stop
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$root = Join-Path $PSScriptRoot "..\..\artifacts\history-focus\$([guid]::NewGuid())"
$root = [IO.Directory]::CreateDirectory($root).FullName
$start = [Diagnostics.ProcessStartInfo]::new($exe)
$start.WorkingDirectory = $root
$start.UseShellExecute = $false
$start.Environment.Clear()
foreach ($key in 'SYSTEMROOT','WINDIR','SYSTEMDRIVE','COMSPEC','PATH','ProgramFiles','ProgramFiles(x86)',
    'ProgramW6432','ProgramData','PROCESSOR_ARCHITECTURE','NUMBER_OF_PROCESSORS') {
    $val = [Environment]::GetEnvironmentVariable($key)
    if ($val) { $start.Environment[$key] = $val }
}
foreach ($pair in @{MEDIAMATCH_SETTINGS_DIR='settings'; MEDIAMATCH_LOG_DIR='logs'; TEMP='scratch'; TMP='scratch';
    USERPROFILE='profile'; LOCALAPPDATA='local'; APPDATA='roaming'}.GetEnumerator()) {
    $start.Environment[$pair.Key] = [IO.Directory]::CreateDirectory((Join-Path $root $pair.Value)).FullName
}
$settings = $start.Environment['MEDIAMATCH_SETTINGS_DIR']
'{"themeMode":1}' | Set-Content "$settings\settings.json"
$firstSession = [guid]::NewGuid()
$journal = foreach ($n in 1..5) {
    $prefix = if ($n -eq 5) { 'Other' } else { 'Breaking' }
    $session = if ($n -le 2) { $firstSession } else { [guid]::NewGuid() }
    $path = "$root\$prefix-renamed-$n.mkv"
    [IO.File]::WriteAllText($path, "Synthetic History fixture $n")
    $file = Get-Item -LiteralPath $path
    @{originalPath="$root\$prefix-original-$n.mkv"; newPath=$path; mediaType=2; action=0; state=1
      entryId=[guid]::NewGuid(); sessionId=$session; timestamp=[DateTimeOffset]::UtcNow.AddMinutes(-$n).ToString('o')
      destinationLength=$file.Length; destinationCreationTimeUtc=$file.CreationTimeUtc.ToString('o')
      destinationLastWriteTimeUtc=$file.LastWriteTimeUtc.ToString('o')}
}
$journal | ConvertTo-Json | Set-Content "$settings\undo.json"
function Uia([string[]]$Arguments) {
    if ($app.HasExited) { throw "Fixture exited: $($app.ExitCode)" }
    $json = (& winapp ui @Arguments -a $app.Id --json 2>&1) -join "`n"
    if ($LASTEXITCODE) { throw "UIA $($Arguments -join ' '): $json" }
    $result = $json | ConvertFrom-Json
    if ($result.timedOut) { throw "Timed out: $($Arguments -join ' ')" }
    $result
}
function Assert-File([int]$Number, [bool]$Reverted) {
    $entry = $journal[$Number - 1]
    $present = if ($Reverted) { $entry.originalPath } else { $entry.newPath }
    $absent = if ($Reverted) { $entry.newPath } else { $entry.originalPath }
    if ([IO.File]::ReadAllText($present) -ne "Synthetic History fixture $Number" -or (Test-Path -LiteralPath $absent)) {
        throw "Unexpected file outcome for $Number (reverted: $Reverted)."
    }
}
function Assert-Focus([string]$Id, [string]$ExpectedName) {
    $null = Uia @('wait-for',$Id,'--property','HasKeyboardFocus','--value','True','-t','3000')
    Start-Sleep -Milliseconds 500
    $owner = (Uia @('get-focused')).element
    if ($owner.automationId -ne $Id -or $owner.isOffscreen -or !$owner.isEnabled -or
        $owner.width -le 0 -or $owner.height -le 0 -or ($ExpectedName -and $owner.name -ne $ExpectedName)) {
        throw "Expected usable $Id '$ExpectedName'; settled on $($owner.automationId) '$($owner.name)'"
    }
}
function Assert-Result([string]$Title, [string]$Message, [int]$Timeout = 5000) {
    $null = Uia @('wait-for','HistoryRevertResultInfoBar','--property','Name','--value',$Title,'-t',"$Timeout")
    $app.Refresh()
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'HistoryRevertResultInfoBar')
    $bars = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($bars.Count -ne 1 -or $bars[0].Current.IsOffscreen -or
        !$bars[0].Current.HelpText.Contains($Message) -or $bars[0].Current.HelpText.Contains($root)) {
        throw "Expected one visible InfoBar with safe accessible guidance: $Message"
    }
    if ((Uia @('get-value','HistorySearchBox')).text -ne 'Breaking' -or
        (Uia @('get-value','HistoryStatusText')).text -match 'Reverted |Revert failed|History is busy') {
        throw 'The filter changed or the footer repeated the result.'
    }
}
function Revert([switch]$Checked, [switch]$Cancel) {
    $button = if ($Checked) { 'RevertCheckedFilesButton' } else { 'RevertSessionButton' }
    $primary = if ($Checked) { 'Revert 1 File' } else { 'Revert Session' }
    $null = Uia @('wait-for','ClearHistoryButton','--property','IsEnabled','--value','True','-t','5000')
    $null = Uia @('wait-for',$button,'--property','IsEnabled','--value','True','-t','5000')
    $null = Uia @('focus',$button)
    Assert-Focus $button
    $null = Uia @('send-keys','enter','--via','send-input')
    $null = Uia @('wait-for','PrimaryButton','--type','Button','--property','Name','--value',$primary,'-t','10000')
    if ($Cancel) {
        $null = Uia @('send-keys','esc','--via','send-input')
    } else {
        $null = Uia @('wait-for','PrimaryButton','--type','Button','--property','IsEnabled','--value','True','-t','5000')
        $null = Uia @('focus','PrimaryButton','--type','Button')
        Assert-Focus 'PrimaryButton' -ExpectedName $primary
        $null = Uia @('send-keys','enter','--via','send-input')
    }
    $null = Uia @('wait-for','PrimaryButton','--type','Button','--gone','-t','5000')
}
function Hold-Journal {
    [IO.File]::Open("$settings\undo.json.lock", 'OpenOrCreate', 'ReadWrite', 'None')
}
function Assert-PendingRevert([IO.FileStream]$JournalLock) {
    if (!$JournalLock.CanWrite) { throw 'Expected the exclusive journal lock to still be held.' }
    $null = Uia @('wait-for','HistoryRevertResultInfoBar','--gone','-t','1500')
    $null = Uia @('wait-for','ClearHistoryButton','--property','IsEnabled','--value','False','-t','1500')
}
$app = [Diagnostics.Process]::Start($start)
$previousWorkflowId = $env:WINAPP_UI_WORKFLOW_ID
$env:WINAPP_UI_WORKFLOW_ID = [guid]::NewGuid().ToString('N')
try {
    $null = Uia @('wait-for','MainNavigationHistory','-t','15000')
    if ($app.Path -ne $exe -or !(Get-ChildItem $start.Environment['MEDIAMATCH_LOG_DIR'] -File)) {
        throw 'Expected the selected executable and a fresh isolated startup log.'
    }
    $null = Uia @('invoke','MainNavigationHistory')
    $null = Uia @('wait-for','RevertSessionButton','--property','IsEnabled','--value','True','-t','5000')
    $null = Uia @('set-value','HistorySearchBox','Breaking')
    $null = Uia @('focus','HistorySearchBox')
    $null = Uia @('send-keys','tab down','--via','send-input')
    $null = Uia @('wait-for','HistoryCheckedSelectionSummary','--value','0 of 1 checked','-t','3000')
    $null = Uia @('send-keys','up','--via','send-input')
    $null = Uia @('wait-for','HistoryCheckedSelectionSummary','--value','0 of 2 checked','-t','3000')
    foreach ($step in 1..4) {
        $null = Uia @('send-keys','tab','--via','send-input')
        $owner = (Uia @('get-focused')).element
        if ($owner.automationId -eq 'HistoryEntryRevertCheckBox') { break }
    }
    if ($owner.automationId -ne 'HistoryEntryRevertCheckBox' -or $owner.name -ne 'Revert Breaking-renamed-1.mkv') {
        throw "Could not Tab to the first checkbox. Settled on $($owner.automationId) '$($owner.name)'."
    }
    $null = Uia @('send-keys','space','--via','send-input')
    $null = Uia @('wait-for','RevertCheckedFilesButton','--property','Name','--value','Revert Checked Files (1)','-t','3000')
    Revert -Checked -Cancel
    Assert-Focus 'RevertCheckedFilesButton' 'Revert Checked Files (1)'
    Assert-File 1 $false
    Assert-File 2 $false
    Revert -Checked
    Assert-Focus 'HistoryRevertResultDismiss'
    Assert-Result 'Revert complete' 'Reverted 1 file.'
    Assert-File 1 $true
    Assert-File 2 $false
    $null = Uia @('wait-for','HistoryCheckedSelectionSummary','--value','0 of 1 checked','-t','3000')
    Revert
    Assert-Focus 'HistoryRevertResultDismiss'
    Assert-Result 'Revert complete' 'Breaking-renamed-2.mkv'
    Assert-File 2 $true

    # Reverted sessions stay selected. Explicitly advance to the next filtered session.
    $null = Uia @('wait-for','HistoryCheckedSelectionSummary','--value','0 of 0 checked','-t','3000')
    $null = Uia @('wait-for','RevertSessionButton','--property','IsEnabled','--value','False','-t','3000')
    $null = Uia @('focus','HistorySearchBox')
    $null = Uia @('send-keys','tab home down','--via','send-input')
    $null = Uia @('wait-for','HistoryCheckedSelectionSummary','--value','0 of 1 checked','-t','3000')
    $lock = Hold-Journal
    try {
        Revert
        Assert-PendingRevert $lock
        Assert-Result 'Revert failed' 'History is busy. Wait a moment, then try again.' 20000
    } finally { $lock.Dispose() }
    Assert-Focus 'RevertSessionButton'
    Assert-File 3 $false

    # Export is also WinUI's automatic toolbar fallback. Exercise both direct UIA
    # focus and a detour through the window footer, without invoking either button.
    foreach ($viaFooter in $false,$true) {
        if ($viaFooter) {
            $null = Uia @('focus','HistorySearchBox')
            $null = Uia @('send-keys','tab home down down','--via','send-input')
        }
        $lock = Hold-Journal
        try {
            Revert
            Assert-PendingRevert $lock
            if ($viaFooter) {
                $null = Uia @('focus','LogViewerButton')
                Assert-Focus 'LogViewerButton'
            }
            $null = Uia @('focus','ExportHistoryButton')
        } finally { $lock.Dispose() }
        Assert-Result 'Revert complete' 'Reverted 1 file.'
        Assert-Focus 'ExportHistoryButton'
        $null = Uia @('wait-for','RevertSessionButton','--property','IsEnabled','--value','False','-t','3000')
    }
    foreach ($n in 1..4) { Assert-File $n $true }
    Assert-File 5 $false
} finally {
    try {
        & winapp ui yield | Out-Null
        if ($LASTEXITCODE) { throw 'Could not release the UI workflow.' }
    } finally {
        $env:WINAPP_UI_WORKFLOW_ID = $previousWorkflowId
        if (!$app.HasExited) {
            $null = $app.CloseMainWindow()
            if (!$app.WaitForExit(3000)) { $app.Kill(); $app.WaitForExit() }
        }
        $app.Dispose()
    }
}
"PASS: session arrows, checkbox Tab/Space, cancel, both scopes, repeated success, lock failure, accessible results, Export focus and files. Fixture: $root"
