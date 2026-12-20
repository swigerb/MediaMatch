Describe 'Local Store qualification (synthetic files only)' {
    BeforeAll {
        $release = Join-Path $PSScriptRoot '..\..\scripts\release'
        $runner = Join-Path $release 'Invoke-StoreQualification.ps1'
        . (Join-Path $release 'StoreQualification.Artifacts.ps1')
        . (Join-Path $release 'StoreQualification.Guest.ps1')

        function Write-Zip($Path, $Parts) {
            $zip = [IO.Compression.ZipFile]::Open($Path, 'Create')
            try {
                foreach ($name in $Parts.Keys) {
                    $value = $Parts[$name]
                    $part = $zip.CreateEntry($name).Open()
                    try {
                        if ($value -is [string]) { $value = [Text.Encoding]::UTF8.GetBytes($value) }
                        $part.Write($value, 0, $value.Length)
                    } finally { $part.Dispose() }
                }
            } finally { $zip.Dispose() }
        }
        function New-Fixture([scriptblock]$EditBundle, [scriptblock]$EditUpload, [scriptblock]$EditCopy,
                             [scriptblock]$EditReceipt, [scriptblock]$EditArm) {
            $dir = (New-Item -ItemType Directory -Path (Join-Path $TestDrive ([guid]::NewGuid()))).FullName
            $p = @{ Receipt = "$dir\run.json"; Upload = "$dir\app.msixupload"; Bundle = "$dir\app.msixbundle"
                    X64 = "$dir\x64.msix"; Arm64 = "$dir\arm64.msix"; SignedCopy = "$dir\copy.msix" }
            $name = 'Example.MediaMatchFixture'
            $publisher = 'CN=00000000-0000-0000-0000-000000000001'
            $version = '1.2.3.0'
            $identity = "Name='$name' Publisher='$publisher' Version='$version'"
            foreach ($arch in 'x64','arm64') {
                $parts = @{
                    'AppxManifest.xml' = "<Package><Identity $identity ProcessorArchitecture='$arch'/>
                      <Properties><PublisherDisplayName>MightyB</PublisherDisplayName><DisplayName>Media Match</DisplayName></Properties>
                      <Applications><Application Id='App'><VisualElements DisplayName='Media Match'/></Application></Applications>
                      <Capabilities><Capability Name='runFullTrust'/></Capabilities>
                      <Dependencies><TargetDeviceFamily Name='Windows.Desktop'/></Dependencies></Package>"
                    '[Content_Types].xml' = "<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Default Extension='dll' ContentType='application/octet-stream'/></Types>"
                }
                foreach ($file in 'resources.pri','MediaMatch.App.exe','MediaMatch.App.dll','MediaMatch.App.deps.json',
                    'MediaMatch.App.runtimeconfig.json','LICENSE.txt','THIRD_PARTY_NOTICES.md','AppxBlockMap.xml') {
                    $parts[$file] = 'fixture'
                }
                if ($arch -eq 'arm64' -and $EditArm) { & $EditArm $parts }
                Write-Zip $p[$arch] $parts
                if ($arch -eq 'x64') {
                    # Not a real signature, executable, block map, installable MSIX or WACK report.
                    $parts['AppxSignature.p7x'] = 'fixture'
                    $parts['[Content_Types].xml'] = $parts['[Content_Types].xml'].Replace('</Types>', "<Override PartName='/AppxSignature.p7x' ContentType='application/vnd.ms-appx.signature'/></Types>")
                    if ($EditCopy) { & $EditCopy $parts }
                    Write-Zip $p.SignedCopy $parts
                }
            }
            $bundle = @{
                'AppxMetadata/AppxBundleManifest.xml' = "<Bundle><Identity $identity/><Packages>
                    <Package Type='application' Architecture='x64' Version='$version' FileName='x.msix'/>
                    <Package Type='application' Architecture='arm64' Version='$version' FileName='a.msix'/>
                    </Packages></Bundle>"
                'x.msix' = [IO.File]::ReadAllBytes($p.X64); 'a.msix' = [IO.File]::ReadAllBytes($p.Arm64)
            }
            if ($EditBundle) { & $EditBundle $bundle }
            Write-Zip $p.Bundle $bundle
            $upload = @{ 'exact.msixbundle' = [IO.File]::ReadAllBytes($p.Bundle) }
            if ($EditUpload) { & $EditUpload $upload }
            Write-Zip $p.Upload $upload
            $receipt = @{ sourceSha = 'a' * 40; buildRunId = '123'; runAttempt = '1'; name = $name; publisher = $publisher
                version = $version; familyName = "${name}_r4vgwd59xmk72"; sha256 = @{} }
            foreach ($key in 'upload','bundle','x64','arm64') { $receipt.sha256[$key] = (Get-FileHash $p[$key]).Hash }
            if ($EditReceipt) { & $EditReceipt $receipt }
            $receipt | ConvertTo-Json | Set-Content -LiteralPath $p.Receipt -Encoding utf8
            $p
        }
        function Assert-Rejected([scriptblock]$Operation, $Expected) {
            try { & $Operation } catch {
                if ($_.Exception.Message -like $Expected) { return }
                throw
            }
            throw "Expected refusal: $Expected"
        }
    }

    It 'validates the nested hashes and signature-only derivative without guest actions or evidence files' {
        $p = New-Fixture
        $out = Join-Path $TestDrive 'no-evidence'
        $result = & $runner @p -EvidenceDirectory $out
        if ($result.status -ne 'preflight-only' -or $result.installed -or $result.process -or $result.wack -or
            $result.signedCopySha256 -ne (Get-FileHash $p.SignedCopy).Hash -or !$result.priSha256.x64.'resources.pri' -or
            $null -ne $result.priSha256.arm64.'MediaMatch.App.pri' -or (Test-Path $out)) {
            throw 'Unexpected evidence from preflight.'
        }
    }
    It 'honors WhatIf before guest inspection, installation, WACK or creation of output' {
        $p = New-Fixture
        $out = Join-Path $TestDrive 'no-whatif-evidence'
        $result = & $runner @p -ExecuteOnApprovedGuest -GuestApproval $p.Receipt -EvidenceDirectory $out -WhatIf
        if ($result.status -ne 'preflight-only' -or (Test-Path $out)) { throw 'WhatIf crossed the guest gate.' }
    }
    It 'requires private approval even with valid input paths' {
        $p = New-Fixture
        Assert-Rejected { & $runner @p -ExecuteOnApprovedGuest } '*requires a signed copy, private guest approval*'
    }
    It 'rejects a stale external digest even if all archives agree' {
        $p = New-Fixture -EditReceipt { param($r) $r.sha256.upload = '0' * 64 }
        Assert-Rejected { & $runner @p } '*digest mismatch: upload*'
    }
    It 'rejects a family name from a different publisher' {
        $p = New-Fixture -EditReceipt { param($r) $r.familyName = "$($r.name)_0000000000000" }
        Assert-Rejected { & $runner @p } '*invalid same-run provenance or identity*'
    }
    It 'rejects replacement of a bundle inside a re-hashed upload' {
        $p = New-Fixture -EditUpload { param($u) $u['exact.msixbundle'] = 'different build' }
        Assert-Rejected { & $runner @p } '*exact same-run bundle*'
    }
    It 'rejects a substituted ARM64 member in an otherwise self-consistent envelope' {
        $p = New-Fixture -EditBundle { param($b) $b['a.msix'] = $b['x.msix'] }
        Assert-Rejected { & $runner @p } '*differs from same-run artifact: arm64*'
    }
    It 'rejects a third architecture not in the manifest' {
        $p = New-Fixture -EditBundle { param($b) $b['other.msix'] = $b['x.msix'] }
        Assert-Rejected { & $runner @p } '*package inventory mismatch*'
    }
    It 'rejects a missing architecture even when two package declarations exist' {
        $p = New-Fixture -EditBundle { param($b)
            $k = 'AppxMetadata/AppxBundleManifest.xml'; $b[$k] = $b[$k].Replace("Architecture='arm64'", "Architecture='x64'") }
        Assert-Rejected { & $runner @p } '*Unexpected bundle declaration*'
    }
    It 'runs reserved payload validation on the inner ARM64 manifest, not just its bundle label' {
        $p = New-Fixture -EditArm { param($a) $a['AppxManifest.xml'] = $a['AppxManifest.xml'].Replace('1.2.3.0','1.2.4.0') }
        Assert-Rejected { & $runner @p } '*Reserved Store payload validation failed: arm64*'
    }
    It 'rejects a changed executable even if the alleged signed copy has the same block map' {
        $p = New-Fixture -EditCopy { param($c) $c['MediaMatch.App.exe'] = 'altered' }
        Assert-Rejected { & $runner @p } '*Signed copy payload differs*'
    }
    It 'rejects OPC metadata edits unrelated to the signature' {
        $p = New-Fixture -EditCopy { param($c) $c['[Content_Types].xml'] = $c['[Content_Types].xml'].Replace('octet-stream','xml') }
        Assert-Rejected { & $runner @p } '*changed OPC content types*'
    }

    Context 'guest approval with synthetic machine facts' {
        BeforeEach {
            $facts = @{ uuid = [guid]::NewGuid().ToString(); model = 'Virtual Machine'; manufacturer = 'Microsoft Corporation'
                build = 26100; productType = 1; shellArch = 'x64'; osArch = 'x64'; elevated = $true; activeSession = $true }
            $approval = @{ guestUuid = $facts.uuid; lane = 'InstalledX64'; expiresUnix = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()+3600
                receiptSha256 = 'a' * 64; signedCopySha256 = 'b' * 64 }
        }
        It 'accepts only matching current approval and native guest facts' {
            Assert-GuestApproval $approval $facts 'InstalledX64' ('a'*64) ('b'*64)
        }
        It 'rejects a different VM rather than trusting a command-line opt-in' {
            $approval.guestUuid = [guid]::NewGuid().ToString()
            Assert-Rejected { Assert-GuestApproval $approval $facts 'InstalledX64' ('a'*64) ('b'*64) } '*Not the approved*'
        }
        It 'rejects x64 emulation as native ARM64 evidence' {
            $approval.lane = 'InstalledArm64'; $facts.osArch = 'arm64'
            Assert-Rejected { Assert-GuestApproval $approval $facts 'InstalledArm64' ('a'*64) ('b'*64) } '*Not the approved*'
        }
        It 'rejects an expired approval even for the intended VM and bytes' {
            $approval.expiresUnix = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()-1
            Assert-Rejected { Assert-GuestApproval $approval $facts 'InstalledX64' ('a'*64) ('b'*64) } '*approval is stale*'
        }
        It 'rejects reuse of approval for a different install copy' {
            Assert-Rejected { Assert-GuestApproval $approval $facts 'InstalledX64' ('a'*64) ('c'*64) } '*these exact inputs*'
        }
    }

    Context 'private WACK XML interpretation, no kit invocation' {
        BeforeEach {
            $report = Join-Path $TestDrive 'synthetic.xml'
            $r = @{ name = 'Example.Fixture'; version = '1.2.3.0' }
            $start = [DateTime]::UtcNow.AddMinutes(-1)
            $xml = '<REPORT APP_NAME="Example.Fixture" APP_VERSION="1.2.3.0" OVERALL_RESULT="PASS" PARTIAL_RUN="FALSE"><TEST NAME="App resources" RESULT="PASS"/></REPORT>'
        }
        It 'retains the individual check and the overall result' {
            $xml | Set-Content $report
            $result = Read-WackResult $report $start $r
            if (!$result.allReportedChecksPassed -or $result.checks[0].name -ne 'App resources') { throw 'Missing check.' }
        }
        It 'never upgrades a partial run or failed optional test to a complete pass' {
            foreach ($data in $xml.Replace('FALSE','TRUE'), $xml.Replace(' RESULT="PASS"', ' OPTIONAL="TRUE" RESULT="FAIL"')) {
                $data | Set-Content $report
                if ((Read-WackResult $report $start $r).allReportedChecksPassed) { throw 'Masked WACK finding.' }
            }
        }
        It 'rejects a different version, a stale report, or a report with no checks' {
            $xml | Set-Content $report
            Assert-Rejected { Read-WackResult $report ([DateTime]::UtcNow.AddHours(1)) $r } '*stale WACK report*'
            Assert-Rejected { Read-WackResult $report $start @{name=$r.name;version='1.2.4.0'} } '*version mismatch*'
            ($xml -replace '<TEST [^>]*/>', '') | Set-Content $report
            Assert-Rejected { Read-WackResult $report $start $r } '*did not report individual checks*'
        }
        It 'retains a nonzero CLI exit and refuses to accept even a successful-looking XML report' {
            $dir = (New-Item -ItemType Directory -Path (Join-Path $TestDrive ([guid]::NewGuid()))).FullName
            $fake = Join-Path $dir 'fixture-kit.ps1'
            @'
if ($args.Count -eq 1 -and $args[0] -eq 'reset') { exit 0 }
if ($args.Count -ne 5 -or $args[0] -ne 'test' -or $args[1] -ne '-packagefullname' -or
    $args[2] -ne 'FixtureFullName' -or $args[3] -ne '-reportoutputpath') { exit 2 }
'<REPORT APP_NAME="Example.Fixture" APP_VERSION="1.2.3.0" OVERALL_RESULT="PASS" PARTIAL_RUN="FALSE"><TEST NAME="Fixture" RESULT="PASS"/></REPORT>' | Set-Content -LiteralPath $args[4]
exit 7
'@ | Set-Content -LiteralPath $fake
            $evidence = @{}
            Assert-Rejected { Invoke-GuestWack (Get-Item $fake) '-packagefullname' 'FixtureFullName' $dir $r $evidence } '*findings require review*'
            if ($evidence.wackExitCode -ne 7 -or !$evidence.reportSha256 -or $evidence.wack.checks.Count -ne 1) {
                throw 'Failed run lost its exit code or raw evidence.'
            }
        }
    }

    Context 'read-only review of retained evidence' {
        BeforeEach {
            $p = New-Fixture
            $folder = (New-Item -ItemType Directory -Path (Join-Path $TestDrive ([guid]::NewGuid()))).FullName
            $report = Join-Path $folder 'wack.xml'
            $summary = Join-Path $folder 'qualification.json'
            $record = (& $runner @p) | ConvertTo-Json -Depth 7 | ConvertFrom-Json -AsHashtable
            $record.status = 'local-observations-only'
            $record.hostArchitecture = 'x64'; $record.guestBuild = 26100
            $record.startedUtc = $record.finishedUtc = [datetime]::UtcNow.ToString('o')
            $record.kitVersion = 'fixture'; $record.wackExitCode = 0
            $fullName = 'Example.MediaMatchFixture_1.2.3.0_x64__r4vgwd59xmk72'
            $record.installed = @{ familyName = $record.expectedFamilyName; version = $record.version; architecture = 'x64'; packageFullName = $fullName }
            $record.process = @{ native = $true; architecture = 'x64'; packageFullName = $fullName }
            '<REPORT><APP_NAME>Example.MediaMatchFixture</APP_NAME><APP_VERSION>1.2.3.0</APP_VERSION><PARTIAL_RUN>FALSE</PARTIAL_RUN><OVERALL_RESULT>PASS</OVERALL_RESULT><TEST><NAME>Fixture</NAME><RESULT>PASS</RESULT></TEST></REPORT>' | Set-Content $report
            $record.wack = Read-WackResult $report ([datetime]::MinValue) @{name=$record.packageName;version=$record.version}
            $record.reportSha256 = (Get-FileHash $report).Hash
            $record | ConvertTo-Json -Depth 7 | Set-Content $summary
        }
        It 'revalidates exact inputs, installed process and the individual checks from XML offline' {
            $result = & $runner @p -VerifyEvidenceDirectory $folder
            if ($result.status -cne 'retained-local-evidence-verified' -or !$result.process.native -or
                $result.wack.checks[0].name -ne 'Fixture') { throw 'No reviewed observations.' }
        }
        It 'rejects evidence from another attempt of the same source build' {
            $record.runAttempt = '2'; $record | ConvertTo-Json -Depth 7 | Set-Content $summary
            Assert-Rejected { & $runner @p -VerifyEvidenceDirectory $folder } '*different inputs: runAttempt*'
        }
        It 'rejects a replaced raw report or a fabricated successful check in the summary' {
            $record.wack.checks[0].name = 'not in report'
            $record | ConvertTo-Json -Depth 7 | Set-Content $summary
            Assert-Rejected { & $runner @p -VerifyEvidenceDirectory $folder } '*findings differ*'
            Add-Content $report ' '
            Assert-Rejected { & $runner @p -VerifyEvidenceDirectory $folder } '*report digest mismatch*'
        }
        It 'does not accept an unobserved native process' {
            $record.process.native = $false; $record | ConvertTo-Json -Depth 7 | Set-Content $summary
            Assert-Rejected { & $runner @p -VerifyEvidenceDirectory $folder } '*process observations mismatch*'
        }
    }
}
