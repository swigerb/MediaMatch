[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Package,

    [Parameter(Mandatory)]
    [ValidateSet('x64', 'arm64')]
    [string]$Architecture,

    [switch]$AllowUnreservedIdentity,

    [string]$ExpectedPackageName,
    [string]$ExpectedPublisher,
    [string]$ExpectedVersion,
    [string]$ExpectedPublisherDisplayName = 'MightyB'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression.FileSystem
$packagePath = (Resolve-Path -LiteralPath $Package).Path
$zip = [System.IO.Compression.ZipFile]::OpenRead($packagePath)
try {
    function Read-EntryText {
        param([Parameter(Mandatory)][string]$Name)

        $entry = $zip.GetEntry($Name)
        if (-not $entry -or $entry.Length -eq 0) {
            throw "Missing or empty Store payload entry: $Name"
        }

        $reader = [System.IO.StreamReader]::new($entry.Open())
        try {
            return $reader.ReadToEnd()
        }
        finally {
            $reader.Dispose()
        }
    }

    if ($zip.GetEntry('AppxSignature.p7x')) {
        throw 'Expected an unsigned Store package; Microsoft signs it after certification.'
    }

    foreach ($entry in $zip.Entries) {
        if ($entry.FullName -match '(?i)(^|[/\\])(?:Velopack\.dll|Update\.exe|sq\.version)$|\.nupkg$') {
            throw "Direct updater content found in Store payload: $($entry.FullName)"
        }
    }

    [xml]$manifest = (Read-EntryText 'AppxManifest.xml').TrimStart([char]0xFEFF)
    $identity = $manifest.Package.Identity
    $properties = $manifest.Package.Properties
    $applications = @($manifest.SelectNodes(
        "/*[local-name()='Package']/*[local-name()='Applications']/*[local-name()='Application']"))
    $capabilities = @($manifest.SelectNodes(
        "/*[local-name()='Package']/*[local-name()='Capabilities']/*"))
    $families = @($manifest.SelectNodes(
        "/*[local-name()='Package']/*[local-name()='Dependencies']/*[local-name()='TargetDeviceFamily']"))

    if ($identity.ProcessorArchitecture -ne $Architecture) {
        throw "Store manifest architecture mismatch: expected $Architecture, found $($identity.ProcessorArchitecture)."
    }
    if ($identity.Name -eq 'MightyB.PodWin') {
        throw 'PodWin product identity cannot be reused for MediaMatch.'
    }
    if ($AllowUnreservedIdentity) {
        if ($identity.Name -cne 'MediaMatch.StoreIdentityPending' -or
            $identity.Publisher -cne 'CN=AppPublisher') {
            throw 'Local validation expects the explicit unreserved MediaMatch placeholder identity.'
        }
    }
    else {
        if ([string]::IsNullOrWhiteSpace($ExpectedPackageName) -or
            [string]::IsNullOrWhiteSpace($ExpectedPublisher)) {
            throw 'Reserved identity validation requires ExpectedPackageName and ExpectedPublisher.'
        }
        if ($identity.Name -eq 'MediaMatch.StoreIdentityPending') {
            throw 'Reserved identity validation cannot use the placeholder package name.'
        }
        if ($identity.Publisher -cnotmatch '\ACN=[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z') {
            throw 'Reserved identity validation requires a Partner Center Publisher of the form CN=<GUID>.'
        }
        if ($identity.Name -cne $ExpectedPackageName -or
            $identity.Publisher -cne $ExpectedPublisher) {
            throw 'Store package identity does not match the supplied Partner Center reservation.'
        }
        if (-not [string]::IsNullOrWhiteSpace($ExpectedVersion) -and
            $identity.Version -cne $ExpectedVersion) {
            throw "Store package version must be $ExpectedVersion."
        }
        if ($identity.Version -notmatch '^[1-9][0-9]*\.[0-9]+\.[0-9]+\.0$') {
            throw 'Store package version must use Major.Minor.Build.0 with a non-zero major version.'
        }
    }

    if ($identity.Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+\.0$') {
        throw 'Store package version must use four numeric parts with Revision 0.'
    }
    if ($properties.PublisherDisplayName -cne $ExpectedPublisherDisplayName) {
        throw "PublisherDisplayName must be '$ExpectedPublisherDisplayName'."
    }
    if ($properties.DisplayName -cne 'Media Match') {
        throw 'The package display name must be Media Match.'
    }
    if ($families.Count -ne 1 -or $families[0].GetAttribute('Name') -cne 'Windows.Desktop') {
        throw 'Store package must declare exactly one Windows.Desktop target family.'
    }
    if ($applications.Count -ne 1 -or $applications[0].GetAttribute('Id') -cne 'App') {
        throw 'Store package must declare exactly one Application with Id App.'
    }
    $visualElements = $applications[0].SelectSingleNode("*[local-name()='VisualElements']")
    if (-not $visualElements -or $visualElements.GetAttribute('DisplayName') -cne 'Media Match') {
        throw 'The Store application display name must be Media Match.'
    }
    if ($capabilities.Count -ne 1 -or $capabilities[0].LocalName -cne 'Capability' -or
        $capabilities[0].GetAttribute('Name') -cne 'runFullTrust') {
        throw 'Store package must declare only the runFullTrust restricted capability.'
    }

    foreach ($name in @(
        'resources.pri',
        'MediaMatch.App.exe',
        'MediaMatch.App.dll',
        'MediaMatch.App.deps.json',
        'MediaMatch.App.runtimeconfig.json',
        'LICENSE.txt',
        'THIRD_PARTY_NOTICES.md'
    )) {
        if (-not $zip.GetEntry($name) -or $zip.GetEntry($name).Length -eq 0) {
            throw "Store payload is missing required entry: $name"
        }
    }

    $binary = Read-EntryText 'MediaMatch.App.dll'
    if ($binary -match '(?i)Velopack|MediaMatchVelopack') {
        throw 'Direct Velopack updater references were compiled into the Store assembly.'
    }

    Write-Output "Unsigned Store payload passed $Architecture validation: $packagePath"
}
finally {
    $zip.Dispose()
}
