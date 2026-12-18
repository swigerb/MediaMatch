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
                [switch]$LowercaseLicenseEntry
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
            if ($LowercaseLicenseEntry) {
                Rename-Item `
                    -LiteralPath (Join-Path $stage 'LICENSE.txt') `
                    -NewName 'license.txt'
            }

            Compress-Archive `
                -Path (Join-Path $stage '*') `
                -DestinationPath (Join-Path $archiveRoot 'MediaMatch-CLI-test.zip') `
                -Force

            $fakeBin = Join-Path $script:TestRoot 'fake-bin'
            New-Item -ItemType Directory -Force -Path $fakeBin | Out-Null
            @(
                '@echo off'
                'echo 11.0.101'
            ) | Set-Content -LiteralPath (Join-Path $fakeBin 'dotnet.cmd')

            $source = $script:ArchiveVerificationScript `
                -replace '\$\{\{\s*matrix\.rid\s*\}\}', 'test' `
                -replace "'\$\{\{\s*matrix\.native\s*\}\}' -eq 'true'", "'false' -eq 'true'"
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
    }

    It 'rejects a lowercased LICENSE.txt archive entry' {
        $result = Invoke-ArchiveVerification -LowercaseLicenseEntry

        $result.Succeeded | Should -BeFalse
        $result.Output |
            Should -Match 'Archive must contain exactly one entry named LICENSE\.txt'
    }

    It 'checks command failures and smoke output contracts explicitly' {
        $script:ArchiveVerificationScript |
            Should -Match 'checkedOutShaExitCode -ne 0'
        $script:ArchiveVerificationScript |
            Should -Match 'checkedOutTreeExitCode -ne 0'
        $script:ArchiveVerificationScript |
            Should -Match 'sdkVersionExitCode -ne 0'
        $script:ArchiveVerificationScript |
            Should -Match "Description:"
        $script:ArchiveVerificationScript |
            Should -Match '\[regex\]::Escape\(\$checkedOutSha\)'
        $script:ArchiveVerificationScript |
            Should -Not -CMatch '\$profile\b'
    }
}
