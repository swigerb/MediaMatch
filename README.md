<p align="center">
  <a href="https://swigerb.github.io/MediaMatch/"><img src="site/assets/media-match-logo.jpg" alt="Media Match — open source media matching and deduplication" width="320" /></a>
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

MediaMatch includes media scanning and renaming components for TV shows, movies, anime, and music, with online metadata from TMDb, TVDB, AniDB, MusicBrainz, and more. A .NET 11 WinUI 3 desktop app and Spectre.Console CLI are present; the Windows 11 right-click context menu is excluded from this prerelease.

**Provider key required for online matching** — enter a TMDb or TVDB key in Settings and save it; provider keys and the datasource apply to the next match without restarting. Valid adjacent NFO/XML sidecars can match offline without a provider key. The Settings save confirms **Saved — applies to the next match.**

> **Preview status:** The Windows 11 `0.3.0-preview.3` is a local-test Velopack prerelease, not a stable release. A successful maintainer-side install and startup is reported, but the broader native matrix and some UI behavior remain unverified; see the [release notes](docs/releases/windows-0.3.0-preview.3.md) and [known issue #32](https://github.com/swigerb/MediaMatch/issues/32).

### Preview feature status

| Area | Status |
|------|--------|
| Native Windows GUI | **Preview** — included in the test prerelease |
| Automatic matching | **Preview** — exact filename season/episode and title/year evidence are required before a plan becomes apply-ready; every preview row remains unchecked and requires review |
| Local NFO/XML and offline metadata | **Preview** — recognized, identity-complete sidecars are checked locally before online providers; incomplete or unrelated XML produces no match |
| Subtitles | **Gated** — download/discovery behavior is incomplete ([#23](https://github.com/swigerb/MediaMatch/issues/23)) |
| Checksums | **Gated** — preview checksum behavior only ([#28](https://github.com/swigerb/MediaMatch/issues/28)) |
| Templates/output roots | **Preview** — plans use the configured per-media template and an explicit output root; contained paths and second-run no-ops are covered by tests |
| Provider selection/retries | **Preview** — selected datasources query only supported providers; AniDB title search stays disabled without a verified title index, and unconfigured AniDB makes no requests |
| Live settings | **Preview.2** — provider keys and datasource apply to the next GUI match without restarting ([#17](https://github.com/swigerb/MediaMatch/issues/17)); the CLI does not share this behavior yet ([#22](https://github.com/swigerb/MediaMatch/issues/22)) |
| Undo journal | **Improved** — write-ahead records support crash reconciliation and cancellation; undo steps themselves are not write-ahead, and 100-entry limit is removed ([#15](https://github.com/swigerb/MediaMatch/issues/15)) |
| Collision preflight | **Preview** — whole-plan collisions are checked before file changes ([#30](https://github.com/swigerb/MediaMatch/issues/30)) |
| Shell extension | **Excluded** — deferred from this package ([#20](https://github.com/swigerb/MediaMatch/issues/20)) |
| macOS/Linux/Uno and WebAssembly | **Planned/development** — not included in the Windows prerelease |
| CLI contract | **Gated** — validate commands against source and current behavior ([#22](https://github.com/swigerb/MediaMatch/issues/22)) |
| Automatic updates | **Not implemented** — the update service is currently a no-op |

---

## Features

### Dual-Pane File Organization
- **Drag-and-Drop Interface** — Drop files into the left pane, see matched/renamed results on the right
- **6 Operating Modes** — Switch instantly via SelectorBar:
  - **Rename** — Match and rename movies, TV, anime
  - **Episodes** — Episode-focused matching with season/episode detection
  - **Subtitles (Preview/gated)** — Subtitle search/download behavior is incomplete
  - **SFV (Preview/gated)** — Checksum verification behavior is gated
  - **Filter** — MediaInfo-powered filtering and inspection
  - **List** — Pattern-based export for file lists

### Smart Matching
- **Heuristic Engine** — Edit-distance, Jaccard similarity, and bigram overlap for accurate file identification
- **Opportunistic Matching** — Fallback mode when strict matching fails; presents ranked suggestions (0.60 confidence threshold) for user selection via `MatchSelectionDialog`
- **Multi-Episode Support** — 6 regex patterns for multi-episode detection with Plex/Jellyfin naming output (`S01E01-E02`)
- **Confidence Thresholds** — 0.85 strict / 0.60 opportunistic, fully configurable

### Metadata Providers
- **TMDb** — Movies and TV series with artwork
- **TVDb** — TV series fallback with episode-level metadata
- **AniDB** — Registered-client ID lookup and XML episode/info parsing with bounded retries and a dedicated 1-req/2s rate limiter; title-to-ID search is disabled until a verified title index is available
- **OpenSubtitles** — Subtitle search and download
- **MusicBrainz + AcoustID** — Music fingerprinting and metadata lookup for audio files
- **Local NFO/XML (Preview)** — Recognized, validated movie and episode sidecars provide keyless matches with file-local precedence; missing numbering is rejected
- **AI/LLM** — Pluggable `ILlmProvider` for complex renaming logic: OpenAI, Azure OpenAI, and Ollama (local) backends

### Expression Editor
- **Visual Expression Builder** — Construct rename patterns with syntax highlighting and token insertion
- **Scriban Templates** — Flexible rename patterns (`{n} - {s00e00} - {t}`)
- **Rich Binding Tokens** — `{jellyfin}` (Jellyfin-compatible naming), `{acf}` (audio channel format: 5.1/7.1), `{dovi}` (Dolby Vision), `{hdr}` (HDR format), `{resolution}` (4K/1080p), `{bitdepth}` (10-bit/8-bit)
- **Live Preview** — See formatted output update in real time as you edit expressions

### MediaInfo Inspector
- **Full ffprobe Analysis** — Detailed per-stream media properties powered by `ffprobe`
- **Stream Tabs** — General, Video, Audio, and Subtitles tabs for organized property display
- **Clipboard Export** — Copy media information to clipboard for easy sharing

### Preset System
- **Save & Load Presets** — Store datasource, language, episode order, match mode, rename action, and expression format
- **Toolbar Dropdown** — Quick preset switching directly from the main toolbar
- **Keyboard Shortcuts** — Assign hotkeys to your most-used presets

### History & Undo
- **History Page** — Full rename history with session tracking and filtering
- **Revert Capability** — Undo individual renames or entire sessions
- **Write-Ahead Undo Journal** — Each file operation is recorded before it happens and confirmed after it completes. Crash reconciliation and cancellation support are implemented; undo steps themselves are not write-ahead, and concurrent multi-instance crash recovery is not certified ([#15](https://github.com/swigerb/MediaMatch/issues/15))

### Checksum Verification (SFV)
- **Preview/gated** — CRC32, MD5, SHA1, SHA256, and SHA512 checksum behavior remains gated ([#28](https://github.com/swigerb/MediaMatch/issues/28))

### File Handling
- **File Operations** — The Windows GUI offers Move, Copy, Symlink, and Test; its Hard Link, ReFS Clone, and Auto Clone choices remain disabled pending GUI acceptance. The CLI supports hard links and independent clone copies: native NTFS hard-link and copy-fallback behavior is verified, but ReFS copy-on-write remains unverified ([#20](https://github.com/swigerb/MediaMatch/issues/20)). Clone fallback creates an independent copy, never a hard link.
- **Music Mode** — ID3v2/Vorbis tag parsing, featuring-artist detection, multi-disc folder organization
- **Subtitle Support (gated)** — Subtitle discovery and rename behavior is not complete for release ([#23](https://github.com/swigerb/MediaMatch/issues/23))

### Desktop UI (WinUI 3)
- **Dual-Pane Layout** — Source/destination pane design for organizing matched files
- **Fluent 2 Design** — Mica backdrop, `ThemeResource` bindings throughout
- **SelectorBar Mode Switching** — 6 operating modes accessible from the top bar
- **Preset Dropdown** — Quick preset selection in the main toolbar
- **MediaInfo Inspector** — One-click media analysis from the toolbar
- **Splash Screen** — Branded splash screen with MediaMatch logo on startup
- **Version Display** — Current version shown in the status bar
- **Dark Mode & HiDPI** — Windows 11 Immersive Dark Mode, 4K/HiDPI support, configurable font scaling
- **Enhanced Dialogs** — `ConflictDialog` with plain-language explanations; `MatchSelectionDialog` with poster thumbnails
- **Accessibility** — `AutomationProperties` on all controls, full keyboard navigation, `AccessKey` bindings, `ProgressRing` feedback, `InfoBar` notifications
- **Keyboard Shortcuts Dialog** — Press `F1` for a full shortcut reference

### Shell Extension
- **Excluded from 0.3.0-preview.3** — Windows 11 File Explorer integration and its registry/context-menu package are deferred ([#20](https://github.com/swigerb/MediaMatch/issues/20)).

### Scripting & Automation
- **Post-Process Components** — Plex/Jellyfin refresh, ffmpeg thumbnail, and custom script implementations exist; preview as gated until production behavior is confirmed
- **CLI `--apply` Flag** — The rename command accepts opt-in post-process action names; no actions run unless explicitly requested

### Performance
- **Parallel File Scanner** — `ParallelFileScanner` with `Channel<T>` for high-throughput ingestion
- **NAS Auto-Optimization** — `NetworkPathDetector` automatically adjusts concurrency and timeouts for network paths
- **Lazy Metadata** — `LazyMetadataResolver` defers provider calls until results are needed
- **Configurable Tuning** — Worker count, rate limits, and cache TTL all configurable

---

## Screenshots

> *Screenshots coming soon — MediaMatch features a modern WinUI 3 Fluent 2 interface with Mica backdrop, dark mode support, and a dual-pane file organization layout.*

---

## Distribution

| Platform | Status | Install |
|----------|--------|---------|
| **Windows 11 x64 CLI** | ✅ Public release | [v0.2.0 Windows CLI ZIP](https://github.com/swigerb/MediaMatch/releases/download/v0.2.0/MediaMatch-CLI-0.2.0-win-x64.zip) |
| **Windows 11 x64 GUI** | 🧪 Private/draft prerelease | [preview.3 release notes](docs/releases/windows-0.3.0-preview.3.md); the unsigned Velopack package is not publicly released |
| **macOS** | 🧪 In Development | Uno Platform desktop head — experimental; build from source on macOS |
| **Linux** | 🧪 In Development | Uno Platform head — build from source (requires X11 libs) |
| **NAS CLI** | ✅ Public release (v0.2.0) | [Synology SPK](https://github.com/swigerb/MediaMatch/releases/tag/v0.2.0) and [QNAP QPKG](https://github.com/swigerb/MediaMatch/releases/tag/v0.2.0) assets |

---

## Quick Start

### Windows 11 preview install

Download the unsigned x64 Velopack test installer supplied for `0.3.0-preview.3`. It is a test prerelease, not a stable release. Follow the [Windows 11 preview installation and SmartScreen guidance](docs/releases/windows-0.3.0-preview.3.md).

The artifact is `MediaMatch.Desktop-win-x64-preview-Setup.exe`. Package metadata and shortcuts use **Media Match**, while the technical package identity remains `MediaMatch.Desktop` for preview upgrades. The per-user Setup.exe displays the new logo and progress, not MSI wizard pages. Uninstall removes the `%LOCALAPPDATA%\MediaMatch.Desktop` app directory; settings and `undo.json` remain under `%LOCALAPPDATA%\MediaMatch\` (verified for preview.2). Preview.3 was installed with the Velopack installer and the splash and app startup were observed; this is successful user preview evidence, not a completed full native matrix.

**First run**

1. Open **Settings**, enter a TMDb or TVDB key, and save.
2. Open **Home**, add files, and start Match/Preview.
3. Review each matched title/year or season/episode and provider ID.
4. Tick only the reviewed rows you want to apply.
5. Choose Move, Copy, Symlink, or Test, then Apply.

Without a provider key, files do not match and Apply remains disabled. Symlinks may require Windows Developer Mode or administrator access.

### Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) (11.0.100 or a later .NET 11 SDK; see `global.json`)
- **Windows**: Windows 10 (1809+) or Windows 11
- **macOS**: Xcode (CI pins 26.6); no Mac Catalyst workload is required
- **Linux**: `libx11-dev libxrandr-dev libxinerama-dev libxcursor-dev libxi-dev`
- Windows App SDK 1.8+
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

### CLI Usage

v0.2.0 has a publicly released Windows CLI ZIP and public NAS CLI packages.
The newer master CLI contract remains under [#22](https://github.com/swigerb/MediaMatch/issues/22);
do not treat preview.2 or winget manifest templates as public CLI releases.

The current source entry point accepts these options, verified through its actual `--help` output:

```powershell
# Detect media in an existing offline directory
dotnet run --project src\MediaMatch.CLI -- match --path "C:\MediaMatch-Offline" --recursive --format table

# Preview rename behavior without applying changes
dotnet run --project src\MediaMatch.CLI -- rename --path "C:\MediaMatch-Offline" --pattern "{n} ({y})" --dry-run

# Inspect the shared App and CLI configuration store
dotnet run --project src\MediaMatch.CLI -- config list

# Preview and save an exact reviewed plan without mutation
dotnet run --project src\MediaMatch.CLI -- rename --path "D:\Incoming" --output "D:\Library" --save-plan ".\plan.json"

# Revalidate and inspect a saved plan without matching or mutation
dotnet run --project src\MediaMatch.CLI -- rename --plan ".\plan.json" --dry-run

# Apply the displayed plan noninteractively after explicit authorization
dotnet run --project src\MediaMatch.CLI -- rename --plan ".\plan.json" --yes
```

The match and configuration examples were exercised against an empty offline fixture; each command
exited successfully and returned the documented no-media/no-configuration result. Provider-backed
behavior is not claimed as verified by that smoke check. The reviewed-plan examples have dedicated
production entry-point coverage.

Rename JSON reports overall `success`, `renameSucceeded`, and nullable `postActionsSucceeded`
separately. Check the file-operation result before retrying a move after a post-action failure;
the overall command still exits with code 1. Plan apply requires an interactive confirmation unless
`--yes` is supplied; JSON and other noninteractive apply requests without `--yes` are rejected.

Add `--no-cache` to `match` or `rename` to bypass metadata cache reads and writes for that
operation only. It does not clear existing entries or change other concurrent operations.
`rename --plan` does not query metadata and rejects `--no-cache`. Use
`mediamatch cache clear --format json` to clear persistent metadata; a failure returns exit
code 1 with `items.cleared: false`, rather than claiming success. Media and settings are not deleted.
Without `--output`, rename uses the configured movie or series root and the matching per-media
pattern. Inputs that require different configured roots are rejected instead of silently choosing
one; supply `--output` for an explicit common destination.

---

## Configuration

For matching in this preview, configure a TMDb or TVDB API key in **Settings** or with `mediamatch config set`. TVDB subscriber accounts can add their optional PIN with `tvdb_pin`; the PIN is encrypted and masked like the API key. The GUI and CLI use the same encrypted `%LOCALAPPDATA%\MediaMatch\settings.json` store. CLI settings apply when its provider graph is next composed. Without a provider key, files do not match and Apply stays disabled. The legacy CLI `config.json` is migrated where safe; typed conflicts, unsupported keys, and invalid values are preserved in encrypted recovery files and the plaintext file is removed. Inspect retained values with `mediamatch config recovery show`; values are never restored automatically. Use `mediamatch config list` for supported keys. Secrets are masked unless `--reveal` is explicitly supplied, and unsupported recovery values always remain masked.

| Provider | Required | Notes | Get Key |
|----------|----------|-------|---------|
| TMDb | Required for TMDb matching | Movies & TV | [themoviedb.org/settings/api](https://www.themoviedb.org/settings/api) |
| TVDB | Required for TVDB matching | TV series | [thetvdb.com/dashboard/account/apikey](https://thetvdb.com/dashboard/account/apikey) |
| AniDB | Optional | Anime (HTTP API) | [anidb.net/perl-bin/animedb.pl?show=account](https://anidb.net/perl-bin/animedb.pl?show=account) |
| OpenSubtitles | Optional | Subtitle search | [opensubtitles.com](https://www.opensubtitles.com/) |
| MusicBrainz | No key | Music metadata | Free, User-Agent required (auto-set) |
| AcoustID | Optional | Audio fingerprinting | [acoustid.org/login](https://acoustid.org/login) |
| OpenAI | Optional | LLM renaming | [platform.openai.com/api-keys](https://platform.openai.com/api-keys) |
| Azure OpenAI | Optional | LLM renaming | Azure Portal |
| Ollama | Optional | Local LLM (no key) | [ollama.ai](https://ollama.ai) |

Settings are stored at `%LOCALAPPDATA%\MediaMatch\settings.json`. API keys are encrypted with Windows DPAPI.

### Windows startup diagnostics

Structured Serilog logs are written to `%LOCALAPPDATA%\MediaMatch\logs\mediamatch-YYYYMMDD.log`,
with 14 rolling files retained. Each event includes the application version/revision, process ID,
and run ID. Logging starts before Velopack and WinRT initialization. Startup phases, successful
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

**Preview status: excluded.** The Windows 11 right-click context menu is deferred and is not part of `0.3.0-preview.3` ([#20](https://github.com/swigerb/MediaMatch/issues/20)). Do not install or expect shell-menu behavior from this prerelease.

When enabled during development, `Organize to Library` requires a non-empty `LibraryRoot` in
`%LOCALAPPDATA%\MediaMatch\shell-presets.json` and runs as a preview only. Preset post-actions are
also suppressed until the reviewed-plan identity gate is available; the shell extension never
silently uses an input file's parent as a library destination.

---

## Keyboard Shortcuts

| Shortcut | Action |
|----------|--------|
| `Ctrl+O` | Add folder |
| `Ctrl+A` | Select all files |
| `Delete` | Remove selected files |
| `Ctrl+Z` | Undo last rename |
| `F5` | Refresh / re-scan folder |
| `F1` | Open keyboard shortcuts reference dialog |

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
MediaMatch.ShellExtension — Preview/deferred Windows 11 right-click integration; excluded from this prerelease
```

Clean architecture: dependencies flow inward (`App/CLI → Application → Core`; `Infrastructure → Core`).

---

## Tech Stack

- **.NET 11 STS** — Standard-term support runtime
- **WinUI 3 + Windows App SDK 1.8** — Native Windows UI with Fluent 2 design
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
| **UI** | Fluent 2, Mica, dark mode, and dual-pane layout |
| **Matching** | Preview/gated; configurable matching and opportunistic fallback are not fully release-qualified |
| **Providers** | TMDb/TVDB, AniDB, MusicBrainz, AcoustID, plus gated NFO/XML and LLM components |
| **Music** | Component-level MusicBrainz + AcoustID fingerprinting and ID3v2/Vorbis tag support; not a release-wide signoff |
| **Tokens** | `{acf}`, `{dovi}`, `{hdr}`, `{resolution}`, `{bitdepth}`, and `{jellyfin}` |
| **Expression Editor** | Visual builder with syntax highlighting and live preview |
| **File Operations** | GUI: move, copy, symlink, and test; other choices remain gated. CLI: hard link and independent clone-copy fallback are available; ReFS copy-on-write remains unverified |
| **Checksums** | Preview/gated; algorithms remain incomplete |
| **Media Information** | ffprobe analysis with per-stream tabs |
| **History** | Rename history with session tracking and revert |
| **Presets** | Preset storage and a toolbar dropdown with keyboard shortcuts |
| **Undo** | Write-ahead journal with crash reconciliation and cancellation support |
| **Shell Integration** | Deferred/preview only; excluded from the current package ([#20](https://github.com/swigerb/MediaMatch/issues/20)) |
| **Post-Process** | Plex/Jellyfin refresh, ffmpeg thumbnails, and custom scripts; production behavior is gated |
| **AI/LLM** | OpenAI, Azure OpenAI, and Ollama components; availability and end-to-end behavior are not release-qualified |
| **Performance** | Parallel scanning, network-path optimization, and lazy metadata resolution |
| **CLI** | Spectre.Console commands for matching, renaming, and configuration |
| **Updates** | Velopack preview installer; automatic update checking is not implemented |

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
