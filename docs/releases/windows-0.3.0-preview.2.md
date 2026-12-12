# MediaMatch 0.3.0-preview.2 for Windows 11

**Test prerelease — not a stable release.**

- **Version:** 0.3.0-preview.2
- **License:** MIT ([LICENSE](../../LICENSE), included in the app folder as `LICENSE.txt`)
- **Setup SHA-256:** `<<SETUP_SHA256>>`

## Fixed

- ### #35: First-run UX
  - The packaged version is shown in the app.
  - The command bar and empty state expose labeled **Add files (Ctrl+O)** and **Add folder** actions.
  - **Match** is disabled until files are added; **Apply** is disabled until rows are reviewed and ticked.
  - Step guidance runs from **Step 1 of 4: Add files** through Apply.
  - Picking Hard Link or Clone shows a friendly unavailable-message; those actions remain unavailable.
  - Navigation is more compact and the duplicate Settings button is removed.
  - Colors are High Contrast-safe, with accessible names and help text.
  - The layout is adaptive, and a minimum window size is being finalized; the final minimum size will be confirmed separately.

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
  - Settings and undo history under `%LOCALAPPDATA%\MediaMatch` are designed to be kept across the upgrade. Preservation is to be verified in the upgrade test.
  - Windows may warn for the unsigned package. Running or not running it is the user's decision; no bypass instructions are provided.

## Known issues

- [#20](https://github.com/swigerb/MediaMatch/issues/20): Hard Link and Clone are unavailable.
- [#21](https://github.com/swigerb/MediaMatch/issues/21): Filename identity matching may remain incorrect.
- [#23](https://github.com/swigerb/MediaMatch/issues/23): Subtitle discovery and rename behavior remains incomplete.
- [#24](https://github.com/swigerb/MediaMatch/issues/24): Provider retry behavior remains incomplete.
- [#28](https://github.com/swigerb/MediaMatch/issues/28): Checksum behavior remains gated.
- [#29](https://github.com/swigerb/MediaMatch/issues/29): Template edge cases remain gated.
- [#31](https://github.com/swigerb/MediaMatch/issues/31): Local NFO/XML and offline metadata remain incomplete.
- The CLI and Windows Explorer shell extension are not included.
- Linux, macOS, and Uno/WebAssembly heads are not included.
- Automatic updates are not implemented.
