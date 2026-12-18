Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Describe 'Windows Velopack release channel' {
    BeforeAll {
        function Set-ManagedPeHeader {
            [CmdletBinding(SupportsShouldProcess)]
            param(
                [Parameter(Mandatory)][string]$Path,
                [Parameter(Mandatory)][uint16]$Machine,
                [uint32]$AdditionalCorFlags = 0
            )

            $bytes = [IO.File]::ReadAllBytes($Path)
            $peOffset = [int][BitConverter]::ToUInt32($bytes, 0x3C)
            $numberOfSections = [BitConverter]::ToUInt16($bytes, $peOffset + 6)
            $optionalHeaderOffset = $peOffset + 24
            $optionalHeaderSize = [BitConverter]::ToUInt16(
                $bytes,
                $peOffset + 20)
            $optionalHeaderMagic = [BitConverter]::ToUInt16(
                $bytes,
                $optionalHeaderOffset)
            $cliDirectoryOffset = if ($optionalHeaderMagic -eq 0x10B) {
                $optionalHeaderOffset + 208
            }
            elseif ($optionalHeaderMagic -eq 0x20B) {
                $optionalHeaderOffset + 224
            }
            else {
                throw "Unsupported optional header magic 0x$(
                    $optionalHeaderMagic.ToString('X4')) in $Path."
            }
            $cliHeaderRva = [BitConverter]::ToUInt32($bytes, $cliDirectoryOffset)
            $sectionTableOffset = $optionalHeaderOffset + $optionalHeaderSize
            $cliHeaderFileOffset = $null
            for ($index = 0; $index -lt $numberOfSections; $index++) {
                $sectionOffset = $sectionTableOffset + ($index * 40)
                $virtualSize = [BitConverter]::ToUInt32($bytes, $sectionOffset + 8)
                $virtualAddress = [BitConverter]::ToUInt32(
                    $bytes,
                    $sectionOffset + 12)
                $rawSize = [BitConverter]::ToUInt32($bytes, $sectionOffset + 16)
                $rawPointer = [BitConverter]::ToUInt32($bytes, $sectionOffset + 20)
                if ($cliHeaderRva -ge $virtualAddress -and
                    $cliHeaderRva + 4 -le $virtualAddress + [Math]::Max(
                        [long]$virtualSize,
                        [long]$rawSize)) {
                    $cliHeaderFileOffset =
                        [long]$rawPointer + ($cliHeaderRva - $virtualAddress)
                    break
                }
            }
            if ($null -eq $cliHeaderFileOffset) {
                throw "CLR header RVA not found in $Path."
            }

            [BitConverter]::GetBytes($Machine).CopyTo($bytes, $peOffset + 4)
            $corFlagsOffset = [int]$cliHeaderFileOffset + 16
            $corFlags =
                [BitConverter]::ToUInt32($bytes, $corFlagsOffset) -bor
                $AdditionalCorFlags
            [BitConverter]::GetBytes($corFlags).CopyTo($bytes, $corFlagsOffset)
            if ($PSCmdlet.ShouldProcess($Path, 'Update managed PE header')) {
                [IO.File]::WriteAllBytes($Path, $bytes)
            }
        }

        function New-ResourceOnlyPe {
            [CmdletBinding(SupportsShouldProcess)]
            param(
                [Parameter(Mandatory)][string]$Path,
                [Parameter(Mandatory)][uint16]$Machine
            )

            $bytes = [byte[]]::new(0x400)
            [BitConverter]::GetBytes([uint16]0x5A4D).CopyTo($bytes, 0)
            [BitConverter]::GetBytes([uint32]0x80).CopyTo($bytes, 0x3C)
            [BitConverter]::GetBytes([uint32]0x00004550).CopyTo($bytes, 0x80)
            [BitConverter]::GetBytes($Machine).CopyTo($bytes, 0x84)
            [BitConverter]::GetBytes([uint16]0x00F0).CopyTo($bytes, 0x94)
            [BitConverter]::GetBytes([uint16]0x020B).CopyTo($bytes, 0x98)
            if ($PSCmdlet.ShouldProcess($Path, 'Create synthetic resource-only PE')) {
                [IO.File]::WriteAllBytes($Path, $bytes)
            }
        }

        function New-ExecutablePe {
            [CmdletBinding(SupportsShouldProcess)]
            param(
                [Parameter(Mandatory)][string]$Path,
                [Parameter(Mandatory)][uint16]$Machine
            )

            $bytes = [byte[]]::new(0x400)
            [BitConverter]::GetBytes([uint16]0x5A4D).CopyTo($bytes, 0)
            [BitConverter]::GetBytes([uint32]0x80).CopyTo($bytes, 0x3C)
            [BitConverter]::GetBytes([uint32]0x00004550).CopyTo($bytes, 0x80)
            [BitConverter]::GetBytes($Machine).CopyTo($bytes, 0x84)
            [BitConverter]::GetBytes([uint16]1).CopyTo($bytes, 0x86)
            [BitConverter]::GetBytes([uint16]0x00F0).CopyTo($bytes, 0x94)
            [BitConverter]::GetBytes([uint16]0x020B).CopyTo($bytes, 0x98)
            [BitConverter]::GetBytes([uint32]0x1000).CopyTo($bytes, 0xA8)
            [BitConverter]::GetBytes([uint32]0x20000020).CopyTo(
                $bytes,
                0x1AC)
            if ($PSCmdlet.ShouldProcess($Path, 'Create synthetic executable PE')) {
                $parent = Split-Path -Parent $Path
                New-Item -ItemType Directory -Force -Path $parent | Out-Null
                [IO.File]::WriteAllBytes($Path, $bytes)
            }
        }

        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $script:ChannelScript = Join-Path $script:RepoRoot `
            'scripts/release/Get-WindowsVelopackChannel.ps1'
        $script:PeArchitectureScript = Join-Path $script:RepoRoot `
            'scripts/release/Assert-WindowsPeArchitecture.ps1'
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
        & $script:ChannelScript `
            -Version '1.0.0' `
            -RuntimeIdentifier 'win-arm64' |
            Should -Be 'win-arm64'
        & $script:ChannelScript `
            -Version '1.0.0-preview.1' `
            -RuntimeIdentifier 'win-arm64' |
            Should -Be 'win-arm64-preview'
    }

    It 'rejects unsupported version shapes' {
        { & $script:ChannelScript -Version '1.0' } |
            Should -Throw "*not a supported semantic version*"
    }

    It 'rejects an x64 native PE mutation in an ARM64 payload' {
        $testRoot = Join-Path $env:TEMP "MediaMatch-tests/pe-architecture-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
        try {
            $path = Join-Path $testRoot 'mutated.exe'
            $bytes = [byte[]]::new(0x100)
            [BitConverter]::GetBytes([uint16]0x5A4D).CopyTo($bytes, 0)
            [BitConverter]::GetBytes([uint32]0x80).CopyTo($bytes, 0x3C)
            [BitConverter]::GetBytes([uint32]0x00004550).CopyTo($bytes, 0x80)
            [BitConverter]::GetBytes([uint16]0xAA64).CopyTo($bytes, 0x84)
            [IO.File]::WriteAllBytes($path, $bytes)

            & $script:PeArchitectureScript `
                -Directory $testRoot `
                -RuntimeIdentifier 'win-arm64' |
                Should -Not -BeNullOrEmpty

            [BitConverter]::GetBytes([uint16]0x8664).CopyTo($bytes, 0x84)
            [IO.File]::WriteAllBytes($path, $bytes)
            {
                & $script:PeArchitectureScript `
                    -Directory $testRoot `
                    -RuntimeIdentifier 'win-arm64'
            } | Should -Throw '*0x8664*'
        }
        finally {
            Remove-Item -LiteralPath $testRoot -Recurse -Force
        }
    }

    It 'accepts architecture-neutral managed IL in an ARM64 payload' {
        $testRoot = Join-Path $env:TEMP "MediaMatch-tests/pe-il-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
        try {
            Copy-Item `
                -LiteralPath (Join-Path `
                    ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) `
                    'Accessibility.dll') `
                -Destination (Join-Path $testRoot 'managed.dll')
            $result = @(& $script:PeArchitectureScript `
                -Directory $testRoot `
                -RuntimeIdentifier 'win-arm64')
            $result.Count | Should -Be 1
            $result[0].managedIl | Should -BeTrue
        }
        finally {
            Remove-Item -LiteralPath $testRoot -Recurse -Force
        }
    }

    It 'rejects x64 managed IL in an ARM64 payload' {
        $testRoot = Join-Path $env:TEMP "MediaMatch-tests/pe-il-x64-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
        try {
            $path = Join-Path $testRoot 'managed-x64.dll'
            Copy-Item `
                -LiteralPath (Join-Path `
                    ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) `
                    'Accessibility.dll') `
                -Destination $path
            Set-ManagedPeHeader -Path $path -Machine 0x8664

            {
                & $script:PeArchitectureScript `
                    -Directory $testRoot `
                    -RuntimeIdentifier 'win-arm64'
            } | Should -Throw '*0x8664*'
        }
        finally {
            Remove-Item -LiteralPath $testRoot -Recurse -Force
        }
    }

    It 'rejects x86 managed IL requiring 32-bit execution in an ARM64 payload' {
        $testRoot = Join-Path $env:TEMP "MediaMatch-tests/pe-il-x86-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
        try {
            $path = Join-Path $testRoot 'managed-x86.dll'
            Copy-Item `
                -LiteralPath (Join-Path `
                    ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) `
                    'Accessibility.dll') `
                -Destination $path
            Set-ManagedPeHeader `
                -Path $path `
                -Machine 0x014C `
                -AdditionalCorFlags 0x00000002

            {
                & $script:PeArchitectureScript `
                    -Directory $testRoot `
                    -RuntimeIdentifier 'win-arm64'
            } | Should -Throw '*0x014C*'
        }
        finally {
            Remove-Item -LiteralPath $testRoot -Recurse -Force
        }
    }

    It 'accepts the exact Windows App SDK ARM64EC PE in each real x64 layout' {
        foreach ($relativePath in @(
            'Microsoft.Windows.Workloads.Resources_ec.dll'
            'lib/app/Microsoft.Windows.Workloads.Resources_ec.dll'
            'current/Microsoft.Windows.Workloads.Resources_ec.dll'
        )) {
            $testRoot = Join-Path $env:TEMP `
                "MediaMatch-tests/pe-x64-allow-$([guid]::NewGuid())"
            New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
            try {
                $path = Join-Path $testRoot $relativePath
                New-ExecutablePe -Path $path -Machine 0xAA64

                $result = @(& $script:PeArchitectureScript `
                    -Directory $testRoot `
                    -RuntimeIdentifier 'win-x64')
                $result.Count | Should -Be 1
                $result[0].path | Should -BeExactly $relativePath
                $result[0].resourceOnly | Should -BeFalse
            }
            finally {
                Remove-Item -LiteralPath $testRoot -Recurse -Force
            }
        }
    }

    It 'accepts x64 native PE and architecture-neutral IL in an x64 payload' {
        $testRoot = Join-Path $env:TEMP "MediaMatch-tests/pe-x64-valid-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
        try {
            New-ExecutablePe `
                -Path (Join-Path $testRoot 'native.exe') `
                -Machine 0x8664
            Copy-Item `
                -LiteralPath (Join-Path `
                    ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) `
                    'Accessibility.dll') `
                -Destination (Join-Path $testRoot 'managed.dll')

            $result = @(& $script:PeArchitectureScript `
                -Directory $testRoot `
                -RuntimeIdentifier 'win-x64')
            $result.Count | Should -Be 2
            @($result | Where-Object managedIl).Count | Should -Be 1
        }
        finally {
            Remove-Item -LiteralPath $testRoot -Recurse -Force
        }
    }

    It 'rejects ARM64EC resources with any non-exact allowlist name in x64' {
        $testRoot = Join-Path $env:TEMP "MediaMatch-tests/pe-x64-name-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
        try {
            $path = Join-Path `
                $testRoot `
                'Microsoft.Windows.Workloads.Resources_ec.backup.dll'
            New-ResourceOnlyPe -Path $path -Machine 0xAA64

            {
                & $script:PeArchitectureScript `
                    -Directory $testRoot `
                    -RuntimeIdentifier 'win-x64'
            } | Should -Throw '*0xAA64*'
        }
        finally {
            Remove-Item -LiteralPath $testRoot -Recurse -Force
        }
    }

    It 'rejects the allowlisted ARM64EC PE at an unexpected x64 subdirectory' {
        $testRoot = Join-Path $env:TEMP "MediaMatch-tests/pe-x64-path-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
        try {
            $path = Join-Path `
                $testRoot `
                'extra/Microsoft.Windows.Workloads.Resources_ec.dll'
            New-ExecutablePe -Path $path -Machine 0xAA64

            {
                & $script:PeArchitectureScript `
                    -Directory $testRoot `
                    -RuntimeIdentifier 'win-x64'
            } | Should -Throw '*extra/Microsoft.Windows.Workloads.Resources_ec.dll*'
        }
        finally {
            Remove-Item -LiteralPath $testRoot -Recurse -Force
        }
    }

    It 'rejects case changes in an allowlisted x64 path' {
        $testRoot = Join-Path $env:TEMP "MediaMatch-tests/pe-x64-case-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
        try {
            $path = Join-Path `
                $testRoot `
                'LIB/APP/Microsoft.Windows.Workloads.Resources_ec.dll'
            New-ExecutablePe -Path $path -Machine 0xAA64

            {
                & $script:PeArchitectureScript `
                    -Directory $testRoot `
                    -RuntimeIdentifier 'win-x64'
            } | Should -Throw '*LIB/APP/Microsoft.Windows.Workloads.Resources_ec.dll*'
        }
        finally {
            Remove-Item -LiteralPath $testRoot -Recurse -Force
        }
    }

    It 'rejects other ARM64EC PE files in an x64 payload' {
        $testRoot = Join-Path $env:TEMP "MediaMatch-tests/pe-x64-arm64ec-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
        try {
            $path = Join-Path $testRoot 'unexpected.dll'
            New-ResourceOnlyPe -Path $path -Machine 0xAA64

            {
                & $script:PeArchitectureScript `
                    -Directory $testRoot `
                    -RuntimeIdentifier 'win-x64'
            } | Should -Throw '*0xAA64*'
        }
        finally {
            Remove-Item -LiteralPath $testRoot -Recurse -Force
        }
    }

    It 'rejects x86 managed IL requiring 32-bit execution in an x64 payload' {
        $testRoot = Join-Path $env:TEMP "MediaMatch-tests/pe-x86-x64-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
        try {
            $path = Join-Path $testRoot 'managed-x86.dll'
            Copy-Item `
                -LiteralPath (Join-Path `
                    ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) `
                    'Accessibility.dll') `
                -Destination $path
            Set-ManagedPeHeader `
                -Path $path `
                -Machine 0x014C `
                -AdditionalCorFlags 0x00000002

            {
                & $script:PeArchitectureScript `
                    -Directory $testRoot `
                    -RuntimeIdentifier 'win-x64'
            } | Should -Throw '*0x014C*'
        }
        finally {
            Remove-Item -LiteralPath $testRoot -Recurse -Force
        }
    }

    It 'rejects a wrong machine at an allowlisted x64 path' {
        $testRoot = Join-Path $env:TEMP "MediaMatch-tests/pe-x64-machine-$([guid]::NewGuid())"
        New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
        try {
            $path = Join-Path `
                $testRoot `
                'current/Microsoft.Windows.Workloads.Resources_ec.dll'
            New-ExecutablePe -Path $path -Machine 0x014C

            {
                & $script:PeArchitectureScript `
                    -Directory $testRoot `
                    -RuntimeIdentifier 'win-x64'
            } | Should -Throw '*0x014C*'
        }
        finally {
            Remove-Item -LiteralPath $testRoot -Recurse -Force
        }
    }
}
