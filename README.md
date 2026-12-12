<p align="center">
  <a href="https://swigerb.github.io/MediaMatch/"><img src="site/assets/media-match-logo.jpg" alt="Media Match — open source media matching and deduplication" width="320" /></a>
</p>

<p align="center">
  <strong>A modern, open-source media file organizer — the spiritual successor to FileBot.</strong>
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

**Provider key required for matching** — enter a TMDb or TVDB key in Settings and save it; provider keys and the datasource apply to the next match without restarting. The Settings save confirms **Saved — applies to the next match.** Without a provider key, files do not match and Apply stays disabled.

> **Preview status:** The Windows 11 `0.3.0-preview.2` is a local-test Velopack prerelease, not a stable release. Several features below remain component-only, gated, or incomplete; see the [release notes](docs/releases/windows-0.3.0-preview.2.md) and [known issue #32](https://github.com/swigerb/MediaMatch/issues/32).

### Preview feature status

| Area | Status |
|------|--------|
| Native Windows GUI | **Preview** — included in the test prerelease |
| Automatic matching | **Preview** — wrong-season and filename-identity results remain gated ([#18](https://github.com/swigerb/MediaMatch/issues/18), [#21](https://github.com/swigerb/MediaMatch/issues/21)); every preview row is unchecked and requires review |
| Local NFO/XML and offline metadata | **Gated in the UI** — preview only; not complete for release ([#31](https://github.com/swigerb/MediaMatch/issues/31)) |
| Subtitles | **Gated** — download/discovery behavior is incomplete ([#23](https://github.com/swigerb/MediaMatch/issues/23)) |
| Checksums | **Gated** — preview checksum behavior only ([#28](https://github.com/swigerb/MediaMatch/issues/28)) |
| Templates/output roots | **Gated** — preview behavior only ([#29](https://github.com/swigerb/MediaMatch/issues/29)) |
| Provider selection/retries | **Preview** — provider selection is honored and AniDB is skipped when unconfigured ([#26](https://github.com/swigerb/MediaMatch/issues/26)); retry behavior remains gated ([#24](https://github.com/swigerb/MediaMatch/issues/24)) |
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
- **AniDB** — Full HTTP API integration with XML parsing, TVDb fallback mapping, dedicated 1-req/2s rate limiter
- **OpenSubtitles** — Subtitle search and download
- **MusicBrainz + AcoustID** — Music fingerprinting and metadata lookup for audio files
- **Local NFO/XML (Preview/gated)** — NFO/XML metadata support is incomplete and is not part of complete offline matching ([#31](https://github.com/swigerb/MediaMatch/issues/31))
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
- **File Clone Operations** — Move, Copy, Symlink, and Test are available. Hard Link, ReFS Clone, and Auto Clone are visible but disabled with **Unavailable in this preview (#20)**.
- **Music Mode** — ID3v2/Vorbis tag parsing, featuring-artist detection, multi-disc folder organization
- **Subtitle Support (gated)** — Subtitle discovery and rename behavior is not complete for release ([#23](https://github.com/swigerb/MediaMatch/issues/23))

### Desktop UI (WinUI 3)
- **Dual-Pane Layout** — FileBot-inspired source/destination pane design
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
- **Excluded from 0.3.0-preview.2** — Windows 11 File Explorer integration and its registry/context-menu package are deferred ([#20](https://github.com/swigerb/MediaMatch/issues/20)).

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

> *Screenshots coming soon — MediaMatch features a modern WinUI 3 Fluent 2 interface with Mica backdrop, dark mode support, and a dual-pane file organization layout inspired by FileBot.*

---

## Distribution

| Platform | Status | Install |
|----------|--------|---------|
| **Windows 11 x64** | 🧪 Test prerelease | [Windows 11 preview release notes](docs/releases/windows-0.3.0-preview.2.md); the unsigned Velopack package is not a stable/public release |
| **macOS** | 🧪 In Development | Uno Platform head — build from source (requires maccatalyst workload) |
| **Linux** | 🧪 In Development | Uno Platform head — build from source (requires X11 libs) |
| **NAS** | 🔜 Planned | Synology SPK, QNAP QPKG |

---

## Quick Start

### Windows 11 preview install

Download the unsigned x64 Velopack test installer supplied for `0.3.0-preview.2`. It is a test prerelease, not a stable release. Follow the [Windows 11 preview installation and SmartScreen guidance](docs/releases/windows-0.3.0-preview.2.md).

The artifact is `MediaMatch.Desktop-win-x64-preview-Setup.exe`. It installs under `%LOCALAPPDATA%\MediaMatch.Desktop` with package identity `MediaMatch.Desktop`. Uninstall removes that app directory; settings and `undo.json` remain under `%LOCALAPPDATA%\MediaMatch\` and are kept on uninstall (verified in a disposable test environment).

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
- **macOS**: `dotnet workload install maccatalyst` + Xcode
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

```powershell
# Detect media in a folder
MediaMatch.CLI.exe match --path "D:\TV Shows" --recursive

# Music mode
MediaMatch.CLI.exe match --path "D:\Music" --mode music

# Preview a rename
MediaMatch.CLI.exe rename --path "D:\TV Shows" --pattern "{n} ({y})" --dry-run
```

---

## Configuration

For matching in this preview, configure a TMDb or TVDB API key in **Settings** and save it. Provider keys and the datasource apply to the next GUI match without restarting; the Settings save confirms **Saved — applies to the next match.** The CLI does not share live settings behavior yet ([#22](https://github.com/swigerb/MediaMatch/issues/22)). Without a provider key, files do not match and Apply stays disabled:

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

---

## Shell Extension

**Preview status: excluded.** The Windows 11 right-click context menu is deferred and is not part of `0.3.0-preview.2` ([#20](https://github.com/swigerb/MediaMatch/issues/20)). Do not install or expect shell-menu behavior from this prerelease.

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

## How It Differs from FileBot

| | MediaMatch | FileBot |
|--|-----------|---------|
| **License** | MIT | Commercial ($6/year) |
| **Platform** | .NET 11, WinUI 3, Windows + Uno Platform (macOS, Linux) | Java, Swing, cross-platform |
| **UI** | Fluent 2, Mica, dark mode, dual-pane layout | Legacy Swing UI |
| **Matching** | Configurable multi-metric + opportunistic fallback | Fixed algorithms |
| **Providers** | TMDb/TVDb matching, AniDB selection, MusicBrainz, AcoustID, gated NFO/XML and LLM components | TMDb, TVDb, AniDB, AniList, others |
| **Music** | MusicBrainz + AcoustID fingerprinting, ID3v2/Vorbis tags | Limited |
| **Tokens** | `{acf}`, `{dovi}`, `{hdr}`, `{resolution}`, `{bitdepth}`, `{jellyfin}` | Basic AV tokens |
| **Expression Editor** | Visual builder with syntax highlighting and live preview | Format dialog |
| **File Ops** | Preview: Move, Copy, Symlink, Test; Hard Link/ReFS/Auto Clone disabled (#20) | Copy/move only |
| **Checksums** | Preview/gated; algorithms remain incomplete | SFV only |
| **MediaInfo** | Full ffprobe analysis with per-stream tabs | MediaInfo bindings |
| **History** | Built-in history page with session tracking and revert | History dialog |
| **Presets** | Full preset system with toolbar dropdown and hotkeys | Preset editor |
| **Undo** | Write-ahead journal with no entry limit | Manual rollback |
| **Shell Extension** | Deferred/preview only; excluded from this package ([#20](https://github.com/swigerb/MediaMatch/issues/20)) | None |
| **Post-Process** | Plex/Jellyfin refresh, ffmpeg thumbnails, custom scripts | Groovy scripts |
| **AI/LLM** | OpenAI, Azure OpenAI, Ollama (local) | None |
| **Performance** | Parallel scanner, NAS auto-optimization, lazy metadata | Single-threaded |
| **CLI** | Spectre.Console with `match`, `rename`, and `config` commands | Basic CLI |
| **Updates** | Velopack installer for preview; automatic updates not implemented | Manual download |
| **Distribution** | Windows 11 unsigned x64 test prerelease | Manual download |

MediaMatch is inspired by [FileBot](https://www.filebot.net/) and the open-source [FB-Mod fork](https://github.com/barry-allen07/FB-Mod) (FileBot v4.7.9). It is a clean-room rewrite — no FileBot code is used.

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
