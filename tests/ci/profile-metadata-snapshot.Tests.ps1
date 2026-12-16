Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Describe 'MediaMatch profile metadata snapshot' {
    BeforeAll {
        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $script:SnapshotScript = Join-Path $script:RepoRoot 'scripts/ci/ProfileMetadataSnapshot.ps1'

        function New-MediaMatchTempRoot {
            [Diagnostics.CodeAnalysis.SuppressMessageAttribute(
                'PSUseShouldProcessForStateChangingFunctions', '',
                Justification = 'State changes are confined to a synthetic MediaMatch TestDrive fixture.')]
            param()
            $root = Join-Path $env:TEMP "MediaMatch-tests/$(New-Guid)"
            New-Item -ItemType Directory -Force -Path $root | Out-Null
            if ([regex]::Matches($root, 'MediaMatch', [Text.RegularExpressions.RegexOptions]::IgnoreCase).Count -ne 1) {
                throw "Synthetic profile root must contain MediaMatch exactly once: $root"
            }
            return $root
        }

        function Invoke-SnapshotPhase {
            [Diagnostics.CodeAnalysis.SuppressMessageAttribute(
                'PSUseShouldProcessForStateChangingFunctions', '',
                Justification = 'This helper only invokes the metadata snapshot control.')]
            param(
                [Parameter(Mandatory)][ValidateSet('Before', 'After')][string]$Phase,
                [Parameter(Mandatory)][string]$ProfileRoot,
                [Parameter(Mandatory)][string]$SnapshotPath
            )
            & $script:SnapshotScript `
                -Phase $Phase `
                -ProfileRoot $ProfileRoot `
                -SnapshotPath $SnapshotPath
        }
    }

    AfterEach {
        $cleanupRoot = Join-Path $env:TEMP 'MediaMatch-tests'
        if (Test-Path -LiteralPath $cleanupRoot) {
            Get-ChildItem -LiteralPath $cleanupRoot -Force -ErrorAction SilentlyContinue |
                Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    It 'passes when profile metadata is unchanged' {
        $profile = New-MediaMatchTempRoot
        $snapshot = Join-Path $env:TEMP "MediaMatch-tests/$(New-Guid)-snapshot.json"
        Set-Content -LiteralPath (Join-Path $profile 'settings.json') -Value 'unchanged'

        Invoke-SnapshotPhase -Phase Before -ProfileRoot $profile -SnapshotPath $snapshot
        { Invoke-SnapshotPhase -Phase After -ProfileRoot $profile -SnapshotPath $snapshot } |
            Should -Not -Throw
    }

    It 'fails for an added relative path' {
        $profile = New-MediaMatchTempRoot
        $snapshot = Join-Path $env:TEMP "MediaMatch-tests/$(New-Guid)-snapshot.json"
        Invoke-SnapshotPhase -Phase Before -ProfileRoot $profile -SnapshotPath $snapshot
        Set-Content -LiteralPath (Join-Path $profile 'added.json') -Value 'new'

        { Invoke-SnapshotPhase -Phase After -ProfileRoot $profile -SnapshotPath $snapshot } |
            Should -Throw '*added: added.json*'
    }

    It 'fails for a removed relative path' {
        $profile = New-MediaMatchTempRoot
        $snapshot = Join-Path $env:TEMP "MediaMatch-tests/$(New-Guid)-snapshot.json"
        $removed = Join-Path $profile 'removed.json'
        Set-Content -LiteralPath $removed -Value 'present'
        Invoke-SnapshotPhase -Phase Before -ProfileRoot $profile -SnapshotPath $snapshot
        Remove-Item -LiteralPath $removed -Force

        { Invoke-SnapshotPhase -Phase After -ProfileRoot $profile -SnapshotPath $snapshot } |
            Should -Throw '*removed: removed.json*'
    }

    It 'fails for a modified file relative path' {
        $profile = New-MediaMatchTempRoot
        $snapshot = Join-Path $env:TEMP "MediaMatch-tests/$(New-Guid)-snapshot.json"
        $modified = Join-Path $profile 'changed.json'
        Set-Content -LiteralPath $modified -Value 'before'
        Invoke-SnapshotPhase -Phase Before -ProfileRoot $profile -SnapshotPath $snapshot
        Set-Content -LiteralPath $modified -Value 'after-longer'
        $modifiedItem = Get-Item -LiteralPath $modified
        $modifiedItem.LastWriteTime = $modifiedItem.LastWriteTime.AddSeconds(2)

        { Invoke-SnapshotPhase -Phase After -ProfileRoot $profile -SnapshotPath $snapshot } |
            Should -Throw '*changed: changed.json*'
    }

    It 'only uses metadata APIs and never reads profile contents' {
        $scriptText = Get-Content -LiteralPath $script:SnapshotScript -Raw
        $forbiddenPatterns = @(
            'Get-FileHash',
            'ReadAllText',
            'ReadAllBytes',
            'OpenText',
            'StreamReader',
            'Invoke-WebRequest',
            'Invoke-RestMethod'
        )
        foreach ($pattern in $forbiddenPatterns) {
            $scriptText | Should -Not -Match ([regex]::Escape($pattern))
        }

        $profile = New-MediaMatchTempRoot
        $snapshot = Join-Path $env:TEMP "MediaMatch-tests/$(New-Guid)-snapshot.json"
        $protectedFile = Join-Path $profile 'contents-unreadable.json'
        Set-Content -LiteralPath $protectedFile -Value 'do-not-read'

        Invoke-SnapshotPhase -Phase Before -ProfileRoot $profile -SnapshotPath $snapshot
        { Invoke-SnapshotPhase -Phase After -ProfileRoot $profile -SnapshotPath $snapshot } |
            Should -Not -Throw
    }

    It 'passes when the profile is missing before and after' {
        $profile = New-MediaMatchTempRoot
        Remove-Item -LiteralPath $profile -Recurse -Force
        $snapshot = Join-Path $env:TEMP "MediaMatch-tests/missing-$(New-Guid).json"

        Invoke-SnapshotPhase -Phase Before -ProfileRoot $profile -SnapshotPath $snapshot
        { Invoke-SnapshotPhase -Phase After -ProfileRoot $profile -SnapshotPath $snapshot } |
            Should -Not -Throw
    }

    It 'fails when a profile appears after the before phase' {
        $profile = New-MediaMatchTempRoot
        Remove-Item -LiteralPath $profile -Recurse -Force
        $snapshot = Join-Path $env:TEMP "MediaMatch-tests/appeared-$(New-Guid).json"

        Invoke-SnapshotPhase -Phase Before -ProfileRoot $profile -SnapshotPath $snapshot
        New-Item -ItemType Directory -Force -Path $profile | Out-Null
        Set-Content -LiteralPath (Join-Path $profile 'created.json') -Value 'appeared'

        { Invoke-SnapshotPhase -Phase After -ProfileRoot $profile -SnapshotPath $snapshot } |
            Should -Throw '*profile appeared*'
    }
}
