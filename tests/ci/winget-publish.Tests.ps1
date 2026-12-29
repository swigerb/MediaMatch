Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Describe 'CLI distribution' {
    BeforeAll {
        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        . (Join-Path $script:RepoRoot 'scripts/release/CliArchive.ps1')
        $script:Assemble = Join-Path $script:RepoRoot 'scripts/release/New-CliDistribution.ps1'
    }

    Context 'Windows archive notice and command verification' {
        BeforeEach {
            $script:Stage = Join-Path $TestDrive 'stage'
            $script:Archive = Join-Path $TestDrive 'MediaMatch-CLI-1.1.0-win-x64.zip'
            $script:Extracted = Join-Path $TestDrive 'extracted'
            $script:Nested = 'THIRD_PARTY_LICENSES/nested/vendor/LICENSE.txt'
            New-Item -ItemType Directory -Path (Split-Path (Join-Path $TestDrive $script:Nested)) -Force | Out-Null
            Set-Content -LiteralPath (Join-Path $TestDrive 'LICENSE') -Value 'repository license'
            Set-Content -LiteralPath (Join-Path $TestDrive 'THIRD_PARTY_NOTICES.md') -Value 'notices'
            Set-Content -LiteralPath (Join-Path $TestDrive $script:Nested) -Value 'vendor license'
            $script:Notices = Get-CliNoticeMap $TestDrive
            New-Item -ItemType Directory -Path $script:Stage | Out-Null
            Copy-Item -LiteralPath (Join-Path $TestDrive 'LICENSE') -Destination (Join-Path $script:Stage 'LICENSE.txt')
            Copy-Item -Path (Join-Path $TestDrive 'THIRD_PARTY*') -Destination $script:Stage -Recurse
            Set-Content -LiteralPath (Join-Path $script:Stage 'mediamatch.exe') -Value 'apphost'
            Set-Content -LiteralPath (Join-Path $script:Stage 'MediaMatch.CLI.pdb') -Value 'debug symbols'
        }

        AfterEach {
            Get-ChildItem -LiteralPath $TestDrive | Remove-Item -Recurse -Force
        }

        It 'ships only the renamed apphost and exact notices when the repository has LICENSE but not LICENSE.txt' {
            Compress-CliArchive $script:Stage $script:Archive $script:Notices
            $entry = Expand-CliArchive $script:Archive $script:Extracted $script:Notices
            (Split-Path $entry -Leaf) | Should -BeExactly 'mediamatch.exe'
            (Get-Content -LiteralPath $entry) | Should -BeExactly 'apphost'
            @(Get-ChildItem -LiteralPath $script:Extracted -File -Recurse).Count | Should -Be 4
            Get-Content -LiteralPath (Join-Path $script:Extracted $script:Nested) | Should -BeExactly 'vendor license'
        }

        It 'rejects missing or changed published notices and extra runtime sidecars' {
            $license = Join-Path $script:Stage 'LICENSE.txt'
            Set-Content -LiteralPath $license -Value 'altered'
            { Compress-CliArchive $script:Stage $script:Archive $script:Notices } | Should -Throw '*LICENSE.txt differs*'
            Remove-Item -LiteralPath $license
            { Compress-CliArchive $script:Stage $script:Archive $script:Notices } | Should -Throw '*missing LICENSE.txt*'
            Copy-Item -LiteralPath (Join-Path $TestDrive 'LICENSE') -Destination $license
            Set-Content -LiteralPath (Join-Path $script:Stage 'MediaMatch.CLI.dll') -Value 'sidecar'
            { Compress-CliArchive $script:Stage $script:Archive $script:Notices } | Should -Throw '*MediaMatch.CLI.dll*'
        }

        It 'rejects <Change> ZIP entry <Name>' -ForEach @(
            @{ Change = 'missing'; Name = 'LICENSE.txt'; Failure = '*one LICENSE.txt entry, found 0*' }
            @{ Change = 'duplicate'; Name = 'LICENSE.txt'; Failure = '*one LICENSE.txt entry, found 2*' }
            @{ Change = 'modified'; Name = 'LICENSE.txt'; Failure = '*LICENSE.txt differs*' }
            @{ Change = 'modified'; Name = 'THIRD_PARTY_LICENSES/nested/vendor/LICENSE.txt'; Failure = '*vendor/LICENSE.txt differs*' }
            @{ Change = 'wrong case'; Name = 'mediamatch.exe'; Failure = '*one mediamatch.exe entry, found 0*' }
        ) {
            param($Change, $Name, $Failure)
            Compress-CliArchive $script:Stage $script:Archive $script:Notices
            $zip = [IO.Compression.ZipFile]::Open($script:Archive, 'Update')
            try {
                if ($Change -ne 'duplicate') { $zip.GetEntry($Name).Delete() }
                if ($Change -eq 'wrong case') { $Name = $Name.ToUpperInvariant() }
                if ($Change -ne 'missing') {
                    $writer = [IO.StreamWriter]::new($zip.CreateEntry($Name).Open())
                    try { $writer.Write('altered') } finally { $writer.Dispose() }
                }
            } finally { $zip.Dispose() }
            { Expand-CliArchive $script:Archive $script:Extracted $script:Notices } | Should -Throw $Failure
        }
    }

    Context 'Native smoke provenance' {
        BeforeAll {
            $script:ValidInfo = @{
                command = 'info'; status = 'success'; exitCode = 0
                items = @{
                    version = '1.0.0'; commit = 'b' * 40; host = 'cli'; runtimeIdentifier = 'win-x64'
                    selfContained = $true
                    paths = @{ settings = 'C:\settings'; logs = 'C:\logs'
                        undoJournal = 'C:\settings\undo.json'; auditLog = 'C:\settings\rename-audit.jsonl' }
                }
            } | ConvertTo-Json -Depth 4 -Compress
            function Invoke-SmokeFixture {
                param([AllowNull()][string]$VersionOutput, [string]$TagSha = ('b' * 40),
                    [string]$Info = $script:ValidInfo)

                $stub = Join-Path $TestDrive 'fake-cli.cmd'
                $lines = @('@echo off', 'if "%~1"=="--version" (')
                if ($VersionOutput) { $lines += @($VersionOutput -split "`r?`n" | ForEach-Object { "  echo $_" }) }
                $lines += @(
                    '  exit /b 0'
                    ')'
                    'if "%~1"=="--help" ('
                    '  echo Description:'
                    '  exit /b 0'
                    ')'
                    'if "%~1"=="scan" ('
                    '  echo {"exitCode":0}'
                    '  exit /b 0'
                    ')'
                    'if "%~1 %~2 %~3"=="info -o json" ('
                    "  echo $Info"
                    '  exit /b 0'
                    ')'
                    'exit /b 1'
                )
                Set-Content -LiteralPath $stub -Value $lines
                Test-CliCommand $stub '1.0.0' $TagSha $TestDrive 'win-x64'
            }
        }

        It 'requires valid info even when help omits it and the process exits zero' {
            $version = '1.0.0+' + ('b' * 40)
            { Invoke-SmokeFixture $version } | Should -Not -Throw
            { Invoke-SmokeFixture $version -Info "[$script:ValidInfo]" } | Should -Throw '*Invalid CLI info*'
            foreach ($mutation in @(
                $script:ValidInfo.Replace('"info"', '"scan"')
                $script:ValidInfo.Replace('"exitCode":0', '"exitCode":"0"')
                $script:ValidInfo.Replace('"exitCode":0', '"exitCode":1')
                $script:ValidInfo.Replace(('b' * 40), ('a' * 40))
                $script:ValidInfo.Replace('win-x64', 'win-arm64')
                $script:ValidInfo.Replace('true', 'false')
                $script:ValidInfo.Replace('"auditLog"', '"missing"')
            )) {
                { Invoke-SmokeFixture $version -Info $mutation } | Should -Throw '*Invalid CLI info*'
            }
        }

        It 'rejects an invalid resolved tag commit' {
            { Invoke-SmokeFixture '1.0.0+short' -TagSha 'short' } | Should -Throw '*not a full lowercase commit ID*'
        }

        It 'rejects <_> as CLI version evidence' -ForEach @(
            '1.0.0', ('1.0.0+' + ('a' * 40)), ('1.0.1+' + ('b' * 40)), '',
            ('1.0.0+' + ('g' * 40)), '1.0.0-preview.1', '1.0.0.0', '1x0x0',
            ("1.0.0+" + ('b' * 40) + "`nunexpected"), '1.0.0+aaaaaaaa'
        ) {
            $output = $_
            { Invoke-SmokeFixture $output } | Should -Throw "*does not match '1.0.0+*"
        }
    }

    Context 'Distribution assets' {
        It 'binds every URL and checksum to its actual architecture and rejects incomplete sets' {
            $archives = New-Item -ItemType Directory -Path (Join-Path $TestDrive 'archives')
            $out = Join-Path $TestDrive 'distribution'
            $names = @('win-x64.zip','win-arm64.zip','linux-x64.tar.gz','osx-arm64.tar.gz')
            foreach ($target in $names) {
                Set-Content -LiteralPath (Join-Path $archives "MediaMatch-CLI-1.1.0-$target") -Value "fixture $target"
            }
            & $script:Assemble -Archives $archives -Destination $out -Version '1.1.0'
            $installer = Get-Content -Raw -LiteralPath (Join-Path $out 'winget-manifests/manifests/s/swigerb/MediaMatch/1.1.0/swigerb.MediaMatch.installer.yaml')
            $brew = Get-Content -Raw -LiteralPath (Join-Path $out 'Formula/mediamatch.rb')
            $sums = Get-Content -LiteralPath (Join-Path $out 'assets/SHA256SUMS')
            $sums.Count | Should -Be 5
            foreach ($target in $names) {
                $name = "MediaMatch-CLI-1.1.0-$target"
                $hash = (Get-FileHash -LiteralPath (Join-Path $archives $name)).Hash.ToLowerInvariant()
                $sums | Should -Contain "$hash  $name"
                if ($target -match '^win-(.+)\.zip$') {
                    $block = ($installer -split '  - Architecture: ' | Where-Object { $_.StartsWith($Matches[1]) })
                    $block | Should -Match ([regex]::Escape("v1.1.0/$name"))
                    $block | Should -Match $hash
                    $block | Should -Match 'RelativeFilePath: mediamatch\.exe\s+PortableCommandAlias: mediamatch'
                } else {
                    $platform = if ($target -like 'osx-*') { 'OS.mac?' } else { 'OS.linux?' }
                    $url = "https://github.com/swigerb/MediaMatch/releases/download/v1.1.0/$name"
                    $brew | Should -Match ([regex]::Escape($platform) + '\s+url "' + [regex]::Escape($url) + '"\s+sha256 "' + $hash + '"')
                }
            }
            $scriptHash = (Get-FileHash -LiteralPath (Join-Path $out 'assets/install.sh')).Hash.ToLowerInvariant()
            $sums | Should -Contain "$scriptHash  install.sh"
            Remove-Item -LiteralPath (Join-Path $archives 'MediaMatch-CLI-1.1.0-win-arm64.zip')
            { & $script:Assemble $archives (Join-Path $TestDrive 'missing') '1.1.0' } | Should -Throw '*win-arm64.zip*'
        }

        It 'refuses a release without the macOS package' {
            $archives = Join-Path $TestDrive 'no-mac'
            New-Item -ItemType Directory -Path $archives | Out-Null
            foreach ($target in 'win-x64.zip','win-arm64.zip','linux-x64.tar.gz') {
                Set-Content -LiteralPath (Join-Path $archives "MediaMatch-CLI-1.1.0-$target") -Value "fixture $target"
            }
            { & $script:Assemble $archives (Join-Path $TestDrive 'no-mac-out') '1.1.0' } | Should -Throw '*osx-arm64.tar.gz*'

            $packages = (Get-Content -LiteralPath (Join-Path $script:RepoRoot '.github/workflows/cli-packages.yml') -Raw) -replace "`r`n", "`n"
            $packages | Should -Match '(?m)^  assemble:\n(?:    name: .+\n)?    needs: \[package, package-macos\]$'
            $checks = [regex]::Match($packages, '(?ms)^  windows-linux-checks:\n.*?(?=^  \w)').Value
            $checks | Should -Match 'never published'
            $checks | Should -Not -Match 'upload-artifact'
            $packages.Replace($checks, '') | Should -Not -Match 'never published'
            $release = Get-Content -LiteralPath (Join-Path $script:RepoRoot '.github/workflows/release-windows.yml') -Raw
            $release | Should -Match '(?m)^    needs: cli\r?$'
            $release | Should -Match "needs\.cli\.result == 'success'"
        }

        It 'checks the published files against the release commit and never uploads to the release' {
            $workflow = Get-Content -LiteralPath (Join-Path $script:RepoRoot '.github/workflows/winget-publish.yml') -Raw
            $workflow | Should -Not -Match 'gh release upload|contents: write|cli-packages\.yml'
            $workflow | Should -Match 'git rev-parse "refs/tags/\$env:RELEASE_TAG\^\{commit\}"'
            $workflow | Should -Match 'RELEASE_TAG_SHA: \$\{\{ needs\.validate\.outputs\.commit \}\}'
            $workflow | Should -Match 'Assert-BuildAttestation\.ps1 -Directory \$published'
            $workflow | Should -Match 'New-CliDistribution\.ps1 -Archives \$archives'
        }

        It 'installs the published bytes on clean runners before the release run can succeed' {
            $publish = Get-Content -LiteralPath (Join-Path $script:RepoRoot '.github/workflows/winget-publish.yml') -Raw
            $publish | Should -Match '(?m)^  verify:\r?\n    needs: homebrew-tap\r?\n    uses: \./\.github/workflows/cli-release-verify\.yml'
            $publish | Should -Match '(?m)^  homebrew-tap:\r?\n    needs: \[validate, metadata\]'
            $verify = Get-Content -LiteralPath (Join-Path $script:RepoRoot '.github/workflows/cli-release-verify.yml') -Raw
            foreach ($rid in 'win-x64','win-arm64','linux-x64','osx-arm64') { $verify | Should -Match "rid: $rid \}" }
            $verify | Should -Match 'sha256sum --check --strict SHA256SUMS'
            $verify | Should -Match 'The tag does not regenerate the published SHA256SUMS'
            $removal = $verify.IndexOf('Remove every .NET installation', [StringComparison]::Ordinal)
            $removal | Should -BeGreaterThan 0
            $verify.IndexOf('Test-Cli $command', [StringComparison]::Ordinal) | Should -BeGreaterThan $removal
            foreach ($method in "'winget'", "'homebrew'", "'script'") { $verify | Should -Match "Test-Cli .+ $method" }
        }
    }

    Context 'CLI files in the draft release' {
        BeforeAll {
            $script:AddAssets = Join-Path $script:RepoRoot 'scripts/release/Add-CliReleaseAssets.ps1'
        }

        BeforeEach {
            $script:Source = Join-Path $TestDrive 'assets'
            $script:Release = Join-Path $TestDrive 'release'
            New-Item -ItemType Directory -Path $script:Source, $script:Release | Out-Null
            Set-Content -LiteralPath (Join-Path $script:Release 'SHA256SUMS.txt') -Value 'desktop'
            $lines = foreach ($name in 'MediaMatch-CLI-1.3.0-win-x64.zip', 'MediaMatch-CLI-1.3.0-win-arm64.zip',
                'MediaMatch-CLI-1.3.0-linux-x64.tar.gz', 'MediaMatch-CLI-1.3.0-osx-arm64.tar.gz', 'install.sh') {
                $path = Join-Path $script:Source $name
                Set-Content -LiteralPath $path -Value "fixture $name"
                (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant() + "  $name"
            }
            Set-Content -LiteralPath (Join-Path $script:Source 'SHA256SUMS') -Value $lines
        }

        AfterEach {
            Get-ChildItem -LiteralPath $TestDrive | Remove-Item -Recurse -Force
        }

        It 'adds the six files and keeps the desktop checksums' {
            & $script:AddAssets -Source $script:Source -Destination $script:Release -Version '1.3.0'
            @(Get-ChildItem -LiteralPath $script:Release).Count | Should -Be 7
            Get-Content -LiteralPath (Join-Path $script:Release 'SHA256SUMS.txt') | Should -BeExactly 'desktop'
        }

        It 'stages nothing when a file is <Change>' -ForEach @(
            @{ Change = 'missing'; Failure = '*CLI release files differ*' }
            @{ Change = 'unexpected'; Failure = '*CLI release files differ*' }
            @{ Change = 'altered'; Failure = '*install.sh does not match SHA256SUMS*' }
            @{ Change = 'already staged'; Failure = '*already contains install.sh*' }
        ) {
            $file = Join-Path $script:Source 'install.sh'
            switch ($Change) {
                'missing' { Remove-Item -LiteralPath $file }
                'unexpected' { Set-Content -LiteralPath (Join-Path $script:Source 'extra.txt') -Value 'extra' }
                'altered' { Set-Content -LiteralPath $file -Value 'altered' }
                'already staged' { Copy-Item -LiteralPath $file -Destination $script:Release }
            }
            $before = @(Get-ChildItem -LiteralPath $script:Release).Count
            { & $script:AddAssets -Source $script:Source -Destination $script:Release -Version '1.3.0' } |
                Should -Throw $Failure
            @(Get-ChildItem -LiteralPath $script:Release).Count | Should -Be $before
        }
    }

    Context 'Build record verification' {
        BeforeAll {
            $script:Attestation = Join-Path $script:RepoRoot 'scripts/release/Assert-BuildAttestation.ps1'
        }

        BeforeEach {
            $script:Files = Join-Path $TestDrive 'files'
            $script:Log = Join-Path $TestDrive 'gh.log'
            New-Item -ItemType Directory -Path $script:Files | Out-Null
            Set-Content -LiteralPath (Join-Path $script:Files 'a.zip') -Value 'a'
            Set-Content -LiteralPath (Join-Path $script:Files 'b.exe') -Value 'b'
            $script:RecordGh = Join-Path $TestDrive 'gh.ps1'
            Set-Content -LiteralPath $script:RecordGh -Value @'
$args -join ' ' | Add-Content -LiteralPath (Join-Path $PSScriptRoot 'gh.log')
if ((Get-Content -LiteralPath $args[2]) -ceq 'forged') { 'no attestations found'; exit 1 }
exit 0
'@
            $script:Arguments = @{
                Directory = $script:Files; Repository = 'swigerb/MediaMatch'; SourceSha = 'a' * 40
                GhPath = $script:RecordGh; RetrySeconds = 0.01
            }
        }

        AfterEach {
            Get-ChildItem -LiteralPath $TestDrive | Remove-Item -Recurse -Force
        }

        It 'checks every file against the repository, commit and workflow' {
            & $script:Attestation @script:Arguments -SignerWorkflow '.github/workflows/release-windows.yml' |
                Should -BeLike 'Verified the build record of 2 files*'
            $calls = @(Get-Content -LiteralPath $script:Log)
            $calls.Count | Should -Be 2
            foreach ($call in $calls) {
                $call | Should -BeLike ('attestation verify * --repo swigerb/MediaMatch --source-digest ' + ('a' * 40) +
                    ' --deny-self-hosted-runners --signer-workflow swigerb/MediaMatch/.github/workflows/release-windows.yml')
            }
        }

        It 'rejects a file without a record after a bounded retry' {
            Set-Content -LiteralPath (Join-Path $script:Files 'b.exe') -Value 'forged'
            { & $script:Attestation @script:Arguments } | Should -Throw '*No valid build record for b.exe*'
            @(Get-Content -LiteralPath $script:Log).Count | Should -Be 4
        }

        It 'rejects an empty directory' {
            Get-ChildItem -LiteralPath $script:Files | Remove-Item
            { & $script:Attestation @script:Arguments } | Should -Throw '*No files to verify*'
        }
    }

    Context 'Homebrew tap update' {
        BeforeAll {
            $script:UpdateTap = Join-Path $script:RepoRoot 'scripts/release/Update-HomebrewTap.ps1'
            function Write-TestFormula([string]$Path, [string]$Version, [string]$Hash = 'aa') {
                New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force | Out-Null
                $text = "class Mediamatch < Formula`n" +
                    "  url `"https://github.com/swigerb/MediaMatch/releases/download/v$Version/MediaMatch-CLI-$Version-osx-arm64.tar.gz`"`n" +
                    "  sha256 `"$Hash`"`n" +
                    "  url `"https://github.com/swigerb/MediaMatch/releases/download/v$Version/MediaMatch-CLI-$Version-linux-x64.tar.gz`"`n" +
                    "end`n"
                [IO.File]::WriteAllText($Path, $text)
            }
        }

        BeforeEach {
            $script:Generated = Join-Path $TestDrive 'generated/mediamatch.rb'
            $script:Tap = Join-Path $TestDrive 'tap'
            $script:TapFormula = Join-Path $script:Tap 'Formula/mediamatch.rb'
            Write-TestFormula $script:Generated '1.2.0'
        }

        AfterEach {
            Get-ChildItem -LiteralPath $TestDrive | Remove-Item -Recurse -Force
        }

        It 'publishes the generated bytes into a new or older tap' -ForEach @(
            @{ Existing = $null },
            @{ Existing = '1.1.2' }
        ) {
            if ($Existing) { Write-TestFormula $script:TapFormula $Existing }
            New-Item -ItemType Directory -Path $script:Tap -Force | Out-Null
            & $script:UpdateTap -Formula $script:Generated -Tap $script:Tap -Version '1.2.0' | Should -Be 'updated'
            (Get-FileHash -LiteralPath $script:TapFormula).Hash | Should -Be (Get-FileHash -LiteralPath $script:Generated).Hash
        }

        It 'leaves an identical published formula unchanged' {
            New-Item -ItemType Directory -Path (Split-Path -Parent $script:TapFormula) -Force | Out-Null
            Copy-Item -LiteralPath $script:Generated -Destination $script:TapFormula
            & $script:UpdateTap -Formula $script:Generated -Tap $script:Tap -Version '1.2.0' | Should -Be 'current'
        }

        It 'refuses to downgrade or rewrite a published version' -ForEach @(
            @{ Existing = '1.10.0'; Hash = 'aa'; Message = '*refusing to downgrade*' },
            @{ Existing = '1.2.0'; Hash = 'bb'; Message = '*different formula for 1.2.0*' }
        ) {
            Write-TestFormula $script:TapFormula $Existing $Hash
            $before = (Get-FileHash -LiteralPath $script:TapFormula).Hash
            { & $script:UpdateTap -Formula $script:Generated -Tap $script:Tap -Version '1.2.0' } | Should -Throw $Message
            (Get-FileHash -LiteralPath $script:TapFormula).Hash | Should -Be $before
        }

        It 'rejects a generated formula for another version' {
            New-Item -ItemType Directory -Path $script:Tap -Force | Out-Null
            { & $script:UpdateTap -Formula $script:Generated -Tap $script:Tap -Version '1.2.1' } |
                Should -Throw '*is for 1.2.0, not 1.2.1*'
            Test-Path -LiteralPath $script:TapFormula | Should -BeFalse
        }
    }
}
