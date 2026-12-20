# Qualify one Store upload locally (#247)

**Start with preflight. It neither installs the app nor runs WACK.** This is QA
for the reserved Media Match MSIX from [#246](https://github.com/swigerb/MediaMatch/issues/246),
not the GitHub Velopack installer. Do not rebuild, sign, publish, or submit
anything with this procedure. Fixture test results are not qualification results.

## 1. Bind the input bytes

Obtain the unsigned `.msixupload`, its `.msixbundle`, and both separate `.msix`
build outputs from **one reviewed packaging run and attempt**. Record the
following private JSON receipt from that run's retained provenance. Field names
below are the qualification input contract, not a required packer output format.
Do not generate expected hashes from whatever files happen to be on the test
machine: hashes prove equality to the receipt, not the receipt's provenance.

```json
{
  "sourceSha": "<40 lowercase hex digits>",
  "buildRunId": "<decimal run id>",
  "runAttempt": "<decimal attempt>",
  "name": "<reserved Identity/Name>",
  "publisher": "<exact reserved Identity/Publisher>",
  "familyName": "<owner-confirmed package family name>",
  "version": "<Major.Minor.Build.0>",
  "sha256": {
    "upload": "<64 hex digits>", "bundle": "<64 hex digits>",
    "x64": "<64 hex digits>", "arm64": "<64 hex digits>"
  }
}
```

In native PowerShell 7.4+ on Windows, set the paths to the actual inputs:

```powershell
$qa = '.\scripts\release\Invoke-StoreQualification.ps1'
$inputs = @{
    Receipt = '.\inputs\run.json'; Upload = '.\inputs\candidate.msixupload'
    Bundle = '.\inputs\candidate.msixbundle'
    X64 = '.\inputs\x64.msix'; Arm64 = '.\inputs\arm64.msix'
}
& $qa @inputs
```

The script hashes the input files, streams the bundle out of the upload **for
comparison only**, checks the manifest and both nested package hashes, and
runs the existing reserved-identity `Test-StorePayload.ps1` on both exact
packages. Root `resources.pri` / `MediaMatch.App.pri` hashes or absence are
recorded per architecture; **presence is not proof of a runtime lookup**.
No installable files are extracted. A placeholder identity is not accepted.
For an offline regression run, use `Invoke-Pester .\tests\ci\store-qualification.Tests.ps1`
from the repo root in native x64 `pwsh`. The suite makes synthetic archives and
XML; it does not invoke the installed kit or deploy any package.

## 2. Run one lane in a disposable guest, only with approval

Never run the execution switch on a shared workstation. Use a clean, authorized
Windows 11 Hyper-V guest, private local disk, synthetic user/media, no existing
MediaMatch install or profile, and an active elevated **native** PowerShell
session. Use a different fresh guest for each lane. The operator, not this
script, provisions the guest and the Windows SDK kit. A VM model check is not
proof that a VM is disposable or that anyone authorized its use.

| Lane | Guest | What the script observes |
|---|---|---|
| `InstalledX64` | x64 | Current-user install; installed identity/version; CLI WACK by package full name; activation and native process identity/architecture |
| `StaticArm64` | x64 | CLI WACK by ARM64 package path; **only the checks present in the XML**, no native install/launch claim |
| `InstalledArm64` | ARM64 | Current-user install, identity, activation and native process architecture; **no WACK claim** |

Supply a **separate already-trusted signed test derivative** for the selected
architecture. Its file hash is different from the unsigned upload member's.
Preflight compares every original part, including the block map and payload;
only the signature part and its OPC content-type registration may be added.
If the signer changed another part, stop. No private key, certificate input,
trust change or signing tool is needed or accepted. Never submit the derivative.
If no acceptable derivative exists, stop after unsigned preflight.

```powershell
$lane = 'InstalledX64'
$copy = '.\inputs\install-copy.msix'
& $qa @inputs -Lane $lane -SignedCopy $copy   # still preflight only
```

The owner supplies a separate private approval JSON with `guestUuid`
(that guest's `Win32_ComputerSystemProduct.UUID`), `lane`, `receiptSha256`,
`signedCopySha256`, and `expiresUnix` (UTC epoch seconds, future and within
24 hours). Bind these to the reviewed inputs **before execution**; do not
self-approve a machine by reading back its own UUID. Keep this file private.
The guards prevent common targeting mistakes; they do not authenticate the
operator or replace control of the guest and evidence files.

Only inside the approved guest, choose a **nonexistent** evidence directory
under an existing private local parent. Nothing is removed or overwritten:

```powershell
$run = @{
    Lane = $lane; SignedCopy = $copy; ExecuteOnApprovedGuest = $true
    GuestApproval = '.\private\approval.json'; EvidenceDirectory = '.\private\new-run'
}
& $qa @inputs @run -WhatIf   # byte validation; no guest actions
& $qa @inputs @run           # guest only; appcert CLI reset/test in WACK lanes
```

The script does not uninstall, reset a profile, close another process, change
VM configuration or adjust Windows trust. WACK itself can deploy/launch during
testing. A failed/interrupted run can leave the test app installed: preserve
the evidence and have the owner discard the guest. Do not rerun in a dirty
guest. Activation proves a native process was observed, not that the UI worked.

## 3. Review the private evidence

Keep `qualification.json` and (WACK lanes only) the actual `wack.xml` together.
The JSON records the source/run and artifact hashes, guest build/architecture,
installed/process observations where applicable, kit version, exit code,
report digest and each reported test result. Failure leaves an incomplete
summary when possible. A missing, partial, mismatched, nonzero-exit or failed
result is **not** accepted; no automatic exception for optional failures.

To recheck a completed record on the QA machine **without deployment**, use
the same inputs, lane and derivative. Review authentic evidence transferred
privately from the approved guest, not untrusted or hand-edited JSON/XML:

```powershell
& $qa @inputs -Lane $lane -SignedCopy $copy -VerifyEvidenceDirectory '.\private\new-run'
```

Retain raw XML privately for findings; WACK may include local paths or create
companion files. Share only redacted findings/checks and digests, not raw logs,
machine IDs, personal paths/screens, signed packages or private keys. Any change
to the source run, attempt or package bytes requires new matching evidence.
Neither replay nor a local WACK result is Store certification.

## Remaining: owner and independent review

- [ ] Qualify the actual #246 upload. Record the three lanes separately; run
  native Snapdragon checks on authorized hardware/a suitable native environment.
  An x64 static report cannot fill a native ARM64 gap.
- [ ] In the installed app, verify first launch, file/folder pick, Explorer
  drop, keyless matching, exact reviewed plan, dry-run, Copy/Move, conflict
  refusal and undo on synthetic media. Check keyboard, screen reader, High
  Contrast and both window extremes. Capture only approved synthetic listing UI.
- [ ] Inspect the installed package's PRI maps and verify which resource is
  resolved for one file and multiple files in a non-English locale. English
  fallback text and Velopack results are not proof for MSIX.
- [ ] Test Store-managed upgrade, settings/history persistence, uninstall and
  safe channel switching/coexistence without cross-updates, media loss or
  erasing the other channel's data. Do not do these on a shared machine.
- [ ] Resolve findings or record owner-accepted exceptions explicitly outside
  the automated result. Repeat affected checks on changed bytes; obtain the
  independent UX/QA verdict before any owner submission decision.

References: [#247](https://github.com/swigerb/MediaMatch/issues/247),
[PodWin same-run model](https://github.com/swigerb/PodWin/blob/cc67fcd44274252971e03188270d204d3ee9aaee/docs/distribution/store-submission-runbook.rst),
[Microsoft WACK CLI](https://learn.microsoft.com/windows/uwp/debug-test-perf/windows-app-certification-kit#validate-your-windows-app-using-the-windows-app-certification-kit-from-a-command-line),
[Store readiness checklist](https://learn.microsoft.com/windows/apps/publish/store-readiness-checklist).
