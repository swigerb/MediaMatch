<p align="center">
  <a href="https://swigerb.github.io/MediaMatch/"><img src="site/assets/media-match-logo.jpg" alt="Media Match — open source media matching and organization" width="320" /></a>
</p>

<p align="center">
  <strong>A modern, open-source media file organizer built for the .NET 11 ecosystem.</strong>
</p>

<p align="center">
  <a href="https://github.com/swigerb/MediaMatch/actions/workflows/ci.yml"><img src="https://github.com/swigerb/MediaMatch/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <a href="https://dotnet.microsoft.com/download/dotnet/11.0"><img src="https://img.shields.io/badge/.NET-11.0-purple.svg" alt=".NET 11" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-yellow.svg" alt="MIT License" /></a>
</p>

<p align="center">
  <a href="https://swigerb.github.io/MediaMatch/">Project website</a> ·
  <a href="https://github.com/swigerb/MediaMatch/releases">Releases</a> ·
  <a href="#quick-start">Quick start</a>
</p>

---

MediaMatch includes media scanning and renaming components for TV shows, movies, anime, and music, with online metadata from TVMaze, Wikidata, TMDb, TVDb, AniDB, MusicBrainz, and more. The 1.0 scope is Windows 11 x64 and native ARM64 WinUI 3 desktop packages plus a cross-platform CLI. Post-1.0 Store builds add [Open in Media Match](#shell-extension) to File Explorer.

**TV and movie matching work without a provider key** — TVMaze's public API is available for TV episodes, and Wikidata is available for movie identity when no keyed movie provider matches. Configured TMDb/TVDb providers retain precedence. Provider keys and the datasource apply to the next match without restarting. Valid adjacent NFO/XML sidecars can also match offline. The Settings save confirms **Saved — applies to the next match.**
> **1.0 scope status:** `1.0.0` is the first stable release, built from Candidate V. Publication does not imply independent native Windows 11 acceptance, which [#138](https://github.com/swigerb/MediaMatch/issues/138) still tracks. The supported scope is the Windows 11 x64 and ARM64 WinUI GUI plus the cross-platform CLI. macOS/Linux GUI heads remain preview with Home **Rename** disabled. See the [1.0.0 release notes](docs/releases/windows-1.0.0.md).

The [command compatibility matrix](docs/cli-command-parity.md) separates current source behavior, accepted host differences, and ongoing safety gates. Candidate S/T results are historical and are not evidence for later source or package revisions.

### Preview feature status

| Area | Status |
|------|--------|
| Native Windows GUI | **Preview source; 1.0 packaging prepared** — Windows 11 x64 and native ARM64 packages; native acceptance pending |
| Automatic matching | **Preview** — validated title/year and episode identity, including bounded date/folder hints; ambiguous matches require explicit selection and GUI rows require review |
| Local NFO/XML and offline metadata | **Preview** — recognized, identity-complete sidecars are checked locally before online providers; incomplete or unrelated XML produces no match |
| Subtitles | **Preview** — search and safe destination handling are implemented. The development CLI adds explicit download by file ID; authorized live quota validation is tracked in [#132](https://github.com/swigerb/MediaMatch/issues/132). |
| Checksums | **Preview/gated** — calculation, verification and cancellation have source coverage; native panel acceptance remains open ([#28](https://github.com/swigerb/MediaMatch/issues/28)) |
| Templates/output roots | **Preview** — plans use the configured per-media template and an explicit output root; contained paths and second-run no-ops are covered by tests |
| Provider selection/retries | **Preview** — the GUI and CLI share kind-scoped provider routing and canonical provider IDs. AniDB title search remains disabled without a verified title index, unconfigured AniDB makes no requests, and provider-only rename defaults require an exact ID or reviewed candidate before mutation |
| Live settings | **Preview/source evidence** — production key composition passed the exact-key check 1/1 at source `1bab73972df5a5750d015c3022144ae22d312162`. Walkthrough and native acceptance remain open ([#17](https://github.com/swigerb/MediaMatch/issues/17), [#41](https://github.com/swigerb/MediaMatch/issues/41)) |
| Undo journal | **Preview** — durable forward/undo transitions, recovery, mutation leases and artifact-ownership checks; no 100-entry truncation ([#15](https://github.com/swigerb/MediaMatch/issues/15)) |
| Collision preflight | **Preview** — whole-plan collisions are checked before file changes ([#30](https://github.com/swigerb/MediaMatch/issues/30)) |
| Shell extension | **Post-1.0 Store preview** — select files and folders in File Explorer to load them for review. Installed Windows 11 acceptance is pending. |
| macOS/Linux/Uno and WebAssembly | **GUI preview** — macOS/Linux GUI builds are not the stable desktop target, and Home **Rename** remains disabled there; WebAssembly is not included in 1.0 |
| CLI contract | **1.0** — shared System.CommandLine commands, structured JSON, exit codes, keyless TVMaze/Wikidata fallbacks and reviewed plans. See [CLI distribution](docs/distribution/cli.md) for the upcoming self-contained builds. |
| Hosted cross-platform proof | **CI preview** — Linux/macOS Uno builds and cross-platform smoke jobs are implemented; Candidate V packages native Windows x64 and ARM64, Linux ARM64 remains cross-publish-only, and the macOS x64 CLI leg uses `macos-26-intel` with native smoke |
| Native UX human gate | **BLOCKED** — master CI is green, but the latest checked UX audit run 49799128922 failed and native Windows 11 keyboard, Narrator, High Contrast and macOS shortcut acceptance remain unverified ([#138](https://github.com/swigerb/MediaMatch/issues/138)) |
| Automatic updates | The Microsoft Store manages Store updates. GitHub builds require manual installation. Unlike the published 1.0 build, the development version can check GitHub Releases from Settings on request. |
| Microsoft Store | **Submitted for certification** — the official Windows channel, published by MightyB. Publication is not yet verified ([#38](https://github.com/swigerb/MediaMatch/issues/38)). |

---

## Features

### File organization
- **Drag-and-drop import** — Files and folders share a serialized import path; the reported Explorer folder-drop failure still needs confirmation on the new installed candidate ([#39](https://github.com/swigerb/MediaMatch/issues/39))
- **6 operating modes** — Use the Windows navigation pane:
  - **Rename** — Match and rename movies, TV, anime
  - **Episodes** — Search for a series using a configured provider. The first search defaults to All Seasons, Airdate and English.
  - **Subtitles (Preview/gated)** — Search/download contracts are covered; native panel acceptance remains open
  - **Checksums** — Calculate hashes or verify a manifest or embedded CRC32.
  - **Filter** — Search and filter by type. Counts reflect the search before category selection. **Parsed Filename** shows inferred details; use **Inspect MediaInfo** for stream data.
  - **List** — Preview file lists as you edit the pattern. After a short typing pause, the preview updates in the background. Export is available only when the latest preview is ready. **Edit Expression** inserts tokens. **Send to Rename** sends the original files for review; it doesn't apply preview text to disk.

### Smart Matching
- **Heuristic Engine** — Edit-distance, Jaccard similarity, and bigram overlap for accurate file identification
- **Opportunistic Matching** — Fallback mode when strict matching fails; presents ranked suggestions (0.60 confidence threshold) for user selection via `MatchSelectionDialog`
- **Multi-Episode Support** — 6 regex patterns for multi-episode detection with Plex/Jellyfin naming output (`S01E01-E02`)
- **Confidence Thresholds** — 0.85 strict / 0.60 opportunistic, fully configurable

## Metadata providers and attribution

- **TVmaze** — "TV data provided by TVmaze, licensed under CC BY-SA 4.0." ([TVmaze API](https://www.tvmaze.com/api), [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/))
- **TMDB** — "This product uses the TMDB API but is not endorsed or certified by TMDB." ([TMDB](https://www.themoviedb.org/))
- **Wikidata** — "Movie data from Wikidata, available under CC0 1.0 (public domain)." ([Wikidata](https://www.wikidata.org/), [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/))
- **TheTVDB** — "Optional BYOK provider: TheTVDB. Metadata provided by TheTVDB." ([TheTVDB](https://thetvdb.com/))
- **OMDb** — "Optional BYOK provider: OMDb API." ([OMDb API](https://www.omdbapi.com/))
- **AniList** — "Anime data provided by the AniList public API." ([AniList](https://anilist.co/))
- **Jikan (MyAnimeList)** — "Anime episode data provided by Jikan, an unofficial MyAnimeList API." ([Jikan](https://jikan.moe/), [MyAnimeList](https://myanimelist.net/))
- **IMDb Non-Commercial Datasets (optional)** — "Information courtesy of IMDb (https://www.imdb.com). Used with permission for personal/non-commercial use." ([IMDb Non-Commercial Datasets](https://developer.imdb.com/non-commercial-datasets/))

The following local and registered providers also expose attribution metadata:

- **NFO** — "Local metadata read from NFO sidecar files." ([MediaMatch](https://github.com/swigerb/MediaMatch))
- **XML** — "Local metadata read from XML sidecar files." ([MediaMatch](https://github.com/swigerb/MediaMatch))
- **AniDB** — "Metadata supplied by AniDB." ([AniDB](https://anidb.net/))

### Expression Editor
- **Visual Expression Builder** — Construct rename patterns with syntax highlighting and token insertion
- **Scriban Templates** — Flexible rename patterns (`{n} - {s00e00} - {t}`)
- **Rich Binding Tokens** — `{jellyfin}` (Jellyfin-compatible naming), `{acf}` (audio channel format: 5.1/7.1), `{dovi}` (Dolby Vision), `{hdr}` (HDR format), `{resolution}` (4K/1080p), `{bitdepth}` (10-bit/8-bit)
- **Live Preview** — On Windows, focus a Rename row and press **Shift+F10 > Edit Format…** to preview its current file, or open **Expression sandbox** from the toolbar for synthetic samples. Previewing never renames files. **Save to Settings** changes the pattern and requires a new review before Apply.

### MediaInfo Inspector
- **Full ffprobe Analysis** — Detailed per-stream media properties powered by `ffprobe`
- **Stream Tabs** — General, Video, Audio, and Subtitles tabs for organized property display
- **Clipboard Export** — Copy media information to clipboard for easy sharing

### Preset System
- **Save & Load Presets** — Store datasource, language, episode order, match mode, rename action, and expression format
- **Toolbar Dropdown** — Quick preset switching directly from the main toolbar
- **Keyboard Shortcuts** — Assign hotkeys to your most-used presets

### History & Revert
- **History Page** — Full rename history with session tracking, filtering, and per-file selection
- **Scoped Revert** — Revert checked files or an entire session without changing unchecked history
- **Write-ahead undo journal** — Forward and undo transitions persist before mutation. Recovery, cancellation and cross-process mutation leases have regression coverage; native workflow acceptance remains separate ([#15](https://github.com/swigerb/MediaMatch/issues/15))

### Checksums
- Open an SFV, MD5, SHA-1, SHA-256 or SHA-512 manifest to verify its entries. The manifest sets the algorithm and expected values.
- When you load files directly with CRC32 selected, the last eight-digit hexadecimal code in brackets (for example, `[7CAC53F8]`) supplies the expected hash. Without a valid code the app only calculates the hash. A mismatch shows both **Expected** and **Actual**. Removing a row leaves the file on disk.
- Windows 11 panel acceptance remains open ([#230](https://github.com/swigerb/MediaMatch/issues/230)).

### File Handling
- **File Operations** — The Windows source build offers **Move**, **Copy**, **Hardlink** and **Symlink**. **Test Plan** checks the reviewed plan without changing files. The CLI supports hard links and independent clone copies. [Storage validation](docs/refs-validation.md) covers ReFS copy-on-write and mapped SMB detection. Clone fallback creates an independent copy, never a hard link.
- **Music components** — ID3v2/Vorbis tag parsing and naming helpers; not a complete desktop-mode signoff
- **Subtitle support (gated)** — Discovery, language mapping and companion naming have source coverage; native panel acceptance remains open ([#23](https://github.com/swigerb/MediaMatch/issues/23))

### Desktop UI (WinUI 3)
- **Rename review** — Each row pairs an original under **Source Files** with its proposal under **Matched Names**. Below 760 DIP, the proposal appears beneath the original. Long names wrap so you can check the episode number and extension. A line separates each pair from the next.
- **Fluent 2 Design** — Mica backdrop, `ThemeResource` bindings throughout
- **Navigation** — Choose **Rename** in the navigation pane to review files.
- **Preset Dropdown** — Quick preset selection in the main toolbar
- **MediaInfo Inspector** — One-click media analysis from the toolbar
- **Splash Screen** — Branded splash screen with MediaMatch logo on startup
- **Version Display** — Current version shown in the status bar
- **Dark Mode & HiDPI** — Windows 11 Immersive Dark Mode, 4K/HiDPI support, configurable font scaling
- **Match choices** — If several matches are possible, the row shows **No proposed name yet** and the number of possible matches. Use **Choose match** on that row to preview a name. The chooser shows each candidate's year, network, country, status, episode title and poster when the provider supplies them. Use **Manual title search** when the right title is missing, or expand the provider ID override to enter an exact ID. For a TV episode, **Apply this series choice to all matching files in this batch** (off by default) applies the same series only to unresolved files with the same parsed series name and folder year. Previewing or cancelling does not rename files.
- **Row actions** — Right-click a row or press **Shift+F10** for **Edit Match…**, **Edit Destination Filename…** (**F2**), **Edit Format…**, **Rematch Row**, **Move Up**/**Move Down** (**Alt+Up**/**Alt+Down**), **Reveal in File Explorer**, **Inspect MediaInfo** and **Remove from List**. Unavailable actions are disabled. Every edit updates the reviewed plan and rechecks conflicts; **Test Plan**, **Apply** and undo still use that reviewed plan. Removing a row requires a new match.
- **Destination conflicts** — Use **Edit filename**, **Choose folder** or **Skip** on the affected row. For an occupied destination, you can also review **Auto-number** or **Replace**. Replacement requires confirmation.
- **Accessibility** — Automation names, keyboard bindings and progress/notification controls are present; full keyboard, Narrator, theme and minimum-window acceptance is not yet certified
- **Keyboard Shortcuts Dialog** — Press `F1` for a full shortcut reference

### File Explorer
- **Open in Media Match** — the [Store preview](#shell-extension) loads a selection into Rename without matching or changing files.

### Scripting & Automation
- **Post-Process Components** — Plex/Jellyfin refresh, ffmpeg thumbnail, and custom script implementations exist; preview as gated until production behavior is confirmed
- **CLI `--apply` Flag** — The rename command accepts opt-in post-process action names; no actions run unless explicitly requested

### Performance components
These helpers are implemented components, not a claim that every entry point uses them:
- **Parallel File Scanner** — `ParallelFileScanner` with `Channel<T>` for high-throughput ingestion
- **NAS Auto-Optimization** — `NetworkPathDetector` automatically adjusts concurrency and timeouts for network paths
- **Lazy Metadata** — `LazyMetadataResolver` defers provider calls until results are needed
- **Configurable Tuning** — Worker count, rate limits, and cache TTL all configurable

---

## Screenshots

The sample files are fictional and were matched offline from local NFO files. The [Store listing folder](store-submission/listing-imports/1.0.0/MediaMatch-1.0.0-store-listing/screenshots) also has captures of presets, the Filter tool, provider settings and the command console.

| Review every proposed name | The same review in the dark theme |
|---|---|
| ![Media Match Rename page in light theme: fictional TV episodes and films with each source file name beside its new matched name, all rows checked and the Apply button highlighted.](store-submission/listing-imports/1.0.0/MediaMatch-1.0.0-store-listing/screenshots/01-rename-review-light.png) | ![Media Match Rename page in dark theme with the same matched list and a green banner reading Preview ready.](store-submission/listing-imports/1.0.0/MediaMatch-1.0.0-store-listing/screenshots/02-rename-review-dark.png) |
| **Resolve conflicts on the row** | **Revert by session or by file** |
| ![Media Match Rename page with an amber review banner and one row showing that the destination file already exists, with Edit filename, Choose folder, Auto-number, Replace and Skip buttons.](store-submission/listing-imports/1.0.0/MediaMatch-1.0.0-store-listing/screenshots/04-rename-conflict-light.png) | ![Media Match Rename History page with a session list, original and new file names, and Revert Session, Revert Checked Files, Export and Clear History buttons.](store-submission/listing-imports/1.0.0/MediaMatch-1.0.0-store-listing/screenshots/06-history-revert-light.png) |

---

## Distribution

### Windows channels

| Channel | Status | Signing and updates |
|---|---|---|
| **Microsoft Store (MSIX)** — official | **1.0.0.0 submitted for certification.** The [Store workflow](docs/distribution/store-submission.md) built the upload package and listing folder. Follow [#38](https://github.com/swigerb/MediaMatch/issues/38) for availability. | Microsoft signs Store packages after certification, and the Microsoft Store manages updates. |
| **GitHub Releases (Velopack)** — alternative | Unsigned per-user Setup.exe installers and portable ZIPs for Windows 11 x64 and native ARM64, published with each release. | Unsigned; verify the SHA-256 checksum before installing or extracting. Updates are manual: download and run the new Setup.exe or extract the new ZIP. No automatic checks, downloads or restarts. |

Neither channel updates the other, and moving between them hasn't been tested yet. Don't run a GitHub Setup.exe to update a Store installation. Store preparation is documented in [Microsoft Store preparation](docs/distribution/store-readiness.md), including the [listing](docs/distribution/store-listing.md) and [privacy policy](https://swigerb.github.io/MediaMatch/privacy.html).

**Release gate:** The direct GitHub release no longer waits for Store qualification. The Store upload is built once from integrated `master` by the Store workflow. Native Windows 11 installed validation and the Windows App Certification Kit (WACK) remain available through the optional [qualification workflow](docs/distribution/store-qualification.md#release-gate); submit only an upload built by the Store workflow, never a local rehearsal.

**Testing on a different PC?** Start with [Validate Media Match on another Windows PC](docs/distribution/validate-on-another-pc.md) to reuse an existing WACK installation, select the native x64 or ARM64 package, and return the right evidence.

### Platform support

| Platform or route | 1.0 support status | Availability and limitations |
|---|---|---|
| **Windows 11 x64 WinUI GUI** | Supported target (native acceptance pending) | Unsigned Velopack Setup route from GitHub Releases; installer behavior and upgrade evidence must be verified before delivery. |
| **Windows 11 ARM64 WinUI GUI** | Supported target (native acceptance pending) | Native `win-arm64` Velopack package alongside the x64 package; Snapdragon-native acceptance is a maintainer verification gate. |
| **CLI win-x64** | Supported once extracted-archive proof exists | Framework-dependent; requires the matching .NET 11 runtime and the whole extracted folder. |
| **CLI linux-x64** | Supported once extracted-archive proof exists | Framework-dependent; requires the matching .NET 11 runtime and the whole extracted folder. |
| **CLI osx-arm64** | Supported once extracted-archive proof exists | Framework-dependent; requires the matching .NET 11 runtime and the whole extracted folder. |
| **CLI osx-x64** | Supported once extracted-archive proof exists | Framework-dependent; requires the matching .NET 11 runtime and the whole extracted folder. |
| **CLI win-arm64 / linux-arm64** | Build-only | Cross-published builds exist, but no runtime-support claim is made. |
| **macOS/Linux GUI heads** | Preview | Uno Platform preview heads; Home Rename is disabled. |
| **Web GUI head** | Preview | Build/use support is not included in the supported matrix. |
| **Microsoft Store MSIX** | Submitted for certification | x64 and native ARM64 in one bundle. Publication on the [official Windows channel](#windows-channels) is not yet verified. |
| **Shell extension** | Not included in 1.0 | The next Store MSIX includes the native Windows 11 command. GitHub installers and portable ZIPs do not register it. |

Historical distribution: v0.2.0 published a [Windows CLI ZIP](https://github.com/swigerb/MediaMatch/releases/download/v0.2.0/MediaMatch-CLI-0.2.0-win-x64.zip) and [Synology SPK/QNAP QPKG assets](https://github.com/swigerb/MediaMatch/releases/tag/v0.2.0). Those assets are historical and are not 1.0 distribution commitments.

The CLI can be built from source (at the release tag once published) with the reproducible framework-dependent commands below. This repository does not promise prebuilt archives, WinGet, Homebrew, NAS packages, or expiring GitHub Actions artifacts as release assets. On Windows use `.\MediaMatch.CLI.exe`; on Unix use `./MediaMatch.CLI`. Both forms require the matching .NET 11 runtime and the whole extracted/published folder.

```powershell
dotnet publish src\MediaMatch.CLI -c Release -r win-x64 --self-contained false -o artifacts\publish\MediaMatch.CLI-win-x64
dotnet publish src\MediaMatch.CLI -c Release -r linux-x64 --self-contained false -o artifacts\publish\MediaMatch.CLI-linux-x64
dotnet publish src\MediaMatch.CLI -c Release -r osx-arm64 --self-contained false -o artifacts\publish\MediaMatch.CLI-osx-arm64
dotnet publish src\MediaMatch.CLI -c Release -r osx-x64 --self-contained false -o artifacts\publish\MediaMatch.CLI-osx-x64
```

Use SDK `11.0.101`, selected by `global.json`. These commands reproduce framework-dependent publishes; they do not promise prebuilt downloads or a stable install channel.

---

## Quick Start

### Windows 11 package status

Microsoft Store (MSIX) is the official Windows channel, but it isn't available until
Microsoft certifies the listing; see [Windows channels](#windows-channels). The steps below
apply to the unsigned GitHub Releases packages: the Velopack installers and the portable ZIPs.

Media Match 1.0.0 is published on the
[GitHub Releases page](https://github.com/swigerb/MediaMatch/releases/latest). The
[1.0.0 release notes](docs/releases/windows-1.0.0.md) describe the
supported scope, package identity, upgrade route, limitations, and evidence boundaries.

The 1.0.0 stable artifact names are `MediaMatch.Desktop-win-x64-Setup.exe` for `win-x64`
and `MediaMatch.Desktop-win-arm64-Setup.exe` for `win-arm64`, as described in the
[1.0.0 release notes](docs/releases/windows-1.0.0.md). Download the installer that matches the
device architecture. For a no-install copy, download `MediaMatch.Desktop-win-x64-Portable.zip` or
`MediaMatch.Desktop-win-arm64-Portable.zip`, extract it to a writable folder, and run `Media Match.exe`.
Package metadata and shortcuts use
**Media Match**, while the technical package identity remains `MediaMatch.Desktop`. The
per-user Setup.exe shows Velopack progress rather than MSI pages. Uninstall removes the
`%LOCALAPPDATA%\MediaMatch.Desktop` app directory; settings and undo data remain under
`%LOCALAPPDATA%\MediaMatch\` unless independently changed.

Before running the unsigned installer, download the checksum file from the same release.
Open PowerShell in the download folder and run the command for your architecture:

| Architecture | Checksum file | PowerShell command |
|---|---|---|
| x64 | `SHA256SUMS.txt` | `(Get-FileHash -Algorithm SHA256 -LiteralPath '.\MediaMatch.Desktop-win-x64-Setup.exe').Hash` |
| ARM64 | `SHA256SUMS.win-arm64.txt` | `(Get-FileHash -Algorithm SHA256 -LiteralPath '.\MediaMatch.Desktop-win-arm64-Setup.exe').Hash` |

Compare the result with the hash next to the exact installer filename. Letter case doesn't
matter. **If the entry is missing or the hashes don't match, stop. Don't run the installer.**
A match confirms that the download matches the checksum file, not who published it.

SmartScreen may warn you, and Smart App Control may block the unsigned installer. Don't
disable these protections. Execution requires maintainer consent and native UX acceptance
remains open. For manual updates, download, verify and run the new Setup.exe for the same
architecture.

Both architectures use the same `MediaMatch.Desktop` package identity. A clean cross-architecture
replacement path is not yet verified, so uninstall the existing MediaMatch desktop package before
switching between x64 and ARM64. Keep any Settings or History data that you need, then install
the matching Setup.exe.

**First run**

1. Start matching with TVMaze for TV episodes or Wikidata for movies; no key is required. Optionally open **Settings** and save a TMDb or TVDb key to use those providers. A valid local NFO/XML sidecar also works without a key.
2. Open **Rename** and add files or a folder. Each row has one checkbox. Before matching, it includes the source file in **Match**. All files start checked. Use **Select all** to include them all again. Clearing the selection disables **Match**.
3. Leave **Move** selected for a normal rename, then choose **Match**. This creates a preview without changing any files.
4. Review each proposed name, folder and provider ID. For a reviewed row, the same checkbox now controls inclusion in **Apply**. A group is preselected only if the file and its companions all have a confirmed identity, at least 85% confidence and no warnings or failures. If you unchecked a companion such as a subtitle before matching, the whole group stays unchecked in review. Checking it includes the video and its companions together. **Select all** selects or clears all eligible results.
5. Choose **Apply**. With no output folder set, each file stays in its original folder. For example, `Barry\Season 04\Barry.S04E01.mp4` becomes `Barry\Season 04\Barry - S04E01 - yikes.mp4`.

To organize files into subfolders, choose an output folder in **Settings** or in a preset. The full naming pattern is applied under that folder. To switch back to renaming in place, clear the output folder, save settings, and make sure the active preset doesn't specify another folder. Run **Match** again to review the new destinations. **Copy** keeps the originals; **Test Plan** makes no file changes.

After **Apply**, use **Revert Batch** to revert that batch. Starting another match or changing the action or data source retires the inline revert button. To revert an earlier batch, select its session in **History**, then choose **Revert Session** or check files and choose **Revert Checked Files**.

In the current source build, **Ctrl+A** selects source files before matching or eligible results during review. The lower-left footer button or **Ctrl+Shift+C** shows and hides the command console. Press **Enter** to run a command. You can type the next command while the first runs. **Up** recalls a command and **Down** returns to your draft. Completion or cancellation doesn't erase the draft. These source behaviors don't imply installed preview or Windows 11 acceptance.

Validated adjacent NFO/XML sidecars, TVMaze episodes, and Wikidata movie identity can match without a provider key. TMDb/TVDb matching needs its provider key; unmatched files cannot be applied. Symlinks may require Windows Developer Mode or administrator access.

### Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) (11.0.101; see `global.json`)
- **Windows GUI**: Windows 11 x64 and native ARM64 in Candidate V's 1.0 scope. The App project declares Windows 10 1809 (`10.0.17763.0`) as its minimum and targets `10.0.26100.0`; source builds require the pinned Windows App SDK and compatible desktop toolchain
- **macOS**: Xcode (CI pins 26.6); no Mac Catalyst workload is required
- **Linux**: `libx11-dev libxrandr-dev libxinerama-dev libxcursor-dev libxi-dev`
- Windows App SDK and Windows SDK versions pinned by the App project; for MSIX packaging and Visual Studio deployment, install the [C++ build tools for the target architecture](docs/distribution/store-readiness.md#build-contract)
- `ffprobe` on `PATH` (optional — required for MediaInfo Inspector and `{acf}`, `{dovi}`, `{hdr}`, `{resolution}`, `{bitdepth}` tokens)

### Build & Run

```powershell
# Clone the repository
git clone https://github.com/swigerb/MediaMatch.git
cd MediaMatch

# Build GUI (Windows, requires Windows App SDK)
dotnet build src\MediaMatch.App\MediaMatch.App.csproj -p:Platform=x64

# Build CLI only (cross-platform)
dotnet build src\MediaMatch.CLI

# Run tests
dotnet test
```

### Isolated settings and logs

The CLI and desktop apps honor `MEDIAMATCH_SETTINGS_DIR` for persistent
settings, credentials, cache, indexes, and undo data, and
`MEDIAMATCH_LOG_DIR` for rolling logs. These variables are intended for tests
and isolated/disposable profiles; use absolute paths. Relative values retain
the CLI's existing behavior of resolving against the process working
directory; null, empty, and whitespace-only values use the normal defaults.

### Live TVMaze acceptance test

The live Breaking Bad rename test is opt-in and is not run as part of normal offline CI.
It uses an isolated settings/cache/log profile and verifies a real TVMaze match, a saved reviewed plan,
a dry-run with no mutation, exact apply destination, file bytes, and committed undo journal entry.

PowerShell:

```powershell
$env:MEDIAMATCH_LIVE_TVMAZE_ACCEPTANCE="1"; dotnet test tests\MediaMatch.CLI.Tests\MediaMatch.CLI.Tests.csproj --filter "FullyQualifiedName~LiveTvMazeAcceptanceTests"
```

Network/provider failures and exact identity mismatches fail this test. No credentials or real media
are required. The test creates synthetic bytes only and performs all mutation in a temporary directory.

### CLI Usage

The shared command contract, scan/match migration, mNamer option mapping,
safety differences, and standalone publish commands are documented in
[CLI command compatibility](docs/cli-command-parity.md). Scripts and agents
should start with [CLI for agents](docs/cli-for-agents.md) (the development
CLI prints its quick start with `--skill`): the plan-then-apply workflow, exit codes,
context defaults, history, the audit log, and shell completion. The CLI route for 1.0
can be built from source at `v1.0.0` with the reproducible
framework-dependent commands above. This route does not imply prebuilt archives
or NAS/WinGet packages.

The terminal CLI and the in-app command console accept the same help forms.
Use `help` for root help and `help <command>` for command help; `--help` and
`<command> --help` remain equivalent. Help never runs the target command.
An unknown help target exits with code 2 and lists the valid commands.

Use disposable media copies. Valid adjacent movie/episode NFO files let you exercise these source-build examples offline:

```powershell
# Discover commands or inspect rename help
dotnet run --project src\MediaMatch.CLI -- help
dotnet run --project src\MediaMatch.CLI -- help rename

# Detect media in an existing offline directory
dotnet run --project src\MediaMatch.CLI -- scan --path "C:\MediaMatch-Offline" --recursive --format json

# Resolve provider metadata offline only when a valid adjacent NFO/XML sidecar matches
dotnet run --project src\MediaMatch.CLI -- match --path "C:\MediaMatch-Offline" --recursive --json

# Detect media type only; this does not query metadata
dotnet run --project src\MediaMatch.CLI -- match --path "C:\MediaMatch-Offline" --recursive --detect-only --format json
dotnet run --project src\MediaMatch.CLI -- scan --path "C:\MediaMatch-Offline" --recursive --format json

# Preview rename behavior without applying changes
dotnet run --project src\MediaMatch.CLI -- rename --path "C:\MediaMatch-Offline" --pattern "{n} ({y})" --dry-run --format json

# Inspect the shared App and CLI configuration store
dotnet run --project src\MediaMatch.CLI -- config list --format json

# Preview and save an exact reviewed plan without mutation
dotnet run --project src\MediaMatch.CLI -- rename --path "D:\Incoming" --output "D:\Library" --pattern "{n} ({y})" --save-plan ".\plan.json" --format json

# Revalidate and inspect a saved plan without matching or mutation
dotnet run --project src\MediaMatch.CLI -- rename --plan ".\plan.json" --dry-run --format json

# Apply the displayed plan noninteractively after explicit authorization
dotnet run --project src\MediaMatch.CLI -- rename --plan ".\plan.json" --yes --format json

# Live-provider example: exact Wikidata provider-ID lookup (requires network access)
dotnet run --project src\MediaMatch.CLI -- match --path ".\The.Matrix.1999.mkv" --provider Wikidata --provider-id Q83495
```

Development builds save schema 2 plans. A checksum detects changes to the ordered
file operations, including a different filename inside the same output folder.
This is not a signature: only use plans from a trusted source, inspect the exact
destinations, and regenerate rather than edit them. The new CLI still reads
schema 1 plans from 1.0 with their original source and destination checks.
The 1.0 CLI cannot read schema 2.

Production-entry-point tests cover these command shapes with nonempty disposable media and NFO
fixtures: detection, exact preview destinations, configuration fields, saved-plan inspection and
authorized application. Those offline tests do not certify credentials or live provider availability.

The live TVMaze CLI acceptance test passed 1/1 at source `df30d37769e1952b03a1a58adb2d22803885e960`.
A live Wikidata Matrix lookup resolved canonical QID `Q83495` for the 1999 release; explicit
`Q83495` save-plan, dry-run and apply exited 0 with hashes and a committed undo journal verified.
That run did not perform a real Matrix undo.

Rename JSON reports overall `success`, `renameSucceeded`, and nullable `postActionsSucceeded`
separately. Check the file-operation result before retrying a move after a post-action failure;
the overall command still exits with code 1. Plan apply requires an interactive confirmation unless
`--yes` is supplied; JSON and other noninteractive apply requests without `--yes` are rejected.

Add `--no-cache` to `match` or `rename` to bypass metadata cache reads and writes for that
operation only. It does not clear existing entries or change other concurrent operations.
`rename --plan` does not query metadata and rejects `--no-cache`. Use
`MediaMatch.CLI cache clear --format json` to clear persistent metadata; a failure returns exit
code 1 with `items.cleared: false`, rather than claiming success. Media and settings are not deleted.
Without `--output`, rename uses the configured movie or series root and the matching per-media
pattern. Inputs that require different configured roots are rejected instead of silently choosing
one; supply `--output` for an explicit common destination.

---

## Configuration

TVMaze episodes, Wikidata movie identity, and valid local NFO/XML sidecars do not need provider keys. To use online TMDb, OMDb, or TVDb matching, configure the provider key in **Settings** where available or with `MediaMatch.CLI config set` (`tmdb_api_key`, `omdb_api_key`, or `tvdb_api_key`). TVDb subscriber accounts can add their optional PIN with `tvdb_pin`; the PIN is encrypted and masked like the API key. The GUI and CLI use the same encrypted `%LOCALAPPDATA%\MediaMatch\settings.json` store. CLI settings apply when its provider graph is next composed. The legacy CLI `config.json` is migrated where safe; typed conflicts, unsupported keys, and invalid values are preserved in encrypted recovery files and the plaintext file is removed. Inspect retained values with `MediaMatch.CLI config recovery show`; values are never restored automatically. Use `MediaMatch.CLI config list` for supported keys. Secrets are masked unless `--reveal` is explicitly supplied, and unsupported recovery values always remain masked.

Only exact old shipped rename defaults migrate automatically. Custom patterns remain unchanged;
unsupported tokens must be corrected before saving settings. The settings preview uses the same
template engine as file organization and names invalid tokens instead of silently substituting them.

| Provider | Required | Notes | Get Key |
|----------|----------|-------|---------|
| TVMaze | No key | Free public API for TV series and episodes; exact provider identities remain required | [tvmaze.com/api](https://www.tvmaze.com/api) |
| Wikidata | No key | Movie identity, release year, IMDb/TMDb IDs (CC0) | [wikidata.org](https://www.wikidata.org/) |
| TMDb | Required for TMDb matching | Movies & TV | [themoviedb.org/settings/api](https://www.themoviedb.org/settings/api) |
| TVDb | Required for TVDb matching | TV series | [thetvdb.com/dashboard/account/apikey](https://thetvdb.com/dashboard/account/apikey) |
| AniDB | Optional | Anime (HTTP API) | [anidb.net/perl-bin/animedb.pl?show=account](https://anidb.net/perl-bin/animedb.pl?show=account) |
| OpenSubtitles | Optional | Subtitle search | [opensubtitles.com](https://www.opensubtitles.com/) |
| MusicBrainz | No key | Music metadata | Free, User-Agent required (auto-set) |
| AcoustID | Optional | Audio fingerprinting | [acoustid.org/login](https://acoustid.org/login) |
| OpenAI | Optional | LLM renaming | [platform.openai.com/api-keys](https://platform.openai.com/api-keys) |
| Azure OpenAI | Optional | LLM renaming | Azure Portal |
| Ollama | Optional | Local LLM (no key) | [ollama.ai](https://ollama.ai) |

TVMaze's public API allows at least 20 requests per 10 seconds. MediaMatch
uses a dedicated 18-request throttle with the shared retry, timeout, redaction,
and metadata-cache mechanisms; API responses use a one-hour default cache. TVMaze
data is licensed under [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/)
and is credited to [TVMaze](https://www.tvmaze.com/) in the application.

Settings are stored at `%LOCALAPPDATA%\MediaMatch\settings.json`. API keys are encrypted with Windows DPAPI.

### Windows startup diagnostics

Structured Serilog logs are written to `%LOCALAPPDATA%\MediaMatch\logs\mediamatch-YYYYMMDD.log`,
with 14 rolling files retained. Each event includes the application version/revision, process ID,
and run ID. Velopack lifecycle hooks are dispatched first and exit without logging; for normal launches, logging starts before WinRT and XAML initialization. Startup phases, successful
initial navigation, XAML binding failures, unhandled exceptions, background-task failures, and
normal shutdown are recorded. Fatal XAML exceptions are logged, not marked as handled.

If the regular log cannot be written, check `%TEMP%\MediaMatch\logging-failures-<PID>.log`.
Also check Windows Event Viewer **Windows Logs > Application** for matching Application Error
and Windows Error Reporting events; Windows may save dumps under `%LOCALAPPDATA%\CrashDumps`.
Dumps are not automatically enabled or uploaded.

For a diagnostic launch, set `$env:MEDIAMATCH_DEBUG = '1'` in PowerShell before starting the app;
remove it with `Remove-Item Env:\MEDIAMATCH_DEBUG` afterward. Include the version, crash time,
and matching run's log when reporting a problem. Review logs before sharing: credential
assignments in startup exception details are masked, but filenames and other local context may
still be present. Do not share `settings.json` or memory dumps publicly.

---

## Shell Extension

**Post-1.0 Microsoft Store preview.** In Windows 11 File Explorer, select one or more
files or folders, right-click, and choose **Open in Media Match**. The **Rename**
workspace scans folders recursively, filters unsupported files, and lists each
supported file once. Choose **Match** when ready. The command doesn't automatically
match, apply a rename, run a preset, or run a post-action, even if auto-match on drop is on.

If the selection exceeds the Windows launch limit (32,000 characters for the arguments),
select the containing folder or use smaller batches. The command never opens a partial batch
to fit the limit. The 1.0.0.0 submission, GitHub installers, and portable ZIPs don't
register this command. No separate CLI or registry setup is needed for the MSIX.

The separate legacy registry helper is for development only. Its `Organize to Library` requires a non-empty `LibraryRoot` in
`%LOCALAPPDATA%\MediaMatch\shell-presets.json` and runs as a preview only. Preset post-actions are
also suppressed until the reviewed-plan identity gate is available; the shell extension never
silently uses an input file's parent as a library destination.

---

## Keyboard Shortcuts

| Shortcut | Action |
|----------|--------|
| `Ctrl+O` | Add files |
| `Ctrl+A` | In Rename, select all source files or eligible review rows |
| `Delete` | Remove selected files |
| `Ctrl+Z` | Revert the completed batch |
| `F5` | Refresh / re-scan folder |
| `Ctrl+M` | Match and build a reviewable plan |
| `Ctrl+Enter` | Apply the reviewed plan |
| `Ctrl+Shift+T` | Test / dry run the reviewed plan |
| `Ctrl+P` | Open Presets |
| `Ctrl+1` through `Ctrl+6` | Open Rename, Episodes, Subtitles, Checksums, Filter or List, respectively |
| `Ctrl+,` | Open Settings |
| `F1` | Open the keyboard shortcuts reference |
| `Ctrl+Shift+C` | Show or hide the command console |

Workflow shortcuts are inactive while typing, while the command console is open, or while a dialog is open.
Apply runs only when a reviewed plan is eligible, and its exact reviewed selections and action are used.

---

## Architecture

```
MediaMatch.Core           — Domain models, interfaces, enums, expression contracts
MediaMatch.Application    — Services (rename pipeline, batch ops, undo, matching, post-process,
                            ChecksumService, MediaInfoService)
MediaMatch.Infrastructure — Providers (TMDb, TVDb, AniDB, MusicBrainz, AcoustID, LLM, NFO/XML),
                            HTTP client, caching, persistence, MediaInfoExtractor
MediaMatch.App            — WinUI 3 desktop application (MVVM, 5 mode panel ViewModels + UserControls,
                            HistoryPage, PresetManager, ExpressionEditor, MediaInfoInspector)
MediaMatch.CLI            — Spectre.Console command-line interface with match, rename, and config commands
MediaMatch.ShellExtension — Native MSIX Explorer command and separate legacy preview helper
```

Clean architecture: dependencies flow inward (`App/CLI → Application → Core`; `Infrastructure → Core`).

---

## Tech Stack

- **.NET 11 STS** — Standard-term support runtime
- **WinUI 3 + Windows App SDK** — Native Windows UI with Fluent 2 design; dependency versions are pinned in the App project
- **CommunityToolkit.Mvvm 8.4** — Source-generated MVVM with partial properties (AOT-safe)
- **Serilog** — Structured logging to file and console
- **OpenTelemetry** — Distributed tracing and metrics (OTel spans per provider/action)
- **Scriban** — Expression template engine for rename patterns
- **Velopack** — Installer framework for this preview; automatic update checking is not implemented
- **Spectre.Console** — Rich CLI output with progress bars and tables
- **ffprobe** — AV stream analysis for media-quality binding tokens

---

## MediaMatch feature overview

| Area | Capabilities |
|------|--------------|
| **Platform** | .NET 11, WinUI 3, Windows 11, and Uno Platform heads in development |
| **UI** | Fluent 2, Mica, dark mode and paired Rename rows |
| **Matching** | Preview/gated; configurable matching and opportunistic fallback are not fully release-qualified |
| **Providers** | TMDb/TVDb and validated local NFO/XML; AniDB verified-ID lookup; music and LLM components have separate end-to-end limits |
| **Music** | Component-level MusicBrainz + AcoustID fingerprinting and ID3v2/Vorbis tag support; not a release-wide signoff |
| **Tokens** | `{acf}`, `{dovi}`, `{hdr}`, `{resolution}`, `{bitdepth}`, and `{jellyfin}` |
| **Expression Editor** | Visual builder with syntax highlighting and live preview |
| **File Operations** | Windows source: Move, Copy, Hardlink, Symlink and a read-only Test Plan. CLI: hard links and cloning with an independent copy fallback. [Post-release checks](https://github.com/swigerb/MediaMatch/issues/20) verified ReFS copy-on-write and mapped SMB detection, not Windows 11 Dev Drive policy. |
| **Checksums** | Calculation/verification contracts covered; native panel acceptance remains open |
| **Media Information** | ffprobe analysis with per-stream tabs |
| **History** | Rename history with session tracking and revert |
| **Presets** | Preset storage and a toolbar dropdown with keyboard shortcuts |
| **Undo** | Write-ahead journal with crash reconciliation and cancellation support |
| **Shell Integration** | Post-1.0 Store preview: right-click selected files and folders to open them for review |
| **Post-Process** | Plex/Jellyfin refresh, ffmpeg thumbnails, and custom scripts; production behavior is gated |
| **AI/LLM** | OpenAI, Azure OpenAI, and Ollama components; availability and end-to-end behavior are not release-qualified |
| **Performance** | Parallel scanning, network-path and lazy-resolution components; not uniformly wired into every workflow |
| **CLI** | Spectre.Console commands for matching, renaming, and configuration |
| **Updates** | GitHub Velopack builds update manually; automatic update checking is not implemented. Store-managed updates apply only after the Microsoft Store listing is available |

MediaMatch is a clean-room .NET implementation.

---

## Contributing

Contributions are welcome! Please open an issue first to discuss what you'd like to change.

1. Fork the repository
2. Create a feature branch (`git checkout -b feature/my-feature`)
3. Make your changes and add tests
4. Run `dotnet build src\MediaMatch.App\MediaMatch.App.csproj -p:Platform=x64` and `dotnet test`
5. Submit a pull request

To preview the project website, open `site/index.html` in a browser. No build is required. GitHub Actions publishes `site/` to [GitHub Pages](https://swigerb.github.io/MediaMatch/) when site changes reach `master`.

---

## License

This project is licensed under the MIT License — see [LICENSE](LICENSE).
This license applies to first-party MediaMatch source and documentation unless a
file or third-party package explicitly states another license. It does not
relicense dependencies, vendor content, provider assets, or third-party packages.
See [third-party notices](THIRD_PARTY_NOTICES.md) for package-level attribution,
retained-license obligations, and the clean-room boundary.
