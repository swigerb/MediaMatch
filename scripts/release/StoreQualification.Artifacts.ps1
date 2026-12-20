# Read-only helpers for Invoke-StoreQualification. No archive member is extracted.
function Get-EntryHash($Entry) {
    $stream = $Entry.Open()
    try { (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
    finally { $stream.Dispose() }
}

function Read-QualificationXml($Stream) {
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = 'Prohibit'
    $settings.MaxCharactersInDocument = 16MB
    $reader = [Xml.XmlReader]::Create($Stream, $settings)
    try {
        $doc = [Xml.XmlDocument]::new()
        $doc.XmlResolver = $null
        $doc.Load($reader)
        return ,$doc
    } finally { $reader.Dispose() }
}

function Read-EntryXml($Zip, $Name) {
    $entry = $Zip.GetEntry($Name)
    if (!$entry) { throw 'Required XML part missing.' }
    $stream = $entry.Open()
    try { Read-QualificationXml $stream }
    finally { $stream.Dispose() }
}

function Assert-UnambiguousParts($Zip) {
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $Zip.Entries) {
        if ($entry.FullName -match '(^/|\\|:|//|(?:^|/)\.{1,2}(?:/|$))' -or !$names.Add($entry.FullName)) {
            throw 'Unsafe or duplicate archive part.'
        }
        if ($entry.FullName -match '\.(p12|pfx|pvk|key|pem)$') { throw 'Unexpected key or certificate file in qualification input.' }
    }
}

function Get-ExpectedFamily($Name, $Publisher) {
    # Windows publisher ID: first 64 bits of SHA-256 over UTF-16LE, padded to
    # 13 base-32 digits (Windows alphabet). Use the exact manifest spelling.
    $digest = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::Unicode.GetBytes($Publisher))
    $bits = -join @(foreach ($byte in $digest[0..7]) { [Convert]::ToString($byte, 2).PadLeft(8, '0') })
    $bits += '0'
    $alphabet = '0123456789abcdefghjkmnpqrstvwxyz'
    $id = -join @(foreach ($i in 0..12) { $alphabet[[Convert]::ToInt32($bits.Substring(5 * $i, 5), 2)] })
    "${Name}_$id"
}

function Test-QualificationArtifacts($Receipt, $Paths) {
    if ($Receipt.sourceSha -cnotmatch '\A[0-9a-f]{40}\z' -or
        $Receipt.buildRunId -notmatch '\A[1-9][0-9]*\z' -or
        $Receipt.runAttempt -notmatch '\A[1-9][0-9]*\z' -or
        $Receipt.name -cnotmatch '\A[A-Za-z0-9.-]{3,50}\z' -or
        $Receipt.familyName -cne (Get-ExpectedFamily $Receipt.name $Receipt.publisher) -or
        $Receipt.version -notmatch '\A[1-9][0-9]*\.[0-9]+\.[0-9]+\.0\z') {
        throw 'Missing or invalid same-run provenance or identity.'
    }
    foreach ($key in 'upload','bundle','x64','arm64') {
        $expected = $Receipt.sha256.$key
        if ($expected -notmatch '\A[0-9a-f]{64}\z' -or (Get-FileHash -LiteralPath $Paths[$key]).Hash -ne $expected) {
            throw "Same-run digest mismatch: $key."
        }
    }

    $upload = [IO.Compression.ZipFile]::OpenRead($Paths.upload)
    try {
        Assert-UnambiguousParts $upload
        $bundles = @($upload.Entries | Where-Object FullName -Match '^[^/]+\.msixbundle$')
        $unexpected = @($upload.Entries | Where-Object FullName -NotMatch '^[^/]+\.(msixbundle|appxsym|msixsym)$')
        if ($unexpected.Count -or $bundles.Count -ne 1 -or (Get-EntryHash $bundles[0]) -ne $Receipt.sha256.bundle) {
            throw 'Upload must contain the exact same-run bundle and only optional symbol packages.'
        }
    } finally { $upload.Dispose() }

    $pri = [ordered]@{}
    $bundle = [IO.Compression.ZipFile]::OpenRead($Paths.bundle)
    try {
        Assert-UnambiguousParts $bundle
        $doc = Read-EntryXml $bundle 'AppxMetadata/AppxBundleManifest.xml'
        $identity = $doc.Bundle.Identity
        $packages = @($doc.Bundle.Packages.Package)
        $members = @($bundle.Entries | Where-Object FullName -Match '\.(msix|appx|msixbundle|appxbundle)$')
        if ($bundle.GetEntry('AppxSignature.p7x') -or $identity.Name -cne $Receipt.name -or
            $identity.Publisher -cne $Receipt.publisher -or $identity.Version -cne $Receipt.version -or
            $members.Count -ne 2 -or $packages.Count -ne 2) {
            throw 'Bundle signature, identity, version or package inventory mismatch.'
        }
        foreach ($arch in 'x64','arm64') {
            $package = @($packages | Where-Object Architecture -CEQ $arch)
            if ($package.Count -ne 1 -or $package[0].Type -cne 'application' -or
                $package[0].Version -cne $Receipt.version -or $package[0].FileName -notmatch '^[^/]+\.msix$') {
                throw "Unexpected bundle declaration: $arch."
            }
            $entry = $bundle.GetEntry($package[0].FileName)
            if (!$entry -or (Get-EntryHash $entry) -ne $Receipt.sha256.$arch) {
                throw "Bundled package differs from same-run artifact: $arch."
            }
            $inner = [IO.Compression.ZipFile]::OpenRead($Paths[$arch])
            try {
                Assert-UnambiguousParts $inner
                $pri[$arch] = [ordered]@{}
                foreach ($file in 'resources.pri','MediaMatch.App.pri') {
                    $part = $inner.GetEntry($file)
                    $pri[$arch][$file] = if ($part) { Get-EntryHash $part } else { $null }
                }
            } finally { $inner.Dispose() }
            try {
                $null = & (Join-Path $PSScriptRoot 'Test-StorePayload.ps1') -Package $Paths[$arch] `
                    -Architecture $arch -ExpectedPackageName $Receipt.name -ExpectedPublisher $Receipt.publisher `
                    -ExpectedVersion $Receipt.version
            } catch { throw "Reserved Store payload validation failed: $arch." }
        }
    } finally { $bundle.Dispose() }
    $pri
}

function Get-ContentTypeMap($Zip, [bool]$Signed) {
    $types = (Read-EntryXml $Zip '[Content_Types].xml').DocumentElement
    $ns = 'http://schemas.openxmlformats.org/package/2006/content-types'
    if ($types.LocalName -cne 'Types' -or $types.NamespaceURI -cne $ns) { throw 'Invalid OPC content types.' }
    if (@($types.Attributes | Where-Object NamespaceURI -CNE 'http://www.w3.org/2000/xmlns/').Count) {
        throw 'Unexpected OPC content types metadata.'
    }
    $map = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($node in $types.SelectNodes('*')) {
        if ($node.NamespaceURI -cne $ns -or $node.LocalName -cnotin 'Default','Override') {
            throw 'Unknown OPC content type declaration.'
        }
        $field = if ($node.LocalName -ceq 'Default') { 'Extension' } else { 'PartName' }
        if ($node.HasChildNodes -or @($node.Attributes | Where-Object {
            $_.NamespaceURI -cne 'http://www.w3.org/2000/xmlns/' -and $_.Name -cnotin $field,'ContentType'
        }).Count) { throw 'Unexpected OPC content type metadata.' }
        $key = "$($node.LocalName):$($node.GetAttribute($field))"
        $type = $node.GetAttribute('ContentType')
        if (!$node.GetAttribute($field) -or !$type -or $map.ContainsKey($key)) { throw 'Invalid or duplicate OPC content type.' }
        $map.Add($key, $type)
    }
    if ($Signed) {
        foreach ($key in 'Default:p7x','Override:/AppxSignature.p7x') {
            if ($map.ContainsKey($key) -and $map[$key] -ceq 'application/vnd.ms-appx.signature') {
                $null = $map.Remove($key)
            }
        }
    }
    return ,$map
}

function Assert-SignedDerivative($Original, $SignedCopy) {
    $a = [IO.Compression.ZipFile]::OpenRead($Original)
    try {
        $b = [IO.Compression.ZipFile]::OpenRead($SignedCopy)
        try {
            Assert-UnambiguousParts $b
            $sig = $b.GetEntry('AppxSignature.p7x')
            if (!$sig -or !$sig.Length -or $b.Entries.Count -ne ($a.Entries.Count + 1)) {
                throw 'Expected only a new signature part in the install copy.'
            }
            foreach ($part in $a.Entries) {
                if ($part.FullName -ceq '[Content_Types].xml') { continue }
                $other = $b.GetEntry($part.FullName)
                if (!$other -or $other.Length -ne $part.Length -or (Get-EntryHash $other) -ne (Get-EntryHash $part)) {
                    throw 'Signed copy payload differs from the exact unsigned package.'
                }
            }
            $before = Get-ContentTypeMap $a $false
            $after = Get-ContentTypeMap $b $true
            if ($before.Count -ne $after.Count) { throw 'Signed copy changed OPC content types.' }
            foreach ($key in $before.Keys) {
                if (!$after.ContainsKey($key) -or $after[$key] -cne $before[$key]) { throw 'Signed copy changed OPC content types.' }
            }
        } finally { $b.Dispose() }
    } finally { $a.Dispose() }
}
