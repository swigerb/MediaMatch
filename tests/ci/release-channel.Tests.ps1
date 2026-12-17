Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Describe 'Windows Velopack release channel' {
    BeforeAll {
        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $script:ChannelScript = Join-Path $script:RepoRoot `
            'scripts/release/Get-WindowsVelopackChannel.ps1'
    }

    It 'keeps preview artifact names unchanged for prerelease versions' {
        & $script:ChannelScript -Version '0.3.0-preview.9' |
            Should -Be 'win-x64-preview'
        & $script:ChannelScript -Version '1.0.0-rc.1+abc123' |
            Should -Be 'win-x64-preview'
    }

    It 'uses the stable channel only for versions without a label' {
        & $script:ChannelScript -Version '1.0.0' |
            Should -Be 'win-x64'
    }

    It 'rejects unsupported version shapes' {
        { & $script:ChannelScript -Version '1.0' } |
            Should -Throw "*not a supported semantic version*"
    }
}
