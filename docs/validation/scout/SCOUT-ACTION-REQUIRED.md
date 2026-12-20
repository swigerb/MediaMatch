# STATUS: SCOUT RUN REQUIRED (MINIMAL SCOPE — 7 CHECKS)

> **HOLD — 0/7 on the consolidated #215; do not start an install.** The following #254 kit is preserved for identification only. Neither `1d730330` nor `e16a32e1` is the consolidated target. Wait for the [corrected #215](https://github.com/swigerb/MediaMatch/pull/215) head, its own verified kit and the maintainer witness. Do not reuse a result, template or installer from a different build. See [owner decisions](../MAINTAINER-DECISIONS.md).

**Microsoft Scout: Windows 11 x64 only, watched by the maintainer.** This list replaces the broad task list in the old kit. Preserve [the 131-file preflight](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7868254986). Do **not** repeat preflight as a run, retest ARM64/Surface, reset a personal device, rerun Squad checks, test UX branches or certify Store packages. Seven assignments are **not** seven passes or a waiver of the other original rows.

The [historical Candidate V failures](../kobayashi/20261219/README.md) and [successor regression results](https://github.com/swigerb/MediaMatch/pull/254) are separate. A test pass on an unpackaged build does not verify installed behavior. Do not use any V kit, template or return folder.

## One target for every row

[HELD PR #254](https://github.com/swigerb/MediaMatch/pull/254), `squad/1.0-corrected-successor`, source `1d7303302e09ca7190e32145ce609c8e34b01356`, tree `9537a712914cc172c127b43e399f636599a91e1f`. Unsigned `MediaMatch.Desktop`, `win-x64`, installed EXE and DLL ProductVersion **`1.0.0+1d7303302e09ca7190e32145ce609c8e34b01356`**.

Use only a clean, approved, disposable Windows 11 x64 VM, not Windows Sandbox or the review runner. Have three independent clean images A/B/C, PowerShell 7, Process Monitor, working Narrator audio and an approved private transfer location. Copy the read-only `D:\MediaMatch-1.0-1d730330\PC-X64` kit to `C:\Kit` in each guest. Keep GitHub access outside. No credentials, real libraries, host profile edits, policy changes, or opening, moving or deleting existing user data. Stop on unexpected paths, missing witness, mismatched bytes, policy refusal or missing observation. Preserve partial results. On a failure capture the first error and pause for the maintainer.

Run in a **non-elevated** PowerShell on each fresh guest, before any install. Only the disposable guest account receives the two overrides, so Settings-driven uninstall inherits them. Sign out and back in **before** starting capture.

```powershell
$ErrorActionPreference = 'Stop'
$os = Get-CimInstance Win32_OperatingSystem
if ($os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000) { throw 'Windows 11 client required' }
if ((Read-Host 'In the approved disposable guest console, type DISPOSABLE-X64; otherwise press Enter') -cne 'DISPOSABLE-X64') { throw 'Stopped before changing the profile' }
if ($env:PROCESSOR_ARCHITECTURE -ne 'AMD64' -or $env:MEDIAMATCH_SETTINGS_DIR -or $env:MEDIAMATCH_LOG_DIR) { throw 'Wrong guest or existing overrides' }
foreach ($p in 'C:\MM-QA-254',"$env:LOCALAPPDATA\MediaMatch","$env:LOCALAPPDATA\MediaMatch.Desktop") {
    if (Test-Path -LiteralPath $p) { throw 'Not clean; stop without changing it' }
}
$setup = 'C:\Kit\candidate\MediaMatch.Desktop-win-x64-Setup.exe'
if ((Get-FileHash $setup).Hash -ne 'F9E9050C9C8E2DA534B08C9FD6A3D6A01AA8AEB3E04D2D1E96E644B63D1BB4D9') { throw 'Wrong Setup' }
if ((Get-FileHash 'C:\Kit\candidate\MediaMatch.Desktop-1.0.0-win-x64-full.nupkg').Hash -ne '8ECA4E33C2E100E02664C7C4705C42FB00592CCAB33EBDC3D907D066622CE809') { throw 'Wrong package' }
$root = 'C:\MM-QA-254'
foreach ($dir in 'media','out','MediaMatch-profile\settings','MediaMatch-profile\logs') {
    New-Item -ItemType Directory -Path "$root\$dir" -Force | Out-Null
}
[Environment]::SetEnvironmentVariable('MEDIAMATCH_SETTINGS_DIR',"$root\MediaMatch-profile\settings",'User')
[Environment]::SetEnvironmentVariable('MEDIAMATCH_LOG_DIR',"$root\MediaMatch-profile\logs",'User')
```

After sign-in run this setup. On **B only**, before the trace baseline, run `New-Item -ItemType Directory "$env:LOCALAPPDATA\MediaMatch"; Set-Content "$env:LOCALAPPDATA\MediaMatch\sentinel.txt" 'synthetic'`. Never seed A or C.

```powershell
$ErrorActionPreference = 'Stop'
$root = 'C:\MM-QA-254'
if ($env:MEDIAMATCH_SETTINGS_DIR -ne "$root\MediaMatch-profile\settings" -or $env:MEDIAMATCH_LOG_DIR -ne "$root\MediaMatch-profile\logs") { throw 'Isolation missing' }
$setup = 'C:\Kit\candidate\MediaMatch.Desktop-win-x64-Setup.exe'
$app = "$env:LOCALAPPDATA\MediaMatch.Desktop\current"
Copy-Item 'C:\Kit\fixtures\Breaking.Bad.S01E01.1080p.mp4' "$root\media"
if ((Get-FileHash "$root\media\Breaking.Bad.S01E01.1080p.mp4").Hash -ne '5CFCA246C24E1931430D43C8BA9A11469F98FB6BA0A0072C8AB29F4F5A36CA9B') { throw 'Wrong synthetic fixture' }
function Confirm-Successor {
    foreach ($ext in 'exe','dll') {
        $v = (Get-Item "$app\MediaMatch.App.$ext").VersionInfo.ProductVersion
        if ($v -ne '1.0.0+1d7303302e09ca7190e32145ce609c8e34b01356') { throw "Wrong version: $v" }
        $v
    }
    if (([xml](Get-Content "$app\sq.version" -Raw)).package.metadata.channel -ne 'win-x64') { throw 'Unexpected channel' }
}
```

**Before each Setup**, have the approved observer start ProcMon. Save `PR254-profile-paths`: Path begins with each of `C:\MM-QA-254\MediaMatch-profile`, the expanded `%LOCALAPPDATA%\MediaMatch` and `%LOCALAPPDATA%\MediaMatch.Desktop` (Include). Keep capture running through exit and removal. Mark each boundary with UTC, image, PID, parent, operation and relative destination. Record path existence, creation/last-write times and sentinel length before, during and after removal. Keep PML private; no environment dumps. The maintainer approves each unsigned launch, not a policy bypass.

## Execute in order

**Disposable Copy or Move, only where called for below:** In Settings > Output folders > Series and anime output folder, browse to `C:\MM-QA-254\out`, then **Save settings**. On Home > Rename, use Add files for `C:\MM-QA-254\media\Breaking.Bad.S01E01.1080p.mp4`. Choose TV Episodes > TVmaze from the Match menu, invoke Match, and require Breaking Bad (169), S01E01 Pilot. Choose the indicated file action, open **Test Plan** and verify the destination is a new file below `out`, not beside the input. Stop on any other destination or conflict. Obtain approval before each Apply. Record `Get-FileHash "$root\media\Breaking.Bad.S01E01.1080p.mp4"` before Apply and `Get-ChildItem "$root\out" -File -Recurse | Get-FileHash` after. Copy leaves the source, Move removes it; the destination must match the original hash. When instructed to undo, use Undo Batch and require the original hash back at source and only the reviewed output removed. Clear and reload before the next action.

| Image / ID | Why Scout is needed | Action and exact pass condition | Mark one |
|---|---|---|---|
| A / T0 | Only fresh Setup includes the installer and first automatic launch. | Run `& $setup`, wait for the first window, run `Confirm-Successor`. Require both versions, one 1.0.0 Installed apps entry, working shortcut, no load error and no default profile. Save `T0.png`. | [ ] PASS [ ] FAIL [ ] BLOCKED |
| A / U-D | Writer attribution needs an uninterrupted trace starting before Setup. | Require a new isolated startup log. Add `C:\MM-QA-254\media\Breaking.Bad.S01E01.1080p.mp4`, Match via TVmaze (169, Pilot), review Test Plan, then individually approve Copy and Move into `C:\MM-QA-254\out` on disposable data, undo each. Mark phases including exit/flush. Require isolated log growth, restored bytes, no default write and attributable writers. Retain a final reviewed disposable Copy for uninstall. Save `U-D.png`. | [ ] PASS [ ] FAIL [ ] BLOCKED |
| A / U-39 | Synthetic drops cannot prove Explorer delivery. | Clear the list. In Explorer create a folder containing a copy of the fixture, a `.txt` and an empty folder. Have the maintainer physically drop that folder, unsupported-only and empty folders, then a mixed file/folder selection on Rename. Require each supported path once, unchanged disk, no extra rows and `No new supported media files were found in the dropped items.` for unsupported/empty input. Save `U-39.png`. | [ ] PASS [ ] FAIL [ ] BLOCKED |
| A / U-NAR | UIA cannot establish what was heard. | Run the fixture block below. Start Narrator with Win+Ctrl+Enter, default verbosity. With the list initially empty, Add folder `500-files`, Clear, repeat without restarting, then stop Narrator. Hear `Rename: 500 file(s) loaded` and `Rename: No files loaded. Add files to begin.` once each per cycle, no bursts. Save `U-NAR.png` and `narrator\U-NAR.txt` with UTC and verbatim speech. Silence with working audio fails. | [ ] PASS [ ] FAIL [ ] BLOCKED |
| A / T17-absent | Only traced removal on a pristine image proves absence. | Save settings, confirm isolated `settings.json` and `undo.json` exist, exit normally. Settings > Apps > Installed apps > Media Match > Uninstall. Require no default directory at any point, app and shortcut gone, both isolated files retained. Save `T17-absent.png`. | [ ] PASS [ ] FAIL [ ] BLOCKED |
| B / T17-seeded | A separate sentinel baseline is incompatible with A. | Record seed metadata, start observer, run `& $setup`, then `Confirm-Successor`. Save a setting and make one approved disposable Copy as above. Exit and uninstall as on A. Same removal and retention requirements; seed file and directory metadata must never change. Save `T17-seeded.png`. | [ ] PASS [ ] FAIL [ ] BLOCKED |
| C / U-UP | Only an in-place upgrade proves continuity across channels. | Use the preview block below, **never uninstall first**. Require a single preview.9 Installed apps entry. Use the output folder as the one changed setting, make one reviewed Copy, record source and output hashes and History ID, close. Run `Get-FileHash "$env:MEDIAMATCH_SETTINGS_DIR\settings.json"` and inventory `Get-ChildItem "$env:LOCALAPPDATA\MediaMatch.Desktop" -Recurse` privately. Run `& $setup`, accept repair if offered, record if absent, run `Confirm-Successor`. Require unchanged setting, same History ID, Undo removing only the copy, unchanged source hash, one 1.0.0 entry, no rollback sibling, shortcut reopening the corrected build. Uninstall as on A; no regression from the profile observation immediately after preview. Save `U-UP.png`. | [ ] PASS [ ] FAIL [ ] BLOCKED |

```powershell
# A only, at U-NAR
$batch = New-Item -ItemType Directory "$root\media\500-files"
1..500 | ForEach-Object { Set-Content ($batch.FullName + ('\Show.S01E{0:000}.mkv' -f $_)) 'x' }
if ((Get-ChildItem $batch.FullName -File).Count -ne 500) { throw 'Wrong fixture count' }
```

```powershell
# C only. Maintainer supplies Candidate S (1d674fc83ee331791ecc4bfc86f12456489bf206)
# separately at this path. Missing or different = BLOCKED, never substitute V5.
$preview = 'C:\preview9\MediaMatch.Desktop-win-x64-preview-Setup.exe'
if ((Get-FileHash $preview).Hash -ne '9974321C18DEB1DB7EF85BF0B0BE7E1752D43631DD8ED93F88D29874080A4C0F') { throw 'Wrong preview' }
& $preview
Test-Path "$env:LOCALAPPDATA\MediaMatch"
```

## Return even if blocked

On the trusted reporting PC use one `$runId = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')` for A/B/C. Create `D:\MediaMatch_Scout\Returns\docs\validation\scout\successor-1d730330\PC-X64\<runId>\` and copy the successor kit's `report` contents there. Checkpoint **before each reset** via approved private transfer. Keep `README.md` (actual identity, Windows build, DPI, UTC, witness decisions, missing evidence), `observations.json` (original seven keys, individual results, evidence IDs and notes), `evidence-redacted.zip` and `manifest.sha256.txt`. Fill `installedProductVersion` only after observing it. Missing evidence is not waived. ZIP only reviewed `screenshots\<ID>.png`, `narrator\U-NAR.txt`, `matrix.csv`, `inventories\hashes.csv` and `timeline.csv` (before/during/after). Explain missing captures. Never include installers, PML, logs, journals, identifiers, secrets or private paths. If nothing is releasable, omit the ZIP, explain why and report partial.

Run **inside the final return folder** after review. Send the resulting location, manifest digest, seven outcomes, first failure and any missing approvals privately to the maintainer for #254. Never substitute a package extraction, desktop unit suite or Windows Server capture for a watched row. Do not assign other rows to Scout: Squad retains the automatable work. No push, PR, merge or publication.

```powershell
$ErrorActionPreference = 'Stop'
Get-Content .\observations.json -Raw | ConvertFrom-Json -ErrorAction Stop | Out-Null
$files = @('README.md','observations.json')
if (Test-Path .\evidence-redacted.zip) { $files += 'evidence-redacted.zip' }
$files | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_).Hash,$_ } | Set-Content .\manifest.sha256.txt -Encoding utf8NoBOM
Get-FileHash .\manifest.sha256.txt | Format-List Path,Hash
```
