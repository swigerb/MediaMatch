[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Directory,
    [Parameter(Mandatory)]
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$RuntimeIdentifier
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $Directory -PathType Container)) {
    throw "PE scan directory not found: $Directory"
}

function Read-UInt16 {
    param([Parameter(Mandatory)][System.IO.BinaryReader]$Reader)

    return $Reader.ReadUInt16()
}

function Read-UInt32 {
    param([Parameter(Mandatory)][System.IO.BinaryReader]$Reader)

    return $Reader.ReadUInt32()
}

function Get-PeInfo {
    param(
        [Parameter(Mandatory)]
        [System.IO.FileInfo]$File
    )

    $stream = [System.IO.File]::Open(
        $File.FullName,
        [System.IO.FileMode]::Open,
        [System.IO.FileAccess]::Read,
        [System.IO.FileShare]::ReadWrite)
    $reader = [System.IO.BinaryReader]::new($stream)
    try {
        if ($stream.Length -lt 64) {
            return $null
        }
        if ((Read-UInt16 -Reader $reader) -ne 0x5A4D) {
            return $null
        }

        $stream.Position = 0x3C
        $peOffset = [long](Read-UInt32 -Reader $reader)
        if ($peOffset -lt 0x40 -or $peOffset + 24 -gt $stream.Length) {
            throw "Invalid PE header in $($File.FullName)."
        }

        $stream.Position = $peOffset
        if ((Read-UInt32 -Reader $reader) -ne 0x00004550) {
            throw "Invalid PE signature in $($File.FullName)."
        }

        $machine = Read-UInt16 -Reader $reader
        $numberOfSections = Read-UInt16 -Reader $reader
        $stream.Position = $peOffset + 20
        $optionalHeaderSize = Read-UInt16 -Reader $reader
        if ($optionalHeaderSize -eq 0) {
            return [pscustomobject]@{
                path = [System.IO.Path]::GetRelativePath($Directory, $File.FullName).Replace('\', '/')
                machine = $machine
                managedIl = $false
                corFlags = 0
                resourceOnly = $false
            }
        }
        if ($peOffset + 24 + $optionalHeaderSize -gt $stream.Length) {
            throw "Invalid PE optional header in $($File.FullName)."
        }

        $optionalHeaderOffset = $peOffset + 24
        $stream.Position = $optionalHeaderOffset
        $optionalHeaderMagic = Read-UInt16 -Reader $reader
        $cliDirectoryOffset = switch ($optionalHeaderMagic) {
            0x10B { $optionalHeaderOffset + 208 }
            0x20B { $optionalHeaderOffset + 224 }
            default { $null }
        }

        $managedIl = $false
        $corFlags = 0
        $resourceOnly = $false
        $stream.Position = $optionalHeaderOffset + 16
        $entryPoint = Read-UInt32 -Reader $reader
        if ($null -ne $cliDirectoryOffset -and
            $cliDirectoryOffset + 8 -le $optionalHeaderOffset + $optionalHeaderSize) {
            $stream.Position = $cliDirectoryOffset
            $cliHeaderRva = Read-UInt32 -Reader $reader
            if ($cliHeaderRva -ne 0) {
                $sectionTableOffset = $optionalHeaderOffset + $optionalHeaderSize
                $cliHeaderFileOffset = $null
                for ($index = 0; $index -lt $numberOfSections; $index++) {
                    $sectionOffset = $sectionTableOffset + ($index * 40)
                    if ($sectionOffset + 40 -gt $stream.Length) {
                        throw "Invalid PE section table in $($File.FullName)."
                    }

                    $stream.Position = $sectionOffset + 8
                    $virtualSize = Read-UInt32 -Reader $reader
                    $virtualAddress = Read-UInt32 -Reader $reader
                    $stream.Position = $sectionOffset + 16
                    $rawSize = Read-UInt32 -Reader $reader
                    $rawPointer = Read-UInt32 -Reader $reader
                    if ($cliHeaderRva -ge $virtualAddress -and
                        $cliHeaderRva + 4 -le $virtualAddress + [Math]::Max(
                            [long]$virtualSize, [long]$rawSize)) {
                        $cliHeaderFileOffset =
                            [long]$rawPointer + ($cliHeaderRva - $virtualAddress)
                        break
                    }
                }

                if ($null -eq $cliHeaderFileOffset -or
                    $cliHeaderFileOffset + 20 -gt $stream.Length) {
                    throw "Invalid CLR header location in $($File.FullName)."
                }
                $stream.Position = $cliHeaderFileOffset + 16
                $corFlags = Read-UInt32 -Reader $reader
                $managedIl = ($corFlags -band 0x00000001) -ne 0
            }
        }
        $executableSectionCount = 0
        $sectionTableOffset = $optionalHeaderOffset + $optionalHeaderSize
        for ($index = 0; $index -lt $numberOfSections; $index++) {
            $sectionOffset = $sectionTableOffset + ($index * 40)
            if ($sectionOffset + 40 -gt $stream.Length) {
                throw "Invalid PE section table in $($File.FullName)."
            }
            $stream.Position = $sectionOffset + 36
            $sectionCharacteristics = Read-UInt32 -Reader $reader
            if (($sectionCharacteristics -band 0x20000000) -ne 0) {
                $executableSectionCount++
            }
        }
        $resourceOnly = -not $managedIl -and
            $entryPoint -eq 0 -and
            $executableSectionCount -eq 0

        return [pscustomobject]@{
            path = [System.IO.Path]::GetRelativePath($Directory, $File.FullName).Replace('\', '/')
            machine = $machine
            managedIl = $managedIl
            corFlags = $corFlags
            resourceOnly = $resourceOnly
        }
    }
    finally {
        $reader.Dispose()
        $stream.Dispose()
    }
}

$expectedMachine = if ($RuntimeIdentifier -eq 'win-arm64') {
    0xAA64
}
else {
    0x8664
}
$peFiles = @(
    Get-ChildItem -LiteralPath $Directory -File -Recurse |
        ForEach-Object { Get-PeInfo -File $_ } |
        Where-Object { $null -ne $_ }
)
if ($peFiles.Count -eq 0) {
    throw "No PE files were found below $Directory."
}

if ($RuntimeIdentifier -eq 'win-arm64') {
    $wrongArchitecture = @($peFiles | Where-Object {
        $architectureNeutralManagedIl =
            $_.managedIl -and
            $_.machine -eq 0x014C -and
            ($_.corFlags -band 0x00000002) -eq 0
        $_.machine -ne $expectedMachine -and
            -not $architectureNeutralManagedIl -and
            -not $_.resourceOnly
    })
}
else {
    $wrongArchitecture = @($peFiles | Where-Object {
        $architectureNeutralManagedIl =
            $_.managedIl -and
            $_.machine -eq 0x014C -and
            ($_.corFlags -band 0x00000002) -eq 0
        # Microsoft.WindowsAppSDK.AI 2.7.0 ships this ARM64EC PE in
        # runtimes-framework/win-x64/native as part of its x64 runtime payload.
        $knownArm64EcResourcePaths = @(
            'Microsoft.Windows.Workloads.Resources_ec.dll'
            'lib/app/Microsoft.Windows.Workloads.Resources_ec.dll'
            'current/Microsoft.Windows.Workloads.Resources_ec.dll'
        )
        $knownArm64EcResource =
            $knownArm64EcResourcePaths -ccontains $_.path -and
            $_.machine -eq 0xAA64
        $architectureNeutralResource =
            $_.resourceOnly -and
            $_.machine -ne 0xAA64
        $_.machine -ne $expectedMachine -and
            -not $architectureNeutralManagedIl -and
            -not $knownArm64EcResource -and
            -not $architectureNeutralResource
    })
}
if ($wrongArchitecture.Count -ne 0) {
    $details = $wrongArchitecture | ForEach-Object {
        '{0} (0x{1:X4})' -f $_.path, $_.machine
    }
    throw "$RuntimeIdentifier payload contains incompatible PE files: $($details -join ', ')."
}

$peFiles
