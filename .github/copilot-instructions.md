# Copilot Instructions — MediaMatch

## Build, Test, and Lint

```powershell
# Build the GUI app (requires -p:Platform=x64)
dotnet build src\MediaMatch.App\MediaMatch.App.csproj -p:Platform=x64

# Build everything else (CLI, Core, Application, Infrastructure)
dotnet build

# Run all tests
dotnet test

# Run a single test project
dotnet test tests\MediaMatch.Application.Tests

# Run a single test by name
dotnet test --filter "FullyQualifiedName~MetadataProviderChainTests.SearchAsync_ReturnsFirstSuccessfulResult"
```

The repository requires the .NET 11 SDK selected by `global.json`. The App project targets `net11.0-windows10.0.26100.0` and requires the Windows App SDK. The shell extension targets `net11.0-windows10.0.22621.0`, the Linux and macOS Uno heads target `net11.0-desktop`, the Web head targets `net11.0-browserwasm`, and the other projects target `net11.0`.

## Architecture

Clean Architecture with dependencies flowing inward:

```
App / CLI ──► Application ──► Core ◄── Infrastructure
```

- **Core** — Domain models, interfaces (`IMovieProvider`, `IEpisodeProvider`, `IMusicProvider`, `ILlmProvider`, `ISubtitleProvider`, `ILocalMetadataProvider`), enums, expression contracts. Zero external dependencies.
- **Application** — Services, pipeline orchestration (`MatchingPipeline`, `MetadataProviderChain`), batch operations, undo journal. Depends only on Core.
- **Infrastructure** — Provider implementations (TMDb, TVDb, AniDB, MusicBrainz, OpenSubtitles, LLM), HTTP client (`MediaMatchHttpClient`), caching (`MetadataCache`), persistence (`SettingsRepository`), `MediaInfoExtractor`. Depends on Core.
- **App** — WinUI 3 desktop UI with MVVM (CommunityToolkit.Mvvm source generators). Composition root in `App.xaml.cs`.
- **CLI** — Spectre.Console commands. Composition root in `Program.cs`.

## Key Conventions

### C# Style

- File-scoped namespaces (enforced as warning)
- Private fields use `_camelCase` prefix
- `var` preferred everywhere
- Nullable reference types enabled, warnings-as-errors
- Expression-bodied members for single-line methods/properties

### Provider Pattern

All metadata providers follow this shape:

1. Constructor injects `MediaMatchHttpClient`, config/API key, `MetadataCache`, `ILogger<T>`
2. Expose a `Name` property for logging/display
3. Use `MetadataCache` for response caching
4. Map API-specific DTOs (private nested classes) to Core domain models
5. Handle errors by logging and returning null/empty — never throw from search methods
6. LLM providers use raw `HttpClient` + `System.Text.Json` (no SDK), through `LlmHttp`, and throw `LlmServiceException` instead of returning null. Only `MatchSuggestionService` may call them, because it checks the user's consent

### HTTP and Serialization

- `MediaMatchHttpClient` wraps `HttpClient` with retry logic. Use `maxRetries: 0` in tests.
- JSON deserialization uses `System.Text.Json` with `PropertyNameCaseInsensitive = true` but **no** snake_case naming policy. Test JSON must use camelCase keys to match PascalCase DTO properties.

### MVVM (App Layer)

- ViewModels extend `ViewModelBase` (which extends `ObservableObject`)
- Use `[ObservableProperty]` and `[RelayCommand]` source generators from CommunityToolkit.Mvvm
- Navigation via `NavigationService` mapping string keys to page types

### Test Conventions

- xUnit with `[Fact]` and `[Theory]`, FluentAssertions (`.Should()`), Moq
- Test class naming: `{ClassName}Tests`, sealed classes
- Test method naming: `Method_Scenario_ExpectedResult`
- Mock `HttpMessageHandler` via `Moq.Protected()` (since `MediaMatchHttpClient` is sealed)
- Use real `MemoryCache` and `MediaMatchHttpClient` with mocked handler in provider tests
- `NfoMetadataProvider`/`XmlMetadataProvider` implement both `IMovieProvider` and `IEpisodeProvider` — cast to the specific interface to avoid CS0121 ambiguity

### DI Registration

Both composition roots (`App.xaml.cs`, `Program.cs`) use manual `ServiceCollection` registration — no auto-scanning. Services are mostly singletons.

### Settings and Secrets

- Settings stored at `%LOCALAPPDATA%\MediaMatch\settings.json`
- API keys encrypted with Windows DPAPI via `ISettingsEncryption`
- `ISettingsRepository` in Core, implementation in `Infrastructure/Persistence`
- Never read `.env` files or commit secrets

### Commit and Pull Request Credit

swigerb is the only credited contributor. In every commit, pull request, comment and release:

- Set both author and committer to the repository owner's Git identity, never to an AI tool.
- Do not add `Co-authored-by` or any other trailer that names Copilot, Claude or another AI tool, even when a tool or skill suggests one by default.
- Do not add "Generated with" lines or links to AI sessions.
- Leave existing history as it is. Never rewrite `main` or release tags to remove older credits.

### Releases

Cut every release with the checklist in `docs/releasing.md`: prepare it on `dev`, ship `dev` to `main` with a merge commit, then run the release workflows from `main`. Every Store submission needs the WACK x64 and WACK arm64 jobs of its Store upload package run to pass; never run WACK on your own Windows profile. The reasons behind the workflows are in the "Facts behind the process" section of `docs/releasing.md`. Squad's `release-process` and `versioning-policy` skills describe how the Squad tool itself is released; don't follow them for Media Match.

### Error Handling

Provider and pipeline code catches exceptions, logs warnings, and continues with fallbacks rather than failing fast. This is intentional — a single provider failure should not block the entire matching pipeline.

### Logging

- Services use `ILogger<T>` with optional parameter (`ILogger<T>? logger = null`) and `NullLogger<T>` fallback
- Serilog is the backend, wired only in App/CLI composition roots — never reference Serilog in Application or Core layers

### P/Invoke

Infrastructure uses `LibraryImport` (not `DllImport`) with `AllowUnsafeBlocks = true` and partial classes for source generation (see `ReFsCloneHandler`, `HardLinkHandler`).
