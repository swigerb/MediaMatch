# STATUS: SCOUT RUN REQUIRED (MINIMAL SCOPE — 7 CHECKS)

> **STOP — no authorized installer.** [Kit `1d128272` withdrawn](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7894685112) after a [delayed refresh enabled Apply with zero visible sources](../kobayashi/20261219/README.md#delayed-refresh). Do not transfer the kit or run any command below. Wait for a replacement guide, reviewed head and new hashes. Never use an older copy.
>
> **Completion log — 21 December 2026 UTC: 0/7 watched passes. All seven are BLOCKED.** No transfer or installation. [Independent review rejected `51ecb337`, `50266e3a` and `cedce012`](../kobayashi/20261219/README.md#final-v-safety-decision). The first two packages are quarantined. The third has no installer. A and B await approved bytes, clean guests and a maintainer witness. C also needs the original preview.9. See [owner decisions](../MAINTAINER-DECISIONS.md).
>
> **Working on the Microsoft Store instead?** Use the [separate WACK guide](https://github.com/swigerb/MediaMatch/blob/f37999acf5f5174ec35454fd8dc554d9fc688d1c/docs/distribution/validate-on-another-pc.md). Tool discovery is safe without a package. Stop before installation without an approved test account, the designated reserved build, independent hashes and an approved test-signed copy. The [synthetic 1.0.0.0 build](../kobayashi/20261219/README.md#store-packaging-rehearsal) is not that build. Neither a local diagnostic nor Store qualification completes a Velopack row.

**Velopack only: Windows 11 x64, watched by the maintainer.** This list replaces the broad task list in the old kit. Preserve [the 131-file preflight](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7868254986). Do **not** repeat preflight as a run, retest ARM64/Surface, reset a personal device, rerun Squad checks, test UX branches or use this procedure to certify Store packages. Seven assignments are **not** seven passes or a waiver of the other original rows.

The [engineering replays](../kobayashi/20261219/README.md#corrected-x64-candidate) do not verify installed behavior. Never use the original V, an intermediate repair, [#254](https://github.com/swigerb/MediaMatch/pull/254), or an earlier return template.

<details>
<summary>Disabled historical procedure and return format. Do not execute, transfer or certify these bytes.</summary>

## Withdrawn target for every row (historical only)

[PR #215](https://github.com/swigerb/MediaMatch/pull/215), `swigerb-integration-1-1`, source `1d128272665105de71c80bf641da5742c7db9a48`, tree `3e1ad91f9a96a57702c65f4b4cac0041fec1739c`. Unsigned `MediaMatch.Desktop`, `win-x64`, installed EXE and DLL ProductVersion **`1.0.0+1d128272665105de71c80bf641da5742c7db9a48`**.

The former kit `artifacts\private-v-1d128272\PC-X64` is quarantined. The hashes below identify **prohibited** bytes. A matching PR head is not permission to use them. The maintainer must replace this guide, including all identity checks and return paths, before any new run.

Use three independent clean disposable Windows 11 x64 images A/B/C, not Windows Sandbox or the protected review runner. Require PowerShell 7, Process Monitor, working Narrator audio and an approved private return location. Keep GitHub access outside. No credentials, real libraries, host profile edits, policy changes, or opening, moving or deleting existing user data. Stop on unexpected paths, missing witness, mismatched bytes, policy refusal or missing observation. Preserve partial results. On a failure capture the first error and pause for the maintainer.

The archived procedure assumed **non-elevated** PowerShell on each fresh guest, before any install. Only the disposable guest account receives the two overrides, so Settings-driven uninstall inherits them. Sign out and back in **before** starting capture.

```powershell
throw 'STOP: this installer is withdrawn. Obtain the current approved handoff before running any checks.'
<#
$ErrorActionPreference = 'Stop'
$os = Get-CimInstance Win32_OperatingSystem
if ($os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000) { throw 'Windows 11 client required' }
if ((Read-Host 'In the approved disposable guest console, type DISPOSABLE-X64; otherwise press Enter') -cne 'DISPOSABLE-X64') { throw 'Stopped before changing the profile' }
if ($env:PROCESSOR_ARCHITECTURE -ne 'AMD64' -or $env:MEDIAMATCH_SETTINGS_DIR -or $env:MEDIAMATCH_LOG_DIR) { throw 'Wrong guest or existing overrides' }
foreach ($p in 'C:\MM-QA-215',"$env:LOCALAPPDATA\MediaMatch","$env:LOCALAPPDATA\MediaMatch.Desktop") {
    if (Test-Path -LiteralPath $p) { throw 'Not clean; stop without changing it' }
}
$setup = 'C:\Kit\candidate\MediaMatch.Desktop-win-x64-Setup.exe'
if ((Get-FileHash $setup).Hash -ne 'F3A7F55F0BFC766DA17D6FD879FD438D3B99069F3E8BD1F717BC797D24257E75' -or
    (Get-Item $setup).Length -ne 117038110 -or (Get-AuthenticodeSignature $setup).Status -ne 'NotSigned') { throw 'Wrong Setup' }
$package = 'C:\Kit\candidate\MediaMatch.Desktop-1.0.0-win-x64-full.nupkg'
if ((Get-FileHash $package).Hash -ne 'C04C51B844C45AA989509ED029C34308BE3C22CC321EFFC6AEC41CAA3E16A01E' -or
    (Get-Item $package).Length -ne 109421086) { throw 'Wrong package' }
$root = 'C:\MM-QA-215'
foreach ($dir in 'media','out','MediaMatch-profile\settings','MediaMatch-profile\logs') {
    New-Item -ItemType Directory -Path "$root\$dir" -Force | Out-Null
}
[Environment]::SetEnvironmentVariable('MEDIAMATCH_SETTINGS_DIR',"$root\MediaMatch-profile\settings",'User')
[Environment]::SetEnvironmentVariable('MEDIAMATCH_LOG_DIR',"$root\MediaMatch-profile\logs",'User')
#>
```

After sign-in the second block prepares the fixture. **B only** needs a synthetic sentinel before the trace baseline. Never seed A or C.

```powershell
throw 'STOP: withdrawn kit. No guest preparation authorized.'
<#
$ErrorActionPreference = 'Stop'
$root = 'C:\MM-QA-215'
if ($env:MEDIAMATCH_SETTINGS_DIR -ne "$root\MediaMatch-profile\settings" -or $env:MEDIAMATCH_LOG_DIR -ne "$root\MediaMatch-profile\logs") { throw 'Isolation missing' }
$imageId = Read-Host 'Disposable guest image (A, B or C)'
if ($imageId -cnotin 'A','B','C') { throw 'Unknown guest image' }
if ($imageId -ceq 'B') {
    New-Item -ItemType Directory "$env:LOCALAPPDATA\MediaMatch"
    Set-Content "$env:LOCALAPPDATA\MediaMatch\sentinel.txt" 'synthetic'
}
$setup = 'C:\Kit\candidate\MediaMatch.Desktop-win-x64-Setup.exe'
$app = "$env:LOCALAPPDATA\MediaMatch.Desktop\current"
Copy-Item 'C:\Kit\fixtures\Breaking.Bad.S01E01.1080p.mp4' "$root\media"
if ((Get-FileHash "$root\media\Breaking.Bad.S01E01.1080p.mp4").Hash -ne 'A55104E199EDDF7831FE514E03D83A806AB41F9483435370550FC21294839EA8') { throw 'Wrong synthetic fixture' }
function Confirm-CandidateV {
    if ((Get-FileHash $setup).Hash -ne 'F3A7F55F0BFC766DA17D6FD879FD438D3B99069F3E8BD1F717BC797D24257E75') { throw 'Setup changed' }
    foreach ($ext in 'exe','dll') {
        $v = (Get-Item "$app\MediaMatch.App.$ext").VersionInfo.ProductVersion
        if ($v -ne '1.0.0+1d128272665105de71c80bf641da5742c7db9a48') { throw "Wrong version: $v" }
        $v
    }
    $identity = ([xml](Get-Content "$app\sq.version" -Raw)).package.metadata
    if ($identity.id -ne 'MediaMatch.Desktop' -or $identity.version -ne '1.0.0' -or $identity.channel -ne 'win-x64') { throw 'Unexpected package identity' }
}
function Show-ProfileState {
    [DateTime]::UtcNow.ToString('o')
    foreach ($path in "$env:LOCALAPPDATA\MediaMatch","$env:LOCALAPPDATA\MediaMatch\sentinel.txt",
        "$env:LOCALAPPDATA\MediaMatch.Desktop",$env:MEDIAMATCH_SETTINGS_DIR,$env:MEDIAMATCH_LOG_DIR) {
        if (Test-Path -LiteralPath $path) {
            Get-Item -LiteralPath $path | Select-Object Name,Length,CreationTimeUtc,LastWriteTimeUtc
        } else { "$(Split-Path $path -Leaf): absent" }
    }
    Get-ChildItem $env:MEDIAMATCH_LOG_DIR -File | Select-Object Length,CreationTimeUtc,LastWriteTimeUtc
}
#>
```

**Before any Setup**, run `Show-ProfileState`. The approved observer starts ProcMon and saves filter `PR215-profile-paths`: Path begins with each of `C:\MM-QA-215\MediaMatch-profile`, the expanded `%LOCALAPPDATA%\MediaMatch` and `%LOCALAPPDATA%\MediaMatch.Desktop` (Include). Leave **Drop Filtered Events** off to check other destinations and parent processes. Capture continuously through exit, flush and removal. Keep the PML and filter private. Mark each startup, Match, plan, Apply, Undo, exit and uninstall boundary with UTC, image, PID, parent, operation and relative destination. Run `Show-ProfileState` before, during and after removal. Include `Update.exe` and any hook process. Attribute writes from observed destinations, never environment dumps. Missing trace, positive log or attribution = BLOCKED; unintended writes = FAIL. The maintainer witnesses unsigned launches, not a policy bypass.

## Archived sequence (blocked)

**Disposable Copy or Move, only where called for below:** In Settings > Output folders > Series and anime output folder, browse to `C:\MM-QA-215\out`, then **Save settings**. On Home > Rename, use Add files for `C:\MM-QA-215\media\Breaking.Bad.S01E01.1080p.mp4`. Choose **Copy or Move before Match**. Changing the action invalidates the preview. Choose Datasource > TV Episodes > TVmaze, invoke Match, and require Breaking Bad (169), S01E01 Pilot. Open **Test Plan** and verify the destination is a new file below `out`, not beside the input. Stop on any other destination or conflict. Obtain approval before each Apply. Record `Get-FileHash "$root\media\Breaking.Bad.S01E01.1080p.mp4"` before Apply and `Get-ChildItem "$root\out" -File -Recurse | Get-FileHash` after. Copy leaves the source, Move removes it; the destination must match the original hash. When instructed to undo, use Undo Batch and require the original hash back at source and only the reviewed output removed. Clear the list and reload before the next action.

| Image / ID | Why Scout is needed | Action and exact pass condition | Mark one |
|---|---|---|---|
| A / T0 | Only fresh Setup includes the installer and first automatic launch. | Run `& $setup`, wait for the first window, run `Confirm-CandidateV`. Require both versions, one 1.0.0 Installed apps entry, working shortcut, no load error and no default profile. Save `T0.png`. | [ ] PASS [ ] FAIL [ ] BLOCKED |
| A / U-D | Writer attribution needs an uninterrupted trace starting before Setup. | Require a new isolated startup log. Run the disposable procedure above for Copy and Move separately, undo each. Mark phases including exit/flush. Require isolated log growth, restored bytes, no default write and attributable writers. Retain a final reviewed disposable Copy for uninstall. Save `U-D.png`. | [ ] PASS [ ] FAIL [ ] BLOCKED |
| A / U-39 | Synthetic drops cannot prove Explorer delivery. | Clear the list. In Explorer create a folder containing a copy of the fixture, a `.txt` and an empty folder. Have the maintainer physically drop that folder, unsupported-only and empty folders, then a mixed file/folder selection on Rename. Require each supported path once, unchanged disk, no extra rows and `No new supported media files were found in the dropped items.` for unsupported/empty input. Save `U-39.png`. | [ ] PASS [ ] FAIL [ ] BLOCKED |
| A / U-NAR | UIA cannot establish what was heard. | Run the fixture block below. Start Narrator with Win+Ctrl+Enter, default verbosity. With the list initially empty, Add folder `500-files`, Select all files > Remove selected, repeat without restarting. Hear `Rename: 500 file(s) loaded` and `Rename: No files loaded. Add files to begin.` once each per cycle, no bursts. Complete the History speech steps below, then stop Narrator. Save `U-NAR.png` and `narrator\U-NAR.txt` with UTC and verbatim speech. Silence with working audio fails. | [ ] PASS [ ] FAIL [ ] BLOCKED |
| A / T17-absent | Only traced removal on a pristine image proves absence. | Save settings, confirm isolated `settings.json` and `undo.json` exist, exit normally. Settings > Apps > Installed apps > Media Match > Uninstall. Require no default directory at any point, app and shortcut gone, both isolated files retained. Save `T17-absent.png`. | [ ] PASS [ ] FAIL [ ] BLOCKED |
| B / T17-seeded | A separate sentinel baseline is incompatible with A. | Record seed metadata, start observer, run `& $setup`, then `Confirm-CandidateV`. Save a setting and make one approved disposable Copy as above. Exit and uninstall as on A. Same removal and retention requirements; seed file and directory metadata must never change. Save `T17-seeded.png`. | [ ] PASS [ ] FAIL [ ] BLOCKED |
| C / U-UP | Only an in-place upgrade proves continuity. | Use the preview block below, **never uninstall first**. Require a single preview.9 Installed apps entry. Use the output folder as the one changed setting, make one reviewed Copy, record source and output hashes and History ID, close. Run `Get-FileHash "$env:MEDIAMATCH_SETTINGS_DIR\settings.json"` and inventory `Get-ChildItem "$env:LOCALAPPDATA\MediaMatch.Desktop" -Recurse` privately. Run `& $setup`, accept repair if offered, record if absent, run `Confirm-CandidateV`. Require unchanged setting, same History ID, Undo removing only the copy, unchanged source hash, one 1.0.0 entry, no rollback sibling, shortcut reopening the corrected build. Uninstall as on A; no regression from the profile observation immediately after preview. Save `U-UP.png`. | [ ] PASS [ ] FAIL [ ] BLOCKED |

```powershell
throw 'STOP: withdrawn kit. No fixture run authorized.'
<#
# A only, at U-NAR
$batch = New-Item -ItemType Directory "$root\media\500-files"
1..500 | ForEach-Object { Set-Content ($batch.FullName + ('\Show.S01E{0:000}.mkv' -f $_)) 'x' }
if ((Get-ChildItem $batch.FullName -File).Count -ne 500) { throw 'Wrong fixture count' }
New-Item -ItemType Directory "$root\out\second","$root\out\third" | Out-Null
#>
```

**A / U-NAR, History speech (#191):** Leave the last U-D Copy in place. Make two separate reviewed Copies of the original fixture, setting the series output to `out\second` then `out\third`. In History search for `Breaking`, select the newest session, choose **Revert Selected** and confirm. On the second session repeat. Expect `Reverted 1 operation.` and the result state each time; Space opens and closes the details. Keep the filter and select the remaining Copy. In a second guest PowerShell hold the lock below. Confirm **Revert Selected** once; wait for the error or 60 seconds before releasing. Require uninterrupted `Revert error: History is busy. Wait a moment, then try again.`, no private path or stale success, usable focus in History, unchanged last Copy and retained filter. Record the final spoken control for each outcome.

```powershell
throw 'STOP: withdrawn kit. No History run authorized.'
<#
if ($env:MEDIAMATCH_SETTINGS_DIR -ne 'C:\MM-QA-215\MediaMatch-profile\settings') { throw 'Wrong guest profile' }
$lock = [IO.File]::Open("$env:MEDIAMATCH_SETTINGS_DIR\undo.json.lock",'OpenOrCreate','ReadWrite','None')
try { Read-Host 'Press Enter only after observing the error or waiting 60 seconds' } finally { $lock.Dispose() }
#>
```

```powershell
throw 'STOP: withdrawn kit. Do not install the preview or start an upgrade.'
<#
# C only. Maintainer supplies Candidate S (1d674fc83ee331791ecc4bfc86f12456489bf206)
# separately at this path. Missing or different = BLOCKED, never substitute V5.
$preview = 'C:\preview9\MediaMatch.Desktop-win-x64-preview-Setup.exe'
if ((Get-FileHash $preview).Hash -ne '9974321C18DEB1DB7EF85BF0B0BE7E1752D43631DD8ED93F88D29874080A4C0F' -or
    (Get-Item $preview).Length -ne 117017883) { throw 'Wrong preview' }
& $preview
Read-Host 'Wait for automatic launch, then press Enter'
if ((Get-Item "$app\MediaMatch.App.exe").VersionInfo.ProductVersion -ne '0.3.0-preview.9+1d674fc83ee331791ecc4bfc86f12456489bf206') { throw 'Wrong preview version' }
Test-Path "$env:LOCALAPPDATA\MediaMatch"
#>
```

## Archived return contract (blocked)

On the trusted reporting PC initialize **one** new folder for A/B/C. No earlier kit template is needed. Checkpoint **before each reset** via approved private transfer.

```powershell
throw 'STOP: withdrawn kit. Do not create a return for this identity.'
<#
$ErrorActionPreference = 'Stop'
$runId = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')
$run = "D:\MediaMatch_Scout\Returns\docs\validation\scout\candidate-v-1d128272\PC-X64\$runId"
New-Item -ItemType Directory $run | Set-Location
$rows = foreach ($id in 'T0','U-D','U-39','U-NAR','T17-absent','T17-seeded','U-UP') {
    $image = switch ($id) { 'T17-seeded' {'B'} 'U-UP' {'C'} default {'A'} }
    [ordered]@{id=$id; image=$image; result='BLOCKED'; witness=$false; installedProductVersion=$null; evidence=@(); notes='Not run'}
}
[ordered]@{
    runId=$runId; pr=215; source='1d128272665105de71c80bf641da5742c7db9a48'
    tree='3e1ad91f9a96a57702c65f4b4cac0041fec1739c'
    setupSha256='F3A7F55F0BFC766DA17D6FD879FD438D3B99069F3E8BD1F717BC797D24257E75'
    packageSha256='C04C51B844C45AA989509ED029C34308BE3C22CC321EFFC6AEC41CAA3E16A01E'
    checks=$rows
} | ConvertTo-Json -Depth 5 | Set-Content .\observations.json -Encoding utf8NoBOM
#>
```

Write `README.md` (actual identity, Windows build, DPI, UTC range, witness decisions, first failure, missing evidence). Update each `observations.json` row: `PASS`, `FAIL` or `BLOCKED`, actual witness boolean, observed installed ProductVersion only, evidence filenames and notes. ZIP only reviewed `screenshots\<ID>.png`, `narrator\U-NAR.txt`, `matrix.csv` (ID, image, result, UTC, reason), `inventories\hashes.csv` (phase, relative path, length, SHA-256) and `timeline.csv` (before/during/after, UTC, process image, PID, parent, operation, relative destination, metadata) into `evidence-redacted.zip`. Never include installers, PML, raw logs, journals, personal identifiers, secrets or private paths. Explain missing files. If nothing is releasable, omit the ZIP and return partial.

Run **inside the final return folder** after review. Send the resulting location, manifest digest, seven outcomes, first failure and missing approvals privately to the maintainer for **#215**. No push, PR, merge or publication.

```powershell
throw 'STOP: withdrawn kit. Do not certify a return for this identity.'
<#
$ErrorActionPreference = 'Stop'
$report = Get-Content .\observations.json -Raw | ConvertFrom-Json -ErrorAction Stop
if ($report.pr -ne 215 -or $report.source -ne '1d128272665105de71c80bf641da5742c7db9a48' -or
    $report.tree -ne '3e1ad91f9a96a57702c65f4b4cac0041fec1739c' -or
    $report.setupSha256 -ne 'F3A7F55F0BFC766DA17D6FD879FD438D3B99069F3E8BD1F717BC797D24257E75' -or
    $report.packageSha256 -ne 'C04C51B844C45AA989509ED029C34308BE3C22CC321EFFC6AEC41CAA3E16A01E' -or
    $report.runId -ne (Get-Item .).Name -or
    $report.checks.Count -ne 7 -or ($report.checks.image -join ',') -cne 'A,A,A,A,A,B,C' -or
    ($report.checks.id -join ',') -cne 'T0,U-D,U-39,U-NAR,T17-absent,T17-seeded,U-UP') { throw 'Check return identity and rows' }
foreach ($row in $report.checks) {
    if ($row.result -cnotin 'PASS','FAIL','BLOCKED' -or !$row.notes -or $row.notes -eq 'Not run') { throw "Complete $($row.id)" }
    if ($row.result -ceq 'PASS' -and ($row.witness -isnot [bool] -or !$row.witness -or !$row.evidence.Count -or
        $row.installedProductVersion -ne "1.0.0+$($report.source)" -or !(Test-Path .\evidence-redacted.zip))) { throw "Incomplete PASS: $($row.id)" }
}
$files = @('README.md','observations.json')
if (Test-Path .\evidence-redacted.zip) { $files += 'evidence-redacted.zip' }
$files | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_).Hash,$_ } | Set-Content .\manifest.sha256.txt -Encoding utf8NoBOM
Get-FileHash .\manifest.sha256.txt | Format-List Path,Hash
#>
```

</details>
