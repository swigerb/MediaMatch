<#
.SYNOPSIS
Updates an installed and a portable older version through the buttons in Settings, and checks the result.
.DESCRIPTION
Runs from the folder that New-InAppUpdateTest.ps1 makes, in an elevated shell on an unlocked desktop. Everything
happens as a temporary Windows user, so an installed Media Match and its settings are not touched. The app opens
and closes several times. Nothing needs to be clicked.
#>
[CmdletBinding()]
param(
    # Set by the script itself when it runs again as the temporary user.
    [string]$TestDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrEmpty($TestDirectory)) {
    $identity = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not $identity.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this in a PowerShell window that was opened with Run as administrator.'
    }
    $shared = Join-Path $env:SystemDrive "mediamatch-update-$([guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Path $shared | Out-Null
    try {
        Copy-Item -Path "$PSScriptRoot\old", "$PSScriptRoot\feed", $PSCommandPath -Destination $shared -Recurse
        Get-ChildItem -LiteralPath $shared -File -Recurse | Unblock-File
        # Windows PowerShell, because a PowerShell from the Microsoft Store can't run as another user.
        & "$PSScriptRoot\Invoke-AsTemporaryUser.ps1" -SharedDirectory $shared -ScriptPath "$shared\Test-InAppUpdate.ps1" `
            -ScriptArguments @('-TestDirectory', $shared) `
            -PowerShellPath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    }
    finally {
        Remove-Item -LiteralPath $shared -Recurse -Force
    }
    return
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Security, System.IO.Compression.FileSystem
$clock = [Diagnostics.Stopwatch]::StartNew()
$installDirectory = Join-Path $env:LOCALAPPDATA 'MediaMatch.Desktop'
$settingsDirectory = Join-Path $env:LOCALAPPDATA 'MediaMatch'
$classKey = 'HKCU:\Software\Classes\CLSID\{8c1f6d0e-4b0a-4a53-9c58-2f7e6b3d91a4}'
$feed = Join-Path $TestDirectory 'feed'
$live = Join-Path $TestDirectory 'live'
$recordName = (Get-Item -Path "$feed\release-verification*.json").Name
$record = Get-Content -LiteralPath (Join-Path $feed $recordName) -Raw | ConvertFrom-Json
$key = 'update-test-key-0123456789'
$script:app = $null

function Step([string]$Text) { Write-Output ('{0,4:0} s  {1}' -f $clock.Elapsed.TotalSeconds, $Text) }

function Wait-Until([string]$What, [scriptblock]$Condition, [int]$Seconds = 60) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        $result = & $Condition
        if ($result) { return $result }
        Start-Sleep -Milliseconds 100
    }
    throw "Waited $Seconds seconds for $What. $(Get-Notification) $(Get-AppLog)"
}

function Find-Control([string]$Id) {
    $byProcess = New-Object Windows.Automation.PropertyCondition(
        [Windows.Automation.AutomationElement]::ProcessIdProperty, $script:app.Id)
    $byId = New-Object Windows.Automation.PropertyCondition(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    foreach ($window in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $byProcess)) {
        $found = $window.FindFirst('Descendants', $byId)
        if ($null -ne $found) { return $found }
    }
}

function Get-Notification {
    if ($null -eq $script:app -or $script:app.HasExited) { return 'The app is not running.' }
    $bar = Find-Control 'SettingsNotification'
    if ($null -eq $bar) { return 'No message is shown.' }
    $texts = @($bar.Current.HelpText)
    $texts += $bar.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name }
    'Message shown: ' + ($texts -join ' ')
}

function Get-AppLog {
    $newest = Get-ChildItem -Path "$settingsDirectory\logs\*" -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime | Select-Object -Last 1
    if ($null -eq $newest) { return }
    # The app still writes to it.
    $stream = [IO.File]::Open($newest.FullName, 'Open', 'Read', 'ReadWrite, Delete')
    $reader = New-Object IO.StreamReader($stream)
    try { "`n" + ((($reader.ReadToEnd() -split "`r?`n") | Select-Object -Last 40) -join "`n") }
    finally { $reader.Dispose() }
}

function Invoke-Control([string]$Id) {
    $control = Wait-Until "the control $Id" { Find-Control $Id }
    $pattern = $null
    if ($control.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) { $pattern.Invoke() }
    else { $control.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select() }
}

function Wait-UpdateButton([string]$Text, [int]$Seconds = 60) {
    $null = Wait-Until "the button '$Text'" {
        $button = Find-Control 'SettingsInstallUpdate'
        $null -ne $button -and $button.Current.Name -eq $Text
    } $Seconds
}

function Wait-Notification([string]$Text) {
    $null = Wait-Until "the message '$Text'" { (Get-Notification) -like "*$Text*" }
}

function Get-App([string]$Root) {
    Get-Process -Name 'MediaMatch.App' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq "$Root\current\MediaMatch.App.exe" } | Select-Object -First 1
}

function Stop-App([string]$Root) {
    Get-Process -Name 'MediaMatch.App' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -like "$Root\*" } | ForEach-Object { $_ | Stop-Process -Force; $_.WaitForExit() }
}

function Get-InstalledVersion([string]$Root) {
    ([xml](Get-Content -LiteralPath "$Root\current\sq.version" -Raw)).package.metadata.version
}

function Use-TestFolder([string]$Root) {
    # The app then reads its updates from the test folder instead of GitHub.
    $path = "$Root\current\MediaMatch.App.runtimeconfig.json"
    $config = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    $config.runtimeOptions.configProperties | Add-Member -NotePropertyName 'MediaMatch.UpdateTestFolder' -NotePropertyValue $live
    [IO.File]::WriteAllText($path, ($config | ConvertTo-Json -Depth 10))
}

function Set-LiveFeed([switch]$Full, [switch]$SmallUpdate, [switch]$WrongRecord) {
    if (Test-Path -LiteralPath $live) { Remove-Item -LiteralPath $live -Recurse }
    New-Item -ItemType Directory -Path $live | Out-Null
    Copy-Item -Path "$feed\*.json" -Destination $live
    if ($Full) { Copy-Item -Path "$feed\*-full.nupkg" -Destination $live }
    if ($SmallUpdate) { Copy-Item -Path "$feed\*-delta.nupkg" -Destination $live }
    if ($WrongRecord) {
        $path = Join-Path $live $recordName
        $text = [IO.File]::ReadAllText($path)
        $hash = ($record.payloadFiles | Where-Object path -eq 'MediaMatch.App.dll').sha256
        [IO.File]::WriteAllText($path, $text.Replace($hash, ('0' * 64)))
    }
}

function Open-Settings([string]$Root) {
    $script:app = Wait-Until 'the app window' {
        $running = Get-App $Root
        if ($null -ne $running -and $running.MainWindowHandle -ne 0) { $running }
    }
    $null = Wait-Until 'the start screen to close' {
        $splash = Find-Control 'SplashOverlay'
        $null -eq $splash -or $splash.Current.IsOffscreen
    }
    Invoke-Control 'MainNavigationSettings'
    # The update controls are at the end of the page, and exist only once that part is in view.
    $null = Wait-Until 'the update settings' {
        $page = Find-Control 'SettingsScrollViewer'
        if ($null -ne $page) {
            $scroll = $page.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
            if ($scroll.Current.VerticallyScrollable) {
                $scroll.SetScrollPercent([Windows.Automation.ScrollPattern]::NoScroll, 100)
            }
        }
        Find-Control 'SettingsCheckForUpdates'
    }
}

function Find-Update {
    # GitHub limits how often one address may ask, so try again before giving up.
    for ($attempt = 1; ; $attempt++) {
        Invoke-Control 'SettingsCheckForUpdates'
        try { Wait-UpdateButton 'Update now' 20; return }
        catch { if ($attempt -eq 4) { throw } }
    }
}

function Assert-Updated([string]$Root) {
    if ((Get-InstalledVersion $Root) -ne $record.version) { throw 'The new version is not in place.' }
    foreach ($file in $record.publishFiles | Where-Object { $_.path -notin $record.packaging.excludedPublishFiles }) {
        $hash = (Get-FileHash -LiteralPath (Join-Path "$Root\current" $file.path) -Algorithm SHA256).Hash
        if ($hash -ne $file.sha256) { throw "$($file.path) differs from the published version." }
    }
}

function Assert-Data {
    $settings = Get-Content -LiteralPath "$settingsDirectory\settings.json" -Raw | ConvertFrom-Json
    if ($settings.themeMode -ne 1) { throw 'The settings changed.' }
    if ((Get-Content -LiteralPath "$settingsDirectory\undo.json" -Raw) -notlike "*$historyId*") { throw 'The history changed.' }
    $stored = Get-Content -LiteralPath "$settingsDirectory\credentials.dat" -Raw
    $plain = [Security.Cryptography.ProtectedData]::Unprotect(
        [Convert]::FromBase64String($stored.Trim().Substring(4)), $null, 'CurrentUser')
    if ([Text.Encoding]::UTF8.GetString($plain) -notlike "*$key*") { throw 'The stored key changed.' }
}

function Assert-Menu {
    if ((Get-ItemPropertyValue -LiteralPath $classKey -Name 'AppPath') -ne "$installDirectory\current\MediaMatch.App.exe") {
        throw 'The File Explorer menu does not open the installed app.'
    }
    $dll = Get-ItemPropertyValue -LiteralPath "$classKey\InprocServer32" -Name '(default)'
    $expected = ($record.publishFiles | Where-Object path -eq 'MediaMatch.ExplorerMenu.dll').sha256
    if ((Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -ne $expected) {
        throw 'The File Explorer menu is not the one of the new version.'
    }
    foreach ($type in '*', 'Directory') {
        if (-not (Test-Path -LiteralPath "HKCU:\Software\Classes\$type\shell\MediaMatch.Open")) {
            throw "The File Explorer menu is missing for '$type'."
        }
    }
}

function Restart-IntoUpdate([string]$Root) {
    $before = $script:app.Id
    Invoke-Control 'SettingsInstallUpdate'
    $script:app = Wait-Until 'the new version to open' {
        $running = Get-App $Root
        if ($null -ne $running -and $running.Id -ne $before -and $running.MainWindowHandle -ne 0) { $running }
    } 120
}

$historyId = [guid]::NewGuid().ToString()
New-Item -ItemType Directory -Force -Path $settingsDirectory | Out-Null
[IO.File]::WriteAllText("$settingsDirectory\settings.json", "{`"themeMode`":1,`"apiKeys`":{`"tmdbApiKey`":`"$key`"}}")
$now = [DateTimeOffset]::UtcNow.ToString('o')
[IO.File]::WriteAllText("$settingsDirectory\undo.json", (ConvertTo-Json @(@{
    originalPath = "$TestDirectory\before.mkv"; newPath = "$TestDirectory\after.mkv"; mediaType = 2; action = 0; state = 1
    entryId = $historyId; sessionId = [guid]::NewGuid().ToString(); timestamp = $now; destinationLength = 1
    destinationCreationTimeUtc = $now; destinationLastWriteTimeUtc = $now
})))

Step 'Installing the older version'
$setup = Start-Process -FilePath "$TestDirectory\old\Setup.exe" -ArgumentList '--silent' -PassThru
$null = $setup.Handle
if (-not $setup.WaitForExit(180000) -or $setup.ExitCode -ne 0) { throw 'Setup.exe failed.' }
Stop-App $installDirectory
$oldVersion = Get-InstalledVersion $installDirectory
Use-TestFolder $installDirectory
Set-LiveFeed -SmallUpdate -WrongRecord
Start-Process -FilePath "$installDirectory\current\MediaMatch.App.exe"
Open-Settings $installDirectory
Assert-Data

Step 'An update that does not match its published file list must be refused'
Find-Update
Invoke-Control 'SettingsInstallUpdate'
Wait-Notification 'could not be downloaded'
Wait-UpdateButton 'Update now'

Step 'Cancelling a download must leave the older version in place'
Set-LiveFeed -SmallUpdate
Invoke-Control 'SettingsInstallUpdate'
Wait-UpdateButton 'Cancel download'
Invoke-Control 'SettingsInstallUpdate'
Wait-Notification 'was cancelled'
Wait-UpdateButton 'Update now'
if ((Get-InstalledVersion $installDirectory) -ne $oldVersion) { throw 'A cancelled update changed the version.' }

Step 'Updating with only the small download on offer'
Set-LiveFeed -SmallUpdate
Invoke-Control 'SettingsInstallUpdate'
Wait-UpdateButton 'Restart now' 120
Restart-IntoUpdate $installDirectory
Assert-Updated $installDirectory
Assert-Data
Assert-Menu
Step "The installed app went from $oldVersion to $($record.version). Settings, history, key and menu are intact"
Stop-App $installDirectory

Step 'Updating the portable ZIP, which starts with the full download'
$portable = Join-Path $TestDirectory 'portable'
[IO.Compression.ZipFile]::ExtractToDirectory("$TestDirectory\old\Portable.zip", $portable)
Use-TestFolder $portable
Set-LiveFeed -Full -SmallUpdate
Start-Process -FilePath "$portable\current\MediaMatch.App.exe"
Open-Settings $portable
Find-Update
Invoke-Control 'SettingsInstallUpdate'
Wait-UpdateButton 'Restart now' 120
Restart-IntoUpdate $portable
Assert-Updated $portable
Assert-Data
Assert-Menu
Stop-App $portable

Step 'Uninstalling'
$uninstall = Get-ItemPropertyValue -Name 'QuietUninstallString' `
    -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MediaMatch.Desktop'
& $env:ComSpec /d /s /c "`"$uninstall`""
$null = Wait-Until 'the uninstall to finish' { -not (Test-Path -LiteralPath $installDirectory) }
if (Test-Path -LiteralPath $classKey) { throw 'Uninstall left the File Explorer menu behind.' }
Step 'All update checks passed'
