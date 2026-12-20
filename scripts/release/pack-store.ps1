[CmdletBinding(DefaultParameterSetName = 'ReservedIdentity')]
param(
    [string]$DotNetPath = (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'),

    [Parameter(Mandatory, ParameterSetName = 'ReservedIdentity')]
    [string]$ExpectedPackageName,

    [Parameter(Mandatory, ParameterSetName = 'ReservedIdentity')]
    [string]$ExpectedPublisher,

    [Parameter(ParameterSetName = 'ReservedIdentity')]
    [string]$ExpectedVersion,

    [Parameter(Mandatory, ParameterSetName = 'LocalValidation')]
    [switch]$LocalValidation,

    [ValidateSet('win-x64', 'win-arm64')]
    [string]$RuntimeIdentifier = 'win-x64',

    [string]$ArtifactRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$ProjectPath = Join-Path $RepositoryRoot 'src\MediaMatch.App\MediaMatch.App.csproj'
$BuildPropertiesPath = Join-Path $RepositoryRoot 'Directory.Build.props'
$ManifestPath = Join-Path $RepositoryRoot 'src\MediaMatch.App\Package.appxmanifest'
$ValidatorPath = Join-Path $PSScriptRoot 'Test-StorePayload.ps1'
$NuGetSource = 'https://packagefeedproxy.microsoft.io/nuget/v3/index.json'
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
if (-not $manifestVersion.StartsWith("$projectNumericPrefix.", [StringComparison]::Ordinal)) {
    throw "Store manifest version '$manifestVersion' does not match project Version '$projectVersion'."
}

if (-not $LocalValidation) {
    if ([string]::IsNullOrWhiteSpace($ExpectedPackageName) -or
        $ExpectedPackageName -eq 'MediaMatch.StoreIdentityPending' -or
        $ExpectedPackageName -eq 'MightyB.PodWin') {
        throw 'Reserved Store packaging requires a non-placeholder MediaMatch package name.'
    }
    if ($ExpectedPublisher -cnotmatch '\ACN=[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z') {
        throw 'Reserved Store packaging requires a Partner Center Publisher of the form CN=<GUID>.'
    }
    $approved = & (Join-Path $PSScriptRoot 'Get-StoreIdentity.ps1')
    if ($approved.packageName -cne $ExpectedPackageName -or $approved.publisher -cne $ExpectedPublisher -or
        ($ExpectedVersion -and $approved.version -cne $ExpectedVersion)) {
        throw 'Requested identity or version differs from the reviewed Media Match reservation.'
    }
}
if ($manifest.Package.Identity.Name -cne 'MediaMatch.StoreIdentityPending' -or
    $manifest.Package.Identity.Publisher -cne 'CN=AppPublisher') {
    throw 'Expected an explicit local-validation template; never build a reserved identity in local mode.'
}

if (-not (Test-Path -LiteralPath $DotNetPath -PathType Leaf)) {
    throw "Required dotnet host not found: $DotNetPath"
}

$artifactRoot = if ([string]::IsNullOrWhiteSpace($ArtifactRoot)) {
    $folder = if ($LocalValidation) { 'store-local-validation' } else { 'store' }
    Join-Path $RepositoryRoot "artifacts\$folder"
}
else {
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactRoot)
}
$packageDirectory = Join-Path $artifactRoot $RuntimeIdentifier

if (Test-Path -LiteralPath $packageDirectory) {
    throw "Store output already exists; choose a fresh ArtifactRoot to preserve prior artifacts: $packageDirectory"
}
New-Item -ItemType Directory -Path $packageDirectory -Force | Out-Null
if (-not $LocalValidation) {
    $manifest.Package.Identity.SetAttribute('Name', $approved.packageName)
    $manifest.Package.Identity.SetAttribute('Publisher', $approved.publisher)
    $manifest.Package.Identity.SetAttribute('Version', $approved.version)
    $manifest.Package.Properties.DisplayName = $approved.displayName
    $manifest.Package.Properties.PublisherDisplayName = $approved.publisherDisplayName
    $manifest.Package.Applications.Application.VisualElements.SetAttribute('DisplayName', $approved.displayName)
}
$stagedManifest = Join-Path $packageDirectory 'Package.appxmanifest'
$manifest.Save($stagedManifest)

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
Invoke-DotNet -Arguments @(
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
    '-p:AppxSymbolPackageEnabled=false',
    "-p:MediaMatchStoreManifest=$stagedManifest",
    "-p:AppxPackageDir=$($packageDirectory.TrimEnd('\'))\"
)

$packages = @(Get-ChildItem -LiteralPath $packageDirectory -Recurse -File -Filter '*.msix')
if ($packages.Count -ne 1) {
    throw "Expected exactly one unsigned Store package, found $($packages.Count)."
}

$validatorArguments = @{
    Package = $packages[0].FullName
    Architecture = $architecture
}
if ($LocalValidation) {
    $validatorArguments.AllowUnreservedIdentity = $true
    $validatorArguments.ExpectedVersion = $manifestVersion
}
else {
    $validatorArguments.ExpectedPackageName = $ExpectedPackageName
    $validatorArguments.ExpectedPublisher = $ExpectedPublisher
    $validatorArguments.ExpectedVersion = $approved.version
    $validatorArguments.ExpectedDisplayName = $approved.displayName
    $validatorArguments.ExpectedPublisherDisplayName = $approved.publisherDisplayName
}

& $ValidatorPath @validatorArguments

if ($LocalValidation) {
    Write-Warning 'This package uses an explicit placeholder identity and must not be uploaded to Partner Center.'
}

Get-FileHash -LiteralPath $packages[0].FullName -Algorithm SHA256
