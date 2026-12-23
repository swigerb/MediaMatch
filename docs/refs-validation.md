# ReFS copy-on-write validation

The normal Windows infrastructure suite must not claim ReFS support from an
NTFS-only machine. `WindowsNativeInteropTests` reports the opt-in test as
**Skipped** only when `MEDIAMATCH_REFS_TEST_ROOT` is unset. When the variable is
supplied, a missing directory fails the test rather than converting it to a
skip. A supplied existing directory also fails if its volume is not ReFS,
`FileCloneService` falls back to `Copy`, cloned bytes differ, or
source/destination modification is not independent.

The test uses the production clone path on a multi-megabyte file. It never
creates or formats a volume. Run it from an existing suitable ReFS directory:

```powershell
$env:MEDIAMATCH_REFS_TEST_ROOT = 'R:\MediaMatch-ReFs-Test'
dotnet test tests\MediaMatch.Infrastructure.Tests\MediaMatch.Infrastructure.Tests.csproj `
    --filter "FullyQualifiedName~FileCloneService_OnConfiguredReFs"
```

## Automated Windows storage validation

[Windows storage validation](../.github/workflows/windows-storage.yml) runs on
a disposable GitHub-hosted Windows Server runner. It formats only the partition
on its newly created blank VHDX and maps a read-only loopback SMB share. The
workflow checks the test report for both named passes; skips do not qualify.
This is a real ReFS volume, not a Windows 11 Dev Drive or a remote NAS.

For an existing mapped drive, set `MEDIAMATCH_MAPPED_TEST_ROOT` to an accessible
drive-letter directory such as `Z:\` and run the filter
`FullyQualifiedName~NetworkPathDetector_OnConfiguredMappedDrive`. A UNC string or
a local drive is not a valid substitute. The test writes nothing to the share.

## Maintainer-created temporary Dev Drive gate

This sequence requires an elevated PowerShell session, Windows 11 build
10.0.22621.2338 or later, the Hyper-V VHD cmdlets, at least 50 GB of available
host-disk space and policy permission to create a Dev Drive. It is an external
gate: do not run it in the non-elevated coordinator or agent session. Run the
entire block from the repository root; its `finally` block dismounts and deletes
only the newly created VHDX.

```powershell
# Elevated PowerShell. Run from the MediaMatch repository root.
$ErrorActionPreference = 'Stop'
$vhdx = Join-Path $env:TEMP "MediaMatch-ReFs-$([Guid]::NewGuid().ToString('N')).vhdx"
$diskNumber = $null
$testRoot = $null
$oldReFsRoot = $env:MEDIAMATCH_REFS_TEST_ROOT

try {
    if (Get-Command New-VHD -ErrorAction SilentlyContinue) {
        New-VHD -Path $vhdx -SizeBytes 50GB -Dynamic | Out-Null
    } else {
        throw 'New-VHD is unavailable; install/enable the Hyper-V VHD management cmdlets first.'
    }

    Mount-VHD -Path $vhdx -PassThru | Out-Null
    $diskNumber = (Get-VHD -Path $vhdx).DiskNumber
    Initialize-Disk -Number $diskNumber -PartitionStyle GPT
    $partition = New-Partition -DiskNumber $diskNumber -AssignDriveLetter -UseMaximumSize
    $volume = Format-Volume `
        -DriveLetter $partition.DriveLetter `
        -FileSystem ReFS `
        -DevDrive `
        -NewFileSystemLabel 'MediaMatch-ReFS' `
        -Confirm:$false

    $testRoot = "$($volume.DriveLetter):\MediaMatch-ReFs-Test"
    New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
    if ((Get-Volume -DriveLetter $volume.DriveLetter).FileSystem -ne 'ReFS') {
        throw "Validation volume $($volume.DriveLetter): is not ReFS."
    }

    $env:MEDIAMATCH_REFS_TEST_ROOT = $testRoot
    dotnet test tests\MediaMatch.Infrastructure.Tests\MediaMatch.Infrastructure.Tests.csproj `
        --filter "FullyQualifiedName~FileCloneService_OnConfiguredReFs"
    if ($LASTEXITCODE -ne 0) {
        throw "ReFS validation failed with exit code $LASTEXITCODE."
    }
}
finally {
    $env:MEDIAMATCH_REFS_TEST_ROOT = $oldReFsRoot
    if (Test-Path -LiteralPath $vhdx) {
        Dismount-VHD -Path $vhdx -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $vhdx -Force -ErrorAction Stop
    }
}
```

Microsoft's [Dev Drive guidance](https://learn.microsoft.com/windows/dev-drive/)
defines a Dev Drive as ReFS and documents VHDX-backed creation plus the
`Format-Volume -DevDrive` gate. Use this route for Windows 11 Dev Drive-specific
validation; the hosted workflow covers the ReFS block-cloning contract.
