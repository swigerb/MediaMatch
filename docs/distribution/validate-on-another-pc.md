# Validate Media Match on another Windows PC

Already have the Windows App Certification Kit (WACK) from a previous Store release? **Reuse the tools, not the other app's package, identity, signing material or report.** You do not need Visual Studio, Partner Center credentials or a copy of the build machine to test. This guide is for the Media Match **Store MSIX**, not the GitHub `Setup.exe`.

| What you want to prove | Where to run |
|---|---|
| An installed app launches and passes WACK on a particular PC | Use a separate test account on any approved, supported Windows 11 PC. Follow the local steps below. No wipe or public-repository runner is needed. This is diagnostic evidence. |
| The exact upload qualifies for release | Use the [protected qualification workflow](store-qualification.md#release-gate). The new PC can host the x64 Hyper-V guest; an ARM64 PC can host the ARM64 guest. WACK and SignTool must be installed **inside each test guest**. The workflow requires attested, one-job VMs, not a daily-use desktop. |

Use an x64 Windows installation for the **x64** slice and native Windows on Arm for the **ARM64** slice. Cross-building on x64, testing x64 under ARM64 emulation, or testing twice on one architecture does not cover both. Record each result separately.

## 1. Find the tools on the target

Open **native PowerShell 7** in the interactive test account. For installed tests use an elevated window in that same account. Start here on each machine; this block installs nothing. If tools are in a custom SDK location, set `MEDIAMATCH_STORE_APPCERT` and `MEDIAMATCH_STORE_SIGNTOOL` to their approved absolute executable paths for this session.

```powershell
$ErrorActionPreference = 'Stop'
$os = Get-CimInstance Win32_OperatingSystem
$arch = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
$processArch = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant()
if ($os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000 -or
    $arch -notin 'x64','arm64' -or $processArch -ne $arch -or
    [Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) { throw 'Use an interactive, native Windows 11 x64 or ARM64 session.' }
$registered = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots' -ErrorAction SilentlyContinue).KitsRoot10
$kits = @($registered, (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10')) | Where-Object { $_ } | Select-Object -Unique
$appcert = $env:MEDIAMATCH_STORE_APPCERT
if (-not $appcert) { $appcert = (Get-Command appcert.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source }
if (-not $appcert) {
    $appcert = Join-Path $kits 'App Certification Kit\appcert.exe' |
        Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}
$signtool = $env:MEDIAMATCH_STORE_SIGNTOOL
if (-not $signtool) { $signtool = (Get-Command signtool.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source }
if (-not $signtool) {
    $signtool = Get-ChildItem (Join-Path $kits "bin\*\$arch\signtool.exe") -File -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
}
foreach ($tool in @($appcert,$signtool)) {
    if (-not $tool -or -not (Test-Path -LiteralPath $tool -PathType Leaf)) { throw 'SDK tool not found; supply its approved path or install the missing SDK component.' }
    Get-Item -LiteralPath $tool | Select-Object Name, @{n='Version';e={$_.VersionInfo.FileVersion}}
}
"Target: Windows $($os.BuildNumber), native $arch"
```

If WACK is already present, do not reinstall or reset it. If missing, use the [Microsoft Windows SDK installer](https://learn.microsoft.com/windows/apps/windows-sdk/downloads) and select **Windows App Certification Kit**; include the SDK signing tools if SignTool is missing. Respect device policy and [Microsoft's WACK prerequisites](https://learn.microsoft.com/windows/uwp/debug-test-perf/windows-app-certification-kit). No policy exception, certificate import or private key is part of this guide.

## 2. Bring the build, not the build machine

Get these from the release coordinator using approved private transfer:

- The **full source SHA**, **run ID and attempt** (`<id>-<attempt>`), **approved Store version**, **upload SHA-256** and **build-ledger SHA-256** from the trusted build job. Get the expected hashes independently of the files you receive.
- Confirmation that the [six Media Match identity fields](store-readiness.md#confirm-the-reserved-product-identity) match the owner's reservation. This diagnostic expects `MightyB.MediaMatch` as `Identity/Name`. If the reservation differs, stop. Don't infer the identity from the app name or edit the ledger.
- A trusted checkout or source export of that SHA, and the complete [build folder](store-qualification.md#artifact-contract): `MediaMatch.msixupload`, `MediaMatch.msixbundle`, `store-build-evidence.json`, `qualification.json`, `bundle-input`, `win-x64` and `win-arm64`.
- An approved **test-signed copy** of the matching architecture package at `signed\<arch>.msix`. Keep the unsigned originals intact. The signing certificate must already be trusted on the target. Never bring a PFX, password, Store token, another app's files or raw user data.

For a **local diagnostic only**, the coordinator may instead designate a specific reserved-identity rehearsal and provide its source, `local-...` build ID and both trusted hashes. Do not select an old build yourself. Its report cannot be carried forward to an integrated release build.

With Git, clone `https://github.com/swigerb/MediaMatch.git` into a fresh folder and check out the **full SHA provided by the build job** in detached mode. Without Git, have the coordinator supply a verified source export over the private transfer channel. Start the following block **at the root of that source** in the same shell. The build folder may be on any drive. Do not select an arbitrary download or a candidate by filename/version alone.

```powershell
$root = (Get-Item -LiteralPath (Read-Host 'Private build folder')).FullName
$sha = (Read-Host 'Full source SHA from the build job').Trim()
$run = (Read-Host 'Exact run ID-attempt or designated local diagnostic build ID').Trim()
$version = (Read-Host 'Approved Store version (Major.Minor.Build.0)').Trim()
$uploadHash = (Read-Host 'Upload SHA-256 from the build job').Trim()
$ledgerHash = (Read-Host 'Build-ledger SHA-256 from the build job').Trim()
$ledger = Join-Path $root 'store-build-evidence.json'
if (Test-Path -LiteralPath '.git') {
    $head = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $head -cne $sha) { throw 'Wrong source checkout.' }
    $changes = git status --porcelain
    if ($LASTEXITCODE -ne 0 -or $changes) { throw 'Use an unmodified checkout.' }
}
if ($sha -notmatch '^[0-9a-f]{40}$' -or $run -notmatch '^(?:[1-9][0-9]*-[1-9][0-9]*|local-[A-Za-z0-9][A-Za-z0-9-]{0,95})$' -or
    (Get-FileHash -LiteralPath (Join-Path $root 'MediaMatch.msixupload')).Hash -ine $uploadHash -or
    (Get-FileHash -LiteralPath $ledger).Hash -ine $ledgerHash) { throw 'Wrong build or transfer; do not install.' }
$build = Get-Content -LiteralPath $ledger -Raw | ConvertFrom-Json
if ($build.SourceSha -cne $sha -or $build.RunId -cne $run -or $build.Version -cne $version -or $build.LocalValidation -ne $false -or
    $build.SourceDirty -ne $false -or $build.PackageName -cne 'MightyB.MediaMatch' -or
    $build.DisplayName -cne 'Media Match' -or $build.PublisherDisplayName -cne 'MightyB') { throw 'Not the reserved Media Match build.' }
$slice = @(Get-ChildItem -LiteralPath (Join-Path $root "win-$arch") -Recurse -File -Filter '*.msix')
if ($slice.Count -ne 1) { throw "Expected one $arch package." }
$unsigned = Join-Path (Join-Path $root 'bundle-input') $slice[0].Name
$signed = Join-Path $root "signed\$arch.msix"
$entry = @($build.Files | Where-Object Name -CEQ $slice[0].Name)
if ($entry.Count -ne 1 -or (Get-FileHash -LiteralPath $unsigned).Hash -ine $entry[0].Sha256) { throw 'Wrong unsigned slice.' }
$identity = @{ ExpectedPackageName=$build.PackageName; ExpectedPublisher=$build.Publisher; ExpectedVersion=$build.Version
    ExpectedDisplayName=$build.DisplayName; ExpectedPublisherDisplayName=$build.PublisherDisplayName }
& .\scripts\release\Test-StorePayload.ps1 -Package $unsigned -Architecture $arch -VerifyNotices @identity
. .\scripts\release\Assert-StoreSignedPackage.ps1
Assert-StoreSignedPackage -UnsignedPackagePath $unsigned -SignedPackagePath $signed -ExpectedArchitecture $arch -SignatureVerificationTool $signtool @identity
```

**Stop here if anything fails.** A `.msixupload` is for submission, not installation. Do not install the unsigned package, turn off signature checks or use a package rebuilt on the test PC.

## 3. Run a local hardware diagnostic

The original 1.0.0.0 upload was self-contained. For subsequent builds, have the
approved test image provision the Microsoft-signed `Microsoft.WindowsAppRuntime.2`
framework (2.7.2.0 or newer) for the test account and target architecture before
installation. Use Microsoft's distribution, not a repackaged or test-signed copy.
Use the scripts at the build's own revision when verifying historical packages.

For **official release qualification**, do not manually install the package below. Give the verified inputs to the [protected native jobs](store-qualification.md#provision-before-enabling-the-workflow); the runner refuses a pre-existing install. For an **independent diagnostic** on the WACK-equipped PC, continue in the same elevated test-account shell:

```powershell
if (@(Get-AppxPackage -AllUsers -Name $build.PackageName).Count) { throw 'Media Match already exists; preserve it and use a separate test target.' }
$out = Join-Path $env:LOCALAPPDATA ("MediaMatch-WACK\{0}-{1}-{2}" -f $run,$arch,[guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $out
$signedHash = (Get-FileHash -LiteralPath $signed).Hash
Add-AppxPackage -Path $signed -ErrorAction Stop
$installed = @(Get-AppxPackage -Name $build.PackageName)
if ($installed.Count -ne 1) { throw 'Expected exactly one installed package for this account.' }
$pkg = $installed[0]
if ($pkg.PackageFamilyName -cne $build.PackageFamilyNameOwnerSupplied -or [string]$pkg.Version -ne $build.Version -or
    [string]$pkg.Architecture -ine $arch) { throw 'Installed identity, version or architecture mismatch.' }
Start-Process explorer.exe -ArgumentList "shell:AppsFolder\$($pkg.PackageFamilyName)!App"
```

Require a responsive **Media Match** window. In Task Manager > **Details**, enable **Architecture** and **Image path name**. Verify `MediaMatch.App.exe` is the native architecture and is under `$pkg.InstallLocation`. Record the result; close **only** that app normally. If it did not launch, record failure instead of claiming WACK proved first launch.

```powershell
$report = Join-Path $out "$arch-wack-report.xml"
& $appcert test -packagefullname $pkg.PackageFullName -reportoutputpath $report
$wackExit = $LASTEXITCODE
if (-not (Test-Path -LiteralPath $report -PathType Leaf)) { throw "WACK produced no XML (exit $wackExit)." }
$reportHash = (Get-FileHash -LiteralPath $report).Hash
$summary = & .\scripts\release\Test-StoreWackReport.ps1 -Report $report -ExpectedArchitecture $arch `
    -ExpectedPackageFullName $pkg.PackageFullName -ExpectedSha256 $reportHash -CreateEvidenceFromReport @identity |
    ConvertFrom-Json
if ($wackExit -ne 0 -or -not $summary.Passing) { throw "WACK did not pass; retain $report and the exit code ($wackExit)." }
"Diagnostic WACK PASS: $arch | $($pkg.PackageFullName) | report SHA-256 $reportHash"
```

Do not deselect failed tests, run `appcert reset`, or replace a missing XML with a screenshot. Save failures and partial runs as such. Once evidence is saved, remove **only the package you just installed**, if desired, with `Remove-AppxPackage -Package $pkg.PackageFullName` in that same test account. Do not remove PodWin, uninstall for all users, or delete profiles, certificates or media.

## 4. Return the result

Return the XML and a short private receipt for each architecture: source SHA, run/attempt, upload and unsigned slice hashes, `$signedHash`, installed package full name, Windows build, observed process architecture and first-launch outcome, WACK version, exit code and report SHA-256. Include the first failing check or missing prerequisite. Keep original reports private; share only reviewed, redacted summaries publicly.

**Two local passes are not a protected release pass.** The controller verifies both protected native records against the same upload and promotes the original unsigned file without rebuilding it. Never paste local results into `qualification.json`, substitute a PodWin pass, or submit the signed test copies.
