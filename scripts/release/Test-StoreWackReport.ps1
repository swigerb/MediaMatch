[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Report,
    [Parameter(Mandatory)][ValidateSet('x64', 'arm64')][string]$ExpectedArchitecture,
    [Parameter(Mandatory)][string]$ExpectedPackageName,
    [Parameter(Mandatory)][string]$ExpectedDisplayName,
    [Parameter(Mandatory)][string]$ExpectedPublisher,
    [Parameter(Mandatory)][string]$ExpectedPublisherDisplayName,
    [Parameter(Mandatory)][string]$ExpectedPackageFullName,
    [Parameter(Mandatory)][string]$ExpectedVersion,
    [Parameter(Mandatory)][string]$ExpectedSha256,
    [string]$EvidenceChecksJson,
    [string]$EvidenceFindingsJson,
    [switch]$CreateEvidenceFromReport
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($ExpectedSha256 -notmatch '\A[0-9a-fA-F]{64}\z') {
    throw 'ExpectedSha256 must be a SHA-256 digest.'
}
if (-not (Test-Path -LiteralPath $Report -PathType Leaf)) {
    throw "WACK XML report is missing: $Report"
}
$reportPath = (Resolve-Path -LiteralPath $Report).Path
$reportHash = (Get-FileHash -LiteralPath $reportPath -Algorithm SHA256).Hash
if ($reportHash -ine $ExpectedSha256) {
    throw 'WACK report hash does not match the evidence manifest.'
}

$settings = [System.Xml.XmlReaderSettings]::new()
$settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
$settings.XmlResolver = $null
$settings.MaxCharactersInDocument = 50MB
$reader = [System.Xml.XmlReader]::Create($reportPath, $settings)
try {
    $document = [System.Xml.XmlDocument]::new()
    $document.XmlResolver = $null
    $document.Load($reader)
}
catch {
    throw "WACK report is not valid XML: $reportPath"
}
finally {
    $reader.Dispose()
}

function Get-RequiredAttribute {
    param(
        [Parameter(Mandatory)][System.Xml.XmlNode]$Node,
        [Parameter(Mandatory)][string]$Name
    )

    $value = $Node.GetAttribute($Name)
    if ([string]::IsNullOrWhiteSpace($value)) {
        throw "WACK report attribute '$Name' is missing."
    }
    return $value.Trim()
}

function ConvertTo-CanonicalWackResult {
    param([Parameter(Mandatory)][string]$Result)

    switch ($Result.Trim().ToUpperInvariant()) {
        { $_ -in @('PASS', 'PASSED') } { return 'PASS' }
        { $_ -in @('FAIL', 'FAILED') } { return 'FAIL' }
        default { return $Result.Trim().ToUpperInvariant() }
    }
}

$reports = @($document.SelectNodes("//*[local-name()='REPORT']"))
if ($reports.Count -ne 1) {
    throw "Expected one WACK REPORT element, found $($reports.Count)."
}
$metadata = $reports[0]
$overallResult = ConvertTo-CanonicalWackResult (Get-RequiredAttribute -Node $metadata -Name 'OVERALL_RESULT')
$reportVersion = Get-RequiredAttribute -Node $metadata -Name 'VERSION'
$toolsetArchitecture = Get-RequiredAttribute -Node $metadata -Name 'TOOLSET_ARCHITECTURE'
$operatingSystem = Get-RequiredAttribute -Node $metadata -Name 'OS'
$operatingSystemVersion = Get-RequiredAttribute -Node $metadata -Name 'OSVERSION'
$partialRun = Get-RequiredAttribute -Node $metadata -Name 'PARTIAL_RUN'
$reportGenerated = $metadata.GetAttribute('ReportGenerationTime')
if ($partialRun -ine 'FALSE') {
    throw "WACK report is partial or has an invalid PARTIAL_RUN value ('$partialRun')."
}

$rootPackageName = $metadata.GetAttribute('APP_NAME')
$rootPackageVersion = $metadata.GetAttribute('APP_VERSION')
if (($rootPackageName.Length -eq 0) -ne ($rootPackageVersion.Length -eq 0)) {
    throw 'WACK report must provide both APP_NAME and APP_VERSION, or neither.'
}
if ($rootPackageName.Length -gt 0 -and
    ($rootPackageName -cne $ExpectedPackageName -or $rootPackageVersion -cne $ExpectedVersion)) {
    throw 'WACK report APP_NAME/APP_VERSION do not match the expected package identity.'
}

$matchingManifests = @()
$programs = @($document.SelectNodes(
    "//*[local-name()='Installed_Programs']/*[local-name()='Program'][@Source='AppxPackage']"))
foreach ($program in $programs) {
    foreach ($manifest in @($program.SelectNodes(".//*[local-name()='PackageManifest']"))) {
        if ($manifest.GetAttribute('PackageFullName') -ieq $ExpectedPackageFullName) {
            $matchingManifests += $manifest
        }
    }
}
if ($matchingManifests.Count -ne 1) {
    throw "WACK report must contain exactly one AppxPackage manifest for '$ExpectedPackageFullName'."
}

$packageManifest = $matchingManifests[0]
$manifestContext = $packageManifest
if ($packageManifest.ParentNode.LocalName -ceq 'PackageManifestIndicator') {
    $manifestContext = $packageManifest.ParentNode
}
$identities = @($manifestContext.SelectNodes(".//*[local-name()='Identity']"))
$properties = @($manifestContext.SelectNodes(".//*[local-name()='Properties']"))
if ($identities.Count -ne 1 -or $properties.Count -ne 1) {
    throw 'WACK report package manifest must contain exactly one Identity and Properties element.'
}
$packageIdentity = $identities[0]
$displayNode = $properties[0].SelectSingleNode("./*[local-name()='DisplayName']")
$publisherDisplayNode = $properties[0].SelectSingleNode("./*[local-name()='PublisherDisplayName']")
if ($packageIdentity.GetAttribute('Name') -cne $ExpectedPackageName -or
    $packageIdentity.GetAttribute('Version') -cne $ExpectedVersion -or
    $packageIdentity.GetAttribute('Publisher') -cne $ExpectedPublisher -or
    $packageIdentity.GetAttribute('ProcessorArchitecture') -ine $ExpectedArchitecture -or
    -not $displayNode -or $displayNode.InnerText -cne $ExpectedDisplayName -or
    -not $publisherDisplayNode -or $publisherDisplayNode.InnerText -cne $ExpectedPublisherDisplayName) {
    throw 'WACK report package manifest identity or display names do not match the expected package.'
}

$tests = @($document.SelectNodes("//*[local-name()='TEST']"))
if ($tests.Count -eq 0) {
    throw 'WACK report contains no TEST results.'
}
$checks = @()
$findings = @()
$seenIndexes = @{}
foreach ($test in $tests) {
    $index = Get-RequiredAttribute -Node $test -Name 'INDEX'
    $name = Get-RequiredAttribute -Node $test -Name 'NAME'
    $description = Get-RequiredAttribute -Node $test -Name 'DESCRIPTION'
    $executionTime = Get-RequiredAttribute -Node $test -Name 'EXECUTIONTIME'
    $optional = $test.GetAttribute('OPTIONAL').Trim().ToUpperInvariant()
    if ($optional -and $optional -notin @('TRUE', 'FALSE')) {
        throw "WACK test '$index' has an invalid OPTIONAL attribute."
    }
    $resultNodes = @($test.SelectNodes("./*[local-name()='RESULT']"))
    if ($resultNodes.Count -ne 1) {
        throw "WACK test '$index' must contain exactly one RESULT element."
    }
    $result = ConvertTo-CanonicalWackResult $resultNodes[0].InnerText
    if ($seenIndexes.ContainsKey($index)) {
        throw "WACK report contains duplicate test index '$index'."
    }
    $seenIndexes[$index] = $true
    $messages = @($test.SelectNodes("./*[local-name()='MESSAGES']/*[local-name()='MESSAGE']") |
        ForEach-Object { $_.GetAttribute('TEXT') })

    $checks += [pscustomobject][ordered]@{
        Index = $index
        Name = $name
        Description = $description
        Optional = $optional
        Result = $result
        ExecutionTime = $executionTime
        Messages = $messages
    }
    if ($result -cne 'PASS') {
        $findings += [pscustomobject][ordered]@{
            Kind = 'TestResult'
            Index = $index
            Name = $name
            Description = $description
            Result = $result
            Messages = $messages
        }
    }
}
if ($overallResult -cne 'PASS') {
    $findings += [pscustomobject][ordered]@{
        Kind = 'OverallResult'
        Index = ''
        Name = ''
        Description = 'WACK overall result'
        Result = $overallResult
        Messages = @()
    }
}

function ConvertTo-CanonicalChecks {
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Items)

    $rows = @($Items | ForEach-Object {
        foreach ($field in @('Index', 'Name', 'Description', 'Optional', 'Result', 'ExecutionTime', 'Messages')) {
            if ($null -eq $_.$field) {
                throw "WACK check evidence is missing '$field'."
            }
        }
        $messages = @($_.Messages) -join [char]0x1e
        "{0}`t{1}`t{2}`t{3}`t{4}`t{5}`t{6}" -f `
            $_.Index, $_.Name, $_.Description, $_.Optional, $_.Result, $_.ExecutionTime, $messages
    })
    return ,$rows
}

function ConvertTo-CanonicalFindings {
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Items)

    $rows = @($Items | ForEach-Object {
        foreach ($field in @('Kind', 'Index', 'Name', 'Description', 'Result', 'Messages')) {
            if ($null -eq $_.$field) {
                throw "WACK finding evidence is missing '$field'."
            }
        }
        $messages = @($_.Messages) -join [char]0x1e
        "{0}`t{1}`t{2}`t{3}`t{4}`t{5}" -f `
            $_.Kind, $_.Index, $_.Name, $_.Description, $_.Result, $messages
    })
    return ,$rows
}

if (-not $CreateEvidenceFromReport) {
    try {
        if ([string]::IsNullOrWhiteSpace($EvidenceChecksJson) -or
            [string]::IsNullOrWhiteSpace($EvidenceFindingsJson) -or
            $EvidenceChecksJson.TrimStart() -notmatch '\A\[' -or
            $EvidenceFindingsJson.TrimStart() -notmatch '\A\[') {
            throw 'Evidence arrays are missing.'
        }
        $evidenceChecks = @(ConvertFrom-Json -InputObject $EvidenceChecksJson -ErrorAction Stop)
        $evidenceFindings = @(ConvertFrom-Json -InputObject $EvidenceFindingsJson -ErrorAction Stop)
    }
    catch {
        throw 'WACK check and findings evidence must be valid JSON arrays.'
    }

    $actualCheckRows = ConvertTo-CanonicalChecks -Items $checks
    $evidenceCheckRows = ConvertTo-CanonicalChecks -Items $evidenceChecks
    if (($actualCheckRows -join "`n") -cne ($evidenceCheckRows -join "`n")) {
        throw 'WACK check evidence does not exactly match the checks in the XML report.'
    }
    $actualFindingRows = ConvertTo-CanonicalFindings -Items $findings
    $evidenceFindingRows = ConvertTo-CanonicalFindings -Items $evidenceFindings
    if (($actualFindingRows -join "`n") -cne ($evidenceFindingRows -join "`n")) {
        throw 'WACK finding evidence does not exactly match findings in the XML report.'
    }
}

[pscustomobject][ordered]@{
    ReportSha256 = $reportHash
    OverallResult = $overallResult
    ReportVersion = $reportVersion
    ToolsetArchitecture = $toolsetArchitecture
    PartialRun = $partialRun
    PackageName = $packageIdentity.GetAttribute('Name')
    PackageVersion = $packageIdentity.GetAttribute('Version')
    DisplayName = $displayNode.InnerText
    PublisherDisplayName = $publisherDisplayNode.InnerText
    PackageFullName = $ExpectedPackageFullName
    PackageArchitecture = $packageIdentity.GetAttribute('ProcessorArchitecture')
    OperatingSystem = $operatingSystem
    OperatingSystemVersion = $operatingSystemVersion
    ReportGenerated = $reportGenerated
    Checks = $checks
    Findings = $findings
    Passing = ($partialRun -ieq 'FALSE' -and $overallResult -ceq 'PASS' -and $findings.Count -eq 0)
} | ConvertTo-Json -Depth 10 -Compress
