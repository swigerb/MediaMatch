<#
.SYNOPSIS
Makes the files for Test-InAppUpdate.ps1: an older version to install, and a folder to update it from.
.DESCRIPTION
The older version is the packed release with an older MediaMatch.App.dll, so it has the same update code.
#>
[CmdletBinding()]
param(
    # The output of pack-windows.ps1 for one architecture.
    [Parameter(Mandatory)]
    [string]$ReleaseDirectory,
    # MediaMatch.App.dll, built from the same source with an older version.
    [Parameter(Mandatory)]
    [string]$OldAssembly,
    [Parameter(Mandatory)]
    [string]$VpkPath,
    [Parameter(Mandatory)]
    [string]$Destination
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Add-Type -AssemblyName System.IO.Compression.FileSystem

$record = Get-Content -Path (Join-Path $ReleaseDirectory 'release-verification*.json') -Raw | ConvertFrom-Json
$version = $record.version
$fullPackage = (Get-Item -Path (Join-Path $ReleaseDirectory '*-full.nupkg')).FullName
$channel = (Split-Path $fullPackage -Leaf) -replace "^MediaMatch\.Desktop-$([regex]::Escape($version))-(.+)-full\.nupkg$", '$1'
$oldVersion = ([Diagnostics.FileVersionInfo]::GetVersionInfo($OldAssembly).ProductVersion -split '\+')[0]
if ([version]($oldVersion -split '-')[0] -ge [version]($version -split '-')[0]) {
    throw "The older app has version $oldVersion, which is not older than $version."
}

$work = Join-Path $Destination 'work'
$payload = Join-Path $work 'payload'
$packed = Join-Path $work 'packed'
$old = Join-Path $Destination 'old'
$feed = Join-Path $Destination 'feed'
New-Item -ItemType Directory -Path $packed, $old, $feed | Out-Null
[IO.Compression.ZipFile]::ExtractToDirectory($fullPackage, $payload)
$app = Join-Path $payload 'lib\app'
$record.packaging.packageOnlyFiles | ForEach-Object { Remove-Item -LiteralPath (Join-Path $app $_) }
Copy-Item -LiteralPath $OldAssembly -Destination (Join-Path $app 'MediaMatch.App.dll')
& $VpkPath pack --packId MediaMatch.Desktop --packVersion $oldVersion --packTitle 'Media Match' `
    --packAuthors 'MediaMatch Contributors' --packDir $app --mainExe MediaMatch.App.exe `
    --icon (Join-Path $app 'Assets\AppIcon.ico') --channel $channel --runtime ($channel -replace '-preview$') `
    --shortcuts 'Desktop,StartMenuRoot' --outputDir $packed
Copy-Item -Path "$packed\*-Setup.exe" -Destination (Join-Path $old 'Setup.exe')
Copy-Item -Path "$packed\*-Portable.zip" -Destination (Join-Path $old 'Portable.zip')

Copy-Item -Path "$ReleaseDirectory\*-full.nupkg", "$ReleaseDirectory\releases.$channel.json",
    "$ReleaseDirectory\RELEASES-$channel", "$ReleaseDirectory\release-verification*.json" -Destination $feed
$base = (Copy-Item -Path "$packed\*-full.nupkg" -Destination $feed -PassThru).FullName
$smallUpdate = Join-Path $feed "MediaMatch.Desktop-$version-$channel-delta.nupkg"
Remove-Item -Path "$feed\*-delta.nupkg" -ErrorAction SilentlyContinue
& $VpkPath delta generate --base $base --new $fullPackage --output $smallUpdate
$feedPath = Join-Path $feed "releases.$channel.json"
$releases = Get-Content -LiteralPath $feedPath -Raw | ConvertFrom-Json
$releases.Assets = @($releases.Assets | Where-Object Type -CEQ 'Full') + [pscustomobject]@{
    PackageId = 'MediaMatch.Desktop'
    Version = $version
    Type = 'Delta'
    FileName = Split-Path $smallUpdate -Leaf
    SHA1 = (Get-FileHash -LiteralPath $smallUpdate -Algorithm SHA1).Hash
    SHA256 = (Get-FileHash -LiteralPath $smallUpdate -Algorithm SHA256).Hash
    Size = (Get-Item -LiteralPath $smallUpdate).Length
}
$releases | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $feedPath
& (Join-Path $PSScriptRoot '..\release\Complete-SmallUpdate.ps1') -OutputDirectory $feed -BasePackage $base `
    -UpdaterPath (Get-Item (Join-Path (Split-Path $VpkPath) '.store\vpk\*\vpk\*\vendor\update.exe')).FullName `
    -Version $version -Channel $channel

Remove-Item -LiteralPath $work -Recurse -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Test-InAppUpdate.ps1'),
    (Join-Path $PSScriptRoot 'Invoke-AsTemporaryUser.ps1') -Destination $Destination
Write-Output "Ready to test the update from $oldVersion to $version in $Destination."
