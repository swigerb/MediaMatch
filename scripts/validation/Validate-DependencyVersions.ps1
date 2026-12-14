[CmdletBinding()]
param(
    [string]$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepositoryRoot = (Resolve-Path -LiteralPath $RepositoryRoot).Path
$manifests = @(
    Get-ChildItem -LiteralPath $RepositoryRoot -Recurse -File |
        Where-Object {
            $_.Extension -in '.csproj', '.props', '.targets' -and
            $_.FullName -notmatch '[\\/](?:bin|obj)[\\/]'
        } |
        Sort-Object FullName
)
$failures = [System.Collections.Generic.List[string]]::new()
$referenceCount = 0
$exactVersionPattern =
    '^[0-9]+(?:\.[0-9]+){1,3}(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$'

foreach ($manifest in $manifests) {
    [xml]$project = Get-Content -LiteralPath $manifest.FullName -Raw
    $references = @(
        $project.SelectNodes('//*[local-name()="PackageReference"]')
    )

    foreach ($reference in $references) {
        $referenceCount++
        $package = [string]$reference.GetAttribute('Include')
        if ([string]::IsNullOrWhiteSpace($package)) {
            $package = [string]$reference.GetAttribute('Update')
        }

        $version = [string]$reference.GetAttribute('Version')
        if ([string]::IsNullOrWhiteSpace($version)) {
            $versionElement = $reference.SelectSingleNode(
                './*[local-name()="Version"]')
            if ($null -ne $versionElement) {
                $version = [string]$versionElement.InnerText
            }
        }

        $relativePath = [System.IO.Path]::GetRelativePath(
            $RepositoryRoot,
            $manifest.FullName)
        if ([string]::IsNullOrWhiteSpace($package)) {
            $failures.Add("$relativePath has a PackageReference without Include or Update.")
        }
        elseif ([string]::IsNullOrWhiteSpace($version)) {
            $failures.Add("$relativePath does not declare an explicit version for '$package'.")
        }
        elseif ($version -cnotmatch $exactVersionPattern) {
            $failures.Add(
                "$relativePath uses non-deterministic version '$version' for '$package'.")
        }
    }
}

$globalJsonPath = Join-Path $RepositoryRoot 'global.json'
if (-not (Test-Path -LiteralPath $globalJsonPath -PathType Leaf)) {
    $failures.Add('global.json is missing.')
}
else {
    $globalJson = Get-Content -LiteralPath $globalJsonPath -Raw | ConvertFrom-Json
    $sdkVersion = [string]$globalJson.sdk.version
    $referenceCount++
    if ($sdkVersion -cnotmatch $exactVersionPattern) {
        $failures.Add("global.json uses non-deterministic SDK version '$sdkVersion'.")
    }
    if ($globalJson.sdk.rollForward -cne 'disable') {
        $failures.Add(
            "global.json rollForward must be 'disable', found '$($globalJson.sdk.rollForward)'.")
    }

    $msbuildSdkNames = @{}
    foreach ($sdk in @($globalJson.'msbuild-sdks'.PSObject.Properties)) {
        $referenceCount++
        $msbuildSdkNames[$sdk.Name] = $true
        $version = [string]$sdk.Value
        if ([string]::IsNullOrWhiteSpace($version)) {
            $failures.Add(
                "global.json does not declare an explicit version for MSBuild SDK '$($sdk.Name)'.")
        }
        elseif ($version -cnotmatch $exactVersionPattern) {
            $failures.Add(
                "global.json uses non-deterministic version '$version' for MSBuild SDK '$($sdk.Name)'.")
        }
    }

    foreach ($manifest in $manifests) {
        [xml]$project = Get-Content -LiteralPath $manifest.FullName -Raw
        $root = $project.DocumentElement
        if ($root.LocalName -ne 'Project') {
            continue
        }

        foreach ($sdkName in @(([string]$root.GetAttribute('Sdk') -split '[;,]') | Where-Object {
                -not [string]::IsNullOrWhiteSpace($_) -and $_ -notlike 'Microsoft.NET.Sdk*'
            })) {
            if (-not $msbuildSdkNames.ContainsKey($sdkName)) {
                $relativePath = [System.IO.Path]::GetRelativePath(
                    $RepositoryRoot,
                    $manifest.FullName)
                $failures.Add(
                    "$relativePath uses MSBuild SDK '$sdkName' without an explicit global.json version.")
            }
        }
    }
}

if ($referenceCount -eq 0) {
    throw "No package or SDK version declarations were found under $RepositoryRoot."
}

if ($failures.Count -gt 0) {
    throw ($failures -join [Environment]::NewLine)
}

Write-Output (
    "Validated $referenceCount explicit, deterministic package and SDK versions " +
    "across $($manifests.Count) project/build manifests and global.json.")
