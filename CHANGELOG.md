# Changelog

All notable changes to MediaMatch will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.4.0](docs/releases/windows-1.4.0.md)

- **Help:** a new **Help** page has short articles that you can search. **Start the walkthrough** shows you around the app in 11 steps without changing your files. On a new installation it starts when Media Match first opens, and **Esc**, **Skip** or **Finish** closes it for good.
- The bottom of every page shows your Media Match version and where it came from: Microsoft Store, GitHub (Velopack) or a direct build. Select it to open **About**.
- On the Rename page, the new name now sits next to the original file on a wide window, and every row is centered. The status is one size larger, the provider ID button reads **Fix match…**, and the remove button is always visible. It takes the file off the list and never deletes it from disk.
- Point at a matched row's poster on the Rename page, or tab to it, to see a larger poster with the match details: title, episode or year, provider and ID, confidence, date, genres, rating and plot.
- A row stays checked when only a character in the title was changed to make a valid file name. A row that you fix with **Fix match…**, **Choose match** or **Rematch** is checked when it is as clean as a preselected match.
- Remove files from the Rename list with the new **Remove** menu: **Remove checked files** (**Ctrl+Delete**) or **Clear list** (**Ctrl+Shift+Delete**). Nothing is deleted from disk, and removing more than three files that aren't applied yet asks first.
- **Test Plan**, the file action and **More options (…)** look and act like buttons. The file action shows the chosen action, such as **File action: Move**, and **Apply** says which action it will use. **Presets** sits on the same row as **Add files**.
- Every control and menu item on the Rename page has a tooltip, and screen readers read the same text.
- **Episodes** shows more details for each series in the search results, with the full plot in a tooltip. The episodes of the selected series appear in a grid that you can sort by any column, filter by text, season and air date, and set up with **Columns**. Your columns are saved. A series that doesn't exist is now told apart from a service that can't be reached, in the app and the CLI.
- **Subtitles** has a **Cancel** button (**Esc**) while a search runs. It stops the request in flight, and the results found so far stay in the list.
- **Font size** in **Settings** now changes the text on every screen, including **Episodes** and **Subtitles**.
- Message bars, such as **API key required** on **Subtitles**, follow a switch between the light and dark themes right away instead of keeping the old colors.
- Each provider in **Settings** says whether it is **Free** or **Paid**, with the terms in a tooltip. Every provider under **Providers** is free. Under **AI suggestions**, OpenAI and Azure OpenAI are paid and Ollama is free.
- The API key boxes and their **Test**, **Save**, **Clear** and **Get key** buttons line up, however long the saved key is. The Movie, Series and Anime pattern boxes are the same width. In a narrow window, wide rows in **Settings** move below their labels instead of being cut off.
- **Naming style** in **Settings** shows the active style as a radio button, and Media Match remembers it. Choosing a style shows a message under the styles that says it is now active. Editing a pattern by hand switches to **Custom**.
- A helper tool path that points at a file that isn't a Windows program no longer makes Windows show "Unsupported 16-Bit Application" and wait for a click. Media Match reports that the tool couldn't start.
- The OpenSubtitles limit is now given as 5 downloads a day without signing in, as [OpenSubtitles documents](https://opensubtitles.tawk.help/article/about-the-api). Media Match never signs in to OpenSubtitles.

## [1.3.0](docs/releases/windows-1.3.0.md)

- **Watch a folder:** choose your downloads folder in **Settings**, and Media Match matches new files there once they have finished downloading. A bar in the app and a Windows notification tell you when files are ready to review. Media Match must be open, but it can be minimized, and **Start with Windows** can open it that way when you sign in. **Rename confident matches automatically** is off by default. Those renames appear in **History**, where you can revert them.
- See matches as they arrive. On the Rename page, a large folder now fills in row by row while the other files are still being matched, and up to four files are matched at once. With your own TMDB, TVDB or OMDb key, a large folder also finishes sooner. **Apply** stays off until every file is matched and checked for conflicts.
- List the episodes that your TV library lacks. **Find missing episodes...** on the **Episodes** page and `mediamatch missing <folder>` compare a folder with each show's aired episodes and show the gaps per season. Files with several episodes, DVD and absolute numbering, specials and unaired episodes are taken into account, and a service that doesn't answer is never shown as missing episodes. Copy the list in the app, or save it as JSON or CSV with `--to`.
- Save posters, backgrounds and NFO files beside renamed videos, with names that Plex, Jellyfin and Kodi use. Everything is off until you turn it on under **Settings**, or name it in the CLI with `--apply nfo,poster,background`. Files that already exist are never replaced, and every added file is listed in **History** and can be reverted. Posters and backgrounds need your own TMDB API key. NFO files work without it but hold fewer details. Pictures and `tvshow.nfo` for a show are saved only when its folder has the name of the show.
- Connect Plex and Jellyfin in **Settings**, under **Media servers**. Enter the server address and a token or API key, and **Test** says whether it works or what to fix. Turn on **Refresh after rename**, which is off by default, and each saved server scans its library once after every rename. A refresh that fails is reported without marking the rename as failed. Tokens are kept in the encrypted credential store.
- Rename songs. Songs with a title, artist and album in their tags are named offline. Other songs can be identified by their sound with AcoustID and MusicBrainz, once you install Chromaprint (`fpcalc`) and add your free AcoustID key under **Music** in **Settings**. If a song could have several names, you choose.
- Set a separate **Music folder**. Songs no longer go to the series folder.
- Use `--media music` with `match` and `rename`, and the new settings `fpcalc_path`, `acoustid_user_key` and `music_root`, in the command line.
- **AI suggestions:** files that match nothing now have a **Suggest a match** button, if you choose an AI service in **Settings**: OpenAI or Azure OpenAI with your own key, or Ollama. It is off by default. Only the file name is sent, and Media Match asks you first unless Ollama runs on your PC. A suggestion appears only when a metadata provider confirms that the title exists, and you always choose the match yourself. OpenAI and Azure OpenAI may charge your account.
- Find subtitles made for your exact video file. **Subtitles** and `mediamatch subtitle` first look the video up by its OpenSubtitles file hash, then search by name as before. Exact matches come first and are marked in the app, in the CLI table and as `exactMatch` in JSON. Files that are very small, locked, unreadable or stored only online are searched by name alone. Searching uses none of your daily downloads.
- The GitHub installer and the portable ZIP can update themselves: in **Settings**, choose **Check for updates**, **Update now** and **Restart now**. Media Match downloads only what changed when it can. Versions before 1.3.0 don't have the button, so install 1.3.0 yourself once.
- Add **Open in Media Match** to the File Explorer right-click menu for the GitHub downloads, under **Show more options**. It takes any mix of files and folders, as the Store edition does. The installer adds it and uninstalling removes it. In the portable ZIP, turn it on with **File Explorer menu** in **Settings**. The same switch turns it off, and later installers keep that choice.
- The Windows app opens about a quarter to a third sooner, because it is now precompiled.
- The GitHub downloads are smaller. They no longer carry Windows AI, machine learning, search and widget files, .NET debugging files or languages that Media Match never used. The x64 portable ZIP drops from 110 MB to about 89 MB.
- Keep matching when an online service is down. After a few failures in a row, Media Match skips the service for 30 seconds to 2 minutes and goes on with the others, then tries it again by itself. The Rename page and the CLI name each skipped service. In JSON output they are in `warnings`, and the exit code doesn't change.
- Files with their own NFO or XML file are matched without going online. Media Match uses the title and IDs in that file as they are, so an ID that the file doesn't list is left out of the new name.
- Previews that use video details, such as `{resolution}`, are faster the second time. Media Match remembers the details of up to 2,000 files until it closes, and reads a file again when its size or modified time changes.
- **Review match** and **Episodes** use less memory, because posters load at the size they are shown.
- Choose which `ffprobe` and `ffmpeg` Media Match uses with **Helper tools** in **Settings**, or with `config set ffprobe_path` and `config set ffmpeg_path`. The file is checked before it is saved. Without a choice, Media Match looks in the folders on your PATH and then in the standard install folders.
- A damaged video can no longer hold up a preview. `ffprobe` is stopped after 30 seconds, or as soon as you cancel, and the file is still matched by its name.
- Thumbnails made with `--apply thumbnail` follow the same conflict rules as renamed files: a picture that already has the name stays as it is. Added thumbnails are listed in **History** and can be reverted, together with their video or on their own.
- Repair the Plex and Jellyfin library refresh in the CLI (`rename --apply plex-refresh,jellyfin-refresh`). It signs in to Jellyfin 12, which refuses the older method. A refresh that the server refuses, can't complete or doesn't answer is now reported as failed, with the reason. Each run sends one refresh after the last file instead of one per file. If no Plex library is set, every library is refreshed.
- Online replies now have size limits: 32 MB for metadata, 10 MB for a subtitle and 1 GB for the IMDb download. A larger reply isn't used, and Media Match says which service sent it.
- Every release file has a signed build record. Run `gh attestation verify FILENAME --repo swigerb/MediaMatch` with the [GitHub CLI](https://cli.github.com) to prove that this repository built your download.
- See [SECURITY.md](SECURITY.md) for how to report a security problem. Every change to Media Match is now scanned for security problems.

## [1.2.0](docs/releases/windows-1.2.0.md)

- Name files that hold several episodes with the full range and every title, such as `S01E01-E03 - Pilot & Cat's in the Bag & ...`. A file whose episodes aren't one consecutive range in a season stays unmatched instead of being named as a single episode.
- Add the pattern tokens `{tmdbid}`, `{imdbid}`, `{tvdbid}`, `{tvmazeid}`, `{vf}`, `{vc}`, `{ac}`, `{channels}` and `{edition}` to the app and the CLI. An ID that the provider didn't supply is left out together with its label, so `[tvdbid-{tvdbid}]` never leaves an empty tag.
- Rename movies, TV episodes and anime together when they have different library folders. Each file goes to its own folder with its own pattern, in one reviewed plan that is applied and undone as a whole, in the app and the CLI. Before, a mixed batch was refused.
- Rename subtitles, metadata and artwork only with the video they really belong to. `Movie.en.forced.srt` and `Movie-poster.jpg` still follow `Movie.mkv`, but `Movie.Returns.srt` no longer does, and a file that could belong to two videos stays where it is. Checking a video in **History** also checks its companion files, so they are reverted together.
- Turn companion files off with **Subtitles, metadata and artwork** in **Settings**, `--companions false` or `config set rename_companions false`. Companion files that you add yourself still follow their video.
- Optionally remove source folders that a move leaves empty. It's off by default: turn on **Remove empty source folders** in **Settings**, or use `--remove-empty-folders` or `config set remove_empty_folders true`. The folders you added, folders that still hold anything and linked folders always stay. **History** lists the removed folders, and undo recreates them.
- When a name you edit is already taken, **Suggest available name** fills in the next free numbered name. Nothing is applied until you choose **Update**.
- See each rename as one card: the poster or media type, the source file, the new name, the active action and a status with its own icon and color. A conflict shows a short reason with **Edit filename** and **Skip** first and the other choices under **Resolve**. Unknown file sizes and resolutions are left out.
- After you send episodes to **Rename**, move files and episodes independently: drag either side of a card, use its move button, or press Alt+Up or Alt+Down. Episodes without a file and files without an episode stay visible, and every changed pair is previewed again and must be checked again.
- Fix anime lookups with AniList, which rejected every request (HTTP 400). A provider that doesn't answer in time now counts as failed, so the match goes on with the next provider instead of stopping.
- **Settings** labels AniList and Jikan as anime providers and shows **No key required** for the free providers. If a provider's last lookup failed, its row says so until a lookup works again. A rejected key that isn't saved shows one status, **Invalid key · not saved**.
- The local IMDb index card says what it is doing, from **Downloading** and **Indexing** to the installed title count or **Cancelled**. **Cancel** first asks in the card and says whether an installed index is kept. Long actions, such as accepting the IMDb terms, wrap at large text sizes instead of being cut off.
- Failures in the app are explained in your language, without command-line options. **Subtitles** asks for the OpenSubtitles key as soon as you open it, links to the setting and removes the notice once a key is saved.
- **History** no longer shows a stray dot before each result.
- While **Review match** is open, the Rename page says it is waiting for your selection instead of **Working**. The dialog's cards and options wrap at large text sizes, and everything scrolls as one list.

## [1.1.3](docs/releases/windows-1.1.3.md)

- Fix names for titles that contain a colon. **Dexter: Resurrection** is now named `Dexter Resurrection` in folder and file names instead of `Dexter- Resurrection`. A colon between numbers, such as `12:30`, still becomes a dash.

## [1.1.2](docs/releases/windows-1.1.2.md)

- Show each candidate's year, network, country, status and poster in **Review match** after an automatic match, so shows with the same name are easy to tell apart.
- Show the Local IMDb index update as two steady progress bars, one for the download and one for indexing, with fewer screen reader announcements. Keyboard focus stays on the index buttons when you start, cancel or finish an update.
- Announce when files finish loading, are removed or are cleared on **Rename**, and when a match finishes.
- On **Subtitles**, **Use Loaded Files** and **Use source folder** are available only when they can act, and screen readers explain why.
- Load hundreds of files faster without freezing the window.
- Show each provider key's saved status and last test result as colored status pills in **Settings**, which also take less vertical space.
- Fix the OpenSubtitles key test, which reported any key as valid. It now checks the key without using a download.
- Show how many OpenSubtitles downloads remain after each download, and explain when the daily limit is reached instead of showing a generic error, in the app and the CLI.
- Fix OpenSubtitles downloads that failed when the provider's file name had no subtitle extension. Downloads are now always saved as SubRip (`.srt`).
- Add **Clear list** to the Rename page's **More options** menu to remove every file from the list without changing the files.
- Follow the Windows display language in English, German, Spanish, French and Japanese in the GitHub builds.

## [1.1.1](docs/releases/windows-1.1.1.md)

- Fix **Use selection** and Enter in **Review match** so you can preview the exact Local IMDb movie you chose, even when two movies share a title.

## [1.1.0](docs/releases/windows-1.1.0.md)

- Open files and folders from the Windows 11 File Explorer menu in the Microsoft Store edition.
- Search for a match by title, apply a series choice across episodes, and edit or reorder individual rows.
- Check saved rename plans for changes and export history as JSON or CSV.
- Add CLI context, shell completion, compact JSON, subtitle downloads and update checks.

## [1.0.0]

This entry records the prepared 1.0.0 source identity and remains neutral to
package, publication, and native-acceptance status. It makes no release or
sign-off claim.

### Added
- Windows 1.0.0 Candidate V packages include native `win-x64` and `win-arm64` Velopack installers for the Windows desktop app
- Unified metadata provider resolution with keyless TVMaze and Wikidata fallbacks, resilient caching, and provider-specific diagnostics
- Optional OMDb provider with protected API-key storage and credential recovery
- Keyless AniList and Jikan anime providers, plus a hardened Wikidata movie provider
- Opt-in local IMDb indexing and provider attribution/credits in the application
- Readable rename history, contextual diagnostics, a separate test-plan flow, and a MediaInfo inspector
- UI workflow support for settings onboarding, immediate preset edits, expression editing, series/episode selection, and paired source/proposal rename review
- Isolated settings and log profiles for desktop test runs
- The CLI and in-app console now accept `help` and `help <command>` as aliases for `--help`; an unknown help target lists the valid commands. (#184)

### Changed
- Metadata lookup and provider routing now share a canonical provider identity and kind-scoped datasource selection between the GUI and CLI
- Episode candidate automation identifiers are provider-unique and malformed provider IDs are rejected before network requests
- Provider transport, cache lifetimes, telemetry, and cache/error recovery behavior are now shared across providers
- macOS x64 cross-platform CI uses the `macos-26-intel` runner and retains native CLI smoke coverage

### Fixed
- Same-file identity now uses Windows volume/file identity and Unix device/inode identity, with normalized path fallback (#190)
- Match cancellation and History revert include hardened focus recovery, with native validation recorded separately (#191)
- Removed unreachable conflict-dialog code; the shipped inline conflict row is the only conflict UI and unresolved conflicts block Apply (#195)
- Rename review, minimum-width layout, dialog theming, preset/editor reachability, console/plan presentation, and keyboard-accessible actions across the tested source UI
- Provider authentication failures now report errors with nonzero CLI exit codes
- Unknown CLI options, template syntax, and legacy/compatibility invocation combinations fail with usage or authentication errors instead of misleading success
- Test-profile isolation and cross-platform test timing/profile-routing gaps
- Uninstall no longer creates the default MediaMatch profile. (#182)
- Home load and clear actions now announce status once per phase with consistent, polite announcements. (#183)
- Match cancellation and history revert now recover focus instead of leaving keyboard or screen-reader navigation stranded. (#185)
- Repeat Copy destinations are now recognized as no-ops, while cancelled rows are not mislabeled and undo safety is preserved. (#186)

### Security
- Provider credentials remain protected in the settings store and telemetry avoids private data

### Known limitations
- The 1.0 source does not imply a public release, in-app updater, Microsoft Store listing, signing approval, or native Windows 11 designer sign-off
- Native UX, keyboard, Narrator, High Contrast, ReFS copy-on-write, WinGet/NAS distribution, and Uno Linux/macOS acceptance remain separate gates
- The Windows shell extension, Store package, and external ReFS/native entry points are not included in the 1.0 scope

## [0.2.0] — 2026-04-27

### Added

#### Metadata Providers
- **AniDB provider** — Full HTTP API integration with XML parsing, TVDb fallback mapping, and a dedicated 1-req/2s rate limiter (Phase 15)
- **MusicBrainz provider** — Music metadata lookup with 1-req/1s rate limiting via `SemaphoreSlim` (Phase 24)
- **AcoustID provider** — Audio fingerprint-based identification; API key stored in `ApiKeySettings` (Phase 24)
- **Local NFO/XML metadata** — `NfoMetadataProvider` and `XmlMetadataProvider` parse sidecar files as the highest-priority source; `ILocalMetadataProvider` interface enables file-path-based lookups without breaking clean architecture (Phase 23)
- **`MetadataProviderChain`** — Priority-ordered provider resolution with `ILocalMetadataProvider` fast-path check (Phase 23)

#### Matching
- **Opportunistic matching** — Fallback mode triggered when strict matching (0.85) fails; returns ranked `MatchSuggestion[]` at 0.60 confidence threshold for user selection (Phase 16)
- **`MatchSelectionDialog`** — Displays ranked match suggestions with poster thumbnails so users can confirm ambiguous matches (Phase 20)
- **Multi-episode detection** — 6 regex patterns covering common multi-episode filename formats; output strategies for Plex (`S01E01E02`) and Jellyfin (`S01E01-E02`) naming (Phase 22)

#### Binding Tokens & MediaInfo
- `{jellyfin}` — Jellyfin-compatible episode naming token (Phase 17)
- `{acf}` — Audio channel format (e.g., `5.1`, `7.1`) (Phase 17)
- `{dovi}` — Dolby Vision flag (Phase 17)
- `{hdr}` — HDR format string (e.g., `HDR10`, `HDR10+`) (Phase 17)
- `{resolution}` — Resolution label (e.g., `4K`, `1080p`, `720p`) (Phase 17)
- `{bitdepth}` — Bit depth string (e.g., `10-bit`, `8-bit`) (Phase 17)
- `MediaInfoExtractor` — Uses `ffprobe` to populate AV-quality tokens from stream metadata (Phase 17)

#### AI/LLM Integration
- Pluggable `ILlmProvider` interface for AI-assisted renaming logic (Phase 18)
- **OpenAI provider** — GPT model integration via OpenAI API (Phase 18)
- **Azure OpenAI provider** — Enterprise Azure-hosted model support (Phase 18)
- **Ollama provider** — Local LLM inference with no API key required (Phase 18)

#### UI — Dark Mode & HiDPI
- Windows 11 Immersive Dark Mode support (Phase 19)
- HiDPI/4K display scaling support (Phase 19)
- Configurable font scaling with live preview in Settings (Phase 19)
- `FontPreviewText` and `FontPreviewCaption` computed properties on `SettingsViewModel` (Phase 19)

#### UI — Enhanced Dialogs
- **`ConflictDialog`** — Shows plain-language explanations of rename conflicts with resolution options (Phase 20)
- **`MatchSelectionDialog`** — Thumbnail-backed match picker for opportunistic match confirmation (Phase 20)
- `ThumbnailService` — ffmpeg-based thumbnail generation with `%TEMP%` caching (Phase 20)

#### File Handling
- **File clone operations** — ReFS Copy-on-Write (instant, zero disk churn), NTFS hardlinks, automatic copy fallback for unsupported filesystems (Phase 21)
- **Music mode** — Minimal ID3v2 and Vorbis comment tag parsing (zero extra NuGet dependencies), featuring-artist detection, multi-disc folder organization (Phase 24)
- `MusicDetector` — Raw byte-level tag reader extracting title, artist, album, track, disc, genre, year with filename fallback (Phase 24)

#### Shell Extension
- Windows 11 right-click context menu entry for all files and folders (Phase 25)
- Registry-based registration under `HKCU\Software\Classes\*\shell\MediaMatch` (Phase 25)
- Preset submenu dispatches to `MediaMatch.CLI.exe` with selected path (Phase 25)
- `MediaMatch.ShellExtension` project added to solution (Phase 25)

#### Scripting & Automation
- **Post-process pipeline** — `IPostProcessAction` interface with `IsAvailable` runtime check; all actions registered as `IEnumerable<IPostProcessAction>` in DI (Phase 26)
- **Plex library refresh** action — HTTP call to Plex Media Server after rename (Phase 26)
- **Jellyfin library refresh** action — HTTP call to Jellyfin server after rename (Phase 26)
- **ffmpeg thumbnail generation** action — Creates poster/thumbnail images post-rename (Phase 26)
- **Custom script** action — Runs user-defined PowerShell or bash scripts (Phase 26)
- CLI `--apply` flag — Opt-in execution of post-process actions; no actions run without this flag (Phase 26)
- OTel spans per action for action-level performance monitoring (Phase 26)

#### UI — Accessibility & Notifications
- `AutomationProperties.Name`, `AutomationProperties.HelpText`, `AutomationProperties.LiveSetting`, and `AutomationProperties.HeadingLevel` on all interactive controls (Phase 27)
- `TabIndex` and `AccessKey` bindings across all pages for full keyboard navigation (Phase 27)
- `KeyboardShortcutsDialog` — Press `F1` anywhere in the app to open a full shortcut reference (Phase 27)
- `NotificationService` — `InfoBar`-based notifications (Success/Error/Info) with 5-second auto-dismiss via `DispatcherTimer` (Phase 27)
- `ProgressRing` feedback during folder scan, file count badge, and empty-state with action button (Phase 27)

#### Performance & NAS
- `ParallelFileScanner` — `Channel<T>`-based producer/consumer pipeline for high-throughput folder ingestion (Phase 28)
- `NetworkPathDetector` — Detects UNC/mapped-drive paths and automatically reduces concurrency and increases timeouts for NAS workloads (Phase 28)
- `LazyMetadataResolver` — Defers provider API calls until results are actually consumed (Phase 28)
- Configurable performance tuning: worker count, rate limits, cache TTL all exposed in `AppSettings` (Phase 28)

### Tests
- Test suite expanded from **264 → 621 tests** covering all new providers, matchers, file operations, and services

---

## [0.1.0] — 2026-04-27

### Added

#### Core Engine
- Heuristic media file matching using edit-distance, Jaccard similarity, and bigram overlap
- `BipartiteMatcher` for optimal file-to-metadata assignment
- `EpisodeMatcher` with season/episode number extraction and fuzzy series name matching
- Scriban-based expression engine for flexible rename patterns (`{n}`, `{s00e00}`, `{t}`)
- `MediaType` detection (Movie, TvSeries, Anime, Subtitle) from file attributes

#### Metadata Providers
- TMDb movie provider with search, lookup, and artwork
- TMDb episode provider for TV series metadata
- TVDb episode provider as fallback source
- `MediaMatchHttpClient` with sliding-window rate limiter (38 req/10s)
- In-memory metadata cache with configurable TTL

#### File Operations
- `FileOrganizationService` — end-to-end rename pipeline with rollback on failure
- `RenamePreviewService` — preview renames without touching the filesystem
- `MediaAnalysisService` — file detection and metadata extraction
- `MatchingPipeline` — multi-provider matching with 0.85 confidence threshold and fallback
- `IFileSystem` abstraction for testable file operations

#### Batch Operations & Undo
- `BatchOperationService` — parallel file processing with configurable concurrency (default 4)
- Per-file status tracking (Pending → Processing → Success/Failed)
- Progress reporting with cancellation support
- `UndoService` — rolling journal of rename operations (max 100 entries)
- Undo journal persisted at `%LOCALAPPDATA%/MediaMatch/undo.json`
- One-click undo from the UI toolbar

#### Desktop Application (WinUI 3)
- Fluent 2 design with Mica backdrop
- Home page — file list with original/new name, confidence, media type columns
- Settings page — API key configuration with encrypted storage (Windows DPAPI)
- About page — version info and project links
- Navigation via `NavigationView` + `Frame` with `NavigationService`
- MVVM architecture using CommunityToolkit.Mvvm with partial property source generation
- Dark/light theme support via `ThemeResource` bindings
- Batch progress bar with real-time status updates
- Keyboard shortcuts: Ctrl+O (add folder), Ctrl+A (select all), Delete (remove), Ctrl+Z (undo), F5 (refresh)

#### Settings & Configuration
- `AppSettings` model with nested API key, rename, and output folder settings
- `SettingsRepository` — thread-safe JSON persistence with atomic writes
- `SettingsEncryption` — Windows DPAPI encryption for API keys (`ENC:` prefix)
- First-run detection with welcome banner

#### Observability
- Serilog structured logging (file + console sinks)
- OpenTelemetry tracing with `ActivitySource` instrumentation
- Global unhandled exception handler

#### Infrastructure
- Clean architecture: Core → Application → Infrastructure → App/CLI
- DI container with `Microsoft.Extensions.DependencyInjection`
- 157+ unit tests across matching, detection, and expression engines

### Notes
- CLI (`MediaMatch.CLI`) is scaffolded but commands are not yet wired
- Velopack auto-update integration is planned for v0.2.0
- Subtitle search/download UI is planned for v0.2.0
