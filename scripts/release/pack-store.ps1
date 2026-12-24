[CmdletBinding(DefaultParameterSetName = 'ReservedIdentity')]
param(
    [string]$DotNetPath = (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'),

    [Parameter(Mandatory, ParameterSetName = 'ReservedIdentity')]
    [string]$ExpectedPackageName,

    [Parameter(Mandatory, ParameterSetName = 'ReservedIdentity')]
    [string]$ExpectedPublisher,

    [Parameter(ParameterSetName = 'ReservedIdentity')]
    [string]$ExpectedVersion,

    [Parameter(ParameterSetName = 'ReservedIdentity')]
    [string]$ExpectedDisplayName,

    [Parameter(ParameterSetName = 'ReservedIdentity')]
    [string]$ExpectedPublisherDisplayName,

    [Parameter(Mandatory, ParameterSetName = 'LocalValidation')]
    [switch]$LocalValidation,

    [ValidateSet('win-x64', 'win-arm64')]
    [string]$RuntimeIdentifier = 'win-x64',

    [string]$PdbCmfPath,

    [string]$NuGetSource = 'https://packagefeedproxy.microsoft.io/nuget/v3/index.json',

    [string]$ArtifactRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$ProjectPath = Join-Path $RepositoryRoot 'src\MediaMatch.App\MediaMatch.App.csproj'
$BuildPropertiesPath = Join-Path $RepositoryRoot 'Directory.Build.props'
$ManifestPath = Join-Path $RepositoryRoot 'src\MediaMatch.App\Package.appxmanifest'
$ValidatorPath = Join-Path $PSScriptRoot 'Test-StorePayload.ps1'
$architecture = if ($RuntimeIdentifier -eq 'win-x64') { 'x64' } else { 'arm64' }

$versionNodes = @(Select-Xml -LiteralPath $BuildPropertiesPath -XPath '/Project/PropertyGroup/Version')
if ($versionNodes.Count -ne 1 -or [string]::IsNullOrWhiteSpace($versionNodes[0].Node.InnerText)) {
    throw "Expected exactly one non-empty Version property in $BuildPropertiesPath."
}
$projectVersion = $versionNodes[0].Node.InnerText.Trim()
if ($projectVersion -notmatch '^(?<major>[0-9]+)\.(?<minor>[0-9]+)\.(?<patch>[0-9]+)(?:-|$)') {
    throw "Project Version '$projectVersion' is not a numeric three-part version with an optional preview label."
}
$projectNumericPrefix = "$($Matches.major).$($Matches.minor).$($Matches.patch)"
[xml]$manifest = Get-Content -LiteralPath $ManifestPath -Raw
$manifestVersion = $manifest.Package.Identity.Version
if ($LocalValidation -and -not $manifestVersion.StartsWith("$projectNumericPrefix.", [StringComparison]::Ordinal)) {
    throw "Store manifest version '$manifestVersion' does not match project Version '$projectVersion'."
}

if (-not $LocalValidation) {
    if ([string]::IsNullOrWhiteSpace($ExpectedPackageName) -or
        $ExpectedPackageName -eq 'MediaMatch.StoreIdentityPending' -or
        $ExpectedPackageName -match '(?i)podwin') {
        throw 'Reserved Store packaging requires a non-placeholder MediaMatch package name.'
    }
    if ($ExpectedPublisher -cnotmatch '\ACN=[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z') {
        throw 'Reserved Store packaging requires a Partner Center Publisher of the form CN=<GUID>.'
    }
    if ($ExpectedVersion -notmatch '^[1-9][0-9]*\.[0-9]+\.[0-9]+\.0$' -or
        @($ExpectedVersion.Split('.') | Where-Object { [uint64]$_ -gt 65535 }).Count -gt 0) {
        throw 'An owner-confirmed Store version of Major.Minor.Build.0 is required (each component <= 65535).'
    }
    if ([string]::IsNullOrWhiteSpace($ExpectedDisplayName) -or
        [string]::IsNullOrWhiteSpace($ExpectedPublisherDisplayName)) {
        throw 'The exact reserved display name and publisher display name are required.'
    }
    if ($ExpectedDisplayName -match '(?i)podwin' -or
        $ExpectedPublisherDisplayName -match '(?i)podwin') {
        throw 'PodWin identity fields cannot be used for Media Match.'
    }
}

if (-not (Test-Path -LiteralPath $DotNetPath -PathType Leaf)) {
    throw "Required dotnet host not found: $DotNetPath"
}
if (-not [string]::IsNullOrWhiteSpace($PdbCmfPath) -and
    -not (Test-Path -LiteralPath $PdbCmfPath -PathType Leaf)) {
    throw "Symbol packaging tool not found: $PdbCmfPath"
}

$artifactRoot = if ([string]::IsNullOrWhiteSpace($ArtifactRoot)) {
    $folder = if ($LocalValidation) { 'store-local-validation' } else { 'store' }
    Join-Path $RepositoryRoot "artifacts\$folder"
}
else {
    [System.IO.Path]::GetFullPath($ArtifactRoot)
}
$packageDirectory = Join-Path $artifactRoot $RuntimeIdentifier

if (Test-Path -LiteralPath $packageDirectory) {
    throw "Store output already exists; choose a fresh ArtifactRoot to preserve prior artifacts: $packageDirectory"
}
New-Item -ItemType Directory -Path $packageDirectory -Force | Out-Null
$buildManifest = $null
if (-not $LocalValidation) {
    $manifest.Package.Identity.Name = $ExpectedPackageName
    $manifest.Package.Identity.Publisher = $ExpectedPublisher
    $manifest.Package.Identity.Version = $ExpectedVersion
    $manifest.Package.Properties.DisplayName = $ExpectedDisplayName
    $manifest.Package.Properties.PublisherDisplayName = $ExpectedPublisherDisplayName
    $visual = $manifest.SelectSingleNode("//*[local-name()='VisualElements']")
    $visual.SetAttribute('DisplayName', $ExpectedDisplayName)
    $buildManifest = Join-Path $packageDirectory 'MediaMatch.Store.appxmanifest'
    $manifest.Save($buildManifest)
}

function Invoke-DotNet {
    param([Parameter(Mandatory)][string[]]$Arguments)

    & $DotNetPath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet failed with exit code $LASTEXITCODE."
    }
}

Invoke-DotNet -Arguments @(
    'restore',
    $ProjectPath,
    '--runtime',
    $RuntimeIdentifier,
    '-p:MediaMatchStore=true',
    '--source',
    $NuGetSource
)
$buildArguments = @(
    'build',
    $ProjectPath,
    '--no-restore',
    '--configuration',
    'Release',
    '--runtime',
    $RuntimeIdentifier,
    "-p:Platform=$architecture",
    '-p:MediaMatchStore=true',
    '-p:AppxPackageSigningEnabled=false',
    "-p:AppxPackageDir=$($packageDirectory.TrimEnd('\'))\"
)
if ($buildManifest) {
    $buildArguments += "-p:MediaMatchStoreManifest=$buildManifest"
}
if (-not [string]::IsNullOrWhiteSpace($PdbCmfPath)) {
    $buildArguments += "-p:MsPdbCmfExeFullpath=$PdbCmfPath"
}
Invoke-DotNet -Arguments $buildArguments

# MSBuild also stages signed framework packages under <app>_Test\Dependencies\<arch>.
$packages = @(Get-ChildItem -LiteralPath $packageDirectory -Depth 1 -File -Filter '*.msix')
if ($packages.Count -ne 1) {
    throw "Expected exactly one unsigned Store package, found $($packages.Count)."
}

$validatorArguments = @{
    Package = $packages[0].FullName
    Architecture = $architecture
    VerifyNotices = $true
    VerifyResources = $true
}
if ($LocalValidation) {
    $validatorArguments.AllowUnreservedIdentity = $true
}
else {
    $validatorArguments.ExpectedPackageName = $ExpectedPackageName
    $validatorArguments.ExpectedPublisher = $ExpectedPublisher
    $validatorArguments.ExpectedVersion = $ExpectedVersion
    $validatorArguments.ExpectedDisplayName = $ExpectedDisplayName
    $validatorArguments.ExpectedPublisherDisplayName = $ExpectedPublisherDisplayName
}

& $ValidatorPath @validatorArguments

if ($LocalValidation) {
    Write-Warning 'This package uses an explicit placeholder identity and must not be uploaded to Partner Center.'
}

Get-FileHash -LiteralPath $packages[0].FullName -Algorithm SHA256
