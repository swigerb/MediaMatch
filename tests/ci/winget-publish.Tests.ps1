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
                [string]$ZipPath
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

        function New-VerifiedPackage {
            $created = Invoke-WorkflowStep -Name 'Create ZIP archive'
            $created.Succeeded | Should -BeTrue -Because $created.Output
            $zipPath = Get-CreatedZipPath
            $verified = Invoke-WorkflowStep `
                -Name 'Verify ZIP notices' `
                -ZipPath $zipPath
            $verified.Succeeded | Should -BeTrue -Because $verified.Output
            return $zipPath
        }

        function Remove-ZipEntry {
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

        function Replace-ZipEntry {
            param(
                [string]$ZipPath,
                [string]$EntryName,
                [string]$Content
            )

            Remove-ZipEntry -ZipPath $ZipPath -EntryName $EntryName
            Add-ZipEntry -ZipPath $ZipPath -EntryName $EntryName -Content $Content
        }

        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $script:WorkflowPath = Join-Path $script:RepoRoot '.github/workflows/winget-publish.yml'
        $script:WorkflowRunScripts = @{}

        foreach ($stepName in @('Create ZIP archive', 'Verify ZIP notices')) {
            $script:WorkflowRunScripts[$stepName] = Get-WorkflowRunScript `
                -Path $script:WorkflowPath `
                -StepName $stepName
        }
    }

    BeforeEach {
        $script:TestRoot = Join-Path $env:TEMP "MediaMatch-tests/winget-$([guid]::NewGuid())"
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
    }

    It 'creates and verifies a ZIP when only the repository LICENSE exists' {
        $created = Invoke-WorkflowStep -Name 'Create ZIP archive'
        $created.Succeeded | Should -BeTrue -Because $created.Output

        $zipPath = Get-CreatedZipPath
        $verified = Invoke-WorkflowStep -Name 'Verify ZIP notices' -ZipPath $zipPath
        $verified.Succeeded | Should -BeTrue -Because $verified.Output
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
        $zipPath = New-VerifiedPackage
        Remove-ZipEntry -ZipPath $zipPath -EntryName 'LICENSE.txt'

        $result = Invoke-WorkflowStep -Name 'Verify ZIP notices' -ZipPath $zipPath

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match 'exactly one LICENSE\.txt entry, found 0'
    }

    It 'fails when the ZIP LICENSE.txt entry bytes changed' {
        $zipPath = New-VerifiedPackage
        Replace-ZipEntry -ZipPath $zipPath -EntryName 'LICENSE.txt' -Content 'changed ZIP license'

        $result = Invoke-WorkflowStep -Name 'Verify ZIP notices' -ZipPath $zipPath

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match 'LICENSE\.txt differs from the repository source'
    }

    It 'fails when the ZIP has duplicate LICENSE.txt entries' {
        $zipPath = New-VerifiedPackage
        Add-ZipEntry -ZipPath $zipPath -EntryName 'LICENSE.txt' -Content 'duplicate license'

        $result = Invoke-WorkflowStep -Name 'Verify ZIP notices' -ZipPath $zipPath

        $result.Succeeded | Should -BeFalse
        $result.Output | Should -Match 'exactly one LICENSE\.txt entry, found 2'
    }

    It 'fails when a nested third-party ZIP license changed' {
        $zipPath = New-VerifiedPackage
        Replace-ZipEntry `
            -ZipPath $zipPath `
            -EntryName 'THIRD_PARTY_LICENSES/nested/vendor/LICENSE.txt' `
            -Content 'changed nested license'

        $result = Invoke-WorkflowStep -Name 'Verify ZIP notices' -ZipPath $zipPath

        $result.Succeeded | Should -BeFalse
        $result.Output |
            Should -Match 'THIRD_PARTY_LICENSES/nested/vendor/LICENSE\.txt differs'
    }
}
