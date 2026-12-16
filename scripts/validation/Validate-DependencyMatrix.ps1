[CmdletBinding()]
param(
    [string]$DotNetPath = 'dotnet',
    [string]$VpkPath = (Join-Path $env:USERPROFILE '.dotnet\tools\vpk.exe'),
    [string]$NuGetSource = 'https://packagefeedproxy.microsoft.io/nuget/v3/index.json',
    [string]$ArtifactRoot,
    [string]$SummaryPath,
    [string]$MarkdownSummaryPath,
    [switch]$FullPublishMatrix
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
if ([string]::IsNullOrWhiteSpace($ArtifactRoot)) {
    $ArtifactRoot = Join-Path ([System.IO.Path]::GetTempPath()) 'mediamatch-dependency-matrix'
}
if ([string]::IsNullOrWhiteSpace($SummaryPath)) {
    $SummaryPath = Join-Path $repositoryRoot 'dependency-validation-matrix.json'
}
if ([string]::IsNullOrWhiteSpace($MarkdownSummaryPath)) {
    $MarkdownSummaryPath = Join-Path $repositoryRoot 'dependency-validation-matrix.md'
}
$ArtifactRoot = [System.IO.Path]::GetFullPath($ArtifactRoot)
$SummaryPath = [System.IO.Path]::GetFullPath($SummaryPath)
$MarkdownSummaryPath = [System.IO.Path]::GetFullPath($MarkdownSummaryPath)
$expectedTestProjects = @(
    'MediaMatch.App.Tests',
    'MediaMatch.Application.Tests',
    'MediaMatch.CLI.Tests',
    'MediaMatch.Commands.Tests',
    'MediaMatch.Core.Tests',
    'MediaMatch.EndToEnd.Tests',
    'MediaMatch.Infrastructure.Tests',
    'MediaMatch.Infrastructure.Unix.Tests',
    'MediaMatch.ShellExtension.Tests'
)
$testProjects = @(
    Get-ChildItem -LiteralPath (Join-Path $repositoryRoot 'tests') `
        -Recurse -File -Filter '*.csproj' |
        Where-Object {
            @(Select-Xml -LiteralPath $_.FullName `
                -XPath "/Project/ItemGroup/PackageReference[@Include='Microsoft.NET.Test.Sdk']").Count -eq 1
        } |
        Sort-Object FullName
)

if ($testProjects.Count -eq 0) {
    throw 'No test projects were discovered under tests.'
}

$discoveredTestProjects = @($testProjects | ForEach-Object BaseName)
$missingTestProjects = @($expectedTestProjects | Where-Object {
    $_ -notin $discoveredTestProjects
})
$unexpectedTestProjects = @($discoveredTestProjects | Where-Object {
    $_ -notin $expectedTestProjects
})
if ($missingTestProjects.Count -gt 0 -or $unexpectedTestProjects.Count -gt 0) {
    throw "Test project enumeration changed. Missing: $($missingTestProjects -join ', '); " +
        "unexpected: $($unexpectedTestProjects -join ', '). Update the matrix gate deliberately."
}

New-Item -ItemType Directory -Force -Path $ArtifactRoot | Out-Null
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $SummaryPath) | Out-Null
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $MarkdownSummaryPath) | Out-Null

$startedAt = [DateTimeOffset]::UtcNow
$failures = [System.Collections.Generic.List[string]]::new()
$testResults = [System.Collections.Generic.List[object]]::new()
$publishResults = [System.Collections.Generic.List[object]]::new()
$packageResults = [System.Collections.Generic.List[object]]::new()

function Invoke-Checked {
    param(
        [Parameter(Mandatory)]
        [string]$Path,
        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    & $Path @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Path $($Arguments[0]) failed with exit code $LASTEXITCODE."
    }
}

function Get-Commit {
    $commit = & git -C $repositoryRoot rev-parse HEAD 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to identify the validated commit: $commit"
    }
    return "$commit".Trim()
}

function New-TestResult {
    param(
        [Parameter(Mandatory)]
        [System.IO.FileInfo]$Project,
        [Parameter(Mandatory)]
        [bool]$Ok,
        [int]$Total = 0,
        [int]$Passed = 0,
        [int]$Failed = 0,
        [int]$Skipped = 0,
        [bool]$TrxPresent = $false,
        [bool]$CoveragePresent = $false,
        [double]$CoverageLineRatePercent = 0,
        [int]$CoverageLinesCovered = 0,
        [int]$CoverageLinesValid = 0,
        [double]$DurationSeconds = 0,
        [string]$Error = ''
    )

    return [pscustomobject][ordered]@{
        project = $Project.BaseName
        path = [System.IO.Path]::GetRelativePath($repositoryRoot, $Project.FullName)
        ok = $Ok
        total = $Total
        passed = $Passed
        failed = $Failed
        skipped = $Skipped
        trxPresent = $TrxPresent
        coverage = [pscustomobject][ordered]@{
            present = $CoveragePresent
            lineRatePercent = [Math]::Round($CoverageLineRatePercent, 3)
            linesCovered = $CoverageLinesCovered
            linesValid = $CoverageLinesValid
        }
        durationSeconds = [Math]::Round($DurationSeconds, 3)
        error = $Error
    }
}

function Get-TestCounts {
    param(
        [Parameter(Mandatory)]
        [string]$ResultDirectory
    )

    $trxFiles = @(Get-ChildItem -LiteralPath $ResultDirectory `
        -Recurse -File -Filter 'results.trx' -ErrorAction SilentlyContinue)
    if ($trxFiles.Count -ne 1) {
        return $null
    }

    try {
        [xml]$trx = Get-Content -LiteralPath $trxFiles[0].FullName -Raw
    }
    catch {
        return $null
    }
    $counters = $trx.SelectSingleNode('//*[local-name()="Counters"]')
    if ($null -eq $counters) {
        return $null
    }

    return [pscustomobject]@{
        total = [int]$counters.GetAttribute('total')
        executed = [int]$counters.GetAttribute('executed')
        passed = [int]$counters.GetAttribute('passed')
        failed = [int]$counters.GetAttribute('failed')
        skipped = [int]$counters.GetAttribute('total') - [int]$counters.GetAttribute('executed')
    }
}

function Get-CoverageSummary {
    param(
        [Parameter(Mandatory)]
        [string]$ResultDirectory
    )

    $coverageFiles = @(Get-ChildItem -LiteralPath $ResultDirectory `
        -Recurse -File -Filter 'coverage.cobertura.xml' -ErrorAction SilentlyContinue)
    if ($coverageFiles.Count -lt 1) {
        return $null
    }

    try {
        [xml]$coverage = Get-Content -LiteralPath $coverageFiles[0].FullName -Raw
        $root = $coverage.SelectSingleNode('/coverage')
        if ($null -eq $root) {
            return $null
        }

        return [pscustomobject]@{
            lineRatePercent = [double]::Parse(
                $root.GetAttribute('line-rate'),
                [Globalization.CultureInfo]::InvariantCulture) * 100
            linesCovered = [int]$root.GetAttribute('lines-covered')
            linesValid = [int]$root.GetAttribute('lines-valid')
        }
    }
    catch {
        return $null
    }
}

$commit = Get-Commit

foreach ($project in $testProjects) {
    $projectResultDirectory = Join-Path $ArtifactRoot "tests\$($project.BaseName)"
    $stopwatch = [Diagnostics.Stopwatch]::StartNew()
    try {
        if (Test-Path -LiteralPath $projectResultDirectory) {
            Remove-Item -LiteralPath $projectResultDirectory -Recurse -Force
        }
        Invoke-Checked -Path $DotNetPath -Arguments @(
            'restore',
            $project.FullName,
            '--source',
            $NuGetSource
        )
        Invoke-Checked -Path $DotNetPath -Arguments @(
            'test',
            $project.FullName,
            '--configuration',
            'Release',
            '--no-restore',
            '--nologo',
            '--verbosity',
            'minimal',
            '--results-directory',
            $projectResultDirectory,
            '--logger',
            'trx;LogFileName=results.trx',
            '--collect:XPlat Code Coverage'
        )
        $counts = Get-TestCounts -ResultDirectory $projectResultDirectory
        if ($null -eq $counts) {
            throw "Expected one TRX results file for $($project.BaseName)."
        }
        if ($counts.executed -eq 0) {
            throw "Expected at least one executed test for $($project.BaseName); found zero."
        }
        $coverage = Get-CoverageSummary -ResultDirectory $projectResultDirectory
        if ($null -eq $coverage) {
            throw "Expected at least one coverage.cobertura.xml file for $($project.BaseName)."
        }

        $stopwatch.Stop()
        $testResults.Add((New-TestResult `
            -Project $project `
            -Ok $true `
            -Total $counts.total `
            -Passed $counts.passed `
            -Failed $counts.failed `
            -Skipped $counts.skipped `
            -TrxPresent $true `
            -CoveragePresent $true `
            -CoverageLineRatePercent $coverage.lineRatePercent `
            -CoverageLinesCovered $coverage.linesCovered `
            -CoverageLinesValid $coverage.linesValid `
            -DurationSeconds $stopwatch.Elapsed.TotalSeconds))
    }
    catch {
        $stopwatch.Stop()
        $message = $_.Exception.Message
        $counts = Get-TestCounts -ResultDirectory $projectResultDirectory
        $coverage = Get-CoverageSummary -ResultDirectory $projectResultDirectory
        $failures.Add("Tests: $($project.BaseName): $message")
        if ($null -eq $counts) {
            $testResults.Add((New-TestResult `
                -Project $project `
                -Ok $false `
                -CoveragePresent ($null -ne $coverage) `
                -CoverageLineRatePercent $(if ($null -eq $coverage) { 0 } else { $coverage.lineRatePercent }) `
                -CoverageLinesCovered $(if ($null -eq $coverage) { 0 } else { $coverage.linesCovered }) `
                -CoverageLinesValid $(if ($null -eq $coverage) { 0 } else { $coverage.linesValid }) `
                -DurationSeconds $stopwatch.Elapsed.TotalSeconds `
                -Error $message))
        }
        else {
            $testResults.Add((New-TestResult `
                -Project $project `
                -Ok $false `
                -Total $counts.total `
                -Passed $counts.passed `
                -Failed $counts.failed `
                -Skipped $counts.skipped `
                -TrxPresent $true `
                -CoveragePresent ($null -ne $coverage) `
                -CoverageLineRatePercent $(if ($null -eq $coverage) { 0 } else { $coverage.lineRatePercent }) `
                -CoverageLinesCovered $(if ($null -eq $coverage) { 0 } else { $coverage.linesCovered }) `
                -CoverageLinesValid $(if ($null -eq $coverage) { 0 } else { $coverage.linesValid }) `
                -DurationSeconds $stopwatch.Elapsed.TotalSeconds `
                -Error $message))
        }
    }
}

$publishTargets = @(
    [pscustomobject]@{
        Project = 'MediaMatch.App'
        ProjectPath = Join-Path $repositoryRoot 'src\MediaMatch.App\MediaMatch.App.csproj'
        Rid = 'win-x64'
        ExtraArguments = @('-p:Platform=x64', '-p:MediaMatchVelopack=true', '-p:PublishProfile=')
    }
)
if ($FullPublishMatrix) {
    foreach ($rid in @('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')) {
        $publishTargets += [pscustomobject]@{
            Project = 'MediaMatch.CLI'
            ProjectPath = Join-Path $repositoryRoot 'src\MediaMatch.CLI\MediaMatch.CLI.csproj'
            Rid = $rid
            ExtraArguments = @()
        }
    }
}

foreach ($target in $publishTargets) {
    $publishDirectory = Join-Path $ArtifactRoot "publish\$($target.Project)\$($target.Rid)"
    $stopwatch = [Diagnostics.Stopwatch]::StartNew()
    try {
        if (Test-Path -LiteralPath $publishDirectory) {
            Remove-Item -LiteralPath $publishDirectory -Recurse -Force
        }
        $arguments = @(
            'publish',
            $target.ProjectPath,
            '--configuration',
            'Release',
            '--runtime',
            $target.Rid,
            '--self-contained',
            'true',
            '--source',
            $NuGetSource,
            '--output',
            $publishDirectory
        ) + @($target.ExtraArguments)
        Invoke-Checked -Path $DotNetPath -Arguments $arguments

        $entryName = if ($target.Project -eq 'MediaMatch.App') {
            'MediaMatch.App.exe'
        }
        elseif ($target.Rid -like 'win-*') {
            'MediaMatch.CLI.exe'
        }
        else {
            'MediaMatch.CLI'
        }
        if (-not (Test-Path -LiteralPath (Join-Path $publishDirectory $entryName) -PathType Leaf)) {
            throw "Publish is missing its self-contained entry point '$entryName'."
        }

        $stopwatch.Stop()
        $publishResults.Add([pscustomobject][ordered]@{
            project = $target.Project
            rid = $target.Rid
            selfContained = $true
            ok = $true
            durationSeconds = [Math]::Round($stopwatch.Elapsed.TotalSeconds, 3)
            error = ''
        })
    }
    catch {
        $stopwatch.Stop()
        $message = $_.Exception.Message
        $failures.Add("Publish: $($target.Project) $($target.Rid): $message")
        $publishResults.Add([pscustomobject][ordered]@{
            project = $target.Project
            rid = $target.Rid
            selfContained = $true
            ok = $false
            durationSeconds = [Math]::Round($stopwatch.Elapsed.TotalSeconds, 3)
            error = $message
        })
    }
}

$stopwatch = [Diagnostics.Stopwatch]::StartNew()
try {
    $packageRoot = Join-Path $ArtifactRoot 'package'
    $previousRollForward = $env:DOTNET_ROLL_FORWARD
    $previousDotNetRoot = $env:DOTNET_ROOT
    $previousDotNetHostPath = $env:DOTNET_HOST_PATH
    try {
        $env:DOTNET_ROLL_FORWARD = 'Major'
        Remove-Item Env:DOTNET_ROOT -ErrorAction SilentlyContinue
        Remove-Item Env:DOTNET_HOST_PATH -ErrorAction SilentlyContinue
        & (Join-Path $repositoryRoot 'scripts\release\pack-windows.ps1') `
            -DotNetPath $DotNetPath `
            -VpkPath $VpkPath `
            -NuGetSource $NuGetSource `
            -ArtifactRoot $packageRoot
    }
    finally {
        if ($null -eq $previousRollForward) {
            Remove-Item Env:DOTNET_ROLL_FORWARD -ErrorAction SilentlyContinue
        }
        else {
            $env:DOTNET_ROLL_FORWARD = $previousRollForward
        }
        if ($null -eq $previousDotNetRoot) {
            Remove-Item Env:DOTNET_ROOT -ErrorAction SilentlyContinue
        }
        else {
            $env:DOTNET_ROOT = $previousDotNetRoot
        }
        if ($null -eq $previousDotNetHostPath) {
            Remove-Item Env:DOTNET_HOST_PATH -ErrorAction SilentlyContinue
        }
        else {
            $env:DOTNET_HOST_PATH = $previousDotNetHostPath
        }
    }
    $stopwatch.Stop()
    $packageResults.Add([pscustomobject][ordered]@{
        project = 'MediaMatch.App'
        rid = 'win-x64'
        kind = 'velopack'
        ok = $true
        durationSeconds = [Math]::Round($stopwatch.Elapsed.TotalSeconds, 3)
        error = ''
    })
}
catch {
    $stopwatch.Stop()
    $message = $_.Exception.Message
    $failures.Add("Package: MediaMatch.App win-x64 Velopack: $message")
    $packageResults.Add([pscustomobject][ordered]@{
        project = 'MediaMatch.App'
        rid = 'win-x64'
        kind = 'velopack'
        ok = $false
        durationSeconds = [Math]::Round($stopwatch.Elapsed.TotalSeconds, 3)
        error = $message
    })
}

$completedAt = [DateTimeOffset]::UtcNow
$summary = [pscustomobject][ordered]@{
    schemaVersion = 1
    commit = $commit
    startedAtUtc = $startedAt.ToString('o')
    completedAtUtc = $completedAt.ToString('o')
    dotnetVersion = (& $DotNetPath --version 2>$null).Trim()
    overallOk = ($failures.Count -eq 0)
    failures = @($failures)
    tests = @($testResults)
    publishes = @($publishResults)
    packages = @($packageResults)
}

$summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $SummaryPath -Encoding utf8

$markdown = [System.Collections.Generic.List[string]]::new()
$markdown.Add('## Dependency validation matrix')
$markdown.Add('')
$markdown.Add("Validated commit: ``$commit``")
$markdown.Add('')
$markdown.Add('| Project | Test result | Self-contained publish | Package |')
$markdown.Add('| --- | ---: | --- | --- |')
foreach ($projectName in @(
    @($testResults | ForEach-Object { $_.project }) +
    @($publishResults | ForEach-Object { $_.project })
) | Sort-Object -Unique) {
    $test = @($testResults | Where-Object project -eq $projectName)
    $publish = @($publishResults | Where-Object project -eq $projectName)
    $package = @($packageResults | Where-Object project -eq $projectName)
    $testText = if ($test.Count -eq 0) {
        '-'
    }
    elseif ($test[0].ok) {
        "$($test[0].passed) passed / $($test[0].failed) failed / $($test[0].skipped) skipped; " +
            "coverage $($test[0].coverage.lineRatePercent)% " +
            "($($test[0].coverage.linesCovered)/$($test[0].coverage.linesValid) lines)"
    }
    else {
        'FAIL'
    }
    $publishText = if ($publish.Count -eq 0) {
        '-'
    }
    else {
        (@($publish | ForEach-Object {
            "$($_.rid): $(if ($_.ok) { 'OK' } else { 'FAIL' })"
        }) -join '<br>')
    }
    $packageText = if ($package.Count -eq 0) {
        '-'
    }
    else {
        (@($package | ForEach-Object {
            "$($_.kind) $($_.rid): $(if ($_.ok) { 'OK' } else { 'FAIL' })"
        }) -join '<br>')
    }
    $markdown.Add("| $projectName | $testText | $publishText | $packageText |")
}
$markdown -join [Environment]::NewLine |
    Set-Content -LiteralPath $MarkdownSummaryPath -Encoding utf8

if ($failures.Count -gt 0) {
    throw ($failures -join [Environment]::NewLine)
}

Write-Output "Dependency matrix passed for $commit. Summary: $SummaryPath"
