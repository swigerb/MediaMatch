Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Describe 'MediaMatch profile metadata snapshot' {
    BeforeAll {
        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $script:SnapshotScript = Join-Path $script:RepoRoot 'scripts/ci/ProfileMetadataSnapshot.ps1'

        function New-MediaMatchProfileRoot {
            [Diagnostics.CodeAnalysis.SuppressMessageAttribute(
                'PSUseShouldProcessForStateChangingFunctions', '',
                Justification = 'State changes are confined to a synthetic MediaMatch TestDrive fixture.')]
            param()
            $root = Join-Path $script:TestRoot 'profile'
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

    BeforeEach {
        $script:TestRoot = Join-Path $env:TEMP "MediaMatch-tests/snapshot-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $script:TestRoot | Out-Null
    }

    AfterEach {
        if (
            -not [string]::IsNullOrWhiteSpace($script:TestRoot) -and
            (Test-Path -LiteralPath $script:TestRoot)
        ) {
            Remove-Item -LiteralPath $script:TestRoot -Recurse -Force
        }
    }

    It 'passes when profile metadata is unchanged' {
        $profileRoot = New-MediaMatchProfileRoot
        $snapshot = Join-Path $script:TestRoot 'snapshot.json'
        Set-Content -LiteralPath (Join-Path $profileRoot 'settings.json') -Value 'unchanged'

        Invoke-SnapshotPhase -Phase Before -ProfileRoot $profileRoot -SnapshotPath $snapshot
        { Invoke-SnapshotPhase -Phase After -ProfileRoot $profileRoot -SnapshotPath $snapshot } |
            Should -Not -Throw
    }

    It 'fails for an added relative path' {
        $profileRoot = New-MediaMatchProfileRoot
        $snapshot = Join-Path $script:TestRoot 'snapshot.json'
        Invoke-SnapshotPhase -Phase Before -ProfileRoot $profileRoot -SnapshotPath $snapshot
        Set-Content -LiteralPath (Join-Path $profileRoot 'added.json') -Value 'new'

        { Invoke-SnapshotPhase -Phase After -ProfileRoot $profileRoot -SnapshotPath $snapshot } |
            Should -Throw '*added: added.json*'
    }

    It 'fails for a removed relative path' {
        $profileRoot = New-MediaMatchProfileRoot
        $snapshot = Join-Path $script:TestRoot 'snapshot.json'
        $removed = Join-Path $profileRoot 'removed.json'
        Set-Content -LiteralPath $removed -Value 'present'
        Invoke-SnapshotPhase -Phase Before -ProfileRoot $profileRoot -SnapshotPath $snapshot
        Remove-Item -LiteralPath $removed -Force

        { Invoke-SnapshotPhase -Phase After -ProfileRoot $profileRoot -SnapshotPath $snapshot } |
            Should -Throw '*removed: removed.json*'
    }

    It 'fails when file size changes' {
        $profileRoot = New-MediaMatchProfileRoot
        $snapshot = Join-Path $script:TestRoot 'snapshot.json'
        $modified = Join-Path $profileRoot 'changed.json'
        Set-Content -LiteralPath $modified -Value 'before'
        Invoke-SnapshotPhase -Phase Before -ProfileRoot $profileRoot -SnapshotPath $snapshot
        Set-Content -LiteralPath $modified -Value 'after-longer'
        $modifiedItem = Get-Item -LiteralPath $modified
        $modifiedItem.LastWriteTime = $modifiedItem.LastWriteTime.AddSeconds(2)

        { Invoke-SnapshotPhase -Phase After -ProfileRoot $profileRoot -SnapshotPath $snapshot } |
            Should -Throw '*changed: changed.json*'
    }

    It 'fails when only last write time changes' {
        $profileRoot = New-MediaMatchProfileRoot
        $snapshot = Join-Path $script:TestRoot 'snapshot.json'
        $modified = Join-Path $profileRoot 'mtime.json'
        Set-Content -LiteralPath $modified -Value 'same-size'
        $modifiedItem = Get-Item -LiteralPath $modified
        $beforeSize = $modifiedItem.Length
        $beforeTime = $modifiedItem.LastWriteTimeUtc
        Invoke-SnapshotPhase -Phase Before -ProfileRoot $profileRoot -SnapshotPath $snapshot

        $modifiedItem.LastWriteTimeUtc = $beforeTime.AddSeconds(2)
        $afterItem = Get-Item -LiteralPath $modified -Force
        $afterItem.Length | Should -Be $beforeSize
        $afterItem.LastWriteTimeUtc | Should -Not -Be $beforeTime

        { Invoke-SnapshotPhase -Phase After -ProfileRoot $profileRoot -SnapshotPath $snapshot } |
            Should -Throw '*changed: mtime.json*'
    }

    It 'only uses metadata APIs and never reads profile contents' {
        $scriptText = Get-Content -LiteralPath $script:SnapshotScript -Raw
        $forbiddenPatterns = @(
            '\bGet-FileHash\b',
            '\[IO\.File\]::Open\b',
            '\[IO\.File\]::OpenRead\b',
            '\[IO\.File\]::ReadAll[A-Za-z]*\b',
            '\bFileStream\b',
            '\bOpenText\b',
            '\bSelect-String\b',
            '\bCopy-Item\b',
            '\bStreamReader\b',
            '\bInvoke-WebRequest\b',
            '\bInvoke-RestMethod\b'
        )
        foreach ($pattern in $forbiddenPatterns) {
            $scriptText | Should -Not -Match $pattern
        }

        $tokens = $null
        $parseErrors = $null
        $scriptAst = [System.Management.Automation.Language.Parser]::ParseFile(
            $script:SnapshotScript,
            [ref]$tokens,
            [ref]$parseErrors)
        $parseErrors | Should -BeNullOrEmpty
        $getContentCommands = @($scriptAst.FindAll({
            param($node)
            $node -is [System.Management.Automation.Language.CommandAst] -and
                $node.GetCommandName() -eq 'Get-Content'
        }, $true))
        $getContentCommands.Count | Should -BeGreaterThan 0
        foreach ($command in $getContentCommands) {
            $elements = @($command.CommandElements)
            $pathArguments = @(
                for ($index = 0; $index -lt $elements.Count; $index++) {
                    $element = $elements[$index]
                    if (
                        $element -is [System.Management.Automation.Language.CommandParameterAst] -and
                        $element.ParameterName -in @('LiteralPath', 'Path')
                    ) {
                        $index + 1 | Should -BeLessThan $elements.Count
                        $elements[$index + 1]
                        $index++
                    }
                }
            )
            $pathArguments.Count | Should -Be 1
            $pathArguments[0] |
                Should -BeOfType [System.Management.Automation.Language.VariableExpressionAst]
            $pathArguments[0].VariablePath.UserPath | Should -Be 'SnapshotPath'
        }

        $profileRoot = New-MediaMatchProfileRoot
        $snapshot = Join-Path $script:TestRoot 'snapshot.json'
        $protectedFile = Join-Path $profileRoot 'contents-unreadable.json'
        Set-Content -LiteralPath $protectedFile -Value 'do-not-read'

        $stream = [IO.File]::Open(
            $protectedFile,
            [IO.FileMode]::Open,
            [IO.FileAccess]::Read,
            [IO.FileShare]::None)
        try {
            Invoke-SnapshotPhase -Phase Before -ProfileRoot $profileRoot -SnapshotPath $snapshot
            { Invoke-SnapshotPhase -Phase After -ProfileRoot $profileRoot -SnapshotPath $snapshot } |
                Should -Not -Throw
        } finally {
            $stream.Dispose()
        }
    }

    It 'passes when the profile is missing before and after' {
        $profileRoot = New-MediaMatchProfileRoot
        Remove-Item -LiteralPath $profileRoot -Recurse -Force
        $snapshot = Join-Path $script:TestRoot 'missing.json'

        Invoke-SnapshotPhase -Phase Before -ProfileRoot $profileRoot -SnapshotPath $snapshot
        { Invoke-SnapshotPhase -Phase After -ProfileRoot $profileRoot -SnapshotPath $snapshot } |
            Should -Not -Throw
    }

    It 'fails when a profile appears after the before phase' {
        $profileRoot = New-MediaMatchProfileRoot
        Remove-Item -LiteralPath $profileRoot -Recurse -Force
        $snapshot = Join-Path $script:TestRoot 'appeared.json'

        Invoke-SnapshotPhase -Phase Before -ProfileRoot $profileRoot -SnapshotPath $snapshot
        New-Item -ItemType Directory -Force -Path $profileRoot | Out-Null
        Set-Content -LiteralPath (Join-Path $profileRoot 'created.json') -Value 'appeared'

        { Invoke-SnapshotPhase -Phase After -ProfileRoot $profileRoot -SnapshotPath $snapshot } |
            Should -Throw '*profile appeared*'
    }
}
