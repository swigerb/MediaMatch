[CmdletBinding()]
param(
    [string]$DotNetPath = (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'),
    [string]$VpkPath = (Join-Path $env:USERPROFILE '.dotnet\tools\vpk.exe')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$ProjectPath = Join-Path $RepositoryRoot 'src\MediaMatch.App\MediaMatch.App.csproj'
$IconPath = Join-Path $RepositoryRoot 'src\MediaMatch.App\Assets\AppIcon.ico'
$PublishDirectory = Join-Path $RepositoryRoot 'artifacts\publish\win-x64'
$OutputDirectory = Join-Path $RepositoryRoot 'artifacts\velopack'
$NuGetSource = 'https://packagefeedproxy.microsoft.io/nuget/v3/index.json'

function Invoke-Checked {
    param(
        [Parameter(Mandatory)]
        [string]$Path,
        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    & $Path @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Path failed with exit code $LASTEXITCODE."
    }
}

foreach ($toolPath in @($DotNetPath, $VpkPath)) {
    if (-not (Test-Path -LiteralPath $toolPath -PathType Leaf)) {
        throw "Required tool not found: $toolPath"
    }
}

if (-not (Test-Path -LiteralPath $IconPath -PathType Leaf)) {
    throw "Required package icon not found: $IconPath"
}

foreach ($artifactDirectory in @($PublishDirectory, $OutputDirectory)) {
    if (Test-Path -LiteralPath $artifactDirectory) {
        Remove-Item -LiteralPath $artifactDirectory -Recurse -Force
    }

    New-Item -ItemType Directory -Path $artifactDirectory -Force | Out-Null
}

Invoke-Checked -Path $DotNetPath -Arguments @(
    'restore',
    $ProjectPath,
    '--runtime',
    'win-x64',
    '--source',
    $NuGetSource
)

Invoke-Checked -Path $DotNetPath -Arguments @(
    'publish',
    $ProjectPath,
    '--no-restore',
    '--configuration',
    'Release',
    '--runtime',
    'win-x64',
    '--self-contained',
    'true',
    '--output',
    $PublishDirectory,
    '-p:Platform=x64',
    '-p:MediaMatchVelopack=true',
    '-p:PublishProfile='
)

$mainExecutable = Join-Path $PublishDirectory 'MediaMatch.App.exe'
if (-not (Test-Path -LiteralPath $mainExecutable -PathType Leaf)) {
    throw "Published payload is missing the expected entry point: $mainExecutable"
}

Invoke-Checked -Path $VpkPath -Arguments @(
    'pack',
    '--packId',
    'MediaMatch.Desktop',
    '--packVersion',
    '0.3.0-preview.1',
    '--packDir',
    $PublishDirectory,
    '--mainExe',
    'MediaMatch.App.exe',
    '--icon',
    $IconPath,
    '--channel',
    'win-x64-preview',
    '--runtime',
    'win-x64',
    '--outputDir',
    $OutputDirectory
)

Get-ChildItem -LiteralPath $OutputDirectory -File |
    Sort-Object Name |
    ForEach-Object {
        $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        '{0}  {1}' -f $hash, $_.FullName
    }
