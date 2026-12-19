Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Describe 'Cross-platform archive verification' {
    BeforeAll {
        function Get-ArchiveVerificationScript {
            param(
                [Parameter(Mandatory)]
                [string]$Path
            )

            $lines = (Get-Content -LiteralPath $Path) -as [string[]]
            $stepIndex = [array]::IndexOf(
                $lines,
                '      - name: Verify extracted CLI archive')
            if ($stepIndex -lt 0) {
                throw 'Archive verification step was not found.'
            }

            $runIndex = -1
            for ($index = $stepIndex + 1; $index -lt $lines.Count; $index++) {
                if ($lines[$index] -eq '        run: |') {
                    $runIndex = $index
                    break
                }
                if ($lines[$index] -match '^\s{6}- name: ') {
                    break
                }
            }
            if ($runIndex -lt 0) {
                throw 'Archive verification step does not have a literal run block.'
            }

            $scriptLines = [Collections.Generic.List[string]]::new()
            for ($index = $runIndex + 1; $index -lt $lines.Count; $index++) {
                $line = $lines[$index]
                if ([string]::IsNullOrWhiteSpace($line)) {
                    $scriptLines.Add('')
                    continue
                }
                if ($line -notmatch '^(?: {10})(.*)$') {
                    break
                }
                $scriptLines.Add($Matches[1])
            }
            return $scriptLines -join "`n"
        }

        function Invoke-ArchiveVerification {
            param(
                [switch]$Native,
                [string[]]$RuntimeVersions = @('11.0.2'),
                [switch]$LowercaseLicenseEntry,
                [switch]$DuplicateLicenseEntry,
                [switch]$LowercaseThirdPartyLicenseEntry,
                [switch]$LowercaseExtractedThirdPartyLicenseDirectory,
                [switch]$LowercaseExecutableEntry
            )

            $stage = Join-Path $script:TestRoot 'stage'
            $archiveRoot = Join-Path $script:RunnerTemp 'mediamatch-cli-archives'
            New-Item -ItemType Directory -Force -Path $stage, $archiveRoot | Out-Null
            Copy-Item `
                -LiteralPath (Join-Path $script:RepoRoot 'LICENSE') `
                -Destination (Join-Path $stage 'LICENSE.txt')
            Copy-Item `
                -LiteralPath (Join-Path $script:RepoRoot 'THIRD_PARTY_NOTICES.md') `
                -Destination $stage
            Copy-Item `
                -LiteralPath (Join-Path $script:RepoRoot 'THIRD_PARTY_LICENSES') `
                -Destination $stage `
                -Recurse
            [IO.File]::WriteAllText(
                (Join-Path $stage 'MediaMatch.CLI.exe'),
                'synthetic executable')
            [IO.File]::WriteAllText(
                (Join-Path $stage 'MediaMatch.CLI.runtimeconfig.json'),
                '{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"11.0.0"}}}')
            if ($LowercaseLicenseEntry) {
                Rename-Item `
                    -LiteralPath (Join-Path $stage 'LICENSE.txt') `
                    -NewName 'license.txt'
            }
            if ($LowercaseThirdPartyLicenseEntry) {
                Rename-Item `
                    -LiteralPath (Join-Path $stage 'THIRD_PARTY_LICENSES') `
                    -NewName 'third_party_licenses'
            }
            if ($LowercaseExecutableEntry) {
                Rename-Item `
                    -LiteralPath (Join-Path $stage 'MediaMatch.CLI.exe') `
                    -NewName 'mediamatch.cli.exe'
            }

            Compress-Archive `
                -Path (Join-Path $stage '*') `
                -DestinationPath (Join-Path $archiveRoot 'MediaMatch-CLI-test.zip') `
                -Force
            if ($DuplicateLicenseEntry) {
                $archivePath = Join-Path $archiveRoot 'MediaMatch-CLI-test.zip'
                $zip = [IO.Compression.ZipFile]::Open(
                    $archivePath,
                    [IO.Compression.ZipArchiveMode]::Update)
                try {
                    $entry = $zip.CreateEntry('license.txt')
                    $writer = [IO.StreamWriter]::new($entry.Open())
                    try {
                        $writer.Write([IO.File]::ReadAllText((Join-Path $stage 'LICENSE.txt')))
                    }
                    finally {
                        $writer.Dispose()
                    }
                }
                finally {
                    $zip.Dispose()
                }
            }

            $fakeBin = Join-Path $script:TestRoot 'fake-bin'
            New-Item -ItemType Directory -Force -Path $fakeBin | Out-Null
            $fakeDotnetLines = @(
                '@echo off'
                'if "%~1"=="--list-runtimes" ('
            )
            foreach ($runtimeVersion in $RuntimeVersions) {
                $fakeDotnetLines +=
                    "  echo Microsoft.NETCore.App $runtimeVersion [fake-runtime-path]"
            }
            $fakeDotnetLines += @(
                '  exit /b 0'
                ')'
                'echo 11.0.101'
                'exit /b 0'
            )
            $fakeDotnetLines | Set-Content -LiteralPath (Join-Path $fakeBin 'dotnet.cmd')

            $source = $script:ArchiveVerificationScript `
                -replace '\$\{\{\s*matrix\.rid\s*\}\}', 'test' `
                -replace "'\$\{\{\s*matrix\.native\s*\}\}' -eq 'true'", "'false' -eq 'true'"
            $nativeValue = if ($Native) { '$true' } else { '$false' }
            $source = $source -replace
                '(\$requestedRuntimeVersion = \[version\]\$cliFrameworks\[0\]\.version)',
                "`$1`n`$native = $nativeValue"
            if ($LowercaseExtractedThirdPartyLicenseDirectory) {
                $pattern =
                    '(?m)^(\s*)Expand-Archive -LiteralPath \$archive -DestinationPath \$extracted -Force$'
                $replacement =
                    '$1Expand-Archive -LiteralPath $archive -DestinationPath $extracted -Force' +
                    "`n`$1Rename-Item -LiteralPath (Join-Path `$extracted 'THIRD_PARTY_LICENSES') " +
                    "-NewName 'third_party_licenses'"
                $source = $source -replace $pattern, $replacement
            }
            $scriptPath = Join-Path $script:TestRoot 'verify-archive.ps1'
            [IO.File]::WriteAllText($scriptPath, $source)

            $previousGitHubWorkspace = $env:GITHUB_WORKSPACE
            $previousRunnerTemp = $env:RUNNER_TEMP
            $previousEventName = $env:GITHUB_EVENT_NAME
            $previousPrHeadSha = $env:PR_HEAD_SHA
            $previousServerUrl = $env:GITHUB_SERVER_URL
            $previousRepository = $env:GITHUB_REPOSITORY
            $previousRunId = $env:GITHUB_RUN_ID
            $previousStepSummary = $env:GITHUB_STEP_SUMMARY
            $previousPath = $env:PATH
            Push-Location $script:RepoRoot
            try {
                $env:GITHUB_WORKSPACE = $script:RepoRoot
                $env:RUNNER_TEMP = $script:RunnerTemp
                $env:GITHUB_EVENT_NAME = 'pull_request'
                $env:PR_HEAD_SHA = 'b' * 40
                $env:GITHUB_SERVER_URL = 'https://github.com'
                $env:GITHUB_REPOSITORY = 'swigerb/MediaMatch'
                $env:GITHUB_RUN_ID = '123'
                $env:GITHUB_STEP_SUMMARY = Join-Path $script:TestRoot 'summary.md'
                $env:PATH = "$fakeBin;$env:PATH"
                try {
                    $output = & $scriptPath 2>&1 | Out-String
                    return [pscustomobject]@{ Succeeded = $true; Output = $output }
                }
                catch {
                    return [pscustomobject]@{
                        Succeeded = $false
                        Output = "$_`n$($_.ScriptStackTrace)"
                    }
                }
            }
            finally {
                Pop-Location
                $env:GITHUB_WORKSPACE = $previousGitHubWorkspace
                $env:RUNNER_TEMP = $previousRunnerTemp
                $env:GITHUB_EVENT_NAME = $previousEventName
                $env:PR_HEAD_SHA = $previousPrHeadSha
                $env:GITHUB_SERVER_URL = $previousServerUrl
                $env:GITHUB_REPOSITORY = $previousRepository
                $env:GITHUB_RUN_ID = $previousRunId
                $env:GITHUB_STEP_SUMMARY = $previousStepSummary
                $env:PATH = $previousPath
            }
        }

        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $script:WorkflowPath = Join-Path $script:RepoRoot '.github/workflows/cross-platform.yml'
        $script:ArchiveVerificationScript = Get-ArchiveVerificationScript `
            -Path $script:WorkflowPath
    }

    BeforeEach {
        $script:TestRoot = Join-Path $env:TEMP `
            "MediaMatch-tests/cross-platform-$([guid]::NewGuid())"
        $script:RunnerTemp = Join-Path $script:TestRoot 'runner'
        New-Item -ItemType Directory -Force -Path $script:RunnerTemp | Out-Null
    }

    AfterEach {
        Remove-Item -LiteralPath $script:TestRoot -Recurse -Force
    }

    It 'verifies a correctly cased synthetic archive and records evidence provenance' {
        $result = Invoke-ArchiveVerification

        $result.Succeeded | Should -BeTrue -Because $result.Output
        $summary = Get-Content -LiteralPath (Join-Path $script:TestRoot 'summary.md') -Raw
        $summary | Should -Match '\|\s*Workflow event\s*\|\s*`pull_request`\s*\|'
        $summary | Should -Match '\|\s*PR head SHA\s*\|\s*`bbbb'
        $summary | Should -Match '\|\s*CLI runtime\s*\|\s*`not executed ' +
            '\(requested 11\.0\.0\)`; requested `11\.0\.0`'
        $summary | Should -Not -Match 'Microsoft\.NETCore\.App 11\.0\.2'
        $summary | Should -Match 'MediaMatch\.CLI\.runtimeconfig\.json'
        Test-Path -LiteralPath (Join-Path $script:TestRoot 'stage/System.Private.CoreLib.dll') |
            Should -BeFalse
    }

    It 'records the highest compatible runtime for a native RID' {
        $result = Invoke-ArchiveVerification `
            -Native `
            -RuntimeVersions @('11.0.1', '11.0.2', '12.0.0')

        $result.Succeeded | Should -BeTrue -Because $result.Output
        $summary = Get-Content -LiteralPath (Join-Path $script:TestRoot 'summary.md') -Raw
        $summary | Should -Match 'Microsoft\.NETCore\.App 11\.0\.2'
        $summary | Should -Not -Match 'Microsoft\.NETCore\.App 11\.0\.1'
        $summary | Should -Not -Match 'Microsoft\.NETCore\.App 12\.0\.0'
        $summary | Should -Match 'requested `11\.0\.0`'
    }

    It 'rejects a lowercased LICENSE.txt archive entry' {
        $result = Invoke-ArchiveVerification -LowercaseLicenseEntry

        $result.Succeeded | Should -BeFalse
        $result.Output |
            Should -Match 'Archive must contain exactly one entry named LICENSE\.txt'
    }

    It 'rejects a differently cased duplicate LICENSE.txt archive entry' {
        $result = Invoke-ArchiveVerification -DuplicateLicenseEntry

        $result.Succeeded | Should -BeFalse
        $result.Output |
            Should -Match 'Archive contains duplicate file entries: LICENSE\.txt'
    }

    It 'rejects a lowercased third-party license archive entry' {
        $result = Invoke-ArchiveVerification -LowercaseThirdPartyLicenseEntry

        $result.Succeeded | Should -BeFalse
        $result.Output |
            Should -Match 'Archive must contain exactly one entry named THIRD_PARTY_LICENSES/'
    }

    It 'rejects differently cased extracted third-party license names' {
        $result = Invoke-ArchiveVerification `
            -LowercaseExtractedThirdPartyLicenseDirectory

        $result.Succeeded | Should -BeFalse
        $result.Output |
            Should -Match 'Extracted third-party license file set differs from the repository'
    }

    It 'rejects a lowercased executable archive entry' {
        $result = Invoke-ArchiveVerification -LowercaseExecutableEntry

        $result.Succeeded | Should -BeFalse
        $result.Output |
            Should -Match 'Archive must contain exactly one executable entry named MediaMatch\.CLI\.exe'
    }

    It 'checks command failures and smoke output contracts explicitly' {
        $script:ArchiveVerificationScript |
            Should -Match 'checkedOutShaExitCode -ne 0'
        $script:ArchiveVerificationScript |
            Should -Match 'checkedOutTreeExitCode -ne 0'
        $script:ArchiveVerificationScript |
            Should -Match 'sdkVersionExitCode -ne 0'
        $script:ArchiveVerificationScript |
            Should -Match 'runtimesExitCode -ne 0'
        $script:ArchiveVerificationScript |
            Should -Not -Match 'System\.Private\.CoreLib'
        $script:ArchiveVerificationScript |
            Should -Match "Description:"
        $script:ArchiveVerificationScript |
            Should -Match '\[regex\]::Escape\(\$checkedOutSha\)'
        $script:ArchiveVerificationScript |
            Should -Not -CMatch '\$profile\b'
    }
}
