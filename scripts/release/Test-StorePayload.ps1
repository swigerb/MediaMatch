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
    [string]$ExpectedDisplayName = 'Media Match',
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

    if ('AppxSignature.p7x' -in $zip.Entries.FullName) {
        throw 'Expected an unsigned Store package; Microsoft signs it after certification.'
    }

    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $zip.Entries) {
        if (-not $names.Add($entry.FullName.Replace('\','/'))) { throw 'Duplicate Store payload entry.' }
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
        if ($identity.Version -notmatch '^[1-9][0-9]*\.[0-9]+\.[0-9]+\.0$') {
            throw 'Store package version must use Major.Minor.Build.0 with a non-zero major version.'
        }
    }

    if ($ExpectedVersion -and $identity.Version -cne $ExpectedVersion) {
        throw "Store package version must be $ExpectedVersion."
    }
    if ($identity.Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+\.0$') {
        throw 'Store package version must use four numeric parts with Revision 0.'
    }
    if ($properties.PublisherDisplayName -cne $ExpectedPublisherDisplayName) {
        throw "PublisherDisplayName must be '$ExpectedPublisherDisplayName'."
    }
    if ($properties.DisplayName -cne $ExpectedDisplayName) {
        throw 'The package display name does not match the reservation.'
    }
    if ($families.Count -ne 1 -or $families[0].GetAttribute('Name') -cne 'Windows.Desktop') {
        throw 'Store package must declare exactly one Windows.Desktop target family.'
    }
    if ($families[0].MinVersion -cne '10.0.26100.0' -or
        $manifest.Package.Dependencies.SelectNodes('*').Count -ne 1) {
        throw 'Expected a self-contained desktop package with the Windows 11 24H2 qualification floor.'
    }
    if ($applications.Count -ne 1 -or $applications[0].GetAttribute('Id') -cne 'App' -or
        $applications[0].GetAttribute('Executable') -cne 'MediaMatch.App.exe' -or
        $applications[0].GetAttribute('EntryPoint') -cne 'Windows.FullTrustApplication') {
        throw 'Store package must declare exactly the MediaMatch full-trust desktop entry point.'
    }
    $visualElements = $applications[0].SelectSingleNode("*[local-name()='VisualElements']")
    if (-not $visualElements -or $visualElements.GetAttribute('DisplayName') -cne $ExpectedDisplayName) {
        throw 'The Store application display name does not match the reservation.'
    }
    if ($capabilities.Count -ne 1 -or $capabilities[0].LocalName -cne 'Capability' -or
        $capabilities[0].GetAttribute('Name') -cne 'runFullTrust' -or
        $capabilities[0].NamespaceURI -cne 'http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities') {
        throw 'Store package must declare only the runFullTrust restricted capability.'
    }

    if ($properties.Logo -cne 'Assets\StoreLogo.png' -or
        $visualElements.Square150x150Logo -cne 'Assets\Square150x150Logo.png' -or
        $visualElements.Square44x44Logo -cne 'Assets\Square44x44Logo.png' -or
        $visualElements.DefaultTile.Wide310x150Logo -cne 'Assets\Wide310x150Logo.png' -or
        $visualElements.SplashScreen.Image -cne 'Assets\SplashScreen.png') {
        throw 'Unexpected Store asset references.'
    }
    foreach ($name in @(
        'Assets/StoreLogo.png',
        'Assets/Square150x150Logo.scale-200.png',
        'Assets/Square44x44Logo.scale-200.png',
        'Assets/Wide310x150Logo.scale-200.png',
        'Assets/SplashScreen.scale-200.png',
        'coreclr.dll',
        'Microsoft.ui.xaml.dll',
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

    # Check the PE machine field; a relabeled x64 apphost is not native ARM64.
    $reader = [IO.BinaryReader]::new($zip.GetEntry('MediaMatch.App.exe').Open())
    try {
        $header = $reader.ReadBytes(64)
        if ($header.Length -ne 64 -or [BitConverter]::ToUInt16($header, 0) -ne 0x5a4d) { throw 'Invalid apphost.' }
        $offset = [BitConverter]::ToInt32($header, 60)
        if ($offset -lt 64 -or $offset -gt 65536) { throw 'Invalid apphost PE offset.' }
        $null = $reader.ReadBytes($offset - 64)
        $machine = if ($Architecture -eq 'x64') { 0x8664 } else { 0xaa64 }
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne $machine) {
            throw 'Apphost machine does not match the expected native architecture.'
        }
    } finally { $reader.Dispose() }
    $dependencies = Read-EntryText 'MediaMatch.App.deps.json'
    if (($dependencies | ConvertFrom-Json -AsHashtable).runtimeTarget.name -cnotlike "*/win-$Architecture") {
        throw 'Runtime dependency target does not match package architecture.'
    }
    $binary = Read-EntryText 'MediaMatch.App.dll'
    if ($dependencies -match 'Velopack/' -or $binary -match '(?i)Velopack|MediaMatchVelopack') {
        throw 'Direct Velopack updater references were compiled into the Store assembly.'
    }

    Write-Output "Unsigned Store payload passed $Architecture validation."
}
finally {
    $zip.Dispose()
}
