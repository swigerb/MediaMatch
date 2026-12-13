# MediaMatch 0.3.0-preview.2 for Windows 11

**Test prerelease — not a stable release.**

- **Version:** 0.3.0-preview.2
- **License:** MIT ([LICENSE](../../LICENSE), included in the app folder as `LICENSE.txt`)
- **Setup SHA-256:** `02886C636BE7EF183326C4304E78C0418B1DE725AFA04D814739CAE354742EA6` (`MediaMatch.Desktop-win-x64-preview-Setup.exe`)

## Fixed

- ### #35: First-run UX
  - The packaged version is shown in the app.
  - The command bar and empty state expose labeled **Add files (Ctrl+O)** and **Add folder** actions.
  - **Match** is disabled until files are added; **Apply** is disabled until rows are reviewed and ticked.
  - Step guidance runs from **Step 1 of 4: Add files** through Apply.
  - Picking Hard Link or Clone shows a friendly unavailable-message; those actions remain unavailable.
  - Navigation is more compact and the duplicate Settings button is removed.
  - Colors are High Contrast-safe, with accessible names and help text.
  - The minimum window size is 520x640 effective pixels.
  - Narrow windows stack the panes; the command bar shows icons only, with an accessible name on each icon.
  - Short windows use a compact empty state.
  - Presets moves to its own row in narrow windows.
  - Layout was verified in Windows Sandbox screenshots in Light, Dark, and High Contrast themes at 1366x768, 800x700, and the 520x640 minimum size.

- ### #17: Live GUI settings
  - Provider keys and the datasource saved in **Settings** apply to the next match without restarting.
  - Settings shows: **Saved — applies to the next match.**
  - Residual: the CLI does not share live settings behavior yet ([#22](https://github.com/swigerb/MediaMatch/issues/22)).

- ### #15: Write-ahead undo journal
  - Each file operation is recorded before it happens and confirmed after it completes.
  - After a crash, the next launch reconciles interrupted operations into undoable or clearly failed entries.
  - Cancelling keeps already-completed operations recorded and undoable.
  - The 100-entry limit is removed.
  - Residual: undo's own steps are not write-ahead yet, and concurrent multi-instance crash recovery is not certified.

## Changed

- ### Preview.1 identity change
  - [#18](https://github.com/swigerb/MediaMatch/issues/18): the identity shown in each preview row comes from the same match that produced its destination.

- ### Install and upgrade
  - The unsigned package installs over preview.1 under the same `MediaMatch.Desktop` identity.
  - Settings and undo history under `%LOCALAPPDATA%\MediaMatch` are kept across the upgrade and the uninstall (verified in a disposable Windows Sandbox: preview.1 installed, preview.2 installed over it, then uninstalled; pre-existing settings and undo files were unchanged throughout).
  - Windows may warn for the unsigned package. Running or not running it is the user's decision; no bypass instructions are provided.

## Known issues

- [#20](https://github.com/swigerb/MediaMatch/issues/20): Hard Link and Clone are unavailable.
- In High Contrast, narrow-window disabled Match/Apply icons may look similar to enabled icons. This is under review.
- [#21](https://github.com/swigerb/MediaMatch/issues/21): Filename identity matching may remain incorrect.
- [#23](https://github.com/swigerb/MediaMatch/issues/23): Subtitle discovery and rename behavior remains incomplete.
- [#24](https://github.com/swigerb/MediaMatch/issues/24): Provider retry behavior remains incomplete.
- [#28](https://github.com/swigerb/MediaMatch/issues/28): Checksum behavior remains gated.
- [#29](https://github.com/swigerb/MediaMatch/issues/29): Template edge cases remain gated.
- [#31](https://github.com/swigerb/MediaMatch/issues/31): Local NFO/XML matching was revised on the integrated follow-up baseline; it was not part of the historical preview.2 package source at commit `594b2bba`.
- Settings and datasource-menu text still says local matching is disabled or preview-only. This documentation increment does not change runtime UI:
  - Welcome banner: `Add API keys below to unlock online providers. Local NFO/XML matching is preview-only in this release and is not enabled.`
  - Datasource item tooltip: `Local identity validation is not enabled yet. This selection remains review-only.`
- The exact native Windows UI Copy-to-root, subtitle picker, SFV, and history behaviors are approved runtime revisions in separate work. This preview.2 document does not claim that every later branch revision is in the packaged source or payload.
- The CLI and Windows Explorer shell extension are not included.
- Linux, macOS, and Uno/WebAssembly heads are not included.
- Automatic updates are not implemented.

## Verification and evidence limits

This is a Windows-preview result, not a full UX or cross-platform signoff. The independent UX reviewer (Kobayashi) gave a conditional Windows-preview signoff with no Blockers.

Not verified:

- Keyboard Tab order and focus-ring visuals (one automated attempt failed).
- The files-loaded review state in the GUI (file-picker automation failed).
- Runtime XAML binding diagnostics (not captured).
- WinApp MCP, Uno Docs MCP, and Uno App MCP checks (servers were not available); macOS and Linux (Uno) are not verified.
- Real-provider (credentialed) end-to-end GUI acceptance (G5b), pending the maintainer.
- Live theme switching.

Windows CLI and Sandbox screenshots evidence layout behavior only and are not full signoff.

## Build and verification record

- Source: branch `swigerb-windows11-velopack-test-release`. The packaged application source is commit `594b2bba7b7f697a3670a7c1d7ed0bc2113ffa7e`; later commits change only docs and release scripts.
- Full package `MediaMatch.Desktop-0.3.0-preview.2-win-x64-preview-full.nupkg`: SHA-256 `9DF31789176B46DA6396B6FB0E14B734AF54C0ACB86E2C9E6A892BE35F2D3B24`.
- `RELEASES-win-x64-preview`: SHA-256 `C26C951E3ECD186D0038E0DA4F7836A9CA6A2D56BEAF3B3C352AFE9B52B92986`.
- Installed payload (fresh Windows Sandbox, upgrade from preview.1):
  - all 562 installed application files match the package; three Velopack packaging stubs are excluded by design, and the installed `Update.exe` matches the package updater
  - `LICENSE.txt` is present
  - the installed version is `0.3.0-preview.2+594b2bba`
- UI Automation: the main window appears, Match and Apply are disabled before files are added, and the app closes gracefully.
- Tests: 912 passed. Release x64 build: 0 errors.
- Independent UX review (Kobayashi): signed off for the Windows preview only, conditional on the evidence limits above; no blockers or major issues. Minor issues still open:
  - the narrow command bar is right-aligned
  - long status text is truncated without a tooltip in narrow windows
  - in High Contrast, disabled command icons may look like enabled ones

## License and notice reconciliation

- **First-party license:** MIT is authoritative for MediaMatch first-party code. `LICENSE.txt` is present in the verified preview.2 package and installed payload.
- **Third-party payload inventory:** The exact final package/license/hash inventory is not complete. It must be reconciled against the parent-approved final source SHA and redistributable payload; do not infer it from build or restore metadata alone.
- **Build-only versus shipped:** A package reference or build tool is not evidence that it is redistributed. The current manifest records `Microsoft.Windows.SDK.BuildTools` and `Microsoft.WindowsAppSDK`; neither should be described as shipped until present in or excluded by the final payload manifest.
- **Integrated manifest:** The integrated app manifest references `Microsoft.WindowsAppSDK` 2.7.0 and `Microsoft.Windows.SDK.BuildTools.WinUIAnalyzer` 0.8.0 with `PrivateAssets=all`. The analyzer is build-only and must not be described as redistributed. The preview.2 package is historical at source `594b2bba`; the parent must supply the final approved SHA/payload for a final Windows payload reconciliation.
- **Existing notice inventory:** The integrated source retains a 62-entry machine-readable Windows inventory at upgrade commit `02cd5ee50173e589516a5de4cb6cb50a931a1dad`; it is an inventory, not certification of the next or historical installer payload. `THIRD_PARTY_NOTICES.md` and `THIRD_PARTY_LICENSES/package-inventory.json` are the source of truth for the recorded packages and hashes.
- **License text gap:** Existing package metadata or exact upstream license files may be inventoried, but missing third-party license or notice text must not be reconstructed or guessed. The protected `microsoft/winappCli` source request is out of scope and was not retried.
- **Branded assets:** The repository history identifies generated/introduced assets, but not distribution rights or third-party provenance:
  - `assets/MediaMatch_Logo.png` and `src/MediaMatch.App/Assets/MediaMatch_Logo.png` were added by commit `968b270`.
  - `assets/MediaMatch.ico` and the packaged app icons derived from `MediaMatch_Logo.png` were generated at commit `0718ac8`.
  - `site/assets/media-match-logo.jpg` and `site/assets/media-match-mark.png` were added by commit `a35fcf8`.
  - No evidence in the current repository history establishes an external creator, license, or redistribution permission for these assets. Do not make a rights claim or replace/rebrand them without maintainer authorization.

