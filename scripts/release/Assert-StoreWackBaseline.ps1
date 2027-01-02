[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Summary,
    [Parameter(Mandatory)][string]$Baseline,
    [string]$MarkdownPath
)

# Compares one WACK report summary, as written by Test-StoreWackReport.ps1, with the results that
# store-wack-baseline.json accepts. Prints a Markdown list and fails when WACK reports anything else.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

foreach ($path in @($Summary, $Baseline)) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "File not found: $path"
    }
}
$report = Get-Content -LiteralPath $Summary -Raw | ConvertFrom-Json
$accepted = Get-Content -LiteralPath $Baseline -Raw | ConvertFrom-Json
if ("$($report.PartialRun)" -ine 'FALSE') {
    throw 'The WACK report is from a partial run. Run WACK again.'
}

$lines = [Collections.Generic.List[string]]::new()
$new = [Collections.Generic.List[string]]::new()
$seen = [Collections.Generic.HashSet[string]]::new()
$lines.Add("WACK $($report.ReportVersion) on $($report.OperatingSystem) $($report.OperatingSystemVersion): overall result $($report.OverallResult), $(@($report.Checks).Count) tests.")
$lines.Add('')

foreach ($finding in @($report.Findings)) {
    if ($finding.Kind -ceq 'OverallResult') {
        if (@($accepted.AllowedOverallResults) -ccontains $finding.Result) {
            $lines.Add("- Known: overall result $($finding.Result)")
        }
        else {
            $new.Add("overall result $($finding.Result)")
            $lines.Add("- **New:** overall result $($finding.Result)")
        }
        continue
    }

    $check = @($report.Checks | Where-Object { $_.Index -ceq $finding.Index })
    $optional = if ($check.Count -eq 1) { "$($check[0].Optional)" } else { '' }
    $label = "[$($finding.Result)] $($finding.Index) $($finding.Name) (optional: $(if ($optional) { $optional } else { 'not stated' }))"
    $match = @($accepted.Findings | Where-Object {
            $_.Index -ceq $finding.Index -and $_.Name -ceq $finding.Name -and
            $_.Result -ceq $finding.Result -and $_.Optional -ceq $optional
        })
    if ($match.Count -eq 1) {
        [void]$seen.Add($finding.Index)
        $lines.Add("- Known: $label")
        continue
    }

    $new.Add($label)
    $lines.Add("- **New:** $label")
    foreach ($message in @($finding.Messages) | Select-Object -First 8) {
        $text = ("$message" -replace '\s+', ' ').Trim()
        if ($text.Length -gt 300) {
            $text = $text.Substring(0, 300) + '...'
        }
        $lines.Add("  - $text")
    }
}

foreach ($entry in @($accepted.Findings)) {
    if (-not $seen.Contains($entry.Index)) {
        $lines.Add("- Not reported this time: $($entry.Index) $($entry.Name). If it stays away, remove it from store-wack-baseline.json.")
    }
}
$lines.Add('')
if ($new.Count -eq 0) {
    $lines.Add('Result: only known findings. This package can be submitted.')
}
else {
    $lines.Add("Result: $($new.Count) new finding(s). Do not submit this package. Fix the cause, or, if Microsoft documents it as acceptable, add it to store-wack-baseline.json with the reason in the same pull request.")
}

if ($MarkdownPath) {
    $lines | Set-Content -LiteralPath $MarkdownPath -Encoding utf8
}
$lines

if ($new.Count -ne 0) {
    throw "WACK reported results that the baseline does not accept: $($new -join '; ')"
}
