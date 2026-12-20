[CmdletBinding()]
param([string]$Path = (Join-Path $PSScriptRoot 'store-identity.json'))

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$identity = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable
foreach ($key in 'displayName','packageName','publisher','publisherDisplayName','packageFamilyName','storeId','version','previousVersion') {
    $value = $identity[$key]
    if ($value -isnot [string] -or [string]::IsNullOrWhiteSpace($value) -or $value -cne $value.Trim()) {
        throw "Missing or invalid owner-approved Store identity field: $key. No default is allowed."
    }
}
if ($identity.packageName -cnotmatch '\A[A-Za-z0-9.-]{3,50}\z' -or
    $identity.packageName -match 'StoreIdentityPending|PodWin|Fixture|Synthetic' -or
    $identity.publisher -cnotmatch '\ACN=[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\z' -or
    $identity.storeId -cnotmatch '\A[A-Z0-9]{12}\z' -or $identity.storeId -eq '9P48Q1CXZ8KH') {
    throw 'Invalid Media Match Store reservation; placeholder, test and PodWin identities are not accepted.'
}

# Windows publisher ID: first 64 bits of SHA-256 over the UTF-16LE publisher,
# encoded in the package identity base-32 alphabet with a zero padding bit.
$digest = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::Unicode.GetBytes($identity.publisher))
$bits = -join ($digest[0..7] | ForEach-Object { [Convert]::ToString($_, 2).PadLeft(8, '0') })
$bits += '0'
$publisherId = -join $(for ($i = 0; $i -lt 65; $i += 5) {
    '0123456789abcdefghjkmnpqrstvwxyz'[[Convert]::ToInt32($bits.Substring($i, 5), 2)]
})
if ($identity.packageFamilyName -cne "$($identity.packageName)_$publisherId") {
    throw 'Package family name does not match the reserved package name and publisher.'
}

foreach ($key in 'version','previousVersion') {
    if ($identity[$key] -cnotmatch '\A(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}\.0\z') {
        throw "$key must use Major.Minor.Build.0."
    }
    $v = [version]$identity[$key]
    if ([Math]::Max($v.Major, [Math]::Max($v.Minor, $v.Build)) -gt 65535) {
        throw "$key exceeds the Store version range."
    }
}
if (([version]$identity.version).Major -eq 0 -or [version]$identity.version -le [version]$identity.previousVersion) {
    throw 'The approved version must have nonzero Major and increase over the confirmed previous version.'
}
return $identity
