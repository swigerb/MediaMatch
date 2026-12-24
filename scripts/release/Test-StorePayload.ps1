[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Package,

    [Parameter(Mandatory)]
    [ValidateSet('x64', 'arm64')]
    [string]$Architecture,

    [switch]$AllowUnreservedIdentity,
    [switch]$VerifyNotices,
    [switch]$VerifyResources,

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
    $dependencies = @($manifest.SelectNodes(
        "/*[local-name()='Package']/*[local-name()='Dependencies']/*"))

    if ($identity.ProcessorArchitecture -ne $Architecture) {
        throw "Store manifest architecture mismatch: expected $Architecture, found $($identity.ProcessorArchitecture)."
    }
    if ($identity.Name -match '(?i)podwin') {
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
    if ($properties.DisplayName -cne $ExpectedDisplayName) {
        throw "The package display name must be '$ExpectedDisplayName'."
    }
    if ($families.Count -ne 1 -or
        $families[0].GetAttribute('Name') -cne 'Windows.Desktop') {
        throw 'Store package must declare exactly one Windows.Desktop target family.'
    }
    $frameworks = @($dependencies | Where-Object LocalName -eq 'PackageDependency')
    if ($dependencies.Count -ne 2 -or $frameworks.Count -ne 1 -or
        $frameworks[0].NamespaceURI -cne $manifest.DocumentElement.NamespaceURI -or
        $frameworks[0].GetAttribute('Name') -cne 'Microsoft.WindowsAppRuntime.2' -or
        $frameworks[0].GetAttribute('MinVersion') -cne '2.7.2.0' -or
        $frameworks[0].GetAttribute('Publisher') -cne 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US') {
        throw 'Store package must depend only on the pinned Microsoft Windows App Runtime framework.'
    }
    foreach ($entry in $zip.Entries) {
        if ($entry.Name -in @('Microsoft.UI.winmd', 'Microsoft.UI.Xaml.winmd', 'Microsoft.Windows.Internal.AI.Generative.winmd',
            'Microsoft.WindowsAppRuntime.dll', 'RestartAgent.exe') -or $entry.Name -like '*.msix') {
            throw "App-local Windows App Runtime content found in Store payload: $($entry.FullName)"
        }
    }
    if ($families[0].GetAttribute('MinVersion') -cne '10.0.22000.0') {
        throw 'Store package must target Windows 11 build 22000 or newer.'
    }
    if ($applications.Count -ne 1 -or $applications[0].GetAttribute('Id') -cne 'App') {
        throw 'Store package must declare exactly one Application with Id App.'
    }
    if ($applications[0].GetAttribute('Executable') -cne 'MediaMatch.App.exe' -or
        $applications[0].GetAttribute('EntryPoint') -cne 'Windows.FullTrustApplication') {
        throw 'Store application entry point must be the full-trust MediaMatch.App.exe.'
    }
    $visualElements = $applications[0].SelectSingleNode("*[local-name()='VisualElements']")
    if (-not $visualElements -or $visualElements.GetAttribute('DisplayName') -cne $ExpectedDisplayName) {
        throw "The Store application display name must be '$ExpectedDisplayName'."
    }
    if ($capabilities.Count -ne 1 -or $capabilities[0].LocalName -cne 'Capability' -or
        $capabilities[0].GetAttribute('Name') -cne 'runFullTrust') {
        throw 'Store package must declare only the runFullTrust restricted capability.'
    }

    $namespaces = [Xml.XmlNamespaceManager]::new($manifest.NameTable)
    $namespaces.AddNamespace('p', $manifest.DocumentElement.NamespaceURI)
    $namespaces.AddNamespace('com', 'http://schemas.microsoft.com/appx/manifest/com/windows10')
    $namespaces.AddNamespace('d4', 'http://schemas.microsoft.com/appx/manifest/desktop/windows10/4')
    $namespaces.AddNamespace('d5', 'http://schemas.microsoft.com/appx/manifest/desktop/windows10/5')
    $commandId = '37d90f5c-1d56-499f-bd26-a0fc155d986a'
    $commandDll = 'MediaMatch.ExplorerCommand.dll'
    $server = $applications[0].SelectNodes(
        "p:Extensions/com:Extension[@Category='windows.comServer']/com:ComServer/com:SurrogateServer/com:Class", $namespaces)
    if ($server.Count -ne 1 -or $server[0].GetAttribute('Id') -ne $commandId -or
        $server[0].GetAttribute('Path') -cne $commandDll -or $server[0].GetAttribute('ThreadingModel') -cne 'STA') {
        throw "Store package must register the Explorer COM surrogate for $commandDll."
    }
    $menus = "p:Extensions/d4:Extension[@Category='windows.fileExplorerContextMenus']/d4:FileExplorerContextMenus"
    foreach ($itemType in @('*', 'Directory')) {
        $verbs = $applications[0].SelectNodes("$menus/d5:ItemType[@Type='$itemType']/d5:Verb", $namespaces)
        if ($verbs.Count -ne 1 -or $verbs[0].GetAttribute('Clsid') -ne $commandId) {
            throw "Store Explorer verb for '$itemType' must reference the registered COM class."
        }
    }

    foreach ($name in @(
        'resources.pri',
        'MediaMatch.App.exe',
        'MediaMatch.App.dll',
        $commandDll,
        'Assets/AppIcon.ico',
        'MediaMatch.App.deps.json',
        'MediaMatch.App.runtimeconfig.json',
        'Assets/StoreLogo.png',
        'Assets/Square150x150Logo.scale-200.png',
        'Assets/Square44x44Logo.scale-200.png',
        'Assets/Wide310x150Logo.scale-200.png',
        'Assets/SplashScreen.scale-200.png',
        'LICENSE.txt',
        'THIRD_PARTY_NOTICES.md'
    )) {
        if (-not $zip.GetEntry($name) -or $zip.GetEntry($name).Length -eq 0) {
            throw "Store payload is missing required entry: $name"
        }
    }

    $command = $zip.GetEntry($commandDll)
    $stream = $command.Open()
    $image = [IO.MemoryStream]::new()
    try {
        $stream.CopyTo($image)
        $image.Position = 0
        $pe = [Reflection.PortableExecutable.PEReader]::new($image)
        try {
            $machine = if ($Architecture -eq 'arm64') { 'Arm64' } else { 'Amd64' }
            $headers = $pe.PEHeaders
            if ($headers.CoffHeader.Machine.ToString() -ne $machine -or -not $headers.IsDll -or
                $headers.CorHeader -or $headers.PEHeader.ExportTableDirectory.Size -eq 0) {
                throw "$commandDll must be a native $Architecture DLL with an export table."
            }
        }
        finally { $pe.Dispose() }
    }
    finally { $image.Dispose(); $stream.Dispose() }

    if ($VerifyNotices) {
        $root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
        $sources = @(
            @{ Source = (Join-Path $root 'LICENSE'); Entry = 'LICENSE.txt' }
            @{ Source = (Join-Path $root 'THIRD_PARTY_NOTICES.md'); Entry = 'THIRD_PARTY_NOTICES.md' }
        )
        $licenseRoot = Join-Path $root 'THIRD_PARTY_LICENSES'
        foreach ($file in Get-ChildItem -LiteralPath $licenseRoot -Recurse -File) {
            $relative = [IO.Path]::GetRelativePath($licenseRoot, $file.FullName).Replace('\', '/')
            $sources += @{ Source = $file.FullName; Entry = "THIRD_PARTY_LICENSES/$relative" }
        }
        foreach ($item in $sources) {
            $entry = $zip.GetEntry($item.Entry)
            if (-not $entry) { throw "Store payload is missing notice: $($item.Entry)" }
            $stream = $entry.Open()
            $hasher = [Security.Cryptography.SHA256]::Create()
            try { $actual = [Convert]::ToHexString($hasher.ComputeHash($stream)) }
            finally { $stream.Dispose(); $hasher.Dispose() }
            if ($actual -cne (Get-FileHash -LiteralPath $item.Source -Algorithm SHA256).Hash) {
                throw "Store payload notice differs from source: $($item.Entry)"
            }
        }
    }

    if ($VerifyResources) {
        $languages = 'en-US', 'de-DE', 'es-ES', 'fr-FR', 'ja-JP'
        $declared = @($manifest.Package.Resources.Resource | ForEach-Object { $_.GetAttribute('Language') })
        if ((Compare-Object $languages $declared) -or $visualElements.GetAttribute('Description') -cne 'ms-resource:AppDescription') {
            throw "Unexpected Store manifest languages or description: $($declared -join ', ')."
        }
        $makePri = "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.0.26100.0\x64\makepri.exe"
        $temp = [IO.Directory]::CreateTempSubdirectory('MediaMatch-Pri-')
        try {
            $pri = Join-Path $temp.FullName 'resources.pri'
            $dump = Join-Path $temp.FullName 'resources.xml'
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('resources.pri'), $pri)
            & $makePri dump /if $pri /of $dump /dt detailed | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "MakePri dump failed: $LASTEXITCODE." }
            $index = [xml]::new()
            $index.PreserveWhitespace = $true
            $index.Load($dump)
            $prefix = "ms-resource://$($identity.Name)/Resources/"
            $candidates = @{}
            foreach ($resource in $index.GetElementsByTagName('NamedResource')) {
                $uri = $resource.GetAttribute('uri')
                if (-not $uri.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { continue }
                $key = $uri.Substring($prefix.Length).Replace('/', '.')
                foreach ($candidate in $resource.SelectNodes("Candidate[@type='String']")) {
                    $language = $candidate.SelectSingleNode("QualifierSet/Qualifier[@name='Language']").GetAttribute('value')
                    $candidates.Add("$language/$key", $candidate.SelectSingleNode('Value').InnerText.ReplaceLineEndings())
                }
            }
            foreach ($language in $languages) {
                $catalog = [xml]::new()
                $catalog.Load((Join-Path $PSScriptRoot "..\..\src\MediaMatch.App\Strings\$language\Resources.resw"))
                foreach ($item in $catalog.root.data) {
                    $key = "$language/$($item.name)"
                    if ($candidates[$key] -cne $item.value.ReplaceLineEndings()) {
                        throw "Missing or incorrect $architecture PRI translation: $key."
                    }
                }
            }
            Write-Output "Verified $($candidates.Count) localized $architecture PRI values in $($languages.Count) languages."
        }
        finally {
            $temp.Delete($true)
        }
    }

    $binary = Read-EntryText 'MediaMatch.App.dll'
    # CLR identifiers are UTF-8, but the updater's name can also occur in UTF-16LE literals.
    if ($binary -match '\bUpdateCheckService\b|UpdateViewModel|DownloadAndApplyAsync' -or
        $binary.Replace("`0", '') -match 'Velopack' -or
        (Read-EntryText 'MediaMatch.App.deps.json') -match 'Velopack') {
        throw 'Direct updater content found in the Store application assembly or dependency manifest.'
    }

    Write-Output "Unsigned Store payload passed $Architecture validation: $packagePath"
}
finally {
    $zip.Dispose()
}
