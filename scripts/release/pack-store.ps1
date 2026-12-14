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
$ValidatorPath = Join-Path $PSScriptRoot 'Test-StorePayload.ps1'
$NuGetSource = 'https://packagefeedproxy.microsoft.io/nuget/v3/index.json'
$architecture = if ($RuntimeIdentifier -eq 'win-x64') { 'x64' } else { 'arm64' }

if (-not $LocalValidation) {
    if ([string]::IsNullOrWhiteSpace($ExpectedPackageName) -or
        $ExpectedPackageName -eq 'MediaMatch.StoreIdentityPending' -or
        $ExpectedPackageName -eq 'MightyB.PodWin') {
        throw 'Reserved Store packaging requires a non-placeholder MediaMatch package name.'
    }
    if ($ExpectedPublisher -cnotmatch '\ACN=[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z') {
        throw 'Reserved Store packaging requires a Partner Center Publisher of the form CN=<GUID>.'
    }
    [xml]$manifest = Get-Content -LiteralPath (Join-Path $RepositoryRoot 'src\MediaMatch.App\Package.appxmanifest') -Raw
    if ($manifest.Package.Identity.Name -cne $ExpectedPackageName -or
        $manifest.Package.Identity.Publisher -cne $ExpectedPublisher) {
        throw 'The source manifest does not match the supplied Partner Center reservation.'
    }
}

if (-not (Test-Path -LiteralPath $DotNetPath -PathType Leaf)) {
    throw "Required dotnet host not found: $DotNetPath"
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
}
else {
    $validatorArguments.ExpectedPackageName = $ExpectedPackageName
    $validatorArguments.ExpectedPublisher = $ExpectedPublisher
    if (-not [string]::IsNullOrWhiteSpace($ExpectedVersion)) {
        $validatorArguments.ExpectedVersion = $ExpectedVersion
    }
}

& $ValidatorPath @validatorArguments

if ($LocalValidation) {
    Write-Warning 'This package uses an explicit placeholder identity and must not be uploaded to Partner Center.'
}

Get-FileHash -LiteralPath $packages[0].FullName -Algorithm SHA256
