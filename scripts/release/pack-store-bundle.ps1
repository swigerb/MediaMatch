[CmdletBinding(DefaultParameterSetName = 'ReservedIdentity')]
param(
    [Parameter(Mandatory, ParameterSetName = 'ReservedIdentity')]
    [string]$ExpectedPackageName,
    [Parameter(Mandatory, ParameterSetName = 'ReservedIdentity')]
    [string]$ExpectedPublisher,
    [Parameter(Mandatory, ParameterSetName = 'ReservedIdentity')]
    [string]$ExpectedVersion,
    [Parameter(Mandatory, ParameterSetName = 'ReservedIdentity')]
    [string]$ExpectedDisplayName,
    [Parameter(Mandatory, ParameterSetName = 'ReservedIdentity')]
    [string]$ExpectedPublisherDisplayName,
    [Parameter(Mandatory, ParameterSetName = 'ReservedIdentity')]
    [string]$ExpectedPackageFamilyName,
    [Parameter(Mandatory, ParameterSetName = 'ReservedIdentity')]
    [string]$StoreId,
    [Parameter(Mandatory, ParameterSetName = 'LocalValidation')]
    [switch]$LocalValidation,
    [Parameter(Mandatory)]
    [string]$ArtifactRoot,
    [Parameter(Mandatory)]
    [string]$SourceSha,
    [string]$BuildRun = $env:GITHUB_RUN_ID,
    [string]$DotNetPath = (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'),
    [string]$PdbCmfPath,
    [string]$NuGetSource = 'https://packagefeedproxy.microsoft.io/nuget/v3/index.json',
    [string]$MakeAppxPath = "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.0.26100.0\x64\makeappx.exe"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if ($SourceSha -notmatch '^[0-9a-fA-F]{40}$') {
    throw 'SourceSha must be a full Git commit SHA.'
}
$head = (& git -C $repositoryRoot rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or $head -ine $SourceSha) {
    throw 'SourceSha must match the checked-out HEAD.'
}
$initialChanges = @(& git -C $repositoryRoot status --porcelain --untracked-files=normal)
if ($LASTEXITCODE -ne 0) { throw 'Unable to inspect source checkout state.' }
if (-not $LocalValidation) {
    if ([string]::IsNullOrWhiteSpace($ExpectedPackageName) -or
        $ExpectedPackageName -eq 'MediaMatch.StoreIdentityPending' -or
        $ExpectedPackageName -match '(?i)podwin' -or
        $ExpectedPublisher -cnotmatch '\ACN=[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z' -or
        $ExpectedVersion -notmatch '^[1-9][0-9]*\.[0-9]+\.[0-9]+\.0$' -or
        @($ExpectedVersion.Split('.') | Where-Object { [uint64]$_ -gt 65535 }).Count -gt 0 -or
        [string]::IsNullOrWhiteSpace($ExpectedDisplayName) -or
        [string]::IsNullOrWhiteSpace($ExpectedPublisherDisplayName) -or
        $ExpectedDisplayName -match '(?i)podwin' -or
        $ExpectedPublisherDisplayName -match '(?i)podwin') {
        throw 'Exact, non-placeholder Media Match identity fields and Store version are required.'
    }
    if ([string]::IsNullOrWhiteSpace($ExpectedPackageFamilyName) -or
        $ExpectedPackageFamilyName -cnotmatch ('^' + [regex]::Escape($ExpectedPackageName) + '_[a-z0-9]{13}$') -or
        $StoreId -notmatch '^[A-Za-z0-9]{12}$') {
        throw 'The exact Media Match package family name and Store ID are required.'
    }
    if (-not ('MediaMatchStorePackageIdentity' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class MediaMatchStorePackageIdentity
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PackageId
    {
        public uint Reserved;
        public uint ProcessorArchitecture;
        public ulong Version;
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
        [MarshalAs(UnmanagedType.LPWStr)] public string Publisher;
        [MarshalAs(UnmanagedType.LPWStr)] public string ResourceId;
        [MarshalAs(UnmanagedType.LPWStr)] public string PublisherId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int PackageFamilyNameFromId(ref PackageId id, ref uint length, StringBuilder result);

    public static string FamilyName(string name, string publisher)
    {
        var id = new PackageId { Name = name, Publisher = publisher, ResourceId = "", ProcessorArchitecture = 9 };
        uint length = 0;
        var error = PackageFamilyNameFromId(ref id, ref length, null);
        if (error != 122) throw new InvalidOperationException("Package family lookup failed: " + error);
        var result = new StringBuilder(checked((int)length));
        error = PackageFamilyNameFromId(ref id, ref length, result);
        if (error != 0) throw new InvalidOperationException("Package family lookup failed: " + error);
        return result.ToString();
    }
}
'@
    }
    $computedFamilyName = [MediaMatchStorePackageIdentity]::FamilyName($ExpectedPackageName, $ExpectedPublisher)
    if ($computedFamilyName -cne $ExpectedPackageFamilyName) {
        throw "Package family name does not match the supplied name and publisher (computed: $computedFamilyName)."
    }
    if ($initialChanges.Count -ne 0) {
        throw 'Reserved-identity packaging requires a clean source checkout.'
    }
    if ([string]::IsNullOrWhiteSpace($BuildRun)) {
        throw 'Reserved builds require a build-run identifier for qualification evidence.'
    }
}
if (-not (Test-Path -LiteralPath $MakeAppxPath -PathType Leaf)) {
    throw "MakeAppx not found: $MakeAppxPath"
}
if (-not $LocalValidation -and [string]::IsNullOrWhiteSpace($PdbCmfPath)) {
    throw 'Reserved builds require -PdbCmfPath pointing to the installed x64 mspdbcmf.exe.'
}
if (-not [string]::IsNullOrWhiteSpace($PdbCmfPath) -and
    -not (Test-Path -LiteralPath $PdbCmfPath -PathType Leaf)) {
    throw "Symbol packaging tool not found: $PdbCmfPath"
}
$root = [IO.Path]::GetFullPath($ArtifactRoot)
if (Test-Path -LiteralPath $root) {
    throw "Output already exists; choose a fresh ArtifactRoot: $root"
}
New-Item -ItemType Directory -Path $root | Out-Null
$arguments = @{ DotNetPath = $DotNetPath; ArtifactRoot = $root; NuGetSource = $NuGetSource }
if (-not [string]::IsNullOrWhiteSpace($PdbCmfPath)) { $arguments.PdbCmfPath = $PdbCmfPath }
if ($LocalValidation) {
    $arguments.LocalValidation = $true
}
else {
    $arguments.ExpectedPackageName = $ExpectedPackageName
    $arguments.ExpectedPublisher = $ExpectedPublisher
    $arguments.ExpectedVersion = $ExpectedVersion
    $arguments.ExpectedDisplayName = $ExpectedDisplayName
    $arguments.ExpectedPublisherDisplayName = $ExpectedPublisherDisplayName
}
foreach ($rid in @('win-x64', 'win-arm64')) {
    & (Join-Path $PSScriptRoot 'pack-store.ps1') @arguments -RuntimeIdentifier $rid
}

$bundleInput = Join-Path $root 'bundle-input'
New-Item -ItemType Directory -Path $bundleInput | Out-Null
$packageFiles = @()
foreach ($rid in @('win-x64', 'win-arm64')) {
    $packages = @(Get-ChildItem -LiteralPath (Join-Path $root $rid) -Recurse -File -Filter '*.msix')
    if ($packages.Count -ne 1) {
        throw "Expected exactly one $rid package; found $($packages.Count)."
    }
    $destination = Join-Path $bundleInput $packages[0].Name
    if (Test-Path -LiteralPath $destination) { throw 'Duplicate package filename.' }
    Copy-Item -LiteralPath $packages[0].FullName -Destination $destination
    $packageFiles += Get-Item -LiteralPath $destination
}
$bundle = Join-Path $root 'MediaMatch.msixbundle'
# Without /bv MakeAppx assigns a timestamp version to the outer bundle.
$bundleVersionArgs = @()
if (-not $LocalValidation) { $bundleVersionArgs = @('/bv', $ExpectedVersion) }
& $MakeAppxPath bundle /d $bundleInput /p $bundle /o @bundleVersionArgs
if ($LASTEXITCODE -ne 0) { throw "MakeAppx bundle failed with exit code $LASTEXITCODE." }

Add-Type -AssemblyName System.IO.Compression.FileSystem
function Assert-EmbeddedFiles {
    param([string]$Archive, [System.IO.FileInfo[]]$Expected, [string]$Extension)
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        $entries = @($zip.Entries | Where-Object { $_.FullName.EndsWith($Extension, [StringComparison]::OrdinalIgnoreCase) })
        if ($entries.Count -ne $Expected.Count) { throw "Unexpected $Extension count in $Archive." }
        foreach ($file in $Expected) {
            $matching = @($entries | Where-Object { $_.FullName -ceq $file.Name })
            if ($matching.Count -ne 1) { throw "Missing or duplicate $($file.Name) in $Archive." }
            $stream = $matching[0].Open()
            $hasher = [Security.Cryptography.SHA256]::Create()
            try { $actual = [Convert]::ToHexString($hasher.ComputeHash($stream)) }
            finally { $stream.Dispose(); $hasher.Dispose() }
            if ($actual -cne (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash) {
                throw "Embedded $($file.Name) differs from its build output."
            }
        }
    }
    finally { $zip.Dispose() }
}
Assert-EmbeddedFiles -Archive $bundle -Expected $packageFiles -Extension '.msix'
$upload = $null
if (-not $LocalValidation) {
    $symbols = @()
    foreach ($rid in @('win-x64', 'win-arm64')) {
        $found = @(Get-ChildItem -LiteralPath (Join-Path $root $rid) -Recurse -File -Filter '*.appxsym')
        if ($found.Count -ne 1) {
            throw "Expected one $rid symbols package; found $($found.Count). Install the Windows SDK symbol packaging prerequisites before creating an upload."
        }
        $symbols += $found[0]
    }
    if ($symbols[0].Name -ceq $symbols[1].Name) { throw 'Duplicate symbols package filename.' }
    $upload = Join-Path $root 'MediaMatch.msixupload'
    $zip = [IO.Compression.ZipFile]::Open($upload, [IO.Compression.ZipArchiveMode]::Create)
    try {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $bundle, 'MediaMatch.msixbundle') | Out-Null
        foreach ($symbol in $symbols) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $symbol.FullName, $symbol.Name) | Out-Null
        }
    }
    finally { $zip.Dispose() }
    Assert-EmbeddedFiles -Archive $upload -Expected @((Get-Item -LiteralPath $bundle)) -Extension '.msixbundle'
    Assert-EmbeddedFiles -Archive $upload -Expected $symbols -Extension '.appxsym'
    $zip = [IO.Compression.ZipFile]::OpenRead($upload)
    try {
        if ($zip.Entries.Count -ne 3) { throw 'Upload contains unexpected entries.' }
    }
    finally { $zip.Dispose() }
    $changes = @(& git -C $repositoryRoot status --porcelain --untracked-files=normal)
    $endHead = (& git -C $repositoryRoot rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $changes.Count -ne 0 -or $endHead -ine $head) {
        throw 'Source checkout changed during Store packaging.'
    }
}
$result = [ordered]@{
    SourceSha = $head
    SourceDirty = $initialChanges.Count -ne 0
    LocalValidation = [bool]$LocalValidation
    RunId = $BuildRun
    PackageName = if ($LocalValidation) { 'MediaMatch.StoreIdentityPending' } else { $ExpectedPackageName }
    Publisher = if ($LocalValidation) { 'CN=AppPublisher' } else { $ExpectedPublisher }
    Version = if ($LocalValidation) { $null } else { $ExpectedVersion }
    DisplayName = if ($LocalValidation) { 'Media Match' } else { $ExpectedDisplayName }
    PublisherDisplayName = if ($LocalValidation) { 'MightyB' } else { $ExpectedPublisherDisplayName }
    PackageFamilyNameOwnerSupplied = if ($LocalValidation) { $null } else { $ExpectedPackageFamilyName }
    StoreIdOwnerSupplied = if ($LocalValidation) { $null } else { $StoreId }
    Files = @($packageFiles + @((Get-Item -LiteralPath $bundle)) + $(if ($upload) { @($symbols) + @(Get-Item -LiteralPath $upload) }) |
        ForEach-Object { [ordered]@{ Name = $_.Name; Sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash } })
}
$result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $root 'store-build-evidence.json') -Encoding utf8
if ($LocalValidation) {
    Write-Warning 'Local validation bundle uses placeholder identity and is not an upload candidate.'
}
else {
    [ordered]@{
        SourceCommit = $head
        BuildRun = $BuildRun
        StoreId = $StoreId
        PackageFamilyName = $ExpectedPackageFamilyName
        PackageVersion = $ExpectedVersion
        UploadSha256 = (Get-FileHash -LiteralPath $upload -Algorithm SHA256).Hash
        Targets = @()
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $root 'qualification.json') -Encoding utf8
    Write-Warning 'Owner must independently verify package family name, Store ID, version history and symbol requirements before any submission.'
}
