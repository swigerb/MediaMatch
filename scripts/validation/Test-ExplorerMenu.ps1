<#
.SYNOPSIS
Installs a packed Setup.exe and checks the File Explorer menu it registers, up to uninstall.
.DESCRIPTION
The Shell leaves out per-user menu commands in elevated processes, and CI jobs are elevated. The checks therefore
run as a temporary standard user, so this needs an elevated shell and only runs on a disposable machine.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$SetupPath,
    [switch]$DisposableProfileAcknowledged,
    # Set by the script itself when it runs again as the standard user.
    [string]$MenuTestPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

if (-not $DisposableProfileAcknowledged) {
    throw 'This adds a user and installs Media Match. Pass -DisposableProfileAcknowledged only on a disposable machine.'
}

if ([string]::IsNullOrEmpty($MenuTestPath)) {
    $repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
    $source = Join-Path $repositoryRoot 'tests\MediaMatch.ShellExtension.Tests\ExplorerMenuTests.cpp'
    $tools = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -all -products '*' `
        -prerelease -find 'VC\Auxiliary\Build\vcvars64.bat' | Select-Object -First 1
    if (-not $tools) { throw 'Visual C++ x64 tools not found.' }

    $userName = 'mediamatch-menu'
    $shared = Join-Path $env:SystemDrive "mediamatch-menu-$([guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Path $shared | Out-Null
    & icacls.exe $shared /grant '*S-1-5-32-545:(OI)(CI)M' | Out-Null
    Push-Location $shared
    try {
        & $env:ComSpec /d /c "call `"$tools`" >nul && cl /nologo /std:c++17 /EHsc /W4 /MT /DUNICODE /D_UNICODE `"$source`" shell32.lib ole32.lib user32.lib advapi32.lib"
        Copy-Item -LiteralPath $SetupPath -Destination 'Setup.exe'
        Copy-Item -LiteralPath $PSCommandPath -Destination 'Test-ExplorerMenu.ps1'

        $password = ConvertTo-SecureString "Mm1!$([guid]::NewGuid())" -AsPlainText -Force
        New-LocalUser -Name $userName -Password $password | Out-Null
        Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $userName
        $process = Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -PassThru `
            -Credential ([pscredential]::new("$env:COMPUTERNAME\$userName", $password)) -LoadUserProfile `
            -WorkingDirectory $shared -RedirectStandardOutput "$shared\output.txt" -RedirectStandardError "$shared\error.txt" `
            -ArgumentList @(
                '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', "$shared\Test-ExplorerMenu.ps1",
                '-SetupPath', "$shared\Setup.exe", '-MenuTestPath', "$shared\ExplorerMenuTests.exe",
                '-DisposableProfileAcknowledged')
        $null = $process.Handle
        $finished = $process.WaitForExit(600000)
        Get-Content -LiteralPath "$shared\output.txt", "$shared\error.txt"
        if (-not $finished) { throw 'The menu checks did not finish.' }
        if ($process.ExitCode -ne 0) { throw "The menu checks failed with exit code $($process.ExitCode)." }
    }
    finally {
        Pop-Location
        Remove-LocalUser -Name $userName -ErrorAction SilentlyContinue
    }
    return
}

# The environment still has the folders of the user who started the job.
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$env:USERPROFILE = Get-ItemPropertyValue -Name 'ProfileImagePath' `
    -LiteralPath "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid"
$env:APPDATA = Join-Path $env:USERPROFILE 'AppData\Roaming'
$env:LOCALAPPDATA = Join-Path $env:USERPROFILE 'AppData\Local'
$env:TEMP = $env:TMP = Join-Path $env:LOCALAPPDATA 'Temp'
$env:USERNAME = Split-Path $env:USERPROFILE -Leaf
New-Item -ItemType Directory -Force -Path $env:TEMP | Out-Null

$installDirectory = Join-Path $env:LOCALAPPDATA 'MediaMatch.Desktop'
$dllDirectory = Join-Path $env:LOCALAPPDATA 'MediaMatch.ExplorerMenu'
$appPath = Join-Path $installDirectory 'current\MediaMatch.App.exe'
$classKey = 'HKCU:\Software\Classes\CLSID\{8c1f6d0e-4b0a-4a53-9c58-2f7e6b3d91a4}'
$choiceKey = 'HKCU:\Software\MediaMatch'
if (Test-Path -LiteralPath $installDirectory) {
    throw "Media Match is already installed: $installDirectory"
}

$work = Join-Path ([IO.Path]::GetTempPath()) "mediamatch-menu-$([guid]::NewGuid().ToString('N'))"
$media = Join-Path $work 'Média & files'
$folder = Join-Path $media 'Season 1'
$file = Join-Path $media '--yes & Film é.mkv'
New-Item -ItemType Directory -Path $folder -Force | Out-Null
Set-Content -LiteralPath $file -Value 'test'

function Install-App {
    $process = Start-Process -FilePath $SetupPath -ArgumentList '--silent' -PassThru
    if (-not $process.WaitForExit(180000)) { throw 'Setup.exe did not finish.' }
    if ($process.ExitCode -ne 0) { throw "Setup.exe exited with code $($process.ExitCode)." }
    Get-Process -Name 'MediaMatch.App' -ErrorAction SilentlyContinue | Stop-Process -Force
}

function Test-Menu([string]$Mode) {
    foreach ($selection in @(@($file), @($folder), @($folder, $file))) {
        Write-Host "Menu ($Mode) for $($selection.Count) item(s):"
        & $MenuTestPath $Mode @selection
    }
}

Test-Menu 'absent'
Install-App
if ((Get-ItemPropertyValue -LiteralPath $classKey -Name 'AppPath') -ne $appPath) {
    throw 'The menu does not point to the installed app.'
}
foreach ($type in @('*', 'Directory')) {
    $verb = "HKCU:\Software\Classes\$type\shell\MediaMatch.Open"
    if ((Get-ItemPropertyValue -LiteralPath $verb -Name 'ExplorerCommandHandler') -ne (Split-Path $classKey -Leaf)) {
        throw "The menu command is not registered for '$type'."
    }
}
Test-Menu 'present'

Write-Host 'Choosing the command for a folder and a file together:'
& $MenuTestPath 'invoke' $folder $file
$deadline = [DateTimeOffset]::UtcNow.AddSeconds(30)
do {
    Start-Sleep -Milliseconds 250
    $apps = @(Get-CimInstance Win32_Process -Filter "Name = 'MediaMatch.App.exe'")
} while ($apps.Count -eq 0 -and [DateTimeOffset]::UtcNow -lt $deadline)
if ($apps.Count -ne 1) { throw "Expected one app for the whole selection, found $($apps.Count)." }
$expected = "`"$appPath`" --explorer `"$folder`" `"$file`""
if ($apps[0].CommandLine -cne $expected) {
    throw "Unexpected command line: $($apps[0].CommandLine)"
}
Stop-Process -Id $apps[0].ProcessId -Force
Wait-Process -Id $apps[0].ProcessId -ErrorAction SilentlyContinue

Write-Host 'Running Setup.exe again must keep the menu:'
Install-App
Test-Menu 'present'

Write-Host 'Running Setup.exe again must respect that the menu was turned off in Settings:'
Remove-Item -LiteralPath $classKey -Recurse
foreach ($type in @('*', 'Directory')) {
    Remove-Item -LiteralPath "HKCU:\Software\Classes\$type\shell\MediaMatch.Open" -Recurse
}
New-Item -Path $choiceKey -Force | Out-Null
Set-ItemProperty -LiteralPath $choiceKey -Name 'ExplorerMenuDeclinedBy' -Value $appPath
Install-App
Test-Menu 'absent'
Remove-Item -LiteralPath $choiceKey -Recurse
Install-App
Test-Menu 'present'

$uninstall = Get-ItemPropertyValue `
    -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MediaMatch.Desktop' `
    -Name 'QuietUninstallString'
& $env:ComSpec /d /s /c "`"$uninstall`""
$deadline = [DateTimeOffset]::UtcNow.AddSeconds(60)
while ((Test-Path -LiteralPath $installDirectory) -and [DateTimeOffset]::UtcNow -lt $deadline) {
    Start-Sleep -Milliseconds 250
}
foreach ($path in @($installDirectory, $dllDirectory, $classKey, $choiceKey)) {
    if (Test-Path -LiteralPath $path) { throw "Uninstall left $path behind." }
}
Test-Menu 'absent'
Remove-Item -LiteralPath $work -Recurse -Force
Write-Host 'The File Explorer menu passed install, use, reinstall, opt-out and uninstall checks.'
