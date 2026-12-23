[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$RepositoryUrl,
    [Parameter(Mandatory)][ValidateRange(1, 2147483647)][int]$PrNumber,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{40}\z')][string]$BaseSha,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{40}\z')][string]$HeadSha,
    [Parameter(Mandatory)][string]$EvidenceArchive,
    [Parameter(Mandatory)][string]$AttestationArchive,
    [Parameter(Mandatory)][string]$ReviewRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

function Expand-UxReviewArchive {
    param(
        [Parameter(Mandatory)][string]$ArchivePath,
        [Parameter(Mandatory)][string[]]$Files,
        [Parameter(Mandatory)][string]$Destination
    )
    $archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $ArchivePath).Path)
    try {
        foreach ($file in $Files) {
            $entries = @($archive.Entries | Where-Object FullName -CEQ $file)
            if ($entries.Count -ne 1 -or $entries[0].Length -eq 0) {
                throw "Expected exactly one non-empty archive entry for '$file'."
            }
            # Use only trusted destination names, never archive paths or link metadata.
            $path = Join-Path $Destination $file
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entries[0], $path, $false)
        }
    } finally {
        $archive.Dispose()
    }
}

$root = (New-Item -ItemType Directory -Path $ReviewRoot).FullName
$diff = Join-Path $root 'complete-diff.txt'
# Fetch objects only. No PR tree, attributes, hooks or submodules are checked out on the reviewer.
$objects = (New-Item -ItemType Directory -Path "$root.git").FullName
try {
    git init --bare --quiet $objects
    git "--git-dir=$objects" -c credential.helper= -c 'credential.helper=!gh auth git-credential' `
        fetch --quiet --no-tags --no-recurse-submodules --no-write-fetch-head $RepositoryUrl `
        "${BaseSha}:refs/ux/base" "refs/pull/$PrNumber/head:refs/ux/head"
    $base = git "--git-dir=$objects" rev-parse --verify 'refs/ux/base^{commit}'
    $head = git "--git-dir=$objects" rev-parse --verify 'refs/ux/head^{commit}'
    if ($base -cne $BaseSha -or $head -cne $HeadSha) {
        throw 'Fetched revisions differ from the authorized base_sha or head_sha.'
    }
    $mergeBases = @(git "--git-dir=$objects" merge-base --all $BaseSha $HeadSha)
    if ($mergeBases.Count -ne 1) {
        throw 'The authorized revisions must have exactly one merge base.'
    }
    git "--git-dir=$objects" diff --no-ext-diff --no-textconv --no-color --binary --full-index `
        "--output=$diff" $mergeBases[0] $HeadSha --
    if ((Get-Item -LiteralPath $diff).Length -eq 0) {
        throw 'The clean pull request diff is empty.'
    }
    $diffHash = (Get-FileHash -LiteralPath $diff -Algorithm SHA256).Hash.ToLowerInvariant()
} finally {
    Remove-Item -LiteralPath $objects -Force -Recurse
}

foreach ($theme in @('Light', 'Dark')) {
    New-Item -ItemType Directory -Path (Join-Path $root $theme) | Out-Null
}
$captureFiles = & (Join-Path $PSScriptRoot 'ux-audit-capture-files.ps1')
Expand-UxReviewArchive -ArchivePath $EvidenceArchive -Files $captureFiles -Destination $root
Expand-UxReviewArchive -ArchivePath $AttestationArchive -Files 'target-attestation.json' -Destination $root
Write-Output $diffHash
