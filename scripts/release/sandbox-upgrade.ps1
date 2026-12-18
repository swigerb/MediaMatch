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

    [switch]$CompatibilityFixtureTest,

    [string]$FixtureNupkg,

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

    $matchingFiles = @(Get-ChildItem -LiteralPath $Directory -File -Filter $Filter)
    if ($matchingFiles.Count -ne 1) {
        throw "Expected exactly one $Label in $Directory, found $($matchingFiles.Count)."
    }
    return $matchingFiles[0]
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

    $normalizedRoot = [IO.Path]::GetFullPath($Root).TrimEnd([char[]]@('\', '/')) + '\'
    $normalizedPath = [IO.Path]::GetFullPath($Path)
    if (-not $normalizedPath.StartsWith($normalizedRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path '$normalizedPath' is not beneath root '$normalizedRoot'."
    }
    $relative = $normalizedPath.Substring($normalizedRoot.Length)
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

function Get-VelopackChannel {
    param(
        [Parameter(Mandatory)]
        [string]$Xml,

        [Parameter(Mandatory)]
        [string]$Source
    )

    try {
        $document = [xml]$Xml
    }
    catch {
        throw "$Source is not valid sq.version XML: $($_.Exception.Message)"
    }

    $channelNode = $document.SelectSingleNode(
        "/*[local-name()='package']/*[local-name()='metadata']/*[local-name()='channel']")
    $packageChannel = if ($null -eq $channelNode) { '' } else { $channelNode.InnerText.Trim() }
    if ([string]::IsNullOrWhiteSpace($packageChannel)) {
        throw "$Source is missing the required package/metadata/channel element in sq.version."
    }
    return $packageChannel
}

function Get-PayloadCustody {
    param(
        [Parameter(Mandatory)]
        [string]$NupkgPath,

        [Parameter(Mandatory)]
        [string]$InstalledCurrentDirectory,

        [Parameter(Mandatory)]
        [string]$OutputPath,

        [switch]$RequireUpdaterTransform
    )

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($NupkgPath)
    $expected = [Collections.Generic.Dictionary[string, string]]::new(
        [StringComparer]::OrdinalIgnoreCase)
    $mismatches = [Collections.Generic.List[object]]::new()
    $packageOnlyExclusions = @(
        'MediaMatch.App_ExecutionStub.exe',
        'Squirrel.exe'
    )
    $exclusions = [Collections.Generic.List[object]]::new()
    $matchedCount = 0
    $squirrelPackageHash = $null
    $packageVelopackChannel = $null
    $installedVelopackChannel = $null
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
            if ($relative.Equals('Squirrel.exe', [StringComparison]::OrdinalIgnoreCase)) {
                $squirrelPackageHash = $expectedHash
            }
            if ($relative.Equals('sq.version', [StringComparison]::OrdinalIgnoreCase)) {
                $metadataStream = $entry.Open()
                $metadataReader = [IO.StreamReader]::new($metadataStream)
                try {
                    $packageVelopackChannel = Get-VelopackChannel `
                        -Xml $metadataReader.ReadToEnd() `
                        -Source $NupkgPath
                }
                finally {
                    $metadataReader.Dispose()
                }
            }

            $installedPath = Join-Path $InstalledCurrentDirectory $relative.Replace('/', '\')
            if (-not (Test-Path -LiteralPath $installedPath -PathType Leaf)) {
                if ($relative -in $packageOnlyExclusions) {
                    $exclusions.Add([PSCustomObject]@{
                        relativePath = $relative
                        kind = 'velopack-package-only'
                        reason = 'Velopack install-control stub is intentionally not copied into current.'
                        expectedHash = $expectedHash
                    })
                    continue
                }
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
            else {
                $matchedCount++
                if ($relative.Equals('sq.version', [StringComparison]::OrdinalIgnoreCase)) {
                    try {
                        $installedVelopackChannel = Get-VelopackChannel `
                            -Xml (Get-Content -LiteralPath $installedPath -Raw -ErrorAction Stop) `
                            -Source $installedPath
                    }
                    catch {
                        throw "Installed sq.version validation failed: $($_.Exception.Message)"
                    }
                    if ($installedVelopackChannel -cne $packageVelopackChannel) {
                        throw "Installed sq.version channel '$installedVelopackChannel' " +
                            "does not equal package channel '$packageVelopackChannel'."
                    }
                    $exclusions.Add([PSCustomObject]@{
                        relativePath = $relative
                        kind = 'velopack-version-metadata'
                        reason = 'Velopack metadata retained in current and verified by hash.'
                        expectedHash = $expectedHash
                        actualHash = $actualHash
                    })
                }
            }
        }
    }
    finally {
        $archive.Dispose()
    }

    $installedFiles = @(Get-ChildItem -LiteralPath $InstalledCurrentDirectory -File -Recurse)
    foreach ($installedFile in $installedFiles) {
        $relative = ConvertTo-RelativePath -Root $InstalledCurrentDirectory -Path $installedFile.FullName
        if (-not $expected.ContainsKey($relative)) {
            $exclusions.Add([PSCustomObject]@{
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
    $updateExeHash = $null
    $transformedUpdaterVerified = $null
    if ($RequireUpdaterTransform) {
        if ([string]::IsNullOrWhiteSpace($squirrelPackageHash)) {
            $mismatches.Add([PSCustomObject]@{
                relativePath = 'Squirrel.exe'
                kind = 'missing-package-updater-hash'
            })
        }
        $updateExePath = Join-Path (Split-Path $InstalledCurrentDirectory -Parent) 'Update.exe'
        if (-not (Test-Path -LiteralPath $updateExePath -PathType Leaf)) {
            $mismatches.Add([PSCustomObject]@{
                relativePath = 'Update.exe'
                kind = 'missing-installed-updater'
            })
        }
        else {
            $updateExeHash = Get-FileHashValue -Path $updateExePath
            $transformedUpdaterVerified = $updateExeHash -eq $squirrelPackageHash
            if (-not $transformedUpdaterVerified) {
                $mismatches.Add([PSCustomObject]@{
                    relativePath = 'Update.exe'
                    kind = 'transformed-updater-hash-mismatch'
                    expectedHash = $squirrelPackageHash
                    actualHash = $updateExeHash
                })
            }
        }
    }
    $result = [PSCustomObject]@{
        packageFileCount = $expected.Count
        installedFileCount = $installedFiles.Count
        matchedFileCount = $matchedCount
        mismatchCount = @($mismatches).Count
        mismatches = $mismatches.ToArray()
        exclusionCount = $exclusions.Count
        exclusions = $exclusions.ToArray()
        licensePresent = Test-Path -LiteralPath $licensePath -PathType Leaf
        assemblyHashes = $assemblyHashes
        installedExeProductVersion = $productVersion
        squirrelPackageHash = $squirrelPackageHash
        updateExeHash = $updateExeHash
        transformedUpdaterVerified = $transformedUpdaterVerified
        packageVelopackChannel = $packageVelopackChannel
        installedVelopackChannel = $installedVelopackChannel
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

function Invoke-CompatibilityFixtureTest {
    param(
        [Parameter(Mandatory)]
        [string]$NupkgPath,

        [Parameter(Mandatory)]
        [string]$EvidencePath
    )

    if (Test-WindowsSandbox) {
        throw 'Compatibility fixture mode must run on the host with Windows PowerShell 5.1.'
    }
    if ($PSVersionTable.PSEdition -and $PSVersionTable.PSEdition -ne 'Desktop') {
        throw "Compatibility fixture mode requires Windows PowerShell 5.1 Desktop; found $($PSVersionTable.PSEdition)."
    }
    if ($PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -ne 1) {
        throw "Compatibility fixture mode requires Windows PowerShell 5.1; found $($PSVersionTable.PSVersion)."
    }

    $NupkgPath = (Resolve-Path -LiteralPath $NupkgPath -ErrorAction Stop).Path
    New-Item -ItemType Directory -Path $EvidencePath -Force | Out-Null
    $EvidencePath = (Resolve-Path -LiteralPath $EvidencePath).Path
    if (@(Get-ChildItem -LiteralPath $EvidencePath -Force).Count -ne 0) {
        throw "Compatibility fixture output directory must be empty: $EvidencePath"
    }

    $fixtureRoot = Join-Path $env:TEMP (
        'mediamatch-upgrade-fixture-{0}' -f [Guid]::NewGuid().ToString('N'))
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    try {
        $extracted = Join-Path $fixtureRoot 'extracted'
        $installed = Join-Path $fixtureRoot 'installed-current'
        New-Item -ItemType Directory -Path $fixtureRoot -Force | Out-Null
        [IO.Compression.ZipFile]::ExtractToDirectory($NupkgPath, $extracted)
        $packageRoot = Join-Path $extracted 'lib\app'
        New-Item -ItemType Directory -Path $installed -Force | Out-Null
        Get-ChildItem -LiteralPath $packageRoot -Force |
            Copy-Item -Destination $installed -Recurse -Force

        $settingsPath = Join-Path $fixtureRoot 'settings.json'
        $undoPath = Join-Path $fixtureRoot 'undo.json'
        '{"sentinel":"SETTINGS-FIXTURE"}' | Set-Content -LiteralPath $settingsPath -Encoding UTF8 -NoNewline
        'UNDO-FIXTURE' | Set-Content -LiteralPath $undoPath -Encoding UTF8 -NoNewline
        $settingsHashBefore = Get-FileHashValue -Path $settingsPath
        $undoHashBefore = Get-FileHashValue -Path $undoPath

        $matchingPath = Join-Path $EvidencePath 'matching-custody.json'
        $matching = Get-PayloadCustody -NupkgPath $NupkgPath `
            -InstalledCurrentDirectory $installed -OutputPath $matchingPath
        if ($matching.mismatchCount -ne 0 -or $matching.matchedFileCount -ne $matching.packageFileCount) {
            throw 'The matching fixture did not produce full payload custody.'
        }
        if (-not $matching.licensePresent) {
            throw 'The matching fixture did not detect LICENSE.txt.'
        }

        $settingsHashAfter = Get-FileHashValue -Path $settingsPath
        $undoHashAfter = Get-FileHashValue -Path $undoPath
        if ($settingsHashAfter -ne $settingsHashBefore -or $undoHashAfter -ne $undoHashBefore) {
            throw 'Sentinel hash helpers changed fixture sentinel files.'
        }

        $squirrelPath = Join-Path $installed 'Squirrel.exe'
        $fixtureUpdatePath = Join-Path (Split-Path $installed -Parent) 'Update.exe'
        Copy-Item -LiteralPath $squirrelPath -Destination $fixtureUpdatePath -Force
        Remove-Item -LiteralPath $squirrelPath -Force
        Remove-Item -LiteralPath (Join-Path $installed 'MediaMatch.App_ExecutionStub.exe') -Force
        $transformedPath = Join-Path $EvidencePath 'transformed-custody.json'
        $transformed = Get-PayloadCustody -NupkgPath $NupkgPath `
            -InstalledCurrentDirectory $installed -OutputPath $transformedPath `
            -RequireUpdaterTransform
        if ($transformed.mismatchCount -ne 0 -or
            $transformed.matchedFileCount -ne 562 -or
            $transformed.exclusionCount -ne 3 -or
            -not $transformed.transformedUpdaterVerified) {
            throw 'The transformed Velopack fixture did not match expected 562/562 custody with three exclusions.'
        }

        $licensePath = Join-Path $installed 'LICENSE.txt'
        Add-Content -LiteralPath $licensePath -Value 'MUTATED-FIXTURE' -Encoding UTF8
        $mutatedPath = Join-Path $EvidencePath 'mutated-custody.json'
        $mutationDetected = $false
        $mutationMessage = $null
        try {
            [void](Get-PayloadCustody -NupkgPath $NupkgPath `
                -InstalledCurrentDirectory $installed -OutputPath $mutatedPath)
        }
        catch {
            $mutationDetected = $true
            $mutationMessage = $_.Exception.Message
        }
        if (-not $mutationDetected) {
            throw 'The mutated fixture was not detected as a custody mismatch.'
        }
        $mutated = Get-Content -LiteralPath $mutatedPath -Raw | ConvertFrom-Json
        if ($mutated.mismatchCount -lt 1) {
            throw 'The mutated fixture report did not record a mismatch.'
        }

        $proof = [PSCustomObject]@{
            success = $true
            powershellEdition = $PSVersionTable.PSEdition
            powershellVersion = [string]$PSVersionTable.PSVersion
            packageFileCount = $matching.packageFileCount
            matchingFileCount = $matching.matchedFileCount
            matchingMismatchCount = $matching.mismatchCount
            licenseDetected = $matching.licensePresent
            mutationDetected = $mutationDetected
            mutationMismatchCount = $mutated.mismatchCount
            mutationMessage = $mutationMessage
            transformedMatchedFileCount = $transformed.matchedFileCount
            transformedMismatchCount = $transformed.mismatchCount
            transformedExclusionCount = $transformed.exclusionCount
            transformedUpdaterVerified = $transformed.transformedUpdaterVerified
            squirrelPackageHash = $transformed.squirrelPackageHash
            updateExeHash = $transformed.updateExeHash
            sentinelSettingsHash = $settingsHashAfter
            sentinelUndoHash = $undoHashAfter
            nupkg = $NupkgPath
        }
        Write-JsonFile -Value $proof -Path (Join-Path $EvidencePath 'compatibility-fixture.json')
        return $proof
    }
    finally {
        if (Test-Path -LiteralPath $fixtureRoot) {
            Remove-Item -LiteralPath $fixtureRoot -Recurse -Force
        }
    }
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
        -OutputPath (Join-Path $EvidencePath 'custody.json') `
        -RequireUpdaterTransform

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
        squirrelPackageHash = $custody.squirrelPackageHash
        updateExeHash = $custody.updateExeHash
        transformedUpdaterVerified = $custody.transformedUpdaterVerified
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
                Write-Verbose `
                    "Windows Sandbox process $($process.Id) exited before it could be stopped."
            }
        }
        if ($null -ne $launcher) {
            $launcher.Dispose()
        }
        Remove-Item -LiteralPath $configurationPath -Force -ErrorAction SilentlyContinue
    }
}

if ($CompatibilityFixtureTest) {
    if ([string]::IsNullOrWhiteSpace($FixtureNupkg)) {
        throw 'Compatibility fixture mode requires -FixtureNupkg.'
    }
    Invoke-CompatibilityFixtureTest -NupkgPath $FixtureNupkg -EvidencePath $OutputDirectory
}
elseif ($GuestMode) {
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
            Write-Verbose `
                "Unable to write failure evidence to $OutputDirectory`: $($_.Exception.Message)"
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
