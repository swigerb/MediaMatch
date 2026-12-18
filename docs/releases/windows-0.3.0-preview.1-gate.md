# Release gate: MediaMatch 0.3.0-preview.1 (Windows 11 x64, Velopack test prerelease)

> Historical preview.1 checkpoint. For Candidate T, see
> [preview.10 release notes](windows-0.3.0-preview.10.md). For the prepared stable
> identity, see [the 1.0.0 release notes](windows-1.0.0.md). The evidence, exclusions
> and residual risks below describe preview.1, not the current implementation.

Status: **release candidate built and verified locally** — not published. License resolved as MIT (2026-12-12); publication remains a separate maintainer decision. Owner: Keaton (release lead). Requested by swigerb, 2026-12-12.

This is a local-test prerelease of the WinUI 3 desktop app packaged with Velopack.
It is **not** a stable release and makes no claim that every review issue is fixed.
The existing `v0.2.0` release (CLI ZIP and NAS) stays untouched.

## Target

- Windows 11 x64 only, unsigned Velopack `Setup.exe` for local testing.
  Windows SmartScreen may warn on the unsigned installer; we do not invent a signing
  identity, install certificates, or bypass the warning.
- Version `0.3.0-preview.1` (SemVer 2, prerelease channel).
- The MSIX manifest is preserved; Velopack is an additional packaging route.
- Not in this release: CLI installer, Explorer shell extension, Linux/macOS/WebAssembly (Uno) heads.

## Must pass before handing the installer to the maintainer

| # | Gate | Evidence required |
|---|------|-------------------|
| G1 | GUI builds Release x64 with 0 errors (#5) | build log |
| G2 | All tests pass (`dotnet test`) on the integration branch | test summary |
| G3 | `VelopackApp.Build().Run()` runs once, first in `Main`, before WinUI startup | code review by Keaton |
| G4 | `vpk pack` produces `Setup.exe`, full `.nupkg` and `RELEASES` | artifact paths + SHA-256 |
| G5 | Installed payload starts and shows the main window (UI automation in Windows Sandbox), from a fresh install location; the installed `MediaMatch.App.exe` SHA-256 matches the exe in the final packaged payload (not an interim build). Host smoke runs before 2026-12-12 15:06 were NOT data-isolated. They ran against the maintainer's real %LOCALAPPDATA%\MediaMatch. Known effects (metadata only, contents not inspected): settings.json unchanged (last written 2026-04-28); no undo.json created; logs\mediamatch-20261212.log created 13:24 and appended until 14:52 (host launches at 13:24:10, 13:57:49, 13:58:06, 13:59:24, 14:00:25, 14:02:06, 14:17:28, 14:52:43 local time). No Roaming, MediaMatch.Desktop, temp or HKCU traces. Sandbox evidence is unaffected. The smoke helper now fails closed outside Windows Sandbox; -DisposableProfileAcknowledged runs against the current user's real known folders and is for disposable profiles/VMs only. | automation log + hash match |
| G5b | First-run workflow, fresh isolated settings: configure a provider in Settings (user-supplied key) or use the documented manual path -> add a disposable file -> valid default-template preview -> apply exactly that preview, with collision refusal shown | automation/test log |
| G6 | Rename safety: destinations contained in output root (#10), GUI applies exactly the previewed names and selected action (#11), no overwrite or deletion of pre-existing files (#12) | regression tests |
| G7 | History safety: Clear History never touches files (#13); undo targets the selected session (#14); undoing a Copy removes only the destination MediaMatch created (skipped with a warning if it changed) and never touches the original; actions that cannot be safely undone report "not undoable" per entry (#15 action-aware slice) | regression tests |
| G8 | Settings saves preserve unrelated settings and read failures never reset them (#16) | regression tests |
| G9 | Credentials are redacted from logs/config output (#25) | regression tests |
| G10 | Unfinished or unsafe features are visibly gated or labeled preview, not silently removed. Hardlink, Clone and drive-detection-dependent actions are disabled in the GUI because the shared Windows native exports are broken (#20) | UI review |
| G10b | No automatic match acceptance: every match is explicitly reviewed and shows its matched identity before Apply (#18 mitigation) | UI review |
| G11 | Release notes and README describe only verified behavior (#32) | docs review |
| G12 | Opus 5.5 lead review of every merged change | review notes |

## Historical staging evidence: license (resolved 2026-12-12, MIT)

- **Historical (at preview.1 staging): #33 license** — README says GPLv3, About says MIT, no `LICENSE` file; GitHub reports no license.
  The maintainer must choose. **Public GitHub release publication is blocked until #33 is resolved.**
  Local test installers may still be built.

## Issue scope for this prerelease

Fix (P1, reachable from the GUI or shared rename/settings path):
#5, #10, #11, #12, #13, #14, #16, #19, #25.

Promoted because they block the G5b first-run workflow:
#17 (GUI settings must reach live providers), the default-template slice of #29
(valid, contained, idempotent destinations under the explicit output root), and #26 only if
provider selection prevents the workflow.

Mitigated, not fixed: #18 (review-only acceptance and identity display, G10b);
#20 (the GUI disables dependent actions; the native exports are not fixed).

Stretch: #30 (collision preflight).

Gate or document as known issues (not fixed in this prerelease):
#15 durable journal, #21 filename identity, #23 subtitles, #24 retries, #26 (unless promoted),
#28 checksums, #29 beyond the default-template slice, #31 offline metadata.

Excluded from the package, deferred:
#27 and the shell extension package (#20 native exports are gated in the GUI, see G10), #22 (CLI contract), #6 (dependency modernization),
#7 and #8 (Uno/Linux/macOS), #34 (roadmap).

## Residual risks

- Unsigned installer: SmartScreen warning expected.
- Undo journal is not durable across crashes (#15).
- Automatic matching can still choose wrong metadata (#18, #21); always review the preview before renaming.

## Evidence (release candidate, 2026-12-12)

Source: branch `swigerb-windows11-velopack-test-release`. The packaged source equals commit
`742f6473b0c5b99f079f614d307b1ca7b2c5a832` (identical src, scripts, tests and workflows to `3e77f61d4c20c4f7d76c53a1bc900ab12330c6e4`).

| Gate | Result |
|------|--------|
| G1 | Release x64 GUI build: 0 errors. CI step added. |
| G2 | `dotnet test`: 891 passed, 0 skipped, 0 failed. |
| G3 | `Program.Main` calls `VelopackApp.Build().Run()` once, first; lead-reviewed; `vpk` 1.2.0 verified the hook. |
| G4 | `MediaMatch.Desktop-win-x64-preview-Setup.exe` SHA-256 `706EC161B7F80C20BBE6D52C287A3D4D870DA481A043B2134F259D5E0E68192A`; full nupkg `E8846872874BD292C76BB2B8F2B7D6BCB8ED441424E8F469D73A3D3D3641976E`; `RELEASES-win-x64-preview` `3A2FF5CB2F9DC885C4CD1667D9C463E4CD0A3F84987816C81C81EC3B1E883D40`. Supersedes the earlier `C8F66372…` build. |
| G5 | Fresh Windows Sandbox: installed without bypassing security, 560/560 installed payload files hash-identical to the nupkg; UIA found the "Media Match" window and all release AutomationIds, Apply disabled before review, graceful close. The published payload also passed the same UIA checks on the host, but those host runs were NOT data-isolated (see G5 above). Uninstall removed `%LOCALAPPDATA%\MediaMatch.Desktop` and left pre-seeded `%LOCALAPPDATA%\MediaMatch` settings/undo sentinels unchanged. |
| G5b | Service level: the first-run E2E test (fresh settings, provider key after restart, default contained preview, exact apply, collision refusal) passes. GUI level: the click path and AutomationIds exist and are verified up to the empty-review state. A full GUI run needs a real provider key and is a manual maintainer test. |
| G6–G9 | Covered by regression tests (#10, #11, #12, #13, #14, #16, #25 backend). |
| G10/G10b | Lead review: #20 actions disabled with explanation; Preview labels on gated features; rows start unchecked, and the displayed identity/provider ID is carried on each immutable plan entry from the same match that produced its destination (one matching pass; alternating-result regression test). Datasource-specific matching is review-only and cannot apply. |
| G11 | Historical evidence: release notes and README were updated; no license was asserted at this staging point; no SmartScreen bypass instructions. |
| G12 | Opus 5.5 lead review of all merged changes. Residuals: reparse-point output roots (e.g. OneDrive placeholders) are refused. |

Historical (at preview.1 staging): Remaining gates: #33 license decision (blocks publication); manual G5b GUI run with a real provider key.

2026-12-12: maintainer chose MIT (#33); resolved at source for 0.3.0-preview.2. Publication still requires the maintainer's separate approval.
