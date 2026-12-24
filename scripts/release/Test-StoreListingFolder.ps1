[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Folder,
    [string[]]$Language
)

# Validates a Partner Center "Import folder" listing package before it is shipped: one UTF-8 CSV
# that keeps the exported Field/ID/Type columns, image paths that begin with the root folder name,
# and PNG assets that meet the published Store size limits.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path -LiteralPath $Folder).Path.TrimEnd('\', '/')
$rootName = Split-Path -Leaf $root
$relPathType = 'Relative path (or URL to file in Partner Center)'

$files = @(Get-ChildItem -LiteralPath $root -Recurse -File)
$csvFiles = @($files | Where-Object { $_.Extension -ceq '.csv' })
if ($csvFiles.Count -ne 1 -or $csvFiles[0].DirectoryName -ine $root) {
    throw "The listing folder must contain exactly one .csv file, in its root (found $($csvFiles.Count))."
}
$unexpected = @($files | Where-Object { $_.Extension -cne '.csv' -and $_.Extension -cne '.png' })
if ($unexpected.Count -gt 0) {
    throw "Only the CSV and PNG assets may be in the import folder: $($unexpected[0].FullName)"
}

$rawBytes = [IO.File]::ReadAllBytes($csvFiles[0].FullName)
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$text = $utf8.GetString($rawBytes).TrimStart([char]0xFEFF)
if ($text -match '(?i)[a-z]:\\users\\|\\appdata\\|api[_-]?key\s*[:=]') {
    throw 'The listing CSV contains a personal path or credential-like text.'
}

$rows = @($text | ConvertFrom-Csv)
if ($rows.Count -eq 0) { throw 'The listing CSV has no rows.' }
$languages = if ($Language) {
    $Language
} elseif ($rootName -in 'MediaMatch-1.0.0-store-listing', 'MediaMatch-1.1.0-store-listing') {
    'en-us'
} else {
    'en-us', 'de-de', 'es-es', 'fr-fr', 'ja-jp'
}
$expectedHeader = @('Field', 'ID', 'Type (Type)', 'default') + @($languages)
$actualHeader = @($rows[0].PSObject.Properties.Name)
if (($actualHeader -join '|') -cne ($expectedHeader -join '|')) {
    throw "Unexpected CSV header: $($actualHeader -join ',')"
}

function Get-FieldContract([string]$Field) {
    $fixed = @{
        Description = @(2, 'Text', 10000); ReleaseNotes = @(3, 'Text', 1500); Title = @(4, 'Text', 255)
        ShortTitle = @(5, 'Text', 50); SortTitle = @(6, 'Text', 255); VoiceTitle = @(7, 'Text', 255)
        ShortDescription = @(8, 'Text', 1000); DevStudio = @(9, 'Text', 255)
        CopyrightTrademarkInformation = @(12, 'Text', 200); AdditionalLicenseTerms = @(13, 'Text', 10000)
        StoreLogo300x300 = @(602, $relPathType, 0)
    }
    if ($fixed.ContainsKey($Field)) { return $fixed[$Field] }
    $series = @(
        @{ Prefix = 'DesktopScreenshotCaption'; Base = 150; Max = 30; Type = 'Text'; Limit = 200 }
        @{ Prefix = 'DesktopScreenshot'; Base = 100; Max = 30; Type = $relPathType; Limit = 0 }
        @{ Prefix = 'Feature'; Base = 700; Max = 20; Type = 'Text'; Limit = 200 }
        @{ Prefix = 'MinimumHardwareReq'; Base = 800; Max = 11; Type = 'Text'; Limit = 200 }
        @{ Prefix = 'RecommendedHardwareReq'; Base = 850; Max = 11; Type = 'Text'; Limit = 200 }
        @{ Prefix = 'SearchTerm'; Base = 900; Max = 7; Type = 'Text'; Limit = 30 }
    )
    foreach ($entry in $series) {
        if ($Field -cmatch "^$($entry.Prefix)([1-9][0-9]*)$" -and [int]$Matches[1] -le $entry.Max) {
            return @(($entry.Base + [int]$Matches[1] - 1), $entry.Type, $entry.Limit)
        }
    }
    return $null
}

function Get-PngSize([string]$Path) {
    $bytes = [byte[]]::new(24)
    $stream = [IO.File]::OpenRead($Path)
    try { $read = $stream.Read($bytes, 0, 24) } finally { $stream.Dispose() }
    if ($read -lt 24 -or [BitConverter]::ToString($bytes, 0, 8) -cne '89-50-4E-47-0D-0A-1A-0A') {
        throw "Not a PNG file: $Path"
    }
    $width = [int]$bytes[16] * 16777216 + [int]$bytes[17] * 65536 + [int]$bytes[18] * 256 + [int]$bytes[19]
    $height = [int]$bytes[20] * 16777216 + [int]$bytes[21] * 65536 + [int]$bytes[22] * 256 + [int]$bytes[23]
    return @($width, $height)
}

$referenced = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
function Test-LanguageColumn([string]$Locale) {
    $values = @{}
    foreach ($row in $rows) {
        $contract = Get-FieldContract $row.Field
        if ($null -eq $contract) { throw "Field '$($row.Field)' is not part of the supported listing contract." }
        if ([string]$row.ID -cne [string]$contract[0] -or $row.'Type (Type)' -cne $contract[1]) {
            throw "Field '$($row.Field)' must keep exported ID $($contract[0]) and Type '$($contract[1])'."
        }
        $value = [string]$row.$Locale
        if ('en-us' -in $languages -and -not [string]::IsNullOrWhiteSpace($row.'en-us') -and [string]::IsNullOrWhiteSpace($value)) {
            throw "Missing $Locale translation for $($row.Field)."
        }
        if ($values.ContainsKey($row.Field)) { throw "Duplicate field '$($row.Field)'." }
        $values[$row.Field] = $value
        if ($contract[1] -ceq 'Text') {
            if ($value.Length -gt $contract[2]) { throw "Field '$($row.Field)' exceeds $($contract[2]) characters." }
            if ($row.Field -ceq 'Description' -and $value -match '(?i)<[a-z/][^>]*>|https?://') {
                throw 'The Store description must be plain text without HTML or URLs.'
            }
            continue
        }
        if ([string]::IsNullOrEmpty($value)) { continue }
        if ($value -cnotmatch "^$([regex]::Escape($rootName))/[^\\:*?`"<>|]+$" -or $value.Contains('..')) {
            throw "Field '$($row.Field)' must be a relative path that begins with '$rootName/'."
        }
        $asset = Join-Path $root ($value.Substring($rootName.Length + 1).Replace('/', [string][IO.Path]::DirectorySeparatorChar))
        if (-not (Test-Path -LiteralPath $asset -PathType Leaf)) { throw "Missing asset for $($row.Field): $value" }
        $assetItem = Get-Item -LiteralPath $asset
        if ($assetItem.Length -gt 50MB) { throw "$value is larger than 50 MB." }
        $size = Get-PngSize $assetItem.FullName
        if ($row.Field -ceq 'StoreLogo300x300') {
            if ($size[0] -ne 300 -or $size[1] -ne 300) { throw "$value must be 300x300 pixels." }
        }
        elseif ($size[0] -lt 1366 -or $size[1] -lt 768 -or $size[0] -gt 3840 -or $size[1] -gt 2160) {
            throw "$value is $($size[0])x$($size[1]); desktop screenshots must be 1366x768 to 3840x2160."
        }
        [void]$referenced.Add($assetItem.FullName)
    }

    foreach ($required in 'Description', 'Title') {
        if (-not $values.ContainsKey($required) -or [string]::IsNullOrWhiteSpace($values[$required])) {
            throw "The $Locale listing requires $required."
        }
    }
    $screenshots = @($values.Keys | Where-Object { $_ -cmatch '^DesktopScreenshot[0-9]+$' -and $values[$_] })
    if ($screenshots.Count -lt 1) { throw 'At least one desktop screenshot is required.' }
    if ($screenshots.Count -gt 10) { throw "Partner Center accepts at most 10 desktop screenshots (found $($screenshots.Count))." }
    foreach ($shot in $screenshots) {
        $caption = $shot -replace '^DesktopScreenshot', 'DesktopScreenshotCaption'
        if (-not $values.ContainsKey($caption) -or [string]::IsNullOrWhiteSpace($values[$caption])) {
            throw "$shot requires a caption in $caption."
        }
    }
    Write-Output "Store listing folder '$rootName' ($Locale) is valid: $($screenshots.Count) screenshot(s), $($rows.Count) field row(s)."
}

foreach ($locale in $languages) { Test-LanguageColumn $locale }
$orphans = @($files | Where-Object { $_.Extension -ceq '.png' -and -not $referenced.Contains($_.FullName) })
if ($orphans.Count -gt 0) { throw "PNG is not referenced by the CSV: $($orphans[0].FullName)" }
