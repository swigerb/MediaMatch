Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Describe 'WinGet package notice verification' {
    BeforeAll {
        function Get-WorkflowRunScript {
            param(
                [Parameter(Mandatory)]
                [string]$Path,
                [Parameter(Mandatory)]
                [string]$StepName
            )

            $lines = (Get-Content -LiteralPath $Path) -as [string[]]
            $stepLine = "      - name: $StepName"
            $stepIndex = [array]::IndexOf($lines, $stepLine)
            if ($stepIndex -lt 0) {
                throw "Workflow step '$StepName' was not found."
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
                throw "Workflow step '$StepName' does not have a literal run block."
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

        function Invoke-WorkflowStep {
            param(
                [Parameter(Mandatory)]
                [string]$Name,
                [string]$ZipPath,
                [string]$ExecutablePath
            )

            $source = $script:WorkflowRunScripts[$Name]
            $source = $source -replace
                '\$\{\{\s*steps\.version\.outputs\.VERSION\s*\}\}',
                '1.0.0'
            if ($ZipPath) {
                $source = $source -replace
                    '\$\{\{\s*steps\.zip\.outputs\.ZIP_NAME\s*\}\}',
                    ($ZipPath -replace "'", "''")
            }
            if ($ExecutablePath) {
                $entryAssignment =
                    '$entry = Join-Path $extractDirectory ''MediaMatch.CLI.exe'''
                if (-not $source.Contains($entryAssignment)) {
                    throw "Smoke step executable assignment was not found."
                }
                $source = $source.Replace(
                    $entryAssignment,
                    '$entry = ''' + ($ExecutablePath -replace "'", "''") + '''')
            }
            $stepScript = Join-Path $script:TestRoot `
                "$($Name -replace '[^A-Za-z0-9]', '-').ps1"
            [IO.File]::WriteAllText($stepScript, $source)
            $outputPath = Join-Path $script:TestRoot `
                "$($Name -replace '[^A-Za-z0-9]', '-')-output.txt"

            $previousOutput = $env:GITHUB_OUTPUT
            Push-Location $script:TestRoot
            try {
                $env:GITHUB_OUTPUT = $outputPath
                try {
                    $output = (& $stepScript 2>&1 | Out-String)
                    return [pscustomobject]@{
                        Succeeded = $true
                        Output = $output
                    }
                }
                catch {
                    return [pscustomobject]@{
                        Succeeded = $false
                        Output = "$_`n$($_.ScriptStackTrace)"
                    }
                }
            }
            finally {
                $env:GITHUB_OUTPUT = $previousOutput
                Pop-Location
            }
        }

        function Get-CreatedZipPath {
            $outputPath = Join-Path $script:TestRoot `
                'Create-ZIP-archive-output.txt'
            $line = Get-Content -LiteralPath $outputPath |
                Where-Object { $_ -match '^ZIP_NAME=' } |
                Select-Object -Last 1
            if (-not $line) {
                throw 'Create ZIP archive did not write ZIP_NAME to GITHUB_OUTPUT.'
            }
            return Join-Path $script:TestRoot ($line -replace '^ZIP_NAME=', '')
        }

        function Build-VerifiedPackage {
            $created = Invoke-WorkflowStep -Name 'Create ZIP archive'
            $created.Succeeded | Should -BeTrue -Because $created.Output
            $zipPath = Get-CreatedZipPath
            $verified = Invoke-WorkflowStep `
                -Name 'Verify ZIP notices' `
                -ZipPath $zipPath
            $verified.Succeeded | Should -BeTrue -Because $verified.Output
            return $zipPath
        }

        function Invoke-SmokeStep {
            param(
                [AllowNull()]
                [object]$VersionOutput,
                [string]$TagSha = ('b' * 40 -join '')
            )

            $fakeCliPath = Join-Path $script:TestRoot 'fake-cli.cmd'
            $fakeCli = @(
                '@echo off'
                'if "%~1"=="--version" ('
            )
            if ($null -ne $VersionOutput) {
                $fakeCli += @($VersionOutput -split "`r?`n" |
                    ForEach-Object { "  echo $_" })
            }
            $fakeCli += @(
                '  exit /b 0'
                ')'
                'if "%~1"=="--help" exit /b 0'
                'if "%~1"=="scan" ('
                '  echo {"exitCode":0}'
                '  exit /b 0'
                ')'
                'exit /b 1'
            )
            $fakeCli | Set-Content -LiteralPath $fakeCliPath

            $zipPath = Join-Path $script:TestRoot 'smoke-package.zip'
            Compress-Archive `
                -Path (Join-Path $script:PublishDirectory '*') `
                -DestinationPath $zipPath

            $previousRunnerTemp = $env:RUNNER_TEMP
            $previousReleaseVersion = $env:RELEASE_VERSION
            $previousReleaseTagSha = $env:RELEASE_TAG_SHA
            try {
                $env:RUNNER_TEMP = $script:SmokeRunnerTemp
                $env:RELEASE_VERSION = '1.0.0'
                $env:RELEASE_TAG_SHA = $TagSha

                # Only the executable path is replaced; all other smoke-block
                # lines are extracted directly from the workflow.
                return Invoke-WorkflowStep `
                    -Name 'Smoke test extracted CLI' `
                    -ZipPath $zipPath `
                    -ExecutablePath $fakeCliPath
            }
            finally {
                if ($null -eq $previousRunnerTemp) {
                    Remove-Item Env:RUNNER_TEMP -ErrorAction SilentlyContinue
                }
                else {
                    $env:RUNNER_TEMP = $previousRunnerTemp
                }
                if ($null -eq $previousReleaseVersion) {
                    Remove-Item Env:RELEASE_VERSION -ErrorAction SilentlyContinue
                }
                else {
                    $env:RELEASE_VERSION = $previousReleaseVersion
                }
                if ($null -eq $previousReleaseTagSha) {
                    Remove-Item Env:RELEASE_TAG_SHA -ErrorAction SilentlyContinue
                }
                else {
                    $env:RELEASE_TAG_SHA = $previousReleaseTagSha
                }
            }
        }

        function Edit-ZipRemoveEntry {
            param(
                [string]$ZipPath,
                [string]$EntryName
            )

            $archive = [IO.Compression.ZipFile]::Open($ZipPath, 'Update')
            try {
                $entry = $archive.GetEntry($EntryName)
                if ($null -ne $entry) {
                    $entry.Delete()
                }
            }
            finally {
                $archive.Dispose()
            }
        }

        function Add-ZipEntry {
            param(
                [string]$ZipPath,
                [string]$EntryName,
                [string]$Content
            )

            $archive = [IO.Compression.ZipFile]::Open($ZipPath, 'Update')
            try {
                $entry = $archive.CreateEntry($EntryName)
                $writer = [IO.StreamWriter]::new($entry.Open())
                try {
                    $writer.Write($Content)
                }
                finally {
                    $writer.Dispose()
                }
            }
            finally {
                $archive.Dispose()
            }
        }

        function Edit-ZipReplaceEntry {
            param(
                [string]$ZipPath,
                [string]$EntryName,
                [string]$Content
            )

            Edit-ZipRemoveEntry -ZipPath $ZipPath -EntryName $EntryName
            Add-ZipEntry -ZipPath $ZipPath -EntryName $EntryName -Content $Content
        }

        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $script:WorkflowPath = Join-Path $script:RepoRoot '.github/workflows/winget-publish.yml'
        $script:WorkflowRunScripts = @{}

        foreach ($stepName in @(
            'Create ZIP archive',
            'Verify ZIP notices',
            'Smoke test extracted CLI'
        )) {
            $script:WorkflowRunScripts[$stepName] = Get-WorkflowRunScript `
                -Path $script:WorkflowPath `
                -StepName $stepName
        }
    }

    BeforeEach {
        $script:TestRoot = Join-Path $env:TEMP "MediaMatch-tests/winget-$([guid]::NewGuid())"
        $script:SmokeRunnerTemp = Join-Path $env:TEMP "winget-smoke-$([guid]::NewGuid())"
        $script:PublishDirectory = Join-Path $script:TestRoot 'publish/win-x64'
        $script:SourceLicenses = Join-Path $script:TestRoot 'THIRD_PARTY_LICENSES'
        $script:PublishedLicenses = Join-Path $script:PublishDirectory 'THIRD_PARTY_LICENSES'
        New-Item -ItemType Directory -Force -Path $script:PublishDirectory,
            $script:SourceLicenses,
            $script:PublishedLicenses | Out-Null

        [IO.File]::WriteAllText(
            (Join-Path $script:TestRoot 'LICENSE'),
            'repository license')
        [IO.File]::WriteAllText(
            (Join-Path $script:TestRoot 'THIRD_PARTY_NOTICES.md'),
            'same-name third-party notice')
        [IO.File]::WriteAllText(
            (Join-Path $script:PublishDirectory 'MediaMatch.CLI.pdb'),
            'debug symbols')
        Copy-Item `
            -LiteralPath (Join-Path $script:TestRoot 'LICENSE') `
            -Destination (Join-Path $script:PublishDirectory 'LICENSE.txt')
        Copy-Item `
            -LiteralPath (Join-Path $script:TestRoot 'THIRD_PARTY_NOTICES.md') `
            -Destination (Join-Path $script:PublishDirectory 'THIRD_PARTY_NOTICES.md')

        $nestedSource = Join-Path $script:SourceLicenses 'nested/vendor/LICENSE.txt'
        $nestedPublished = Join-Path $script:PublishedLicenses 'nested/vendor/LICENSE.txt'
        New-Item -ItemType Directory -Force -Path (Split-Path $nestedSource),
            (Split-Path $nestedPublished) | Out-Null
        [IO.File]::WriteAllText($nestedSource, 'nested third-party license')
        Copy-Item -LiteralPath $nestedSource -Destination $nestedPublished

        Test-Path -LiteralPath (Join-Path $script:TestRoot 'LICENSE.txt') |
            Should -BeFalse
    }

    AfterEach {
        Remove-Item -LiteralPath $script:TestRoot -Recurse -Force
        if (Test-Path -LiteralPath $script:SmokeRunnerTemp) {
            Remove-Item -LiteralPath $script:SmokeRunnerTemp -Recurse -Force
        }
    }

    It 'creates and verifies a ZIP when only the repository LICENSE exists' {
        $created = Invoke-WorkflowStep -Name 'Create ZIP archive'
        $created.Succeeded | Should -BeTrue -Because $created.Output

        $zipPath = Get-CreatedZipPath
        $verified = Invoke-WorkflowStep -Name 'Verify ZIP notices' -ZipPath $zipPath
        $verified.Succeeded | Should -BeTrue -Because $verified.Output
        $archive = [IO.Compression.ZipFile]::OpenRead($zipPath)
        try {
            @($archive.Entries | Where-Object Name -Like '*.pdb').Count |
                Should -Be 0
        }
        finally {
            $archive.Dispose()
        }
    }

    It 'fails when the published LICENSE.txt is missing' {
        Remove-Item -LiteralPath (Join-Path $script:PublishDirectory 'LICENSE.txt')

        $result = Invoke-WorkflowStep -Name 'Create ZIP archive'

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match 'missing LICENSE\.txt'
    }

    It 'fails when the published LICENSE.txt bytes changed' {
        [IO.File]::WriteAllText(
            (Join-Path $script:PublishDirectory 'LICENSE.txt'),
            'changed license')

        $result = Invoke-WorkflowStep -Name 'Create ZIP archive'

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match 'LICENSE\.txt differs from the repository source'
    }

    It 'fails when the ZIP LICENSE.txt entry is missing' {
        $zipPath = Build-VerifiedPackage
        Edit-ZipRemoveEntry -ZipPath $zipPath -EntryName 'LICENSE.txt'

        $result = Invoke-WorkflowStep -Name 'Verify ZIP notices' -ZipPath $zipPath

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match 'exactly one LICENSE\.txt entry, found 0'
    }

    It 'fails when the ZIP LICENSE.txt entry bytes changed' {
        $zipPath = Build-VerifiedPackage
        Edit-ZipReplaceEntry -ZipPath $zipPath -EntryName 'LICENSE.txt' -Content 'changed ZIP license'

        $result = Invoke-WorkflowStep -Name 'Verify ZIP notices' -ZipPath $zipPath

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match 'LICENSE\.txt differs from the repository source'
    }

    It 'fails when the ZIP has duplicate LICENSE.txt entries' {
        $zipPath = Build-VerifiedPackage
        Add-ZipEntry -ZipPath $zipPath -EntryName 'LICENSE.txt' -Content 'duplicate license'

        $result = Invoke-WorkflowStep -Name 'Verify ZIP notices' -ZipPath $zipPath

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match 'exactly one LICENSE\.txt entry, found 2'
    }

    It 'fails when a nested third-party ZIP license changed' {
        $zipPath = Build-VerifiedPackage
        Edit-ZipReplaceEntry `
            -ZipPath $zipPath `
            -EntryName 'THIRD_PARTY_LICENSES/nested/vendor/LICENSE.txt' `
            -Content 'changed nested license'

        $result = Invoke-WorkflowStep -Name 'Verify ZIP notices' -ZipPath $zipPath

        $result.Succeeded | Should -BeFalse
        $result.Output |
            Should -Match 'THIRD_PARTY_LICENSES/nested/vendor/LICENSE\.txt differs'
    }

    It 'accepts the smoke CLI version with a SourceRevisionId suffix' {
        $result = Invoke-SmokeStep `
            -VersionOutput ('1.0.0+' + ('b' * 40 -join ''))

        $result.Succeeded | Should -BeTrue -Because $result.Output
    }

    It 'rejects the smoke CLI version without the release tag commit' {
        $result = Invoke-SmokeStep -VersionOutput '1.0.0'

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match "does not match '1\.0\.0\+"
    }

    It 'rejects the smoke CLI version with a different commit' {
        $result = Invoke-SmokeStep `
            -VersionOutput ('1.0.0+' + ('a' * 40 -join ''))

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match "does not match '1\.0\.0\+"
    }

    It 'rejects an invalid resolved release tag commit' {
        $result = Invoke-SmokeStep `
            -VersionOutput '1.0.0+short' `
            -TagSha 'short'

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match 'not a full lowercase commit ID'
    }

    It 'rejects the smoke CLI version with the wrong core version' {
        $result = Invoke-SmokeStep `
            -VersionOutput ('1.0.1+' + ('a' * 40 -join ''))

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match "does not match '1\.0\.0\+"
    }

    It 'rejects the smoke CLI version when output is missing' {
        $result = Invoke-SmokeStep -VersionOutput $null

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match "version '' does not match '1\.0\.0\+"
    }

    It 'rejects the smoke CLI version with a non-hex suffix' {
        $result = Invoke-SmokeStep `
            -VersionOutput ('1.0.0+' + ('g' * 40 -join ''))

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match "does not match '1\.0\.0\+"
    }

    It 'rejects the smoke CLI version with a prerelease suffix' {
        $result = Invoke-SmokeStep -VersionOutput '1.0.0-preview.1'

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match "does not match '1\.0\.0\+"
    }

    It 'rejects the smoke CLI version with a fourth component' {
        $result = Invoke-SmokeStep -VersionOutput '1.0.0.0'

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match "does not match '1\.0\.0\+"
    }

    It 'rejects the smoke CLI version when dots are used as metacharacters' {
        $result = Invoke-SmokeStep -VersionOutput '1x0x0'

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match "does not match '1\.0\.0\+"
    }

    It 'rejects multi-line smoke CLI version output' {
        $result = Invoke-SmokeStep -VersionOutput "1.0.0`nunexpected"

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match "does not match '1\.0\.0\+"
    }

    It 'rejects the smoke CLI version with a short suffix' {
        $result = Invoke-SmokeStep -VersionOutput '1.0.0+aaaaaaaa'

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match "does not match '1\.0\.0\+"
    }

    It 'does not hard-code the public NuGet endpoint' {
        $workflow = Get-Content -LiteralPath $script:WorkflowPath -Raw

        $workflow | Should -Not -Match 'api\.nuget\.org'
        $workflow |
            Should -Match 'git rev-parse "refs/tags/\$env:RELEASE_TAG\^\{commit\}"'
        $workflow |
            Should -Match 'RELEASE_TAG_SHA: \$\{\{ steps\.tag\.outputs\.SHA \}\}'
    }
}
