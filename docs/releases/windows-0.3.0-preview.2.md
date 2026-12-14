# MediaMatch 0.3.0-preview.2 for Windows 11

**Test prerelease — not a stable release.**

- **Version:** 0.3.0-preview.2
- **License:** MIT ([LICENSE](../../LICENSE), included in the app folder as `LICENSE.txt`)
- **Historical preview.2 setup SHA-256:** `02886C636BE7EF183326C4304E78C0418B1DE725AFA04D814739CAE354742EA6` (`MediaMatch.Desktop-win-x64-preview-Setup.exe`)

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
- On the integrated follow-up source, Settings explains that local NFO/XML matching runs before online providers. The separate local-only datasource preview remains unavailable; use Match for the production local-first path.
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

- **Private candidate:** Source `4bd36fd382b9fcb48a97b83deff4192195cc077d` produced this private payload; it is pending native runtime approval and is not a public release or publication approval.
- **Candidate artifacts:** Full nupkg SHA-256 `F5CD064FF5A4F6C839531ACFF82379DC901F6731F4F048A6F4F59F7CD9D537CB`; Setup SHA-256 `1A7E62104AEE7C6E07D7CE6912265B634EA920E630D543326808B7772E95CD7E`; Portable ZIP SHA-256 `DBB9A510A4D5943912C6C5E6DEEC3367F55EB2E70FE80F489E1DAFCC7E46870F`; `RELEASES-win-x64-preview` SHA-256 `6966F3F6741E78CDBF5A91FD4679A9314784C715015C52BE586C6F46892A4723`.
- **First-party license:** MIT is authoritative for MediaMatch first-party code. `LICENSE.txt` is present in the candidate publish payload and full nupkg.
- **Resolved payload:** `MediaMatch.App.deps.json` records the resolved direct/transitive package graph. The publish payload contains 327 `.dll` files, 172 `.mui` resource files, 53 WinMD metadata files, three executables, and five PRI resource files; native/runtime/native-dependency components are included in the actual payload rather than inferred from project references.
- **Third-party payload inventory:** The existing machine-readable Windows inventory has 62 package/version entries from the source graph upgrade baseline. Candidate payload/license hashes were reconciled against `deps.json`, the publish payload, repository copies, and `lib/app` entries in the full nupkg. The inventory remains an inventory, not certification of native runtime approval or public distribution.
- **Build-only versus shipped:** A package reference or build tool is not evidence that it is redistributed. The current manifest records `Microsoft.Windows.SDK.BuildTools` and `Microsoft.WindowsAppSDK`; neither should be described as shipped until present in or excluded by the final payload manifest.
- **Integrated manifest:** The integrated app manifest references `Microsoft.WindowsAppSDK` 2.7.0 and `Microsoft.Windows.SDK.BuildTools.WinUIAnalyzer` 0.8.0 with `PrivateAssets=all`. The analyzer is build-only and must not be described as redistributed.
- **Existing notice inventory:** The integrated source retains a 62-entry machine-readable Windows inventory at upgrade commit `02cd5ee50173e589516a5de4cb6cb50a931a1dad`. `THIRD_PARTY_NOTICES.md` and `THIRD_PARTY_LICENSES/package-inventory.json` are the source of truth for recorded packages and hashes; exact candidate notice and license copies are present under `THIRD_PARTY_LICENSES` in the publish payload and `lib/app` in the nupkg.
- **License text gap:** Existing package metadata or exact upstream license files may be inventoried, but missing third-party license or notice text must not be reconstructed or guessed. The protected `microsoft/winappCli` source request is out of scope and was not retried.
- **Branded assets:** The repository history identifies where the branded assets entered and how derivatives were generated. The maintainer has now confirmed creator and distribution rights for the newer preview.3 artwork:
  - `assets/MediaMatch_Logo.png` and `src/MediaMatch.App/Assets/MediaMatch_Logo.png` were added by commit `968b270`.
  - `assets/MediaMatch.ico` and the packaged app icons derived from `MediaMatch_Logo.png` were generated at commit `0718ac8`.
  - `site/assets/media-match-logo.jpg` and `site/assets/media-match-mark.png` were added by commit `a35fcf8`.
  - The maintainer confirms that the preview.3 artwork was created with Google Gemini and that the maintainer owns and may distribute the output. This is the maintainer's attestation, not an independent review of Google service terms. Commit `a35fcf8` remains the source asset provenance record.

