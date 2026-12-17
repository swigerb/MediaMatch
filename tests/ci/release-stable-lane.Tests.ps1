Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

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
'@ | Set-Content -LiteralPath $script:FakeGh
    }

    AfterEach {
        Remove-Item -LiteralPath $script:TestRoot -Recurse -Force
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
