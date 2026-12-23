[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Archives,
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z')][string]$Version
)

$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$templates = Join-Path $repository 'packaging'
$assets = Join-Path $Destination 'assets'
$winget = Join-Path $Destination "winget-manifests/manifests/s/swigerb/MediaMatch/$Version"
$formula = Join-Path $Destination 'Formula'
New-Item -ItemType Directory -Path $assets,$winget,$formula | Out-Null

$sums = @()
$tokens = @{ VERSION = $Version }
foreach ($rid in 'win-x64','win-arm64','linux-x64','osx-arm64') {
    $extension = if ($rid.StartsWith('win-')) { '.zip' } else { '.tar.gz' }
    $name = "MediaMatch-CLI-$Version-$rid$extension"
    $source = Get-Item -LiteralPath (Join-Path $Archives $name)
    if ($source.Name -cne $name -or !$source.Length) { throw "Missing CLI archive $name." }
    $copy = Copy-Item -LiteralPath $source.FullName -Destination $assets -PassThru
    $hash = (Get-FileHash -LiteralPath $copy.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $tokens[$rid.Replace('-', '_').ToUpperInvariant() + '_SHA256'] = $hash
    $sums += "$hash  $name"
}
if (@(Get-ChildItem -LiteralPath $Archives -Force).Count -ne $sums.Count) {
    throw 'Unexpected CLI archives. Expected exactly four target RIDs.'
}
$installer = Join-Path $assets 'install.sh'
[IO.File]::WriteAllText($installer, [IO.File]::ReadAllText((Join-Path $repository 'install.sh')).Replace("`r`n", "`n"))
$sums += (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant() + '  install.sh'
[IO.File]::WriteAllText((Join-Path $assets 'SHA256SUMS'), ($sums -join "`n") + "`n")

function Write-Template {
    param([string]$Source, [string]$OutputPath)
    $text = [IO.File]::ReadAllText($Source)
    foreach ($key in $tokens.Keys) { $text = $text.Replace('${' + $key + '}', $tokens[$key]) }
    if ($text.Contains('${')) { throw "Unresolved token in $Source." }
    [IO.File]::WriteAllText($OutputPath, $text.Replace("`r`n", "`n"))
}

foreach ($name in 'swigerb.MediaMatch.yaml','swigerb.MediaMatch.installer.yaml','swigerb.MediaMatch.locale.en-US.yaml') {
    Write-Template (Join-Path $templates "winget/$name") (Join-Path $winget $name)
}
Write-Template (Join-Path $templates 'homebrew/mediamatch.rb.in') (Join-Path $formula 'mediamatch.rb')
