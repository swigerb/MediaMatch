# Shared by the native build matrix and the archive mutation tests.
function Get-CliNoticeMap {
    param([string]$Repository)

    $licenses = @(Get-ChildItem -LiteralPath (Join-Path $Repository 'THIRD_PARTY_LICENSES') -File -Recurse -Force)
    if (!$licenses.Count) { throw 'THIRD_PARTY_LICENSES contains no files.' }
    $notices = @{
        'LICENSE.txt' = Join-Path $Repository 'LICENSE'
        'THIRD_PARTY_NOTICES.md' = Join-Path $Repository 'THIRD_PARTY_NOTICES.md'
    }
    foreach ($file in $licenses) {
        $name = [IO.Path]::GetRelativePath($Repository, $file.FullName).Replace('\', '/')
        $notices[$name] = $file.FullName
    }
    return $notices
}

function Assert-CliPayload {
    param([string]$Directory, [string]$Executable, [hashtable]$Notices)

    $files = @(Get-ChildItem -LiteralPath $Directory -File -Recurse -Force | ForEach-Object {
        [IO.Path]::GetRelativePath($Directory, $_.FullName).Replace('\', '/')
    })
    foreach ($name in $Notices.Keys) {
        if ($files -cnotcontains $name) { throw "CLI payload is missing $name." }
        $hash = (Get-FileHash -LiteralPath (Join-Path $Directory $name) -Algorithm SHA256).Hash
        if ($hash -cne (Get-FileHash -LiteralPath $Notices[$name] -Algorithm SHA256).Hash) {
            throw "CLI $name differs from the repository source."
        }
    }
    if ($files -cnotcontains $Executable -or !(Get-Item -LiteralPath (Join-Path $Directory $Executable)).Length) {
        throw "Missing or empty $Executable."
    }
    if ($files.Count -ne $Notices.Count + 1) {
        throw "Unexpected single-file payload: $($files -cne $Executable | Where-Object { !$Notices.ContainsKey($_) })"
    }
}

function Compress-CliArchive {
    param([string]$Directory, [string]$Archive, [hashtable]$Notices)

    $zip = $Archive.EndsWith('.zip')
    $executable = if ($zip) { 'mediamatch.exe' } else { 'mediamatch' }
    Get-ChildItem -LiteralPath $Directory -File -Recurse -Filter '*.pdb' | Remove-Item -Force
    Assert-CliPayload $Directory $executable $Notices
    if ($zip) {
        [IO.Compression.ZipFile]::CreateFromDirectory($Directory, $Archive)
    } else {
        & tar -czf $Archive -C $Directory mediamatch LICENSE.txt THIRD_PARTY_NOTICES.md THIRD_PARTY_LICENSES
        if ($LASTEXITCODE) { throw "Cannot create $Archive." }
    }
}

function Expand-CliArchive {
    param([string]$Archive, [string]$Directory, [hashtable]$Notices)

    $zip = $Archive.EndsWith('.zip')
    $executable = if ($zip) { 'mediamatch.exe' } else { 'mediamatch' }
    if ($zip) {
        $package = [IO.Compression.ZipFile]::OpenRead($Archive)
        try { $entries = @($package.Entries.FullName) } finally { $package.Dispose() }
    } else {
        $entries = @(& tar -tzf $Archive)
        if ($LASTEXITCODE) { throw "Cannot list $Archive." }
    }
    foreach ($name in @($Notices.Keys) + $executable) {
        $found = @($entries -ceq $name).Count
        if ($found -ne 1) { throw "Expected exactly one $name entry, found $found." }
    }
    if (@($entries -cnotlike '*/').Count -ne $Notices.Count + 1) {
        throw "Unexpected files in $Archive."
    }
    New-Item -ItemType Directory -Path $Directory | Out-Null
    if ($zip) {
        [IO.Compression.ZipFile]::ExtractToDirectory($Archive, $Directory)
    } else {
        & tar -xzf $Archive -C $Directory
        if ($LASTEXITCODE) { throw "Cannot extract $Archive." }
    }
    Assert-CliPayload $Directory $executable $Notices
    return Join-Path $Directory $executable
}

function Test-CliCommand {
    param([string]$Entry, [string]$Version, [string]$Commit, [string]$InputDirectory, [string]$Rid)

    if ($Commit -cnotmatch '^[0-9a-f]{40}\z') { throw "Resolved release tag SHA '$Commit' is not a full lowercase commit ID." }
    $actual = (& $Entry --version | Out-String).Trim()
    if ($LASTEXITCODE -or $actual -cne "$Version+$Commit") {
        throw "Extracted CLI version '$actual' does not match '$Version+$Commit'."
    }
    $help = & $Entry --help | Out-String
    if ($LASTEXITCODE -or $help -cnotmatch '(?m)^Description:') { throw 'Extracted CLI help failed.' }
    $scan = & $Entry scan --path $InputDirectory --json
    if ($LASTEXITCODE -or ($scan | ConvertFrom-Json).exitCode -ne 0) { throw 'Extracted CLI JSON scan failed.' }
    $json = & $Entry info -o json
    if ($LASTEXITCODE) { throw 'Extracted CLI info -o json failed.' }
    $info = $json | ConvertFrom-Json -AsHashtable -NoEnumerate -ErrorAction Stop
    if ($info -isnot [Collections.IDictionary] -or $info['command'] -cne 'info' -or
        $info['status'] -cne 'success' -or $info['exitCode'] -isnot [long] -or $info['exitCode'] -ne 0 -or
        $info['items'] -isnot [Collections.IDictionary]) {
        throw 'Invalid CLI info response.'
    }
    $items = $info['items']
    if ($items['version'] -cne $Version -or $items['commit'] -cne $Commit -or
        $items['host'] -cne 'cli' -or $items['runtimeIdentifier'] -cne $Rid -or
        $items['selfContained'] -isnot [bool] -or !$items['selfContained'] -or
        $items['paths'] -isnot [Collections.IDictionary]) {
        throw 'Invalid CLI info package identity.'
    }
    foreach ($key in 'settings','logs','undoJournal','auditLog') {
        if ($items['paths'][$key] -isnot [string] -or ![IO.Path]::IsPathFullyQualified($items['paths'][$key])) {
            throw "Invalid CLI info path: $key."
        }
    }
}
