# Release gate: MediaMatch 0.3.0-preview.1 (Windows 11 x64, Velopack test prerelease)

Status: **in progress** — not published. Owner: Keaton (release lead). Requested by swigerb, 2026-12-12.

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
| G5 | Installed payload starts and shows the main window (UI automation, isolated profile), from a fresh install location; the installed `MediaMatch.App.exe` SHA-256 matches the exe in the final packaged payload (not an interim build) | automation log + hash match |
| G5b | First-run workflow, fresh isolated settings: configure a provider in Settings (user-supplied key) or use the documented manual path -> add a disposable file -> valid default-template preview -> apply exactly that preview, with collision refusal shown | automation/test log |
| G6 | Rename safety: destinations contained in output root (#10), GUI applies exactly the previewed names and selected action (#11), no overwrite or deletion of pre-existing files (#12) | regression tests |
| G7 | History safety: Clear History never touches files (#13); undo targets the selected session (#14); undoing a Copy removes only the destination MediaMatch created (skipped with a warning if it changed) and never touches the original; actions that cannot be safely undone report "not undoable" per entry (#15 action-aware slice) | regression tests |
| G8 | Settings saves preserve unrelated settings and read failures never reset them (#16) | regression tests |
| G9 | Credentials are redacted from logs/config output (#25) | regression tests |
| G10 | Unfinished or unsafe features are visibly gated or labeled preview, not silently removed. Hardlink, Clone and drive-detection-dependent actions are disabled in the GUI because the shared Windows native exports are broken (#20) | UI review |
| G10b | No automatic match acceptance: every match is explicitly reviewed and shows its matched identity before Apply (#18 mitigation) | UI review |
| G11 | Release notes and README describe only verified behavior (#32) | docs review |
| G12 | Opus 5.5 lead review of every merged change | review notes |

## Publication blocker (external)

- **#33 license** — README says GPLv3, About says MIT, no `LICENSE` file; GitHub reports no license.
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
