<#
.SYNOPSIS
Runs a script as a temporary standard user, and removes that user and their files afterwards.
.DESCRIPTION
Keeps the settings and programs of the person at the computer out of a test. Needs an elevated shell.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ScriptPath,
    # The temporary user can change this folder. The script and its input files belong here.
    [Parameter(Mandatory)]
    [string]$SharedDirectory,
    [string[]]$ScriptArguments = @(),
    [string]$PowerShellPath = (Join-Path $PSHOME 'pwsh.exe'),
    [int]$TimeoutSeconds = 600
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$userName = 'mediamatch-test'
$startScript = Join-Path $SharedDirectory 'Start-AsUser.ps1'
@'
param([Parameter(Mandatory)][string]$ScriptPath, [Parameter(ValueFromRemainingArguments)][string[]]$ScriptArguments)
$ErrorActionPreference = 'Stop'
# The environment still has the folders of the user who started the test.
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$env:USERPROFILE = Get-ItemPropertyValue -Name 'ProfileImagePath' `
    -LiteralPath "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid"
$env:APPDATA = Join-Path $env:USERPROFILE 'AppData\Roaming'
$env:LOCALAPPDATA = Join-Path $env:USERPROFILE 'AppData\Local'
$env:TEMP = $env:TMP = Join-Path $env:LOCALAPPDATA 'Temp'
$env:USERNAME = Split-Path $env:USERPROFILE -Leaf
New-Item -ItemType Directory -Force -Path $env:TEMP | Out-Null
if ($PSVersionTable.PSVersion.Major -lt 6) {
    # Windows PowerShell can't load the modules of the newer PowerShell that started it.
    $env:PSModulePath = [Environment]::GetEnvironmentVariable('PSModulePath', 'Machine')
}
$named = @{}
for ($i = 0; $i -lt $ScriptArguments.Count; $i += 2) { $named[$ScriptArguments[$i].TrimStart('-')] = $ScriptArguments[$i + 1] }
& $ScriptPath @named
'@ | Set-Content -LiteralPath $startScript -Encoding ascii

function Remove-TemporaryUser {
    $user = Get-LocalUser -Name $userName -ErrorAction SilentlyContinue
    if ($null -eq $user) { return }
    Get-CimInstance Win32_Process -Filter "Name = 'MediaMatch.App.exe' OR Name = 'Update.exe'" | Where-Object {
        (Invoke-CimMethod -InputObject $_ -MethodName GetOwnerSid).Sid -eq $user.SID.Value
    } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    for ($attempt = 1; $attempt -le 10; $attempt++) {
        $userProfile = Get-CimInstance Win32_UserProfile -Filter "SID = '$($user.SID.Value)'"
        if ($null -eq $userProfile) { break }
        try { $userProfile | Remove-CimInstance -ErrorAction Stop; break }
        catch { Start-Sleep -Seconds 2 }
    }
    if ($attempt -gt 10) { Write-Warning "Windows still uses the files of the temporary user in $($userProfile.LocalPath)." }
    Remove-LocalUser -Name $userName
}

Remove-TemporaryUser
& icacls.exe $SharedDirectory /grant '*S-1-5-32-545:(OI)(CI)M' /T /Q | Out-Null
try {
    $password = ConvertTo-SecureString "Mm1!$([guid]::NewGuid())" -AsPlainText -Force
    New-LocalUser -Name $userName -Password $password | Out-Null
    Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $userName
    $output = Join-Path $SharedDirectory 'output.txt'
    $errors = Join-Path $SharedDirectory 'error.txt'
    $process = Start-Process -FilePath $PowerShellPath -PassThru `
        -Credential ([pscredential]::new("$env:COMPUTERNAME\$userName", $password)) -LoadUserProfile `
        -WorkingDirectory $SharedDirectory -RedirectStandardOutput $output -RedirectStandardError $errors `
        -ArgumentList (@('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $startScript,
            $ScriptPath) + $ScriptArguments)
    $null = $process.Handle
    $finished = $process.WaitForExit($TimeoutSeconds * 1000)
    if (-not $finished) { Stop-Process -Id $process.Id -Force }
    Get-Content -LiteralPath $output, $errors
    if (-not $finished) { throw "The checks did not finish in $TimeoutSeconds seconds." }
    if ($process.ExitCode -ne 0) { throw "The checks failed with exit code $($process.ExitCode)." }
}
finally {
    Remove-TemporaryUser
}
