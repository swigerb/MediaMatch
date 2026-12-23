[Diagnostics.CodeAnalysis.SuppressMessageAttribute(
    'PSReviewUnusedParameter', '',
    Justification = 'Top-level parameters are consumed by nested preparation helpers in the script scope.')]
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidateSet('Machine', 'User')][string]$Phase,
    [ValidatePattern('\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,19}\z')][string]$UserName = 'uxrunner',
    [ValidateNotNullOrEmpty()][string]$OfflineManifest,
    [ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+\z')][string]$RunnerVersion = '2.339.0',
    [ValidatePattern('\A[0-9a-fA-F]{64}\z')][string]$RunnerSha256 = '49e22434985b55afba13e17301bdb2a67eee043f5528f65f261a6e7dda2bfded',
    [string]$RunnerRoot = 'C:\actions-runner'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$configurationDirectory = 'C:\ProgramData\MediaMatchUxRunner'
$pluginCommit = '696222f72e80c669671845bd6c7b0286eefab987'

function Assert-UxGuestWorkstation {
    $os = Get-CimInstance -ClassName Win32_OperatingSystem
    if ([int]$os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000 -or
        $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
        throw 'Use 64-bit PowerShell on an x64 Windows 11 Workstation (ProductType 1, build >= 22000).'
    }
}

function Get-UxToken {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    [pscustomobject]@{
        Sid = $identity.User.Value
        Elevated = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        Groups = @($identity.Groups | ForEach-Object Value)
    }
}

function Assert-UxStandardUser {
    param([string]$Sid)
    $admins = Get-LocalGroupMember -SID 'S-1-5-32-544' -ErrorAction Stop
    if (@($admins | ForEach-Object { $_.SID.Value }) -contains $Sid) {
        throw "Remove '$UserName' from local Administrators before preparing the golden guest."
    }
}

function Assert-UxUserSid {
    param($Token, [string]$Sid)
    if ($Token.Sid -ne $Sid -or $Token.Groups -contains 'S-1-5-32-544') {
        throw "Sign in as the dedicated standard local user '$UserName', not an administrator."
    }
}

function Assert-UxWinlogon {
    $key = Get-Item -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
    # Inspect value names only: never load a stored password.
    if ($key.GetValueNames() -contains 'DefaultPassword') {
        throw 'Remove the plaintext Winlogon DefaultPassword value before preparing this image.'
    }
    if ($key.GetValue('AutoAdminLogon', '0') -eq '1') {
        throw 'Disable automatic logon until both phases finish. Then use Sysinternals Autologon.'
    }
}

function Assert-UxRunnerState {
    param([string]$Phase)
    foreach ($file in '.runner', '.credentials', '.credentials_rsaparams') {
        if (Test-Path -LiteralPath (Join-Path $RunnerRoot $file)) {
            throw "Runner registration '$file' found. Golden images must remain token-free."
        }
    }
    if ($Phase -eq 'Machine') {
        if ((Test-Path -LiteralPath $RunnerRoot) -or (Test-Path -LiteralPath $configurationDirectory)) {
            throw 'Use a clean guest without an existing runner or JIT configuration directory.'
        }
    } elseif ($env:MEDIAMATCH_DISPOSABLE_TARGET -ne '1' -or
        $env:MEDIAMATCH_ISOLATION_MODE -ne 'hyperv-checkpoint-ephemeral' -or
        -not (Test-Path -LiteralPath (Join-Path $RunnerRoot 'run.cmd') -PathType Leaf) -or
        -not (Test-Path -LiteralPath (Join-Path $RunnerRoot 'Start-UxEphemeralRunner.ps1') -PathType Leaf) -or
        -not (Test-Path -LiteralPath $configurationDirectory -PathType Container) -or
        (Test-Path -LiteralPath (Join-Path $configurationDirectory 'jitconfig.txt'))) {
        throw 'Complete Machine setup on a clean guest, then sign out and back in before User setup.'
    }
}

function Get-UxPackageCatalog {
    param([string]$Phase)
    # x64 InstallerSha256 values from the versioned microsoft/winget-pkgs manifests.
    if ($Phase -eq 'Machine') {
        @(
            @{ Id = 'Microsoft.PowerShell'; Version = '7.6.11.0'; File = 'PowerShell-7.6.11-win-x64.msi'
               Sha256 = '630C66F5D33CC658B30A3D1DF597DA9A02324A8704F4A912D20A99A09AB9DB87' }
            @{ Id = 'Git.Git'; Version = '2.56.1.2'; File = 'Git-2.56.1.2-64-bit.exe'
               Sha256 = '4666C08263A3D9E2B2631CC27A4B4B4FAC67CE9815470B8FE10219DC09BD8B1F' }
            @{ Id = 'Microsoft.DotNet.SDK.11'; Version = '11.0.101'; File = 'dotnet-sdk-11.0.101-win-x64.exe'
               Sha256 = '7F91DD135973A4F8D18ADC27F341A3C11F6A54ECF6C24AE4F468D544BFCC69CE' }
            # WinGet marks the runtime installer portable. Run it, don't just place it on PATH.
            @{ Id = 'Microsoft.WindowsAppRuntime.2'; Version = '2.7.2'; File = 'windowsappruntimeinstall-x64.exe'
               Url = 'https://aka.ms/windowsappsdk/2.7/2.7.2/windowsappruntimeinstall-x64.exe'
               Sha256 = '868F590FB7C3D714F00DE4131B2C2B7108147FE3F52E4C6CB00A343918305F4F' }
            @{ Id = 'Actions.Runner'; Version = $RunnerVersion; File = "actions-runner-win-x64-$RunnerVersion.zip"
               Url = "https://github.com/actions/runner/releases/download/v$RunnerVersion/actions-runner-win-x64-$RunnerVersion.zip"
               Sha256 = $RunnerSha256 }
        )
    } else {
        @(
            @{ Id = 'GitHub.Copilot'; Version = '1.0.129'; File = 'copilot-x64.msi'
               Sha256 = '5D02B954B3440278E9C1669983383CFBA990F44EF10A8D41127AEF350DE0844C' }
            @{ Id = 'Microsoft.WinAppCli'; Version = '0.9.0'; File = 'winappcli_x64.msix'
               Sha256 = '7E76AD475552B383BCD6B95534223C8B17DAEAC3AEF8E713360CB8D341FD6089' }
            @{ Id = 'WinAppCli.Plugins'; Version = $pluginCommit; File = "winappCli-$pluginCommit.zip"
               Sha256 = '76545687998BAA23AF4F8ED57F97FC40118B5B243ED92018DDA31DB1AE4F40FD' }
        )
    }
}

function Read-UxOfflineManifest {
    param([string]$Path, [array]$Packages)
    if ($Path -notmatch '\A[A-Za-z]:\\[^:/*?"<>\[\]|]+\z' -or
        [IO.DriveInfo]::new($Path.Substring(0, 3)).DriveType -ne 'Fixed' -or
        [IO.Path]::GetFullPath($Path) -ne $Path) {
        throw 'OfflineManifest must be an absolute, canonical path on a fixed local guest drive.'
    }
    $manifest = Get-Item -LiteralPath $Path -Force
    if ($manifest -isnot [IO.FileInfo] -or $manifest.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'OfflineManifest must be a regular local file, not a link.'
    }
    for ($dir = $manifest.Directory; $null -ne $dir; $dir = $dir.Parent) {
        if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'The offline staging directory must not traverse links or junctions.'
        }
    }
    $files = @{}
    $lineNumber = 0
    foreach ($line in Get-Content -LiteralPath $Path) {
        $lineNumber++
        $fields = $line -split ' '
        $package = $Packages | Where-Object { $_.Id -ceq $fields[0] }
        if ($fields.Count -ne 4 -or $null -eq $package -or $files.ContainsKey($package.Id) -or
            $fields[1] -cne $package.Version -or $fields[2] -cne $package.File -or
            $fields[3] -ne $package.Sha256) {
            throw "Invalid, duplicate or unpinned entry in '$Path' line $lineNumber. Use the exact phase catalog (ID version filename SHA256)."
        }
        $file = Join-Path $manifest.DirectoryName $package.File
        if (-not (Test-Path -LiteralPath $file -PathType Leaf) -or
            (Get-Item -LiteralPath $file -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Missing or linked offline artifact for $($package.Id): '$file'."
        }
        $files[$package.Id] = $file
    }
    foreach ($package in $Packages) {
        if (-not $files.ContainsKey($package.Id)) {
            throw "Offline manifest is missing $($package.Id) $($package.Version)."
        }
    }
    return $files
}

function Assert-UxPackageFile {
    param([hashtable]$Package, [string]$Path, [Collections.Generic.List[IDisposable]]$Locks)
    # Keep verified files read-locked through installation, including the runner and plugin archives.
    $stream = [IO.File]::OpenRead($Path)
    $Locks.Add($stream)
    if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -ne $Package.Sha256) {
        throw "SHA-256 mismatch for $($Package.Id) at '$Path'. Re-stage the pinned artifact from its official source."
    }
    if ($Path -match '\.(msi|exe)$' -and (Get-AuthenticodeSignature -LiteralPath $Path).Status -ne 'Valid') {
        throw "Invalid Authenticode signature for $($Package.Id) at '$Path'. Verify the guest trust store and source."
    }
}

function Invoke-UxWingetPackage {
    param([hashtable]$Package, [string]$Scope)
    winget.exe install --id $Package.Id --exact --version $Package.Version --source winget `
        --scope $Scope --architecture x64 --silent --disable-interactivity `
        --accept-package-agreements --accept-source-agreements
    if ($LASTEXITCODE -ne 0) {
        throw "WinGet failed for $($Package.Id) (exit $LASTEXITCODE). Repair the source or use a verified -OfflineManifest."
    }
}

function Test-UxWinget {
    return [bool](Get-Command winget.exe -CommandType Application -ErrorAction SilentlyContinue)
}

function Invoke-UxLocalPackage {
    param([hashtable]$Package, [string]$Path)
    $installer = $Path
    $arguments = switch ($Package.Id) {
        { $_ -in 'Microsoft.PowerShell', 'GitHub.Copilot' } {
            $installer = Join-Path $env:SystemRoot 'System32\msiexec.exe'
            "/i `"$Path`" /qn /norestart"
        }
        'Git.Git' { '/ALLUSERS /SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART' }
        'Microsoft.DotNet.SDK.11' { '/install /quiet /norestart' }
        'Microsoft.WindowsAppRuntime.2' { '--quiet' }
        'Microsoft.WinAppCli' { Add-AppxPackage -Path $Path -ErrorAction Stop; return }
        'Actions.Runner' { Expand-Archive -LiteralPath $Path -DestinationPath $RunnerRoot; return }
        'WinAppCli.Plugins' {
            $destination = Join-Path $env:LOCALAPPDATA 'MediaMatchUxPlugins'
            if (Test-Path -LiteralPath $destination) { throw "Use a clean profile without '$destination'." }
            Expand-Archive -LiteralPath $Path -DestinationPath $destination
            return
        }
        default { throw "No trusted installer for $($Package.Id)." }
    }
    $process = Start-Process -FilePath $installer -ArgumentList $arguments -Wait -PassThru
    if ($process.ExitCode -ne 0) {
        throw "Installation failed for $($Package.Id) (exit $($process.ExitCode)). Do not take a checkpoint."
    }
}

function Invoke-UxPowerPolicy {
    foreach ($setting in 'monitor-timeout-ac', 'standby-timeout-ac', 'hibernate-timeout-ac') {
        powercfg.exe /change $setting 0
        if ($LASTEXITCODE -ne 0) { throw "powercfg failed for $setting (exit $LASTEXITCODE)." }
    }
}

function Invoke-UxMachineSetup {
    param($Sid)
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Start-UxEphemeralRunner.ps1') -Destination $RunnerRoot
    New-Item -ItemType Directory -Path $configurationDirectory | Out-Null
    foreach ($directory in $RunnerRoot, $configurationDirectory) {
        $acl = Get-Acl -LiteralPath $directory
        $acl.SetAccessRuleProtection($true, $false)
        foreach ($rule in $acl.Access) { [void]$acl.RemoveAccessRule($rule) }
        foreach ($identity in 'S-1-5-18', 'S-1-5-32-544', $Sid) {
            $rights = if ($identity -eq $Sid) { 'Modify' } else { 'FullControl' }
            $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
                [Security.Principal.SecurityIdentifier]::new($identity), $rights,
                'ContainerInherit, ObjectInherit', 'None', 'Allow'))
        }
        Set-Acl -LiteralPath $directory -AclObject $acl
    }
    Invoke-UxPowerPolicy
    [Environment]::SetEnvironmentVariable('MEDIAMATCH_DISPOSABLE_TARGET', '1', 'Machine')
    [Environment]::SetEnvironmentVariable(
        'MEDIAMATCH_ISOLATION_MODE', 'hyperv-checkpoint-ephemeral', 'Machine')
    Write-Output "Machine setup complete. Sign out, then run -Phase User as '$UserName' without elevation."
}

function Resolve-UxUserApplication {
    param([string]$Name)
    # WinGet can install the user MSI or a portable alias. Refresh the process PATH after install.
    $originalPath = $env:Path
    try {
        $env:Path = [Environment]::GetEnvironmentVariable('Path', 'User') + ';' + $originalPath
        $command = Get-Command $Name -CommandType Application -ErrorAction Stop | Select-Object -First 1
        if (-not $command.Source.StartsWith("$env:LOCALAPPDATA\", [StringComparison]::OrdinalIgnoreCase)) {
            throw "'$Name' must be installed in the '$UserName' profile."
        }
        return $command.Source
    } finally {
        $env:Path = $originalPath
    }
}

function Invoke-UxUserSetup {
    param([bool]$Offline)
    $null = Resolve-UxUserApplication -Name 'winapp.exe'
    $copilot = Resolve-UxUserApplication -Name 'copilot.exe'
    $desktopKey = 'HKCU:\Control Panel\Desktop'
    Set-ItemProperty -LiteralPath $desktopKey -Name LogPixels -Type DWord -Value 96
    Set-ItemProperty -LiteralPath $desktopKey -Name Win8DpiScaling -Type DWord -Value 1
    Set-ItemProperty -LiteralPath $desktopKey -Name ScreenSaveActive -Type String -Value '0'
    $plugins = @('winui@awesome-copilot', 'winappcli@awesome-copilot')
    if ($Offline) {
        $root = Join-Path $env:LOCALAPPDATA "MediaMatchUxPlugins\winappCli-$pluginCommit\plugins"
        $plugins = @((Join-Path $root 'winui\agent-plugin'), (Join-Path $root 'winapp'))
    }
    foreach ($plugin in $plugins) {
        & $copilot plugin install $plugin
        if ($LASTEXITCODE -ne 0) { throw "Copilot plugin installation failed for '$plugin' (exit $LASTEXITCODE)." }
    }
    Write-Output (@(
        "User setup complete. Configure Sysinternals Autologon for '$UserName'."
        'Sign out and back in, verify the interactive 1920x1080 desktop at 100%, then shut down cleanly.'
        'Only then take the token-free Clean-Golden checkpoint.'
    ) -join "`n")
}

function Invoke-UxGuestPreparation {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Phase, [string]$OfflineManifest)
    Assert-UxGuestWorkstation
    $user = Get-LocalUser -Name $UserName -ErrorAction Stop
    if (-not $user.Enabled) { throw "Enable the dedicated local user '$UserName' first." }
    $token = Get-UxToken
    if ($Phase -eq 'Machine') {
        if (-not $token.Elevated) { throw 'Machine setup requires an elevated administrator.' }
        Assert-UxStandardUser -Sid $user.SID.Value
    } else {
        if ($token.Elevated) { throw 'User setup must run without elevation.' }
        Assert-UxStandardUser -Sid $user.SID.Value
        Assert-UxUserSid -Token $token -Sid $user.SID.Value
    }
    Assert-UxWinlogon
    Assert-UxRunnerState -Phase $Phase
    $packages = Get-UxPackageCatalog -Phase $Phase
    $locks = [Collections.Generic.List[IDisposable]]::new()
    $downloads = [Collections.Generic.List[string]]::new()
    try {
        if ($OfflineManifest) {
            $files = Read-UxOfflineManifest -Path $OfflineManifest -Packages $packages
            foreach ($package in $packages) {
                Assert-UxPackageFile -Package $package -Path $files[$package.Id] -Locks $locks
            }
        } elseif (-not (Test-UxWinget)) {
            throw 'WinGet is required for online setup. For offline setup supply a verified -OfflineManifest.'
        }
        if (-not $PSCmdlet.ShouldProcess("$UserName on this Windows 11 guest", "Prepare $Phase prerequisites")) {
            return
        }
        foreach ($package in $packages) {
            if ($OfflineManifest) {
                Invoke-UxLocalPackage -Package $package -Path $files[$package.Id]
            } elseif ($package.ContainsKey('Url')) {
                if ($downloads.Count -eq 0) { New-Item -ItemType Directory -Path $RunnerRoot | Out-Null }
                $file = Join-Path $RunnerRoot $package.File
                $downloads.Add($file)
                Invoke-WebRequest -UseBasicParsing -Uri $package.Url -OutFile $file
                Assert-UxPackageFile -Package $package -Path $file -Locks $locks
                Invoke-UxLocalPackage -Package $package -Path $file
            } elseif ($package.Id -ne 'WinAppCli.Plugins') {
                Invoke-UxWingetPackage -Package $package -Scope $Phase.ToLowerInvariant()
            }
        }
    } finally {
        foreach ($stream in $locks) { $stream.Dispose() }
        foreach ($file in $downloads) {
            if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
        }
    }
    if ($Phase -eq 'Machine') {
        Invoke-UxMachineSetup -Sid $user.SID.Value
    } else {
        Invoke-UxUserSetup -Offline ([bool]$OfflineManifest)
    }
}

if ($MyInvocation.InvocationName -ne '.') {
    Invoke-UxGuestPreparation -Phase $Phase -OfflineManifest $OfflineManifest
}
