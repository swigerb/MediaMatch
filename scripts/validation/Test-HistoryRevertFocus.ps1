#requires -Version 7.0
<#
.SYNOPSIS
    Opt-in, PID-scoped Windows smoke for History using keyboard confirmation and UIA.
    Requires an interactive desktop. Not an install or speech test.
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
$journal = foreach ($n in 1..4) {
    $path = "$root\Breaking-renamed-$n.mkv"
    [IO.File]::WriteAllText($path, "Synthetic History fixture $n")
    $file = Get-Item -LiteralPath $path
    @{originalPath="$root\Breaking-original-$n.mkv"; newPath=$path; mediaType=2; action=0; state=1
      entryId=[guid]::NewGuid(); sessionId=[guid]::NewGuid(); timestamp=[DateTimeOffset]::UtcNow.AddMinutes(-$n).ToString('o')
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
function Revert {
    # The previous result can appear before the toolbar is ready again. Wait for
    # each state, never repeat an Enter or invoke a disappearing dialog peer.
    $null = Uia @('wait-for','UndoSelectedSessionButton','--property','IsEnabled','--value','True','-t','10000')
    $null = Uia @('focus','UndoSelectedSessionButton')
    Assert-Focus 'UndoSelectedSessionButton'
    $null = Uia @('send-keys','enter','--via','send-input')
    $null = Uia @('wait-for','PrimaryButton','--type','Button','--property','Name','--value','Revert','-t','10000')
    $null = Uia @('wait-for','PrimaryButton','--type','Button','--property','IsEnabled','--value','True','-t','5000')
    $null = Uia @('focus','PrimaryButton','--type','Button')
    Assert-Focus 'PrimaryButton' -ExpectedName 'Revert'
    $null = Uia @('send-keys','enter','--via','send-input')
    $null = Uia @('wait-for','PrimaryButton','--type','Button','--gone','-t','5000')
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
function Hold-Journal {
    [IO.File]::Open("$settings\undo.json.lock", 'OpenOrCreate', 'ReadWrite', 'None')
}
function Assert-PendingRevert([IO.FileStream]$JournalLock) {
    if (!$JournalLock.CanWrite) { throw 'Expected the exclusive journal lock to still be held.' }
    $null = Uia @('wait-for','HistoryRevertResultToggle','--gone','-t','1500')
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
    $null = Uia @('wait-for','UndoSelectedSessionButton','--property','IsEnabled','--value','True','-t','5000')
    $null = Uia @('set-value','HistorySearchBox','Breaking')
    Revert
    Assert-Focus 'HistoryRevertResultToggle'
    if ((Uia @('get-focused')).element.name -ne 'Reverted 1 operation.') {
        throw 'Missing or incorrect success summary.'
    }

    $lock = Hold-Journal
    try {
        Revert
        Assert-PendingRevert $lock
        $null = Uia @('wait-for','HistoryStatusText','--value','Revert error: History is busy','--contains','-t','20000')
    } finally { $lock.Dispose() }
    $hidden = Uia @('wait-for','HistoryRevertResultToggle','--gone','-t','1500')
    if ($hidden.timedOut -or (Uia @('get-value','HistorySearchBox')).text -ne 'Breaking') {
        throw 'Stale success or lost filter after lock timeout.'
    }
    Assert-Focus 'UndoSelectedSessionButton'
    if (!(Test-Path "$root\Breaking-renamed-2.mkv") -or (Test-Path "$root\Breaking-original-2.mkv")) {
        throw 'The blocked session changed on disk.'
    }

    # Export is also WinUI's automatic toolbar fallback. Exercise both direct UIA
    # focus and a detour through the window footer, without invoking either button.
    foreach ($viaFooter in $false,$true) {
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
        $null = Uia @('wait-for','HistoryRevertResultToggle','-t','4000')
        Assert-Focus 'ExportHistoryButton'
    }
    foreach ($n in 1..3) {
        if ([IO.File]::ReadAllText("$root\Breaking-original-$n.mkv") -ne "Synthetic History fixture $n" -or
            (Test-Path "$root\Breaking-renamed-$n.mkv")) { throw "Unexpected revert outcome for $n" }
    }
    if (!(Test-Path "$root\Breaking-renamed-4.mkv") -or (Test-Path "$root\Breaking-original-4.mkv")) {
        throw 'The unrelated session changed.'
    }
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
"PASS: header focus, Clear disabled under lock, lock failure, direct and footer-to-Export focus and file outcomes. Fixture: $root"
