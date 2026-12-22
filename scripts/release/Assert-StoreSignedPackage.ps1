function Get-StorePackageEntryHash {
    param([Parameter(Mandatory)][System.IO.Compression.ZipArchiveEntry]$Entry)

    $stream = $Entry.Open()
    try {
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try {
            return [Convert]::ToHexString($sha.ComputeHash($stream))
        }
        finally {
            $sha.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }
}

function Read-StorePackageXmlEntry {
    param([Parameter(Mandatory)][System.IO.Compression.ZipArchiveEntry]$Entry)

    if ($Entry.Length -gt 2MB) {
        throw "Package XML entry is too large to validate safely: $($Entry.FullName)"
    }
    $stream = $Entry.Open()
    try {
        $reader = [System.IO.StreamReader]::new($stream, [System.Text.Encoding]::UTF8, $true)
        try {
            $settings = [System.Xml.XmlReaderSettings]::new()
            $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
            $settings.XmlResolver = $null
            $xmlReader = [System.Xml.XmlReader]::Create($reader, $settings)
            try {
                $document = [System.Xml.XmlDocument]::new()
                $document.XmlResolver = $null
                $document.Load($xmlReader)
                return $document
            }
            finally {
                $xmlReader.Dispose()
            }
        }
        finally {
            $reader.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }
}

function ConvertTo-StoreCanonicalValue {
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Value)

    return "$($Value.Length):$Value"
}

function Get-StoreCanonicalXml {
    param([Parameter(Mandatory)][System.Xml.XmlNode]$Node)

    if ($Node -is [System.Xml.XmlElement]) {
        $attributes = @($Node.Attributes | Where-Object {
            $_.NamespaceURI -cne 'http://www.w3.org/2000/xmlns/'
        } | ForEach-Object {
            (ConvertTo-StoreCanonicalValue $_.NamespaceURI) +
            (ConvertTo-StoreCanonicalValue $_.LocalName) +
            (ConvertTo-StoreCanonicalValue $_.Value)
        } | Sort-Object -CaseSensitive)
        $children = @($Node.ChildNodes | ForEach-Object {
            if ($_ -is [System.Xml.XmlElement]) {
                "E$(ConvertTo-StoreCanonicalValue (Get-StoreCanonicalXml -Node $_))"
            }
            elseif ($_ -is [System.Xml.XmlComment]) {
                "C$(ConvertTo-StoreCanonicalValue $_.Value)"
            }
            elseif (($_ -is [System.Xml.XmlText] -or $_ -is [System.Xml.XmlCDataSection]) -and
                -not [string]::IsNullOrWhiteSpace($_.Value)) {
                "T$(ConvertTo-StoreCanonicalValue $_.Value)"
            }
        })
        return "E$(ConvertTo-StoreCanonicalValue $Node.NamespaceURI)" +
            "$(ConvertTo-StoreCanonicalValue $Node.LocalName)" +
            "$(ConvertTo-StoreCanonicalValue ($attributes -join ''))" +
            "$(ConvertTo-StoreCanonicalValue ($children -join ''))"
    }
    throw "Unsupported node in package content-types XML: $($Node.NodeType)"
}

function Assert-StoreContentTypesSignatureChange {
    param(
        [Parameter(Mandatory)][System.IO.Compression.ZipArchiveEntry]$UnsignedEntry,
        [Parameter(Mandatory)][System.IO.Compression.ZipArchiveEntry]$SignedEntry
    )

    $unsignedXml = Read-StorePackageXmlEntry -Entry $UnsignedEntry
    $signedXml = Read-StorePackageXmlEntry -Entry $SignedEntry
    $expectedNamespace = 'http://schemas.openxmlformats.org/package/2006/content-types'
    if ($unsignedXml.DocumentElement.LocalName -cne 'Types' -or
        $signedXml.DocumentElement.LocalName -cne 'Types' -or
        $unsignedXml.DocumentElement.NamespaceURI -cne $expectedNamespace -or
        $signedXml.DocumentElement.NamespaceURI -cne $expectedNamespace) {
        throw 'Package [Content_Types].xml has an invalid root element or namespace.'
    }

    $signatureOverrideXPath = "/*[local-name()='Types']/*[local-name()='Override' and namespace-uri()='$expectedNamespace'][translate(@PartName,'abcdefghijklmnopqrstuvwxyz','ABCDEFGHIJKLMNOPQRSTUVWXYZ')='/APPXSIGNATURE.P7X']"
    $signatureOverrides = @($signedXml.SelectNodes($signatureOverrideXPath))
    $unsignedSignatureOverrides = @($unsignedXml.SelectNodes($signatureOverrideXPath))
    if ($unsignedSignatureOverrides.Count -ne 0 -or $signatureOverrides.Count -ne 1 -or
        $signatureOverrides[0].GetAttribute('PartName') -cne '/AppxSignature.p7x' -or
        $signatureOverrides[0].GetAttribute('ContentType') -cne 'application/vnd.ms-appx.signature') {
        throw 'Signed package must add exactly the correct AppxSignature.p7x content-type Override.'
    }

    $unsignedCanonical = Get-StoreCanonicalXml -Node $unsignedXml.DocumentElement
    $signedRoot = $signedXml.DocumentElement.CloneNode($true)
    $signatureOverride = @($signedRoot.SelectNodes(
        "./*[local-name()='Override'][@PartName='/AppxSignature.p7x']"))
    if ($signatureOverride.Count -ne 1) {
        throw 'Signed package has an ambiguous signature content-type Override.'
    }
    [void]$signedRoot.RemoveChild($signatureOverride[0])
    $signedCanonical = Get-StoreCanonicalXml -Node $signedRoot
    if ($unsignedCanonical -cne $signedCanonical) {
        throw 'Signed package [Content_Types].xml contains changes beyond the signature Override.'
    }
}

function Assert-StoreSignedPackage {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$UnsignedPackagePath,
        [Parameter(Mandatory)][string]$SignedPackagePath,
        [Parameter(Mandatory)][ValidateSet('x64', 'arm64')][string]$ExpectedArchitecture,
        [Parameter(Mandatory)][string]$ExpectedPackageName,
        [Parameter(Mandatory)][string]$ExpectedDisplayName,
        [Parameter(Mandatory)][string]$ExpectedPublisher,
        [Parameter(Mandatory)][string]$ExpectedPublisherDisplayName,
        [Parameter(Mandatory)][string]$ExpectedVersion,
        [Parameter(Mandatory)][string]$SignatureVerificationTool
    )

    $unsignedArchive = [System.IO.Compression.ZipFile]::OpenRead($UnsignedPackagePath)
    $signedArchive = [System.IO.Compression.ZipFile]::OpenRead($SignedPackagePath)
    try {
        $unsignedEntries = @($unsignedArchive.Entries)
        $signedEntries = @($signedArchive.Entries)
        $unsignedNames = @($unsignedEntries | ForEach-Object FullName)
        $signedNames = @($signedEntries | ForEach-Object FullName)
        if (@($unsignedNames | Group-Object -CaseSensitive | Where-Object Count -ne 1).Count -ne 0 -or
            @($signedNames | Group-Object -CaseSensitive | Where-Object Count -ne 1).Count -ne 0) {
            throw 'Package archive contains duplicate entry names.'
        }

        $signatureEntries = @($signedEntries | Where-Object { $_.FullName -ceq 'AppxSignature.p7x' })
        if ($signatureEntries.Count -ne 1 -or
            @($unsignedEntries | Where-Object { $_.FullName -ceq 'AppxSignature.p7x' }).Count -ne 0) {
            throw "$ExpectedArchitecture WACK input must be a signed copy with exactly one AppxSignature.p7x."
        }

        $unsignedNamesWithoutSignature = @($unsignedNames | Where-Object { $_ -cne 'AppxSignature.p7x' } |
            Sort-Object -CaseSensitive)
        $signedNamesWithoutSignature = @($signedNames | Where-Object { $_ -cne 'AppxSignature.p7x' } |
            Sort-Object -CaseSensitive)
        if (($unsignedNamesWithoutSignature -join "`n") -cne ($signedNamesWithoutSignature -join "`n")) {
            throw "$ExpectedArchitecture signed package has added or removed entries beyond AppxSignature.p7x."
        }

        $contentTypesName = '[Content_Types].xml'
        $unsignedContentTypes = @($unsignedEntries | Where-Object { $_.FullName -ceq $contentTypesName })
        $signedContentTypes = @($signedEntries | Where-Object { $_.FullName -ceq $contentTypesName })
        if ($unsignedContentTypes.Count -ne 1 -or $signedContentTypes.Count -ne 1) {
            throw 'Unsigned and signed packages must each contain one [Content_Types].xml entry.'
        }
        Assert-StoreContentTypesSignatureChange -UnsignedEntry $unsignedContentTypes[0] `
            -SignedEntry $signedContentTypes[0]

        foreach ($name in $unsignedNamesWithoutSignature) {
            if ($name -ceq $contentTypesName) {
                continue
            }
            $unsignedEntry = $unsignedArchive.GetEntry($name)
            $signedEntry = $signedArchive.GetEntry($name)
            if ((Get-StorePackageEntryHash -Entry $unsignedEntry) -cne
                (Get-StorePackageEntryHash -Entry $signedEntry)) {
                throw "$ExpectedArchitecture signed package changed entry '$name'."
            }
        }

        $manifestEntry = @($signedEntries | Where-Object { $_.FullName -ceq 'AppxManifest.xml' })
        if ($manifestEntry.Count -ne 1) {
            throw "$ExpectedArchitecture signed package must contain exactly one AppxManifest.xml."
        }
        $manifest = Read-StorePackageXmlEntry -Entry $manifestEntry[0]
        $identity = $manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Identity']")
        $displayName = $manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Properties']/*[local-name()='DisplayName']")
        $publisherDisplayName = $manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Properties']/*[local-name()='PublisherDisplayName']")
        $visualDisplayName = $manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Applications']/*[local-name()='Application']/*[local-name()='VisualElements']")
        if (-not $identity -or
            $identity.GetAttribute('Name') -cne $ExpectedPackageName -or
            $identity.GetAttribute('Publisher') -cne $ExpectedPublisher -or
            $identity.GetAttribute('Version') -cne $ExpectedVersion -or
            $identity.GetAttribute('ProcessorArchitecture') -cne $ExpectedArchitecture -or
            -not $displayName -or $displayName.InnerText -cne $ExpectedDisplayName -or
            -not $publisherDisplayName -or $publisherDisplayName.InnerText -cne $ExpectedPublisherDisplayName -or
            -not $visualDisplayName -or $visualDisplayName.GetAttribute('DisplayName') -cne $ExpectedDisplayName) {
            throw "$ExpectedArchitecture signed package identity or display names do not match the reservation."
        }

        if (-not (Test-Path -LiteralPath $SignatureVerificationTool -PathType Leaf)) {
            throw "Windows SDK SignTool was not found: $SignatureVerificationTool"
        }
        $signToolOutput = & $SignatureVerificationTool verify /pa /v $SignedPackagePath 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw "$ExpectedArchitecture WACK input signature verification failed. SignTool exit code: $LASTEXITCODE. $($signToolOutput -join ' ')"
        }
    }
    finally {
        $unsignedArchive.Dispose()
        $signedArchive.Dispose()
    }
}
