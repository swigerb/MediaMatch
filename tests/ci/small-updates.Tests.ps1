Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Describe 'Small updates' {
    BeforeAll {
        $script:ReleaseScripts = (Resolve-Path (Join-Path $PSScriptRoot '../../scripts/release')).Path
        Add-Type -AssemblyName System.IO.Compression.FileSystem

        function Write-Package([string]$Path, [hashtable]$Files) {
            $archive = [IO.Compression.ZipFile]::Open($Path, 'Create')
            try {
                foreach ($name in $Files.Keys) {
                    $writer = [IO.StreamWriter]::new($archive.CreateEntry("lib/app/$name").Open())
                    try { $writer.Write($Files[$name]) } finally { $writer.Dispose() }
                }
            }
            finally { $archive.Dispose() }
        }
    }

    BeforeEach {
        $script:Root = Join-Path ([IO.Path]::GetTempPath()) "MediaMatch-tests/small-updates-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $script:Root | Out-Null
    }

    AfterEach {
        Remove-Item -LiteralPath $script:Root -Recurse -Force
    }

    Context 'finding the previous release' {
        BeforeEach {
            $script:FakeGh = Join-Path $script:Root 'gh.ps1'
            $script:Calls = Join-Path $script:Root 'calls.txt'
            $script:Destination = Join-Path $script:Root 'previous'
            @'
Add-Content -LiteralPath (Join-Path $PSScriptRoot 'calls.txt') -Value ($args -join ' ')
$global:LASTEXITCODE = 0
if ($args[0] -eq 'api' -and $args[1] -like '*/releases*') { Get-Content (Join-Path $PSScriptRoot 'tags.txt') }
elseif ($args[0] -eq 'api') { 'a' * 40 }
elseif ($args[0] -eq 'release') {
    $folder = $args[$args.IndexOf('--dir') + 1]
    Get-Content (Join-Path $PSScriptRoot 'assets.txt') | ForEach-Object { Set-Content (Join-Path $folder $_) 'package' }
}
elseif (Test-Path (Join-Path $PSScriptRoot 'no-record')) { 'no attestation'; exit 1 }
'@ | Set-Content -LiteralPath $script:FakeGh
            'MediaMatch.Desktop-1.10.0-win-x64-full.nupkg', 'MediaMatch.Desktop-1.10.0-win-arm64-full.nupkg' |
                Set-Content -LiteralPath (Join-Path $script:Root 'assets.txt')

            function Get-Previous([string]$Version, [string[]]$Tags) {
                $Tags | Set-Content -LiteralPath (Join-Path $script:Root 'tags.txt')
                & (Join-Path $script:ReleaseScripts 'Get-PreviousWindowsPackages.ps1') -Repository 'o/r' `
                    -Version $Version -Destination $script:Destination -GhPath $script:FakeGh
            }
        }

        It 'starts from the newest published version and checks its build records' {
            Get-Previous '1.11.0' @('v1.9.0', 'v1.10.0', 'v1.3.0', 'cli-v9.0.0')

            @(Get-ChildItem -LiteralPath $script:Destination).Count | Should -Be 2
            $calls = Get-Content -LiteralPath $script:Calls
            @($calls -like 'release download v1.10.0*').Count | Should -Be 1
            $checks = @($calls -like 'attestation verify*')
            $checks.Count | Should -Be 2
            $checks | ForEach-Object {
                $_ | Should -BeLike "*--source-digest $('a' * 40)*o/r/.github/workflows/release-windows.yml*"
            }
        }

        It 'makes no small update for <Version> after <Tags>' -TestCases @(
            @{ Version = '1.3.0'; Tags = @('v1.2.0', 'v1.1.3') }
            @{ Version = '1.4.0-preview.1'; Tags = @('v1.3.0') }
        ) {
            Get-Previous $Version $Tags

            @(Get-ChildItem -LiteralPath $script:Destination).Count | Should -Be 0
        }

        It 'refuses a version that is not newer than the published one' {
            { Get-Previous '1.9.1' @('v1.10.0', 'v1.9.0') } | Should -Throw '*must be newer*'
        }

        It 'refuses a previous package without a build record' {
            New-Item -ItemType File -Path (Join-Path $script:Root 'no-record') | Out-Null
            Mock Start-Sleep {}
            { Get-Previous '1.11.0' @('v1.10.0') } | Should -Throw '*No valid build record*'
        }

        It 'refuses a previous release without a package for each architecture' {
            'MediaMatch.Desktop-1.10.0-win-x64-full.nupkg' | Set-Content -LiteralPath (Join-Path $script:Root 'assets.txt')
            { Get-Previous '1.11.0' @('v1.10.0') } | Should -Throw '*has no MediaMatch.Desktop-1.10.0-win-arm64-full.nupkg*'
        }
    }

    Context 'checking the packed small update' {
        BeforeEach {
            $script:Base = Join-Path $script:Root 'MediaMatch.Desktop-1.3.0-win-x64-full.nupkg'
            $script:Full = Join-Path $script:Root 'MediaMatch.Desktop-1.4.0-win-x64-full.nupkg'
            $script:Delta = Join-Path $script:Root 'MediaMatch.Desktop-1.4.0-win-x64-delta.nupkg'
            Write-Package $script:Base @{ 'app.dll' = 'old' }
            Write-Package $script:Full @{ 'app.dll' = 'new' }
            Set-Content -LiteralPath $script:Delta -Value 'delta'
            $assets = foreach ($file in $script:Full, $script:Delta, $script:Base) {
                @{
                    Version = if ($file -eq $script:Base) { '1.3.0' } else { '1.4.0' }
                    Type = if ($file -eq $script:Delta) { 'Delta' } else { 'Full' }
                    FileName = Split-Path $file -Leaf
                    SHA256 = (Get-FileHash -LiteralPath $file).Hash
                }
            }
            @{ Assets = $assets } | ConvertTo-Json -Depth 4 |
                Set-Content -LiteralPath (Join-Path $script:Root 'releases.win-x64.json')
            $script:Base, $script:Full | ForEach-Object { "$('a' * 40) $(Split-Path $_ -Leaf) 1" } |
                Set-Content -LiteralPath (Join-Path $script:Root 'RELEASES-win-x64')
            # Stands in for the updater: the "rebuilt" package is whatever the test puts in rebuilt.nupkg.
            $script:Updater = Join-Path $script:Root 'updater.ps1'
            'Copy-Item (Join-Path $PSScriptRoot "rebuilt.nupkg") $args[$args.IndexOf("--output") + 1]; exit 0' |
                Set-Content -LiteralPath $script:Updater

            function Complete-Update {
                & (Join-Path $script:ReleaseScripts 'Complete-SmallUpdate.ps1') -UpdaterPath $script:Updater `
                    -OutputDirectory $script:Root -BasePackage $script:Base -Version '1.4.0' -Channel 'win-x64'
            }
        }

        It 'leaves only the new version in the output' {
            Write-Package (Join-Path $script:Root 'rebuilt.nupkg') @{ 'app.dll' = 'new' }

            Complete-Update

            $script:Base | Should -Not -Exist
            $feed = Get-Content -LiteralPath (Join-Path $script:Root 'releases.win-x64.json') -Raw | ConvertFrom-Json
            $feed.Assets.FileName | Should -Be @((Split-Path $script:Full -Leaf), (Split-Path $script:Delta -Leaf))
            Get-Content -LiteralPath (Join-Path $script:Root 'RELEASES-win-x64') | Should -BeLike '*-1.4.0-*'
        }

        It 'refuses a small update that gives <Case>' -TestCases @(
            @{ Case = 'another file'; Files = @{ 'app.dll' = 'mixed' } }
            @{ Case = 'a leftover file'; Files = @{ 'app.dll' = 'new'; 'removed.dll' = 'old' } }
        ) {
            Write-Package (Join-Path $script:Root 'rebuilt.nupkg') $Files
            { Complete-Update } | Should -Throw '*does not rebuild version 1.4.0*'
        }

        It 'refuses a release whose feed <Case>' -TestCases @(
            @{ Case = 'leaves out the small update'; Expected = '*must list every package once*'; Edit = {
                param($feed) $feed.Assets = @($feed.Assets | Where-Object Type -EQ 'Full') } }
            @{ Case = 'has another hash for the small update'; Expected = '*does not describe the small update*'; Edit = {
                param($feed) ($feed.Assets | Where-Object Type -EQ 'Delta').SHA256 = 'b' * 64 } }
        ) {
            Write-Package (Join-Path $script:Root 'rebuilt.nupkg') @{ 'app.dll' = 'new' }
            Complete-Update
            Remove-Item -LiteralPath (Join-Path $script:Root 'rebuilt.nupkg')
            Set-Content -LiteralPath (Join-Path $script:Root 'Setup.exe') -Value 'setup'
            Set-Content -LiteralPath (Join-Path $script:Root 'Portable.zip') -Value 'portable'
            @(
                @{ Type = 'Installer'; RelativeFileName = 'Setup.exe' }
                @{ Type = 'Portable'; RelativeFileName = 'Portable.zip' }
                @{ Type = 'Full'; RelativeFileName = Split-Path $script:Full -Leaf }
                @{ Type = 'Delta'; RelativeFileName = Split-Path $script:Delta -Leaf }
            ) | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $script:Root 'assets.win-x64.json')
            $check = Join-Path $script:ReleaseScripts 'Assert-VelopackAssetReferences.ps1'
            { & $check -ReleaseDirectory $script:Root } | Should -Not -Throw

            $path = Join-Path $script:Root 'releases.win-x64.json'
            $feed = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
            & $Edit $feed
            $feed | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $path
            { & $check -ReleaseDirectory $script:Root } | Should -Throw $Expected
        }
    }
}
