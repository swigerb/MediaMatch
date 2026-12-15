[Diagnostics.CodeAnalysis.SuppressMessageAttribute(
    'PSReviewUnusedParameter', '',
    Justification = 'Top-level parameters are consumed by nested preparation helpers in the script scope.')]
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Machine', 'User')]
    [string]$Phase,
    [string]$UserName = 'uxrunner',
    [string]$RunnerVersion = '2.339.0',
    [string]$RunnerSha256 = '49e22434985b55afba13e17301bdb2a67eee043f5528f65f261a6e7dda2bfded',
    [string]$RunnerRoot = 'C:\actions-runner'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

function Assert-UxGuestWorkstation {
    $os = Get-CimInstance -ClassName Win32_OperatingSystem
    if ([int]$os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000) {
        throw "The golden VM must be a Windows 11 Workstation (ProductType 1, build >= 22000); found $(
            $os.Caption) ProductType $($os.ProductType), build $($os.BuildNumber)."
    }
}

function Assert-UxGuestMachineContext {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw "Run the Machine phase from an elevated PowerShell session."
    }
}

function Assert-UxGuestUserSid {
    param(
        [Parameter(Mandatory)][string]$CurrentSid,
        [Parameter(Mandatory)][string]$TargetSid
    )
    if ($CurrentSid -ne $TargetSid) {
        throw 'Run the User phase in the target user profile.'
    }
}

function Assert-UxGuestUserContext {
    param([Parameter(Mandatory)][string]$Name)
    $targetUser = Get-LocalUser -Name $Name -ErrorAction Stop
    $currentSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    Assert-UxGuestUserSid -CurrentSid $currentSid -TargetSid $targetUser.SID.Value
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw "Run the User phase from a non-elevated PowerShell session logged in as '$Name'."
    }
}

function Assert-UxRunnerAdministratorSid {
    param(
        [Parameter(Mandatory)][string]$TargetSid,
        [Parameter(Mandatory)][string[]]$MemberSids
    )
    if ($MemberSids -contains $TargetSid) {
        throw 'The UX runner must be a standard user, not a member of local Administrators, before checkpointing.'
    }
}

function Assert-UxRunnerNotLocalAdministrator {
    param([Parameter(Mandatory)][string]$Name)
    $targetUser = Get-LocalUser -Name $Name -ErrorAction Stop
    $administratorSid = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
    $memberSids = @(
        Get-LocalGroupMember -SID $administratorSid -ErrorAction Stop |
            ForEach-Object { $_.SID.Value }
    )
    Assert-UxRunnerAdministratorSid `
        -TargetSid $targetUser.SID.Value `
        -MemberSids $memberSids
}

function Assert-UxWinlogonPasswordAbsent {
    param([Parameter(Mandatory)]$Winlogon)
    $defaultPassword = $Winlogon.PSObject.Properties['DefaultPassword']
    if ($null -ne $defaultPassword) {
        throw 'A Winlogon DefaultPassword value is stored. Remove it and use Sysinternals Autologon.'
    }
    $autoAdminLogon = $Winlogon.PSObject.Properties['AutoAdminLogon']
    return $null -ne $autoAdminLogon -and [string]$autoAdminLogon.Value -eq '1'
}

function Install-UxWingetPackage {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)][string]$Id,
        [Parameter(Mandatory)][string]$DisplayName
    )
    $installed = winget list --id $Id --exact --source winget --accept-source-agreements 2>$null
    if ($LASTEXITCODE -ne 0) {
        throw "winget package lookup failed for $Id."
    }
    if (($installed -join "`n") -match [regex]::Escape($Id)) {
        return
    }
    if ($PSCmdlet.ShouldProcess($DisplayName, "Install winget package $Id")) {
        winget install --id $Id --exact --source winget `
            --accept-package-agreements --accept-source-agreements --silent
        if ($LASTEXITCODE -ne 0) { throw "winget failed to install $Id with exit $LASTEXITCODE." }
    }
}

function Set-UxMachineEnvironment {
    [CmdletBinding(SupportsShouldProcess)]
    param()
    if ($PSCmdlet.ShouldProcess('Machine environment', 'Set MediaMatch disposable target facts')) {
        [Environment]::SetEnvironmentVariable('MEDIAMATCH_DISPOSABLE_TARGET', '1', 'Machine')
        [Environment]::SetEnvironmentVariable(
            'MEDIAMATCH_ISOLATION_MODE', 'hyperv-checkpoint-ephemeral', 'Machine')
    }
}

function Install-UxActionsRunner {
    [CmdletBinding(SupportsShouldProcess)]
    param()
    $registrationFiles = @('.credentials', '.credentials_rsaparams', '.runner')
    foreach ($registrationFile in $registrationFiles) {
        if (Test-Path -LiteralPath (Join-Path $RunnerRoot $registrationFile)) {
            throw "The runner image is already configured ('$registrationFile'). Golden images must remain token-free."
        }
    }
    if (Test-Path -LiteralPath (Join-Path $RunnerRoot 'run.cmd') -PathType Leaf) {
        return
    }
    if (-not $RunnerVersion -match '^\d+\.\d+\.\d+$') {
        throw 'RunnerVersion must contain an exact semantic version.'
    }
    if ($RunnerSha256 -notmatch '^[0-9a-fA-F]{64}$') {
        throw 'RunnerSha256 must contain a 64-character SHA-256.'
    }
    $fileName = "actions-runner-win-x64-$RunnerVersion.zip"
    $url = "https://github.com/actions/runner/releases/download/v$RunnerVersion/$fileName"
    $archive = Join-Path ([IO.Path]::GetTempPath()) $fileName
    if ($PSCmdlet.ShouldProcess($RunnerRoot, "Download and verify GitHub Actions runner $RunnerVersion")) {
        try {
            Invoke-WebRequest -Uri $url -OutFile $archive
            $actualHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
            if ($actualHash -ne $RunnerSha256) {
                throw "Actions runner SHA-256 mismatch. Expected $RunnerSha256, actual $actualHash."
            }
            New-Item -ItemType Directory -Force -Path $RunnerRoot | Out-Null
            Expand-Archive -LiteralPath $archive -DestinationPath $RunnerRoot -Force
        } finally {
            Remove-Item -LiteralPath $archive -Force -ErrorAction SilentlyContinue
        }
    }
}

function Install-UxRunnerWrapper {
    [CmdletBinding(SupportsShouldProcess)]
    param()
    $source = Join-Path $PSScriptRoot 'Start-UxEphemeralRunner.ps1'
    $destination = Join-Path $RunnerRoot 'Start-UxEphemeralRunner.ps1'
    if ($PSCmdlet.ShouldProcess($destination, 'Pre-stage the JIT runner wrapper')) {
        Copy-Item -LiteralPath $source -Destination $destination -Force
        $configurationDirectory = 'C:\ProgramData\MediaMatchUxRunner'
        New-Item -ItemType Directory -Force -Path $configurationDirectory | Out-Null
        $acl = Get-Acl -LiteralPath $configurationDirectory
        $acl.SetAccessRuleProtection($true, $false)
        $acl.Access | ForEach-Object { [void]$acl.RemoveAccessRule($_) }
        foreach ($identity in @('SYSTEM', 'BUILTIN\Administrators', $UserName)) {
            $rule = [Security.AccessControl.FileSystemAccessRule]::new(
                $identity,
                [Security.AccessControl.FileSystemRights]::FullControl,
                [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit',
                [Security.AccessControl.PropagationFlags]::None,
                [Security.AccessControl.AccessControlType]::Allow)
            $acl.AddAccessRule($rule)
        }
        Set-Acl -LiteralPath $configurationDirectory -AclObject $acl
    }
}

Assert-UxGuestWorkstation
if (-not (Get-LocalUser -Name $UserName -ErrorAction SilentlyContinue)) {
    throw "Create the dedicated standard user '$UserName' before preparing the image."
}

switch ($Phase) {
    'Machine' {
        Assert-UxGuestMachineContext
        if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
            throw 'winget is required to prepare the golden Windows 11 image.'
        }
        $packages = @(
            @{ Id = 'Microsoft.PowerShell'; Name = 'PowerShell' },
            @{ Id = 'Git.Git'; Name = 'Git' },
            @{ Id = 'GitHub.Copilot'; Name = 'GitHub Copilot CLI' },
            @{ Id = 'Microsoft.DotNet.SDK.11'; Name = '.NET 11 SDK' },
            @{ Id = 'Microsoft.WindowsAppRuntime.2'; Name = 'Windows App Runtime 2' },
            @{ Id = 'Microsoft.WinAppCli'; Name = 'WinApp CLI' }
        )
        foreach ($package in $packages) {
            Install-UxWingetPackage -Id $package.Id -DisplayName $package.Name
        }
        Install-UxActionsRunner
        Install-UxRunnerWrapper
        Set-UxMachineEnvironment
        Assert-UxRunnerNotLocalAdministrator -Name $UserName

        Write-Output (@(
            'Machine phase complete; runner registration and tokens remain absent.'
            "Sign in as '$UserName', open a non-elevated PowerShell session, and run -Phase User."
            'Do not take the Clean-Golden checkpoint until the User phase succeeds.'
        ) -join "`n")
    }
    'User' {
        Assert-UxGuestUserContext -Name $UserName
        if (-not (Get-Command copilot -ErrorAction SilentlyContinue)) {
            throw 'Run the Machine phase before the User phase so Copilot CLI is installed.'
        }
        if ($PSCmdlet.ShouldProcess('User display settings', 'Set 100% scaling for the interactive user')) {
            $desktopKey = 'HKCU:\Control Panel\Desktop'
            New-Item -Path $desktopKey -Force | Out-Null
            Set-ItemProperty -Path $desktopKey -Name LogPixels -Type DWord -Value 96
            Set-ItemProperty -Path $desktopKey -Name Win8DpiScaling -Type DWord -Value 1
        }
        if ($PSCmdlet.ShouldProcess('Power and lock settings', 'Keep the disposable desktop interactive')) {
            powercfg /change monitor-timeout-ac 0
            powercfg /change standby-timeout-ac 0
            powercfg /change hibernate-timeout-ac 0
            if ($LASTEXITCODE -ne 0) { throw "powercfg failed with exit $LASTEXITCODE." }
            $screenSaverKey = 'HKCU:\Control Panel\Desktop'
            Set-ItemProperty -Path $screenSaverKey -Name ScreenSaveActive -Value '0' -ErrorAction SilentlyContinue
        }
        if ($PSCmdlet.ShouldProcess('Copilot plugins', "Install WinUI plugins for $UserName")) {
            copilot plugin install winui@awesome-copilot
            if ($LASTEXITCODE -ne 0) { throw 'The WinUI Copilot plugin installation failed.' }
            copilot plugin install winappcli@awesome-copilot
            if ($LASTEXITCODE -ne 0) { throw 'The WinApp CLI Copilot plugin installation failed.' }
        }

        $winlogon = Get-ItemProperty `
            -Path 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' `
            -ErrorAction Stop
        $autoAdminLogon = Assert-UxWinlogonPasswordAbsent -Winlogon $winlogon
        Assert-UxRunnerNotLocalAdministrator -Name $UserName

        Write-Output (@(
            'User phase complete; profile-specific settings and Copilot plugins are staged.'
            if ($autoAdminLogon) {
                'AutoAdminLogon is enabled using external secure credential storage.'
            } else {
                "Configure auto-logon for '$UserName' with Sysinternals Autologon."
            }
            'Verify the interactive Session 1 desktop and remove every runner registration or credential file.'
            'Take the Clean-Golden checkpoint only after sign-out, re-logon, and a clean shutdown from uxrunner.'
        ) -join "`n")
    }
}
