[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Preview1ReleaseDirectory,

    [Parameter(Mandatory)]
    [string]$Preview2ReleaseDirectory,

    [Parameter(Mandatory)]
    [string]$OutputDirectory,

    [ValidateRange(300, 3600)]
    [int]$TimeoutSeconds = 1800,

    [switch]$GuestMode
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$Preview1SetupHash = '706EC161B7F80C20BBE6D52C287A3D4D870DA481A043B2134F259D5E0E68192A'

function Test-WindowsSandbox {
    return [string]::Equals(
        $env:USERNAME,
        'WDAGUtilityAccount',
        [StringComparison]::OrdinalIgnoreCase)
}

function Write-JsonFile {
    param(
        [Parameter(Mandatory)]
        [object]$Value,

        [Parameter(Mandatory)]
        [string]$Path
    )

    $Value | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $Path -Encoding UTF8
}

function Get-RequiredFile {
    param(
        [Parameter(Mandatory)]
        [string]$Directory,

        [Parameter(Mandatory)]
        [string]$Filter,

        [Parameter(Mandatory)]
        [string]$Label
    )

    $matches = @(Get-ChildItem -LiteralPath $Directory -File -Filter $Filter)
    if ($matches.Count -ne 1) {
        throw "Expected exactly one $Label in $Directory, found $($matches.Count)."
    }
    return $matches[0]
}

function Get-FileHashValue {
    param([Parameter(Mandatory)][string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Invoke-SilentOnce {
    param(
        [Parameter(Mandatory)]
        [string]$Step,

        [Parameter(Mandatory)]
        [string]$Executable,

        [Parameter(Mandatory)]
        [string[]]$Arguments,

        [Parameter(Mandatory)]
        [int]$Timeout
    )

    $process = Start-Process -FilePath $Executable -ArgumentList $Arguments -PassThru
    try {
        if (-not $process.WaitForExit($Timeout * 1000)) {
            $process.Kill()
            throw "$Step timed out after $Timeout seconds."
        }
        if ($process.ExitCode -ne 0) {
            throw "$Step exited with code $($process.ExitCode)."
        }
    }
    finally {
        $process.Dispose()
    }
}

function Wait-ForPath {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [DateTimeOffset]$Deadline,

        [switch]$Absent
    )

    do {
        if ((Test-Path -LiteralPath $Path) -xor $Absent) {
            return
        }
        Start-Sleep -Milliseconds 250
    }
    while ([DateTimeOffset]::UtcNow -lt $Deadline)

    $expectation = if ($Absent) { 'absent' } else { 'present' }
    throw "Timed out waiting for $Path to become $expectation."
}

function Assert-FileHash {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [string]$ExpectedHash,

        [Parameter(Mandatory)]
        [string]$Label
    )

    $actualHash = Get-FileHashValue -Path $Path
    if ($actualHash -ne $ExpectedHash) {
        throw "$Label hash mismatch. Expected $ExpectedHash, found $actualHash."
    }
    return $actualHash
}

function ConvertTo-RelativePath {
    param(
        [Parameter(Mandatory)]
        [string]$Root,

        [Parameter(Mandatory)]
        [string]$Path
    )

    $relative = [IO.Path]::GetRelativePath($Root, $Path)
    return $relative.Replace('\', '/')
}

function Get-StreamHash {
    param([Parameter(Mandatory)][IO.Stream]$Stream)

    $hashAlgorithm = [Security.Cryptography.SHA256]::Create()
    try {
        return [BitConverter]::ToString($hashAlgorithm.ComputeHash($Stream)).Replace('-', '')
    }
    finally {
        $hashAlgorithm.Dispose()
    }
}

function Get-PayloadCustody {
    param(
        [Parameter(Mandatory)]
        [string]$NupkgPath,

        [Parameter(Mandatory)]
        [string]$InstalledCurrentDirectory,

        [Parameter(Mandatory)]
        [string]$OutputPath
    )

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($NupkgPath)
    $expected = [Collections.Generic.Dictionary[string, string]]::new(
        [StringComparer]::OrdinalIgnoreCase)
    $mismatches = [Collections.Generic.List[object]]::new()
    try {
        foreach ($entry in $archive.Entries) {
            if (-not $entry.FullName.StartsWith('lib/app/', [StringComparison]::OrdinalIgnoreCase) -or
                [string]::IsNullOrEmpty($entry.Name)) {
                continue
            }

            $relative = $entry.FullName.Substring('lib/app/'.Length)
            $stream = $entry.Open()
            try {
                $expectedHash = Get-StreamHash -Stream $stream
            }
            finally {
                $stream.Dispose()
            }
            $expected[$relative] = $expectedHash

            $installedPath = Join-Path $InstalledCurrentDirectory $relative.Replace('/', '\')
            if (-not (Test-Path -LiteralPath $installedPath -PathType Leaf)) {
                $mismatches.Add([PSCustomObject]@{
                    relativePath = $relative
                    kind = 'missing'
                    expectedHash = $expectedHash
                })
                continue
            }

            $actualHash = Get-FileHashValue -Path $installedPath
            if ($actualHash -ne $expectedHash) {
                $mismatches.Add([PSCustomObject]@{
                    relativePath = $relative
                    kind = 'hash-mismatch'
                    expectedHash = $expectedHash
                    actualHash = $actualHash
                })
            }
        }
    }
    finally {
        $archive.Dispose()
    }

    $installedFiles = @(Get-ChildItem -LiteralPath $InstalledCurrentDirectory -File -Recurse)
    $extras = [Collections.Generic.List[object]]::new()
    foreach ($installedFile in $installedFiles) {
        $relative = ConvertTo-RelativePath -Root $InstalledCurrentDirectory -Path $installedFile.FullName
        if (-not $expected.ContainsKey($relative)) {
            $extras.Add([PSCustomObject]@{
                relativePath = $relative
                kind = 'installed-only'
                hash = Get-FileHashValue -Path $installedFile.FullName
            })
        }
    }

    $requiredAssemblies = @(
        'MediaMatch.App.dll',
        'MediaMatch.Core.dll',
        'MediaMatch.Application.dll',
        'MediaMatch.Infrastructure.dll'
    )
    $assemblyHashes = [ordered]@{}
    foreach ($assembly in $requiredAssemblies) {
        $assemblyPath = Join-Path $InstalledCurrentDirectory $assembly
        if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) {
            $mismatches.Add([PSCustomObject]@{
                relativePath = $assembly
                kind = 'missing-required-assembly'
            })
            continue
        }
        $assemblyHashes[$assembly] = Get-FileHashValue -Path $assemblyPath
    }

    $licensePath = Join-Path $InstalledCurrentDirectory 'LICENSE.txt'
    $exePath = Join-Path $InstalledCurrentDirectory 'MediaMatch.App.exe'
    $productVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($exePath).ProductVersion
    $matchedCount = $expected.Count - @($mismatches | Where-Object {
        $_.kind -in @('missing', 'hash-mismatch')
    }).Count
    $result = [PSCustomObject]@{
        packageFileCount = $expected.Count
        installedFileCount = $installedFiles.Count
        matchedFileCount = $matchedCount
        mismatchCount = @($mismatches).Count
        mismatches = $mismatches.ToArray()
        exclusionCount = $extras.Count
        exclusions = $extras.ToArray()
        licensePresent = Test-Path -LiteralPath $licensePath -PathType Leaf
        assemblyHashes = $assemblyHashes
        installedExeProductVersion = $productVersion
    }
    Write-JsonFile -Value $result -Path $OutputPath

    if ($mismatches.Count -ne 0) {
        throw "Payload custody failed with $($mismatches.Count) missing or mismatched files."
    }
    if (-not $result.licensePresent) {
        throw 'Payload custody failed because installed LICENSE.txt is missing.'
    }
    if ($productVersion -notmatch '^0\.3\.0-preview\.2\+') {
        throw "Installed executable has unexpected ProductVersion '$productVersion'."
    }
    return $result
}

function Find-ByAutomationId {
    param(
        [Parameter(Mandatory)]
        [System.Windows.Automation.AutomationElement]$Root,

        [Parameter(Mandatory)]
        [string]$AutomationId
    )

    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
        $AutomationId)
    return $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Wait-ForInstalledWindow {
    param(
        [Parameter(Mandatory)]
        [Diagnostics.Process]$Process,

        [Parameter(Mandatory)]
        [DateTimeOffset]$Deadline
    )

    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty,
        $Process.Id)
    while ([DateTimeOffset]::UtcNow -lt $Deadline) {
        if ($Process.HasExited) {
            throw "Installed app exited with code $($Process.ExitCode) before its window appeared."
        }
        $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
            [System.Windows.Automation.TreeScope]::Children,
            $condition)
        foreach ($candidate in $windows) {
            if ([string]$candidate.Current.Name -eq 'Media Match') {
                return $candidate
            }
        }
        Start-Sleep -Milliseconds 200
    }
    throw "Timed out waiting for the installed Media Match window owned by PID $($Process.Id)."
}

function Invoke-UiaCheck {
    param(
        [Parameter(Mandatory)]
        [string]$Executable,

        [Parameter(Mandatory)]
        [string]$OutputPath,

        [Parameter(Mandatory)]
        [int]$Timeout
    )

    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    $process = Start-Process -FilePath $Executable -PassThru
    try {
        $window = Wait-ForInstalledWindow -Process $process `
            -Deadline ([DateTimeOffset]::UtcNow.AddSeconds($Timeout))
        Start-Sleep -Milliseconds 2500

        $requiredIds = @(
            'MainWindow',
            'MainNavigationHome',
            'MainNavigationHistory',
            'MainNavigationAbout',
            'MainNavigationSettings',
            'AddFilesButton',
            'MatchPreviewButton',
            'RenameActionSelector',
            'RenameApplyButton',
            'WorkflowGuidanceBar'
        )
        $automationResults = [Collections.Generic.List[object]]::new()
        foreach ($automationId in $requiredIds) {
            $element = if ($automationId -eq 'MainWindow') {
                $window
            }
            else {
                Find-ByAutomationId -Root $window -AutomationId $automationId
            }
            $automationResults.Add([PSCustomObject]@{
                automationId = $automationId
                found = $null -ne $element
                name = if ($null -ne $element) { [string]$element.Current.Name } else { $null }
                isEnabled = if ($null -ne $element) { [bool]$element.Current.IsEnabled } else { $null }
            })
        }
        $missing = @($automationResults | Where-Object { -not $_.found })
        if ($missing.Count -ne 0) {
            throw "UIA check is missing AutomationId(s): $($missing.automationId -join ', ')."
        }

        $match = Find-ByAutomationId -Root $window -AutomationId 'MatchPreviewButton'
        $apply = Find-ByAutomationId -Root $window -AutomationId 'RenameApplyButton'
        if ($match.Current.IsEnabled -or $apply.Current.IsEnabled) {
            throw "UIA empty state expected Match and Apply disabled; Match=$($match.Current.IsEnabled), Apply=$($apply.Current.IsEnabled)."
        }

        $title = [string]$window.Current.Name
        $windowPattern = [System.Windows.Automation.WindowPattern]$window.GetCurrentPattern(
            [System.Windows.Automation.WindowPattern]::Pattern)
        $windowPattern.Close()
        if (-not $process.WaitForExit([Math]::Min($Timeout, 15) * 1000)) {
            throw 'Installed app did not close gracefully within 15 seconds.'
        }

        $result = [PSCustomObject]@{
            success = $true
            title = $title
            processExitCode = $process.ExitCode
            automationIds = $automationResults.ToArray()
            matchEnabled = [bool]$match.Current.IsEnabled
            applyEnabled = [bool]$apply.Current.IsEnabled
            closedGracefully = $true
        }
        Write-JsonFile -Value $result -Path $OutputPath
        return $result
    }
    finally {
        if (-not $process.HasExited) {
            $process.Kill()
            $process.WaitForExit()
        }
        $process.Dispose()
    }
}

function Invoke-GuestUpgradeTest {
    param(
        [Parameter(Mandatory)]
        [string]$Preview1Path,

        [Parameter(Mandatory)]
        [string]$Preview2Path,

        [Parameter(Mandatory)]
        [string]$EvidencePath,

        [Parameter(Mandatory)]
        [int]$Timeout
    )

    if (-not (Test-WindowsSandbox)) {
        throw 'GuestMode is available only inside Windows Sandbox. Host execution is refused.'
    }

    $script:CurrentUpgradeStep = 'preflight asset validation'
    New-Item -ItemType Directory -Path $EvidencePath -Force | Out-Null
    $preview1Setup = Get-RequiredFile -Directory $Preview1Path `
        -Filter '*-Setup.exe' -Label 'preview.1 Setup.exe'
    $preview2Setup = Get-RequiredFile -Directory $Preview2Path `
        -Filter '*-Setup.exe' -Label 'preview.2 Setup.exe'
    $preview2Package = Get-RequiredFile -Directory $Preview2Path `
        -Filter '*-full.nupkg' -Label 'preview.2 full nupkg'
    $preview2Releases = Get-RequiredFile -Directory $Preview2Path `
        -Filter 'RELEASES-*' -Label 'preview.2 RELEASES file'

    $preview1SetupHash = Assert-FileHash -Path $preview1Setup.FullName `
        -ExpectedHash $Preview1SetupHash -Label 'Preserved preview.1 Setup.exe'
    $releaseHashes = [ordered]@{
        preview1Setup = $preview1SetupHash
        preview2Setup = Get-FileHashValue -Path $preview2Setup.FullName
        preview2Nupkg = Get-FileHashValue -Path $preview2Package.FullName
        preview2Releases = Get-FileHashValue -Path $preview2Releases.FullName
    }
    Write-JsonFile -Value $releaseHashes -Path (Join-Path $EvidencePath 'release-hashes.json')

    $desktopDirectory = Join-Path $env:LOCALAPPDATA 'MediaMatch.Desktop'
    $dataDirectory = Join-Path $env:LOCALAPPDATA 'MediaMatch'
    $currentDirectory = Join-Path $desktopDirectory 'current'
    $installedExe = Join-Path $currentDirectory 'MediaMatch.App.exe'
    $updateExe = Join-Path $desktopDirectory 'Update.exe'

    $script:CurrentUpgradeStep = 'preview.1 install'
    Invoke-SilentOnce -Step 'Preview.1 install' -Executable $preview1Setup.FullName `
        -Arguments @('--silent') -Timeout $Timeout
    Wait-ForPath -Path $installedExe `
        -Deadline ([DateTimeOffset]::UtcNow.AddSeconds(30))
    Write-JsonFile -Value ([PSCustomObject]@{
        success = $true
        setup = $preview1Setup.FullName
        sha256 = $preview1SetupHash
        installedExe = $installedExe
    }) -Path (Join-Path $EvidencePath 'install-preview1.json')

    $script:CurrentUpgradeStep = 'sentinel seeding'
    New-Item -ItemType Directory -Path $dataDirectory -Force | Out-Null
    $settingsPath = Join-Path $dataDirectory 'settings.json'
    $undoPath = Join-Path $dataDirectory 'undo.json'
    $settingsSentinel = @'
{
  "themeMode": 0,
  "fontScale": 1,
  "sentinel": "MEDIAMATCH-PREVIEW-UPGRADE-SETTINGS-SENTINEL"
}
'@
    $undoSentinel = 'MEDIAMATCH-PREVIEW-UPGRADE-UNDO-SENTINEL'
    $settingsSentinel | Set-Content -LiteralPath $settingsPath -Encoding UTF8 -NoNewline
    $undoSentinel | Set-Content -LiteralPath $undoPath -Encoding UTF8 -NoNewline
    $sentinelHashes = [ordered]@{
        settingsBefore = Get-FileHashValue -Path $settingsPath
        undoBefore = Get-FileHashValue -Path $undoPath
    }

    $script:CurrentUpgradeStep = 'preview.2 install over preview.1'
    Invoke-SilentOnce -Step 'Preview.2 install over preview.1' -Executable $preview2Setup.FullName `
        -Arguments @('--silent') -Timeout $Timeout
    Wait-ForPath -Path $installedExe `
        -Deadline ([DateTimeOffset]::UtcNow.AddSeconds(30))
    $script:CurrentUpgradeStep = 'sentinel verification after upgrade'
    $sentinelHashes.settingsAfterUpgrade = Get-FileHashValue -Path $settingsPath
    $sentinelHashes.undoAfterUpgrade = Get-FileHashValue -Path $undoPath
    $sentinelHashes.unchangedAfterUpgrade =
        $sentinelHashes.settingsAfterUpgrade -eq $sentinelHashes.settingsBefore -and
        $sentinelHashes.undoAfterUpgrade -eq $sentinelHashes.undoBefore
    Write-JsonFile -Value $sentinelHashes -Path (Join-Path $EvidencePath 'sentinels-after-upgrade.json')
    if (-not $sentinelHashes.unchangedAfterUpgrade) {
        throw 'Sentinels changed during the preview.2 upgrade.'
    }
    Write-JsonFile -Value ([PSCustomObject]@{
        success = $true
        setup = $preview2Setup.FullName
        sha256 = $releaseHashes.preview2Setup
        installedExe = $installedExe
    }) -Path (Join-Path $EvidencePath 'install-preview2.json')

    $script:CurrentUpgradeStep = 'payload custody verification'
    $custody = Get-PayloadCustody -NupkgPath $preview2Package.FullName `
        -InstalledCurrentDirectory $currentDirectory `
        -OutputPath (Join-Path $EvidencePath 'custody.json')

    $script:CurrentUpgradeStep = 'installed UIA smoke and graceful close'
    $uia = Invoke-UiaCheck -Executable $installedExe `
        -OutputPath (Join-Path $EvidencePath 'uia.json') -Timeout $Timeout

    $script:CurrentUpgradeStep = 'uninstall'
    if (-not (Test-Path -LiteralPath $updateExe -PathType Leaf)) {
        throw 'Uninstall step failed: MediaMatch.Desktop Update.exe was not present.'
    }
    Invoke-SilentOnce -Step 'Uninstall' -Executable $updateExe `
        -Arguments @('--uninstall', '--silent') -Timeout $Timeout
    Wait-ForPath -Path $desktopDirectory -Absent `
        -Deadline ([DateTimeOffset]::UtcNow.AddSeconds(30))
    $script:CurrentUpgradeStep = 'sentinel verification after uninstall'
    $sentinelHashes.settingsAfterUninstall = Get-FileHashValue -Path $settingsPath
    $sentinelHashes.undoAfterUninstall = Get-FileHashValue -Path $undoPath
    $sentinelHashes.unchangedAfterUninstall =
        $sentinelHashes.settingsAfterUninstall -eq $sentinelHashes.settingsBefore -and
        $sentinelHashes.undoAfterUninstall -eq $sentinelHashes.undoBefore
    Write-JsonFile -Value $sentinelHashes -Path (Join-Path $EvidencePath 'sentinels-final.json')
    if (-not $sentinelHashes.unchangedAfterUninstall) {
        throw 'Sentinels changed during uninstall.'
    }
    Write-JsonFile -Value ([PSCustomObject]@{
        success = $true
        mediaMatchDesktopRemoved = -not (Test-Path -LiteralPath $desktopDirectory)
        sentinelSettingsUnchanged = $sentinelHashes.unchangedAfterUninstall
        sentinelUndoUnchanged = $sentinelHashes.unchangedAfterUninstall
    }) -Path (Join-Path $EvidencePath 'uninstall.json')

    $completion = [PSCustomObject]@{
        success = $true
        sandbox = $true
        preview1SetupHash = $releaseHashes.preview1Setup
        preview2SetupHash = $releaseHashes.preview2Setup
        preview2NupkgHash = $releaseHashes.preview2Nupkg
        preview2ReleasesHash = $releaseHashes.preview2Releases
        installedProductVersion = $custody.installedExeProductVersion
        packageFileCount = $custody.packageFileCount
        installedFileCount = $custody.installedFileCount
        matchedFileCount = $custody.matchedFileCount
        mismatchCount = $custody.mismatchCount
        exclusionCount = $custody.exclusionCount
        licensePresent = $custody.licensePresent
        assemblyHashes = $custody.assemblyHashes
        sentinelsUnchangedAfterUpgrade = $sentinelHashes.unchangedAfterUpgrade
        sentinelsUnchangedAfterUninstall = $sentinelHashes.unchangedAfterUninstall
        uiaTitle = $uia.title
        matchEnabled = $uia.matchEnabled
        applyEnabled = $uia.applyEnabled
        closedGracefully = $uia.closedGracefully
        desktopRemoved = -not (Test-Path -LiteralPath $desktopDirectory)
        freshInstallChecked = $false
        freshInstallSkippedReason = 'Not attempted after required upgrade/uninstall sequence; release lead marked this as time-optional.'
    }
    Write-JsonFile -Value $completion -Path (Join-Path $EvidencePath 'upgrade-completion.json')
}

function Invoke-HostUpgradeTest {
    param(
        [Parameter(Mandatory)]
        [string]$Preview1Path,

        [Parameter(Mandatory)]
        [string]$Preview2Path,

        [Parameter(Mandatory)]
        [string]$EvidencePath,

        [Parameter(Mandatory)]
        [int]$Timeout
    )

    if (Test-WindowsSandbox) {
        throw 'Host mode cannot run inside Windows Sandbox.'
    }
    $Preview1Path = (Resolve-Path -LiteralPath $Preview1Path -ErrorAction Stop).Path
    $Preview2Path = (Resolve-Path -LiteralPath $Preview2Path -ErrorAction Stop).Path
    $preview1Setup = Get-RequiredFile -Directory $Preview1Path `
        -Filter '*-Setup.exe' -Label 'preview.1 Setup.exe'
    [void](Assert-FileHash -Path $preview1Setup.FullName `
        -ExpectedHash $Preview1SetupHash -Label 'Preserved preview.1 Setup.exe')
    [void](Get-RequiredFile -Directory $Preview2Path -Filter '*-Setup.exe' -Label 'preview.2 Setup.exe')
    [void](Get-RequiredFile -Directory $Preview2Path -Filter '*-full.nupkg' -Label 'preview.2 full nupkg')
    [void](Get-RequiredFile -Directory $Preview2Path -Filter 'RELEASES-*' -Label 'preview.2 RELEASES file')

    New-Item -ItemType Directory -Path $EvidencePath -Force | Out-Null
    $EvidencePath = (Resolve-Path -LiteralPath $EvidencePath).Path
    if (@(Get-ChildItem -LiteralPath $EvidencePath -Force).Count -ne 0) {
        throw "Output directory must be empty: $EvidencePath"
    }
    $sandboxProcesses = @(Get-Process `
        -Name WindowsSandbox, WindowsSandboxRemoteSession, WindowsSandboxServer `
        -ErrorAction SilentlyContinue)
    if ($sandboxProcesses.Count -ne 0) {
        throw 'A Windows Sandbox guest is already running. This harness starts only its own disposable guest.'
    }

    $templatePath = Join-Path $PSScriptRoot 'sandbox-upgrade.wsb.template'
    $escapeXml = { param($Value) [Security.SecurityElement]::Escape([string]$Value) }
    $configuration = Get-Content -LiteralPath $templatePath -Raw
    $configuration = $configuration.Replace('{{SCRIPTS_DIRECTORY}}', (& $escapeXml $PSScriptRoot))
    $configuration = $configuration.Replace('{{PREVIEW1_DIRECTORY}}', (& $escapeXml $Preview1Path))
    $configuration = $configuration.Replace('{{PREVIEW2_DIRECTORY}}', (& $escapeXml $Preview2Path))
    $configuration = $configuration.Replace('{{OUTPUT_DIRECTORY}}', (& $escapeXml $EvidencePath))
    $configurationPath = Join-Path $env:TEMP (
        'mediamatch-sandbox-upgrade-{0}.wsb' -f [Guid]::NewGuid().ToString('N'))
    $configuration | Set-Content -LiteralPath $configurationPath -Encoding UTF8

    $launcher = $null
    try {
        $launcher = Start-Process -FilePath $configurationPath -PassThru
        $deadline = [DateTimeOffset]::UtcNow.AddSeconds($Timeout)
        $completionPath = Join-Path $EvidencePath 'upgrade-completion.json'
        $failurePath = Join-Path $EvidencePath 'failure.json'
        $guestStarted = $false
        $startupDeadline = [DateTimeOffset]::UtcNow.AddSeconds(60)
        while (-not (Test-Path -LiteralPath $completionPath) -and
            -not (Test-Path -LiteralPath $failurePath) -and
            [DateTimeOffset]::UtcNow -lt $deadline) {
            $active = @(Get-Process `
                -Name WindowsSandbox, WindowsSandboxRemoteSession, WindowsSandboxServer `
                -ErrorAction SilentlyContinue)
            if ($active.Count -gt 0) {
                $guestStarted = $true
            }
            elseif ($guestStarted -or [DateTimeOffset]::UtcNow -ge $startupDeadline) {
                throw 'Windows Sandbox exited before writing upgrade evidence.'
            }
            Start-Sleep -Milliseconds 500
        }

        if (Test-Path -LiteralPath $failurePath) {
            $failure = Get-Content -LiteralPath $failurePath -Raw | ConvertFrom-Json
            throw "Sandbox upgrade test failed: $($failure.step): $($failure.error)"
        }
        if (-not (Test-Path -LiteralPath $completionPath)) {
            throw "Timed out after $Timeout seconds waiting for upgrade evidence."
        }
        Get-Content -LiteralPath $completionPath -Raw
    }
    finally {
        $owned = @(Get-Process `
            -Name WindowsSandbox, WindowsSandboxRemoteSession, WindowsSandboxServer `
            -ErrorAction SilentlyContinue)
        foreach ($process in $owned) {
            try {
                Stop-Process -Id $process.Id -Force -ErrorAction Stop
            }
            catch {
                # The guest may have completed its own shutdown between enumeration and stop.
            }
        }
        if ($null -ne $launcher) {
            $launcher.Dispose()
        }
        Remove-Item -LiteralPath $configurationPath -Force -ErrorAction SilentlyContinue
    }
}

if ($GuestMode) {
    $script:CurrentUpgradeStep = 'sandbox initialization'
    try {
        Invoke-GuestUpgradeTest -Preview1Path $Preview1ReleaseDirectory `
            -Preview2Path $Preview2ReleaseDirectory -EvidencePath $OutputDirectory `
            -Timeout $TimeoutSeconds
    }
    catch {
        try {
            New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
            Write-JsonFile -Value ([PSCustomObject]@{
                success = $false
                sandbox = (Test-WindowsSandbox)
                step = $script:CurrentUpgradeStep
                error = $_.Exception.Message
                stack = $_.ScriptStackTrace
            }) -Path (Join-Path $OutputDirectory 'failure.json')
        }
        catch {
            # A mapped-output failure is terminal; there is no safe alternate evidence path.
        }
        exit 1
    }
    finally {
        if (Test-WindowsSandbox) {
            Start-Process -FilePath (Join-Path $env:WINDIR 'System32\shutdown.exe') `
                -ArgumentList @('/s', '/t', '2', '/f') | Out-Null
        }
    }
}
else {
    Invoke-HostUpgradeTest -Preview1Path $Preview1ReleaseDirectory `
        -Preview2Path $Preview2ReleaseDirectory -EvidencePath $OutputDirectory `
        -Timeout $TimeoutSeconds
}
