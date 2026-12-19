Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Describe 'Windows visual script safety decisions' {
    BeforeAll {
        function Invoke-HostSafeScript {
            param(
                [Parameter(Mandatory)][string]$Path,
                [Parameter(Mandatory)][string[]]$Arguments
            )

            $previousUserName = $env:USERNAME
            try {
                $env:USERNAME = 'MediaMatchCiHost'
                $output = @(
                    & pwsh `
                        -NoLogo `
                        -NoProfile `
                        -NonInteractive `
                        -File $Path `
                        @Arguments 2>&1
                ) | Out-String
                $exitCode = $LASTEXITCODE
                return [PSCustomObject]@{
                    ExitCode = $exitCode
                    Output = $output
                }
            }
            finally {
                $env:USERNAME = $previousUserName
            }
        }

        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $script:SmokeScript = Join-Path $script:RepoRoot 'scripts/release/smoke-windows.ps1'
        $script:VisualScript =
            Join-Path $script:RepoRoot 'scripts/release/sandbox-visual.ps1'
    }

    BeforeEach {
        $script:TestRoot = Join-Path $env:TEMP `
            "MediaMatch-tests/visual-script-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $script:TestRoot | Out-Null
    }

    AfterEach {
        Remove-Item -LiteralPath $script:TestRoot -Recurse -Force
    }

    It 'refuses smoke execution on a host without disposable-profile acknowledgement' {
        $result = Invoke-HostSafeScript `
            -Path $script:SmokeScript `
            -Arguments @(
                '-ExePath',
                (Join-Path $script:TestRoot 'missing.exe')
            )

        $result.ExitCode | Should -Be 3
        $record = $result.Output | ConvertFrom-Json
        $record.success | Should -BeFalse
        $record.status | Should -Be 'refused'
        $record.error | Should -Match 'Refusing to launch outside Windows Sandbox'
    }

    It 'validates the smoke timeout before execution' {
        $result = Invoke-HostSafeScript `
            -Path $script:SmokeScript `
            -Arguments @(
                '-ExePath',
                (Join-Path $script:TestRoot 'missing.exe'),
                '-TimeoutSeconds',
                '0'
            )

        $result.ExitCode | Should -Not -Be 0
        $result.Output | Should -Match 'argument is less than the minimum allowed range'
    }

    It 'keeps path, extension, window, and launch smoke checks in fail-closed order' {
        $source = Get-Content -LiteralPath $script:SmokeScript -Raw
        $refusal = $source.IndexOf(
            'Refusing to launch outside Windows Sandbox',
            [StringComparison]::Ordinal)
        $resolution = $source.IndexOf(
            'Resolve-Path -LiteralPath $ExePath',
            [StringComparison]::Ordinal)
        $extension = $source.IndexOf(
            "throw `"The resolved payload is not an executable:",
            [StringComparison]::Ordinal)
        $launch = $source.IndexOf(
            '[System.Diagnostics.Process]::Start($startInfo)',
            [StringComparison]::Ordinal)
        $windowIdentity = $source.IndexOf(
            '$candidateTitle.Equals("Media Match"',
            [StringComparison]::Ordinal)

        $refusal | Should -BeGreaterThan -1
        $refusal | Should -BeLessThan $resolution
        $resolution | Should -BeLessThan $extension
        $extension | Should -BeLessThan $launch
        $windowIdentity | Should -BeGreaterThan $launch
    }

    It 'checks release-gate Home selectors against production XAML controllers' {
        $source = Get-Content -LiteralPath $script:SmokeScript -Raw
        $homeXamlPath = Join-Path $script:RepoRoot 'src/MediaMatch.App/Pages/HomePage.xaml'
        $homeXaml = [xml](Get-Content -LiteralPath $homeXamlPath -Raw)
        $controllerIds = @(
            $homeXaml.SelectNodes('//*') | ForEach-Object {
                foreach ($attribute in $_.Attributes) {
                    if (
                        $attribute.Name -eq 'AutomationProperties.AutomationId' -or
                        ($attribute.Prefix -eq 'x' -and $attribute.LocalName -eq 'Name')
                    ) {
                        $attribute.Value
                    }
                }
            }
        )
        $expectedPageIds = @(
            'AddFilesButton',
            'MatchPreviewButton',
            'RenameActionSelector',
            'PairedReviewDropArea',
            'EmptyStateArea',
            'RenameApplyButton'
        )
        $expectedPageIds | ForEach-Object {
            $controllerIds | Should -Contain $_
        }

        $navigationMarkup = @(
            Get-Content -LiteralPath (
                Join-Path $script:RepoRoot 'src/MediaMatch.App/MainWindow.xaml'
            ) -Raw
            Get-Content -LiteralPath (
                Join-Path $script:RepoRoot 'src/MediaMatch.App/MainWindow.xaml.cs'
            ) -Raw
        ) -join "`n"
        $expectedNavigationIds = @(
            'MainNavigationHome',
            'MainNavigationSettings',
            'MainNavigationHistory'
        )
        $expectedNavigationIds | ForEach-Object {
            $navigationMarkup | Should -Match "`"$_`""
        }

        $expectedHomeIds = @(
            $expectedNavigationIds
            $expectedPageIds
        )
        $homeBlock = [regex]::Match(
            $source,
            '(?s)Home\s*=\s*@\((?<ids>.*?)\)\s*History\s*='
        )
        $homeBlock.Success | Should -BeTrue
        $smokeHomeIds = @(
            [regex]::Matches($homeBlock.Groups['ids'].Value, '"([^"]+)"') |
                ForEach-Object { $_.Groups[1].Value }
        )
        $smokeHomeIds | Should -Be $expectedHomeIds
        $controllerIds | Should -Not -Contain 'RenamePreviewList'
        $source | Should -Match (
            '(?s)\$applyButton = Find-ByAutomationId.*?' +
            '"RenameApplyButton".*?if \(\$applyButton\.Current\.IsEnabled\)'
        )

        $maximize = $source.IndexOf(
            '$windowPattern.SetWindowVisualState(',
            [StringComparison]::Ordinal)
        $homeWait = $source.IndexOf(
            '-AutomationId "MainNavigationHome"',
            [StringComparison]::Ordinal)
        $maximize | Should -BeGreaterThan -1
        $maximize | Should -BeLessThan $homeWait
    }

    It 'validates the sandbox capture plan before visual setup' {
        $result = Invoke-HostSafeScript `
            -Path $script:VisualScript `
            -Arguments @(
                '-PayloadDirectory',
                $script:TestRoot,
                '-OutputDirectory',
                (Join-Path $script:TestRoot 'output'),
                '-CapturePlan',
                'NotAPlan'
            )

        $result.ExitCode | Should -Not -Be 0
        $result.Output | Should -Match 'Cannot validate argument on parameter'
    }

    It 'refuses guest mode on the host and writes failure evidence' {
        $outputDirectory = Join-Path $script:TestRoot 'guest-output'
        $result = Invoke-HostSafeScript `
            -Path $script:VisualScript `
            -Arguments @(
                '-GuestMode',
                '-PayloadDirectory',
                $script:TestRoot,
                '-OutputDirectory',
                $outputDirectory
            )

        $result.ExitCode | Should -Be 1
        $failurePath = Join-Path $outputDirectory 'failure.json'
        $failure = Get-Content -LiteralPath $failurePath -Raw | ConvertFrom-Json
        $failure.success | Should -BeFalse
        $failure.sandbox | Should -BeFalse
        $failure.error | Should -Match 'GuestMode is available only inside Windows Sandbox'
    }

    It 'rejects a missing visual payload directory before starting a sandbox' {
        $result = Invoke-HostSafeScript `
            -Path $script:VisualScript `
            -Arguments @(
                '-PayloadDirectory',
                (Join-Path $script:TestRoot 'missing'),
                '-OutputDirectory',
                (Join-Path $script:TestRoot 'output')
            )

        $result.ExitCode | Should -Not -Be 0
        $result.Output | Should -Match 'Payload directory not found'
    }

    It 'rejects a payload without the expected application identity' {
        $payloadDirectory = Join-Path $script:TestRoot 'payload'
        New-Item -ItemType Directory -Force -Path $payloadDirectory | Out-Null

        $result = Invoke-HostSafeScript `
            -Path $script:VisualScript `
            -Arguments @(
                '-PayloadDirectory',
                $payloadDirectory,
                '-OutputDirectory',
                (Join-Path $script:TestRoot 'output')
            )

        $result.ExitCode | Should -Not -Be 0
        $result.Output | Should -Match 'does not contain MediaMatch\.App\.exe'
    }

    It 'rejects existing visual evidence before checking sandbox availability' {
        $payloadDirectory = Join-Path $script:TestRoot 'payload'
        $outputDirectory = Join-Path $script:TestRoot 'output'
        New-Item -ItemType Directory -Force `
            -Path $payloadDirectory, $outputDirectory | Out-Null
        [IO.File]::WriteAllText(
            (Join-Path $payloadDirectory 'MediaMatch.App.exe'),
            'not executable; the no-clobber guard must reject first')
        [IO.File]::WriteAllText(
            (Join-Path $outputDirectory 'existing.txt'),
            'evidence')

        $result = Invoke-HostSafeScript `
            -Path $script:VisualScript `
            -Arguments @(
                '-PayloadDirectory',
                $payloadDirectory,
                '-OutputDirectory',
                $outputDirectory
            )

        $result.ExitCode | Should -Not -Be 0
        $result.Output | Should -Match 'Output directory must be empty'
        $result.Output | Should -Not -Match 'Windows Sandbox is unavailable'
    }
}
