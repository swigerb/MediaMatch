[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'osx-arm64')][string]$Rid,
    [Parameter(Mandatory)][string]$WorkDirectory,
    [Parameter(Mandatory)][string]$Commit,
    [Parameter(Mandatory)][string]$Version,
    [switch]$RequireInfo
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CliArchive.ps1')
$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$project = Join-Path $repository 'src/MediaMatch.CLI/MediaMatch.CLI.csproj'
if ($Version -cnotmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z') {
    throw 'Expected a stable version.'
}
$arch = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
$os = if ($IsWindows) { 'win' } elseif ($IsMacOS) { 'osx' } else { 'linux' }
if ($Rid -cne "$os-$arch") { throw "Expected native $Rid runner, got $os-$arch." }
$work = (New-Item -ItemType Directory -Path $WorkDirectory).FullName
$publish = Join-Path $work 'publish'
$out = Join-Path $work 'archives'
$settings = Join-Path $work 'settings'
$logs = Join-Path $work 'logs'
$empty = Join-Path $work 'empty'
New-Item -ItemType Directory -Path $out,$settings,$logs,$empty | Out-Null
$options = @('publish', $project, '-c', 'Release', '-r', $Rid, '--artifacts-path', (Join-Path $work 'build'))
& dotnet @options --self-contained true -p:PublishSingleFile=true -p:PublishReadyToRun=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:AppHostDotNetSearch=AppLocal `
    -p:DebugSymbols=false -p:DebugType=None -o $publish
if ($LASTEXITCODE) { throw "Single-file publish failed for $Rid." }
$suffix = if ($IsWindows) { '.exe' } else { '' }
$extension = if ($IsWindows) { '.zip' } else { '.tar.gz' }
Rename-Item -LiteralPath (Join-Path $publish "MediaMatch.CLI$suffix") -NewName "mediamatch$suffix"
$archive = Join-Path $out "MediaMatch-CLI-$Version-$Rid$extension"
$notices = Get-CliNoticeMap $repository
Compress-CliArchive $publish $archive $notices
$entry = Expand-CliArchive $archive (Join-Path $work 'extracted') $notices
if ((Get-FileHash -LiteralPath $entry).Hash -cne (Get-FileHash -LiteralPath (Join-Path $publish "mediamatch$suffix")).Hash) {
    throw 'Extracted command differs from the published command.'
}

function Measure-Help {
    param([string]$Path)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    & $Path --help | Out-Null
    $watch.Stop()
    if ($LASTEXITCODE) { throw "Startup failed: $Path" }
    return $watch.Elapsed.TotalMilliseconds
}

$saved = @{}
foreach ($name in 'MEDIAMATCH_SETTINGS_DIR','MEDIAMATCH_LOG_DIR','DOTNET_BUNDLE_EXTRACT_BASE_DIR',
    'PATH','DOTNET_ROOT','DOTNET_ROOT_X64','DOTNET_ROOT_ARM64') {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name)
}
try {
    $env:MEDIAMATCH_SETTINGS_DIR = $settings
    $env:MEDIAMATCH_LOG_DIR = $logs
    $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $work 'bundle'
    $env:PATH = $env:DOTNET_ROOT = $env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT_ARM64 = $empty
    Test-CliCommand $entry $Version $Commit $empty -RequireInfo:$RequireInfo
    foreach ($name in 'PATH','DOTNET_ROOT','DOTNET_ROOT_X64','DOTNET_ROOT_ARM64') {
        [Environment]::SetEnvironmentVariable($name, $saved[$name])
    }
    if ($Rid -eq 'win-x64') {
        $baseline = Join-Path $work 'framework'
        & dotnet @options --self-contained false -o $baseline
        if ($LASTEXITCODE) { throw 'Framework-dependent baseline publish failed.' }
        $reference = Join-Path $baseline 'MediaMatch.CLI.exe'
        $null = Measure-Help $reference
    }
    $times = @()
    $baselineTimes = @()
    foreach ($iteration in 1..11) {
        $times += Measure-Help $entry
        if ($Rid -eq 'win-x64') { $baselineTimes += Measure-Help $reference }
    }
    $median = ($times | Sort-Object)[5]
    $summary = "$Rid at $Commit - mediamatch: $((Get-Item $entry).Length) bytes; warm --help median (11): $([math]::Round($median, 2)) ms"
    if ($Rid -eq 'win-x64') {
        $baselineMedian = ($baselineTimes | Sort-Object)[5]
        $summary += "; framework-dependent: $([math]::Round($baselineMedian, 2)) ms"
    }
    Write-Output $summary
    if ($env:GITHUB_STEP_SUMMARY) { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $summary }
    if ($Rid -eq 'win-x64' -and $median -gt $baselineMedian * 1.20) {
        throw 'win-x64 startup regressed by more than 20%.'
    }
} finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
}
