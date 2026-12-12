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
| G5 | Installed payload starts and shows the main window (UI automation, isolated profile) | automation log |
| G6 | Rename safety: destinations contained in output root (#10), GUI applies exactly the previewed names and selected action (#11), no overwrite or deletion of pre-existing files (#12) | regression tests |
| G7 | History safety: Clear History never touches files (#13); undo targets the selected session (#14) | regression tests |
| G8 | Settings saves preserve unrelated settings and read failures never reset them (#16) | regression tests |
| G9 | Credentials are redacted from logs/config output (#25) | regression tests |
| G10 | Unfinished or unsafe features are visibly gated or labeled preview, not silently removed | UI review |
| G11 | Release notes and README describe only verified behavior (#32) | docs review |
| G12 | Opus 5.5 lead review of every merged change | review notes |

## Publication blocker (external)

- **#33 license** — README says GPLv3, About says MIT, no `LICENSE` file; GitHub reports no license.
  The maintainer must choose. **Public GitHub release publication is blocked until #33 is resolved.**
  Local test installers may still be built.

## Issue scope for this prerelease

Fix (P1, reachable from the GUI or shared rename/settings path):
#5, #10, #11, #12, #13, #14, #16, #19, #25.

Stretch, fix if small and safe, otherwise gate and list as known issue:
#17 (effective configuration), #18 (wrong-season matches), #30 (collision preflight).

Gate or document as known issues (not fixed in this prerelease):
#15 durable journal, #21 filename identity, #23 subtitles, #24 retries, #26 provider selection,
#28 checksums, #29 templates/output roots, #31 offline metadata.

Excluded from the package, deferred:
#20 and #27 (shell extension and native exports), #22 (CLI contract), #6 (dependency modernization),
#7 and #8 (Uno/Linux/macOS), #34 (roadmap).

## Residual risks

- Unsigned installer: SmartScreen warning expected.
- Undo journal is not durable across crashes (#15).
- Automatic matching can still choose wrong metadata (#18, #21); always review the preview before renaming.
