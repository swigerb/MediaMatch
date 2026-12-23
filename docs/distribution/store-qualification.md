# Store upload qualification

This guide covers automated checks for the Store bundle and qualification
evidence. It does not substitute for Microsoft certification or release
approval. Do not use a personal Windows profile for installation or WACK.
If you are moving validation to a different machine, start with the
[portable x64 and ARM64 operator guide](validate-on-another-pc.md). It distinguishes
a diagnostic in a separate test account from the protected native VM jobs below.

## December 2026 installed diagnostics

The [submitted 1.0.0.0](https://github.com/swigerb/MediaMatch/actions/runs/51211826765)
and the [separate 1.0.1.0 experiment](https://github.com/swigerb/MediaMatch/actions/runs/51240554904)
both returned **WARNING**, not a clean pass. These were full, 24-test runs of
WACK 10.0.26100.7705 on Windows 11 Enterprise ARM64 (native ARM64 and emulated x64).
The experiment used unchanged inputs from [31f191ec](https://github.com/swigerb/MediaMatch/actions/runs/51239386487);
it was not submitted and does not replace 1.0.0.0.

| WACK check | 1.0.0.0 | 1.0.1.0 | Interpretation on both architectures |
|---|---|---|---|
| 58 General metadata correctness (optional) | FAIL | PASS | The signed Microsoft framework dependency avoids bundling conflicting Windows App Runtime WinMD files. |
| 88 Blocked executables (optional) | FAIL | FAIL | The GUI DLL no longer reports `Process.Start`. Media inspection, thumbnail generation and configured scripts still have external launch paths. The .NET apphost, core runtime and third-party libraries also contain flagged API or string references. These are static findings, not an execution trace. |
| 92 DPI awareness | WARNING | WARNING | WACK reported it could not process `MediaMatch.App.exe`. Windows reported **PerMonitorV2** for all four running windows. |

The [WACK 10.0.28000.3231 comparison](https://github.com/swigerb/MediaMatch/actions/runs/51252314352)
verified the same unsigned 1.0.1.0 package hashes against the build ledger before
test-signing fresh copies. For each architecture, all 24 test results and all
non-passing messages matched 10.0.26100.7705: **22 PASS, one optional FAIL and
one WARNING**. Both full reports returned `WARNING` and failed the repository
check. Updating the kit alone did not clear either finding.

The [window comparison](https://github.com/swigerb/MediaMatch/actions/runs/51242509991)
verified the unsigned package hashes before test-signing copies, checked the installed
identity and executable path, queried `GetWindowDpiAwarenessContext`, compared it with
`AreDpiAwarenessContextsEqual`, and confirmed exit code 0. This does not establish
why WACK could not process the file or certify rendering on every display.
[Microsoft distinguishes optional Desktop Bridge tests from onboarding requirements](https://learn.microsoft.com/windows/uwp/debug-test-perf/windows-desktop-bridge-app-tests).
The strict repository check still rejects these reports, even with `appcert` exit 0.
Neither these diagnostics nor a test signature establish Store certification.

## Release gate

1. Merge all intended application, UX and packaging changes to `master`. Record its full SHA.
   A feature branch, local rehearsal, unsigned package inspection, previous version's WACK
   pass or manual ARM64 app check does **not** qualify the integrated build.
2. From the trusted repo, dispatch `gh workflow run store-qualification.yml -R swigerb/MediaMatch --ref master -f version=1.0.0.0`
   (use the actual approved next version). The controller builds the unsigned upload **once**.
   It records the upload and build-ledger SHA-256 digests as Actions job outputs. The run key
   is `<source-sha>-<run-id>-<attempt>`; a retry uses **Re-run all jobs** and a fresh key.
3. For builds after 1.0.0.0, provision the Microsoft-signed `Microsoft.WindowsAppRuntime.2`
   framework (2.7.2.0 or newer, matching the target architecture) on each disposable
   Windows 11 target. Use the official runtime distribution or the matching SDK-generated
   `Dependencies\<architecture>` package. The Store resolves this dependency for customers;
   never bundle the framework into the upload or test-sign it.
   Before authorizing the native jobs, have the approved test-signing process stage signed
   **copies** of this run's `bundle-input` packages under `<staging>\<run-key>\signed\x64.msix`
   and `signed\arm64.msix`. Do not replace the unsigned originals. The workflow never signs
   anything or changes a trust store. Each native job checks the pinned upload, ledger and
   package hash and calls `Invoke-StoreTargetQualification.ps1` to install, launch, verify
   the process architecture and run `appcert.exe test`. The launcher also checks the installed
   main window's DPI context against `DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2` and records
   `WindowDpiAwareness`. A runtime match does not override a WACK warning or failure.
   x64 then ARM64 append separate reports.
4. The controller runs `Test-StoreQualification.ps1` on both installed records, both signed
   test copies, the actual WACK XML and the original unsigned upload. Missing, skipped,
   failed, partial or mismatched evidence stops promotion. A changed `master` tip invalidates
   the attempt. The only submission file is
   `<qualified-root>\<run-key>\MediaMatch.msixupload` from the successful
   **Qualify Store upload &lt;SHA-256&gt;** job. Ignore `.pending-*` directories. Never submit
   from staging, from a build-only run, or from the `1.0.0.0` rehearsal.
5. Before manual Partner Center submission, recheck the run, current `master`, and
   `(Get-FileHash -LiteralPath '<qualified file>' -Algorithm SHA256).Hash` against that
   job's digest. Do not rebuild after WACK. Any source, package, identity, version or
   upload-byte change requires a new complete run. The separate [Velopack draft workflow](../../scripts/release/README.md#release-workflow)
   also verifies the successful Store run ID and digest before creating any draft. WACK
   does not certify Velopack or replace direct-channel tests. Partner Center certification
   and publication are separate owner decisions; restrict dashboard submission permissions
   to release owners. GitHub cannot prevent an owner manually uploading a different file.

### Provision before enabling the workflow

Restrict the `store-wack-build` and `store-wack-native` GitHub environments to `master`
and authorized approvals. Use dedicated one-job runners and encrypted, ACL-restricted
private storage: do not connect a persistent release runner, a personal PC or a developer
Surface to this public repository. Do not expose private reports, signed test copies,
certificates or the upload as public Actions artifacts. Release operators may read the
qualified handoff; only the trusted controller may write it. Keep raw staging private.

For each approved queued job, the trusted host provisions an ephemeral runner labelled
`store-<run-id>-<attempt>-<job-id>` plus `self-hosted` and its role (`store-controller`,
`store-win11-x64` or `store-win11-arm64`). Jobs use IDs `package`, `x64`, `arm64` and
`qualify`. Validate the queued run's repo, workflow, branch, SHA, job and approval on
the host **before** minting a just-in-time runner registration. Configure an administrator-owned
copy of [`Assert-RunnerLease.ps1`](../../infra/store-wack/Assert-RunnerLease.ps1) as
`ACTIONS_RUNNER_HOOK_JOB_STARTED` outside the checkout. The host writes the exact authorized
`{"sha":"<40 hex>","job":"x64","runId":"<id>","attempt":"1"}` to
`%ProgramData%\MediaMatch\Qualification\runner-lease.json`; runners may read but not
modify the hook or lease. The hook rejects other jobs before checkout. Labels alone
are not authorization. Destroy the runner and reset the disposable guest after the job.
If trusted one-shot infrastructure is unavailable, the release stays blocked.

| Runner setting | Provisioning contract |
|---|---|
| `MEDIAMATCH_STORE_STAGING_ROOT` | Existing private run storage accessible on all three machines. Pin/retain the original packages and build ledger; restrict native writes to the run's evidence. |
| `MEDIAMATCH_STORE_RESERVATION_FILE` | Read-only owner-managed JSON with strings `PackageName`, `Publisher`, `DisplayName`, `PublisherDisplayName`, `PackageFamilyName`, `StoreId` for the actual Media Match reservation. No secrets. |
| `MEDIAMATCH_STORE_QUALIFIED_ROOT` | Separate existing private directory, controller-only write access. Never expose a staged file as qualified. |
| `MEDIAMATCH_STORE_PDBCMF`, `MEDIAMATCH_STORE_MAKEAPPX` | On the build controller, absolute paths to approved x64 MSVC/SDK tools; install the repo's pinned .NET SDK and provide access to its approved NuGet feed. |
| `MEDIAMATCH_STORE_SIGNTOOL` | Absolute SDK `signtool.exe` on both native targets and verifier; provision trust for the approved test signer out of band. |
| `MEDIAMATCH_STORE_APPCERT`, `MEDIAMATCH_STORE_ATTESTATION`, `MEDIAMATCH_DISPOSABLE_TARGET_ID` | Absolute SDK `appcert.exe`, trusted disposable-target attestation file and matching machine marker on each native target (see below). Use a clean interactive Windows 11 client of the requested native architecture, not session zero. |

Keep the staging log `<run-key>-<stage>.log` and evidence on private storage when diagnosing
a failure. A queued job without a runner or an unapproved environment is **not** a pass.
Use the direct script examples below for diagnostics; they cannot authorize a release.

## Artifact contract

The bundle builder's `ArtifactRoot` must contain:

- `MediaMatch.msixupload` — exact upload candidate.
- `MediaMatch.msixbundle` — the exact unsigned bundle in the upload. Both
  entries must be application packages, not resource packages. The bundle
  and both packages must use the owner-confirmed version, not MakeAppx's
  default timestamp version.
- `bundle-input\*.msix` — exactly one x64 and one ARM64 unsigned package.
- One `.appxsym` under each architecture output directory (`win-x64` and
  `win-arm64`), both included in the upload.
- `store-build-evidence.json` — source/build provenance and SHA-256 for the
  two packages, two symbol files, bundle, and upload.
- `qualification.json` — reserved-build qualification manifest generated by
  `pack-store-bundle.ps1`, with source, build, reservation, upload hash, and an
  initially empty `Targets` array.

The verifier requires build evidence to include `SourceSha`, `RunId`,
`SourceDirty`, `LocalValidation`, `PackageName`, `DisplayName`, `Publisher`,
`PublisherDisplayName`, `Version`, `PackageFamilyNameOwnerSupplied`,
`StoreIdOwnerSupplied`, and a `Files` array containing exactly those six artifacts as
`{ "Name": "...", "Sha256": "..." }`. It fails closed if any value or hash is
absent or mismatched. `RunId` must match the qualification record's exact
`BuildRun`; a local build without a run ID is not sufficient provenance.

## Qualification evidence

Use the builder-generated `qualification.json`; do not recreate or edit its
identity fields manually. It identifies the exact `SourceCommit`, `BuildRun`,
`StoreId`, `PackageFamilyName`, `PackageVersion`, and `UploadSha256`, and
starts with an empty `Targets` array. The target runner appends one result per
architecture. The verifier requires exactly two target records. Each target
records:

- `Architecture`, `HostArchitecture`, `ProcessArchitecture`.
- `PackageFamilyName`, `PackageFullName`, `PackageVersion`,
  `UploadPackageSha256`.
- `WackInputPackage` (a relative path), `WackInputPackageSha256`, and
  `InstalledPackageSha256` (the hash of the exact signed package supplied to
  Add-AppxPackage and recorded with the installed package full name).
- `InstallVerified`, `FirstLaunchPassed`.
- `WackVersion`, `WackReport` (relative path), `WackReportSha256`,
  `WackExitCode`, report-derived WACK metadata, `Checks`, and `Findings`.

The WACK input must be a locally test-signed copy of the exact unsigned upload
package. The shared signed-package check requires all non-signature entries
except `[Content_Types].xml` to be byte-identical; that XML may differ only by
one exact `/AppxSignature.p7x` override with content type
`application/vnd.ms-appx.signature`. It then verifies the signature with
Windows SDK `signtool.exe verify /pa /v`; a signature entry alone is never
trusted. Keep signed inputs separate from the `.msixupload`; never upload
them.

The WACK parser reads metadata from `REPORT` attributes and tests from nested
`TEST` attributes plus their `RESULT` child. `APP_NAME` is checked as package
identity (not display name); `APP_VERSION` is the package version. `VERSION`
is recorded as the WACK report/toolset version, `OSVERSION` as the tested OS
version, and `TOOLSET_ARCHITECTURE` as report metadata only—not proof of target
architecture. `PARTIAL_RUN` must be `FALSE`. Native architecture is instead
verified from the installed package and launched process on the disposable
host. Any failed test or WACK finding fails the clean-evidence gate.

## Disposable-target install and WACK

The target runner is deliberately opt-in and does not sign packages or install
certificates. Pre-provision a disposable Windows VM with the test-signing
certificate already trusted, set the machine-level environment variable
`MEDIAMATCH_DISPOSABLE_TARGET_ID`, and provision an attestation JSON file at
`%ProgramData%\MediaMatch\Qualification` for the dedicated test user:

```json
{
  "IsDisposable": true,
  "TargetId": "<same value as MEDIAMATCH_DISPOSABLE_TARGET_ID>",
  "AuthorizedUserSid": "<dedicated test user's SID>",
  "AuthorizedUserProfile": "<dedicated test user's profile path>",
  "AuthorizedActions": ["Install", "FirstLaunch", "Wack"]
}
```

The script additionally requires an explicit authorization switch and exact
confirmation phrase. It refuses non-VM hosts, architecture mismatches, an
existing app installation for any user, pre-existing evidence outputs,
untrusted signatures, and non-matching package identity/display name. It
installs only in the attested current user, launches the packaged app, checks
the app process architecture with `IsWow64Process2`, runs `appcert.exe test`
(not `appcert.exe reset`), validates the actual WACK XML, and appends the
report-derived target record. Failed WACK results are preserved when the
report is parseable; malformed reports are retained for review but do not
produce a passing target record.

Run once on a native x64 VM and once on a native ARM64 VM. Example (use the
actual reserved identity, signed package, SDK paths, and evidence values):

```powershell
.\scripts\release\Invoke-StoreTargetQualification.ps1 `
    -UnsignedPackage '<ArtifactRoot>\bundle-input\<x64 package>.msix' `
    -SignedPackage '<test-signed x64 package>.msix' `
    -EvidenceDirectory '<ArtifactRoot>' `
    -QualificationEvidence '<ArtifactRoot>\qualification.json' `
    -Architecture x64 `
    -ExpectedPackageName '<reserved Identity/Name>' `
    -ExpectedDisplayName '<reserved display name>' `
    -ExpectedPublisher '<reserved Identity/Publisher>' `
    -ExpectedPublisherDisplayName '<reserved PublisherDisplayName>' `
    -ExpectedVersion '<Major.Minor.Build.0>' `
    -ExpectedPackageFamilyName '<reserved package family name>' `
    -ExpectedUploadPackageSha256 '<SHA-256 of exact unsigned architecture package>' `
    -ExpectedUploadSha256 '<SHA-256 of exact .msixupload>' `
    -SourceCommit '<40-character source SHA>' `
    -BuildRun '<exact build-run identifier>' `
    -StoreId '<reserved 12-character Store product ID>' `
    -SignToolPath '<Windows SDK>\signtool.exe' `
    -AppCertPath '<Windows SDK>\appcert.exe' `
    -DisposableTargetAttestation '<attestation.json>' `
    -TargetId '<pre-provisioned target ID>' `
    -AuthorizeDisposableTarget `
    -Confirmation 'INSTALL-AND-RUN-WACK ON DISPOSABLE TARGET'
```

The `-WhatIf` option runs preflight checks without installing, launching, or
running WACK. The target runner writes the exact signed package copy, XML
report, tool versions, report hash, and report-derived checks/findings into
the evidence directory. It does not reset WACK, change trust stores, sign,
submit, or use an interactive WACK GUI.

After the first VM appends its target result, transfer the **entire** evidence
directory to the second disposable VM using an organization-approved
encrypted transfer method (for example, encrypted removable media or a
managed encrypted file-transfer service). Keep access restricted; the
directory contains test-signed package inputs and reports. Do not send it
through public links or unencrypted shares. On receipt, verify the upload and
package SHA-256 values against `qualification.json` and the builder evidence
before running the second target; preserve the first target's report, signed
input, and manifest record unchanged.

## Run the read-only verifier

Supply the real identity values from the MediaMatch Partner Center reservation
and exact output paths; do not infer them from another product. The package
paths must point to the two files under `bundle-input`:

```powershell
$artifactRoot = '<builder ArtifactRoot>'
$qualificationEvidence = '<qualification evidence JSON>'
$x64Package = '<ArtifactRoot>\bundle-input\<x64 package filename>'
$arm64Package = '<ArtifactRoot>\bundle-input\<ARM64 package filename>'

.\scripts\release\Test-StoreQualification.ps1 `
    -Upload "$artifactRoot\MediaMatch.msixupload" `
    -ExpectedBundle "$artifactRoot\MediaMatch.msixbundle" `
    -BuildEvidence "$artifactRoot\store-build-evidence.json" `
    -Evidence $qualificationEvidence `
    -ExpectedPackageName '<reserved Identity/Name>' `
    -ExpectedDisplayName '<reserved display name>' `
    -ExpectedPublisher '<reserved Identity/Publisher>' `
    -ExpectedPublisherDisplayName '<reserved PublisherDisplayName>' `
    -ExpectedPackageFamilyName '<reserved MediaMatch package family name>' `
    -ExpectedVersion '<Major.Minor.Build.0>' `
    -ExpectedSourceCommit '<40-character source SHA>' `
    -ExpectedBuildRun '<exact build-run identifier>' `
    -ExpectedStoreId '<reserved 12-character Store product ID>' `
    -ExpectedX64Package $x64Package `
    -ExpectedArm64Package $arm64Package `
    -ExpectedX64Symbols "$artifactRoot\win-x64\<x64 .appxsym filename>" `
    -ExpectedArm64Symbols "$artifactRoot\win-arm64\<arm64 .appxsym filename>" `
    -SignToolPath '<Windows SDK>\signtool.exe'
```

The verifier checks the upload contains exactly one bundle and the two
architecture-specific symbol files, each matching its build artifact
byte-for-byte. The bundle matches the sibling bundle byte-for-byte, contains
exactly the expected x64 and ARM64 packages, and each embedded package matches
its build input. It invokes the existing payload validator for both unsigned
inputs, verifies trusted signatures, parses each WACK XML report, and requires
report identity, architecture, every test result, and findings to match the
evidence. It is read-only and does not install, sign, launch WACK, access a
user package profile, or alter the machine. Only any signing workflow that
cannot be automated remains a handoff step; the WACK CLI path is automated.
