Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Describe 'GitHub release visibility retry' {
    BeforeAll {
        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $script:RetryScript = Join-Path $script:RepoRoot `
            'scripts/release/Invoke-GhReleaseWithVisibilityRetry.ps1'
        $script:Workflow = Join-Path $script:RepoRoot `
            '.github/workflows/release-windows.yml'
    }

    BeforeEach {
        $script:TestRoot = Join-Path $env:TEMP "MediaMatch-tests/release-retry-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $script:TestRoot | Out-Null
        $script:FakeGh = Join-Path $script:TestRoot 'gh.ps1'
        $script:CountFile = Join-Path $script:TestRoot 'gh-count.txt'
        $script:ArgumentsFile = Join-Path $script:TestRoot 'gh-arguments.txt'
        @'
param([Parameter(ValueFromRemainingArguments = $true)][string[]]$CliArguments)
$count = if (Test-Path -LiteralPath $env:FAKE_GH_COUNT_FILE) {
    [int](Get-Content -LiteralPath $env:FAKE_GH_COUNT_FILE -Raw)
} else {
    0
}
$count++
Set-Content -LiteralPath $env:FAKE_GH_COUNT_FILE -Value $count
if ($env:FAKE_GH_ARGUMENTS_FILE) {
    $CliArguments | Set-Content -LiteralPath $env:FAKE_GH_ARGUMENTS_FILE
}
if ($count -eq 1) {
    Write-Output 'release not found'
    exit 1
}
Write-Output 'release upload succeeded'
exit 0
'@ | Set-Content -LiteralPath $script:FakeGh
    }

    AfterEach {
        Remove-Item -LiteralPath $script:TestRoot -Recurse -Force
        Remove-Item Env:FAKE_GH_COUNT_FILE -ErrorAction SilentlyContinue
        Remove-Item Env:FAKE_GH_ARGUMENTS_FILE -ErrorAction SilentlyContinue
    }

    It 'retries extracted assets until gh reports release visibility' {
        $env:FAKE_GH_COUNT_FILE = $script:CountFile
        {
            & $script:RetryScript `
                -Arguments @('upload', 'v1.0.0', 'MediaMatch.zip') `
                -GhPath $script:FakeGh `
                -WaitSeconds 2 `
                -PollIntervalSeconds 0.01
        } | Should -Not -Throw

        [int](Get-Content -LiteralPath $script:CountFile -Raw) |
            Should -Be 2
    }

    It 'passes every upload asset to gh as a separate argument' {
        $workflow = Get-Content -LiteralPath $script:Workflow -Raw
        $uploadInvocationPattern =
            '(?s)Invoke-GhReleaseWithVisibilityRetry\.ps1 -Arguments @\(\s*' +
            '''upload''\s+\$env:RELEASE_TAG\s+\$assets\s*\)'
        $workflow | Should -Match $uploadInvocationPattern

        $env:FAKE_GH_COUNT_FILE = $script:CountFile
        $env:FAKE_GH_ARGUMENTS_FILE = $script:ArgumentsFile
        $assets = @('a.zip', 'b.exe', 'c.nupkg')
        {
            & $script:RetryScript `
                -Arguments @(
                    'upload'
                    'v1.0.0'
                    $assets
                ) `
                -GhPath $script:FakeGh `
                -WaitSeconds 2 `
                -PollIntervalSeconds 0.01
        } | Should -Not -Throw

        @(Get-Content -LiteralPath $script:ArgumentsFile) |
            Should -Be @('release', 'upload', 'v1.0.0', 'a.zip', 'b.exe', 'c.nupkg')
    }

    It 'does not retry gh failures outside release visibility' {
        $otherFakeGh = Join-Path $script:TestRoot 'other-gh.ps1'
        $otherCountFile = Join-Path $script:TestRoot 'other-gh-count.txt'
        $env:FAKE_GH_COUNT_FILE = $otherCountFile
        @'
param([Parameter(ValueFromRemainingArguments = $true)][string[]]$CliArguments)
$count = if (Test-Path -LiteralPath $env:FAKE_GH_COUNT_FILE) {
    [int](Get-Content -LiteralPath $env:FAKE_GH_COUNT_FILE -Raw)
} else {
    0
}
$count++
Set-Content -LiteralPath $env:FAKE_GH_COUNT_FILE -Value $count
Write-Output 'authentication required'
exit 1
exit 0
'@ | Set-Content -LiteralPath $otherFakeGh

        {
            & $script:RetryScript `
                -Arguments @('upload', 'v1.0.0', 'MediaMatch.zip') `
                -GhPath $otherFakeGh `
                -WaitSeconds 2 `
                -PollIntervalSeconds 0.01
        } | Should -Throw '*authentication required*'

        [int](Get-Content -LiteralPath $otherCountFile -Raw) |
            Should -Be 1
    }

    It 'times out when the draft release never becomes visible' {
        $alwaysMissingGh = Join-Path $script:TestRoot 'always-missing-gh.ps1'
        @'
Write-Output 'release not found'
exit 1
'@ | Set-Content -LiteralPath $alwaysMissingGh

        $retryScript = $script:RetryScript
        $ghPath = $alwaysMissingGh
        $job = Start-Job {
            & $using:retryScript `
                -Arguments @('upload', 'v1.0.0', 'MediaMatch.zip') `
                -GhPath $using:ghPath `
                -WaitSeconds 0
        }
        try {
            @(Wait-Job -Job $job -Timeout 5).Count | Should -Be 1
            { Receive-Job -Job $job -ErrorAction Stop } |
                Should -Throw '*Timed out*'
        }
        finally {
            if ($job.State -eq 'Running') {
                Stop-Job -Job $job
            }
            Remove-Job -Job $job -Force
        }
    }

    It 'workflow uses the extracted retry script for upload and download' {
        $workflow = Get-Content -LiteralPath $script:Workflow -Raw
        $workflow | Should -Match 'Invoke-GhReleaseWithVisibilityRetry\.ps1'
        ($workflow.Split("`n") |
            Where-Object { $_ -match 'Invoke-GhReleaseWithVisibilityRetry\.ps1' }).Count |
            Should -Be 2
        $workflow | Should -Not -Match 'function\s+Invoke-GhReleaseWithVisibilityRetry'
    }
}

Describe 'Stable release state assertion' {
    BeforeAll {
        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $script:AssertionScript = Join-Path $script:RepoRoot `
            'scripts/release/Assert-GitHubReleaseState.ps1'
        $script:SourceSha = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'
    }

    BeforeEach {
        $script:TestRoot = Join-Path $env:TEMP "MediaMatch-tests/release-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $script:TestRoot | Out-Null
        $script:FakeGh = Join-Path $script:TestRoot 'gh.ps1'
        @'
param([Parameter(ValueFromRemainingArguments = $true)][string[]]$CliArguments)
Write-Output $env:FAKE_RELEASE_JSON
exit 0
'@ | Set-Content -LiteralPath $script:FakeGh
    }

    AfterEach {
        Remove-Item -LiteralPath $script:TestRoot -Recurse -Force
        Remove-Item Env:FAKE_RELEASE_JSON -ErrorAction SilentlyContinue
    }

    It 'accepts a draft with the expected stable state' {
        $env:FAKE_RELEASE_JSON = @(
            @(
                @{
                    id = 9
                    tag_name = 'v1.0.0'
                    draft = $true
                    prerelease = $false
                    target_commitish = $script:SourceSha
                    assets = @()
                }
            )
        ) | ConvertTo-Json -Compress -Depth 5

        {
            & $script:AssertionScript `
                -Repository 'swigerb/MediaMatch' `
                -Tag 'v1.0.0' `
                -ExpectedTargetSha $script:SourceSha `
                -ExpectedPrerelease $false `
                -GhPath $script:FakeGh
        } | Should -Not -Throw
    }

    It 'rejects a prerelease when stable state was requested' {
        $env:FAKE_RELEASE_JSON = @(
            @(
                @{
                    id = 9
                    tag_name = 'v1.0.0'
                    draft = $true
                    prerelease = $true
                    target_commitish = $script:SourceSha
                    assets = @()
                }
            )
        ) | ConvertTo-Json -Compress -Depth 5

        {
            & $script:AssertionScript `
                -Repository 'swigerb/MediaMatch' `
                -Tag 'v1.0.0' `
                -ExpectedTargetSha $script:SourceSha `
                -ExpectedPrerelease $false `
                -GhPath $script:FakeGh
        } | Should -Throw '*prerelease flag*'
    }
}

Describe 'Stable release dispatch provenance' {
    BeforeAll {
        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
    }

    It 'binds <Workflow> to a validated, published stable tag before side effects' `
        -ForEach @(
            @{ Workflow = '.github/workflows/nas-build.yml' },
            @{ Workflow = '.github/workflows/winget-publish.yml' }
        ) {
        param($Workflow)

        $text = Get-Content -LiteralPath (Join-Path $script:RepoRoot $Workflow) -Raw
        $validation = $text.IndexOf('Validate stable release tag', [StringComparison]::Ordinal)
        $checkout = $text.IndexOf('ref: refs/tags/${{ inputs.release_tag }}',
            [StringComparison]::Ordinal)
        $state = $text.IndexOf('gh release view', [StringComparison]::Ordinal)
        $build = $text.IndexOf('Setup .NET', [StringComparison]::Ordinal)

        $validation | Should -BeGreaterOrEqual 0
        $checkout | Should -BeGreaterThan $validation
        $state | Should -BeGreaterThan $checkout
        $build | Should -BeGreaterThan $state
        $text | Should -Match '--json isDraft,isPrerelease'
        $text | Should -Match 'false,false'

        $inRunBlock = $false
        foreach ($line in ($text -split "`r?`n")) {
            if ($line -match '^\s{8}run:') {
                $inRunBlock = $true
                continue
            }
            if ($inRunBlock -and
                -not [string]::IsNullOrWhiteSpace($line) -and
                $line -notmatch '^\s{10}') {
                $inRunBlock = $false
            }
            if ($inRunBlock) {
                $line | Should -Not -Match '\$\{\{\s*inputs\.'
            }
        }
    }
}

Describe 'Windows release SemVer and command contract' {
    BeforeAll {
        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $script:ChannelScript = Join-Path $script:RepoRoot `
            'scripts/release/Get-WindowsVelopackChannel.ps1'
        $workflow = Get-Content -LiteralPath `
            (Join-Path $script:RepoRoot '.github/workflows/release-windows.yml') -Raw
        $patternLines = @(
            $workflow -split "`r?`n" |
                Where-Object { $_ -match '^\s*\$versionPattern = ' }
        )
        $patternLines.Count | Should -Be 1
        $script:WorkflowVersionPattern =
            (($patternLines[0] -replace '^\s*\$versionPattern = ', '').Trim()).Trim("'")
        $script:ReleaseWindowsWorkflow = $workflow
    }

    It 'classifies <Version> consistently in the workflow and channel script' `
        -TestCases @(
            @{
                Version = '0.3.0-preview.10'
                Valid = $true
                Prerelease = $true
                Channel = 'win-x64-preview'
            },
            @{
                Version = '1.0.0'
                Valid = $true
                Prerelease = $false
                Channel = 'win-x64'
            },
            @{
                Version = '1.0.0+sha.abc'
                Valid = $true
                Prerelease = $false
                Channel = 'win-x64'
            },
            @{
                Version = '1.0.0-beta'
                Valid = $true
                Prerelease = $true
                Channel = 'win-x64-preview'
            },
            @{
                Version = '1.0.0-rc.1+abc'
                Valid = $true
                Prerelease = $true
                Channel = 'win-x64-preview'
            },
            @{ Version = '01.0.0'; Valid = $false },
            @{ Version = '1.0.0.0'; Valid = $false },
            @{ Version = '1.0.0-rc..1'; Valid = $false },
            @{ Version = '1.0.0-01'; Valid = $false },
            @{ Version = '1.0.0+'; Valid = $false }
        ) {
        param($Version, $Valid, $Prerelease, $Channel)

        $workflowMatch = [regex]::Match($Version, $script:WorkflowVersionPattern)
        $workflowMatch.Success | Should -Be $Valid
        if ($Valid) {
            $workflowMatch.Groups['prerelease'].Success | Should -Be $Prerelease
            & $script:ChannelScript -Version $Version | Should -Be $Channel
        }
        else {
            { & $script:ChannelScript -Version $Version } |
                Should -Throw '*not a supported semantic version*'
        }
    }

    It 'keeps literal prerelease flags inside the controlled argument array' {
        $start = $script:ReleaseWindowsWorkflow.IndexOf(
            'gh release create $env:RELEASE_TAG',
            [StringComparison]::Ordinal)
        $start | Should -BeGreaterOrEqual 0
        $end = $script:ReleaseWindowsWorkflow.IndexOf(
            '--notes-file',
            $start,
            [StringComparison]::Ordinal)
        $end | Should -BeGreaterThan $start
        $command = $script:ReleaseWindowsWorkflow.Substring($start, $end - $start)

        $command | Should -Not -Match '--prerelease'
        $script:ReleaseWindowsWorkflow |
            Should -Match '\$prereleaseArguments \+= ''--prerelease'''
    }
}
