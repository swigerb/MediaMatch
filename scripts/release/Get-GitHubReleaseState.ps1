[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$Repository,
    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$Tag,
    [string]$GhPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($GhPath)) {
    $command = Get-Command gh -CommandType Application -ErrorAction Stop |
        Select-Object -First 1
    $GhPath = $command.Source
}
if (-not (Test-Path -LiteralPath $GhPath -PathType Leaf)) {
    throw "GitHub CLI not found: $GhPath"
}

$errorPath = Join-Path ([System.IO.Path]::GetTempPath()) (
    'mediamatch-gh-releases-' + [guid]::NewGuid().ToString('N') + '.txt')
$previousNativePreference = $PSNativeCommandUseErrorActionPreference
try {
    $PSNativeCommandUseErrorActionPreference = $false
    $response = & $GhPath api --paginate --slurp `
        "repos/$Repository/releases?per_page=100" 2> $errorPath
    $exitCode = $LASTEXITCODE
} finally {
    $PSNativeCommandUseErrorActionPreference = $previousNativePreference
}
if ($exitCode -ne 0) {
    $detail = if (Test-Path -LiteralPath $errorPath) {
        $content = Get-Content -LiteralPath $errorPath -Raw -ErrorAction SilentlyContinue
        if ($null -eq $content) { '' } else { $content.Trim() }
    }
    Remove-Item -LiteralPath $errorPath -Force -ErrorAction SilentlyContinue
    throw "GitHub release listing failed with exit code $exitCode$(
        if ($detail) { ": $detail" })"
}

$stderr = if (Test-Path -LiteralPath $errorPath) {
    $content = Get-Content -LiteralPath $errorPath -Raw -ErrorAction SilentlyContinue
    if ($null -eq $content) { '' } else { $content.Trim() }
}
Remove-Item -LiteralPath $errorPath -Force -ErrorAction SilentlyContinue
if (-not [string]::IsNullOrWhiteSpace($stderr)) {
    throw "GitHub release listing wrote unexpected stderr: $stderr"
}
try {
    $pages = ($response -join [Environment]::NewLine) | ConvertFrom-Json -ErrorAction Stop
} catch {
    throw "GitHub release listing returned invalid JSON: $($_.Exception.Message)"
}

$matching = @(
    foreach ($page in @($pages)) {
        foreach ($release in @($page)) {
            if ($release.tag_name -ceq $Tag) {
                $release
            }
        }
    }
)
if ($matching.Count -gt 1) {
    throw "Duplicate GitHub releases exist for exact tag '$Tag'."
}
if ($matching.Count -eq 0) {
    return [pscustomobject]@{
        state = 'absent'
        release = $null
    }
}

$release = $matching[0]
return [pscustomobject]@{
    state = if ($release.draft) { 'draft' } else { 'published' }
    release = $release
}
