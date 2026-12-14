# MediaMatch command compatibility

The terminal executable and native command pane use the same `MediaMatch.Commands`
System.CommandLine tree. The CLI remains a standalone Spectre.Console host; the
pane supplies its own structured output and interaction adapters.

## Revision provenance

| Revision | Role | Evidence boundary |
|---|---|---|
| `8fdc7ba414836104c7a31fcdb2f88d7d1e7468c8` | Published CI evidence checkpoint | CI run 49187568308 and CrossPlatform run 49187568245 succeeded. UX run 49187568249 failed at the fail-closed gate and remains BLOCKED. |
| `a4af890c72b4cfa9b68b5397db4d88267190d5ef` | Current reviewed source checkpoint, descended from published 8fd through the review chain | Includes reviewed GUI source `d2215483a46f9ab2f53a01d03ba1e638b7ed23fa` and source-approved UI `6d8f6215b595643148ac855a66c924e39a5d0c5d`, forced-media and parsed-query fixes, TMDb domain preservation, command defaults with explicit presence, and structured replacement rules. The pinned composed set passed 1,788 tests with 3 skipped and 0 failures. Parent App Release x64 build had 0 errors and 5 Pivot warnings. |
| `df30d37769e1952b03a1a58adb2d22803885e960` | Immutable preview.5 package source | Produces the unsigned private 0.3.0-preview.5 candidate only. It is not installed or published and does not contain later source changes. |
| `34807d6dfbdc236258721cd15500c9199e0c75cd` | Historical source-approved command checkpoint | 1,707 tests passed, 3 skipped and 0 failed in that historical run. It is not a full-suite claim for later revisions or a package certificate. |

Revision `8bbc8a0135b41659f547cf95b97a198fd04c73c8` was UX-rejected for tertiary
help text at 3.30:1 Light and is superseded by the later reviewed
`a4af890c72b4cfa9b68b5397db4d88267190d5ef` source. The 66 focused checks passed
and 1 live check was skipped; that result belongs to the rejected intermediate
source and is not release evidence.

## Scan and match migration

`scan` is the compatibility command for the pre-migration `match` behavior: it
detects file media type without metadata lookup. `match` now performs metadata
lookup and returns resolved provider, provider ID, year, confidence and
`applyReady`. Existing scripts that only need detection can replace `match` with
`scan`, or keep the command name and pass `--detect-only`.

## mNamer settings mapping

This is a capability inventory for **MediaMatch source `34807d6`**, not a
declaration of completed parity. The pinned mNamer 2.8.0 sources are
[settings and directives](https://github.com/jkwill87/mnamer/blob/f352733508631e793ec5355121fd2c98b3faff35/mnamer/setting_store.py),
[argument handling](https://github.com/jkwill87/mnamer/blob/f352733508631e793ec5355121fd2c98b3faff35/mnamer/argument.py)
and [target processing](https://github.com/jkwill87/mnamer/blob/f352733508631e793ec5355121fd2c98b3faff35/mnamer/target.py).
The older wiki is not authoritative where these disagree.

Use an explicit MediaMatch verb (`scan`, `match` or `rename`) and the canonical
spelling below. mNamer's short/compact aliases, such as `-b`, `--movieapi` and
`--nocache`, are not promised as literal aliases. Format strings must use
MediaMatch's template syntax rather than copying Python format strings.

| mNamer capability | MediaMatch mapping | Terminal at 34807d6 | Native at 34807d6 | Evidence or remaining acceptance |
|---|---|---|---|---|
| Targets | Repeat `--path` or positional paths after a verb | Implemented | Implemented, invocation-local CWD | E1 path/quoted-input tests; E2 scan test |
| `--batch` | `--batch` / `--non-interactive` | No unattended prompts; reviewed apply requires `--yes` | Same authorization rule | E2 batch-without-yes; E3 reviewed-plan authorization |
| `--verbose` | `--verbose` | Redacted invocation summary on stderr | Structured informational summary | E1/E2 diagnostics cases; not per-item execution tracing or a global log-level change |
| `--hits` | `match --hits <COUNT>` / `rename --hits <COUNT>` | Defaults to 10 for rename (previously unlimited) and limits retained candidates returned or offered for each metadata search | Same shared rename/match candidate limit | The configured `hits` default now applies to rename when `--hits` is omitted; explicit options override it |
| `--no-style` | `--no-style` | Disables Spectre ANSI styling | Structured XAML output has no terminal ANSI styling | Source behavior; no dedicated styling-equivalence case |
| Interactive selection | `--provider` with `--candidate` or exact ID; native selection dialog | Implemented | Implemented | E2 ambiguous selection; E3 exact selection |
| Help/version | `--help`, `--version` | Implemented | Same command tree | Native-RID CLI smoke; installed pane interaction still unverified |
| `--recurse` | `--recursive` / `--recurse` | Implemented | Implemented | E1 request equivalence; E3 README process example |
| `--ignore` | Repeat `--ignore <REGEX>` | Bounded regex filtering | Bounded regex filtering | E1 malformed regex; E3 before-mutation rejection; complete filter parity not yet demonstrated |
| `--mask` | `--mask <GLOB[,GLOB...]>` | Implemented | Implemented | Shared discovery source; dedicated cross-host filter case still needed |
| `--media` | Values: `auto`, `movie`, `episode`, `series`, `tv`, `music` | Forced-media and provider-domain preservation are source-corrected at `a4af890` | Shared forced-media/provider-domain behavior is source-corrected at `a4af890` | Caller-native domain QA is approved and integrated at `5591e63`; mixed automatic `movie_api`/`episode_api` routing per detected file is in source `36e3df3` |
| `--lower`, `--scene` | Same long options on rename | Transform generated path segments | Same shared transformation | E2/E3 contained-path cases |
| `--language` | `--language <CODE>` / `--lang` | Invocation-local provider language | Match and rename use invocation-local language | E2 language scope and native rename options |
| `movie_format`, `episode_format` | `--movie-format`, `--episode-format` | Implemented | Implemented, including explicit media override | E4 exact pattern/root destinations; lookup-domain limitation is separate |
| Per-type directories | `--movie-directory`, `--episode-directory` | Implemented | Implemented, including explicit media override | E4 exact destination roots |
| `replace_before` | `--replace-before SEARCH=REPLACEMENT` | Transforms parsed string metadata before lookup | Same shared parsed-metadata pipeline | E5 real provider queries and CLI/native preview paths; JSON config supports every .NET regex search; templates are not rewritten |
| `replace_after` | `--replace-after SEARCH=REPLACEMENT` | Rewrites generated path segments | Same shared transformation | E2/E3 contained-path cases; JSON config supports every .NET regex search |
| `movie_api` | `--movie-api` with `TMDb` or `OMDb` | Restricts normal search to that provider; provider-only rename is review-only | Same shared selection contract | E1/E5 provider-only search and selection tests; exact selection is still required to authorize ambiguous work |
| `episode_api` | `--episode-api` with `TVMaze` or `TVDb` | Restricts normal search to that provider | Same shared selection contract | TVDb is a MediaMatch extension; 2.8.0 removed it |
| `--id-imdb`, `--id-tmdb`, `--id-tvmaze` | Those options or `--imdb-id`, `--tmdb-id`, `--tvmaze-id` | Infer OMDb, TMDb or TVMaze respectively | Same shared converter | E1 canonical provider inference and namespace tests |
| Historical `--id-tvdb` | `--id-tvdb` / `--tvdb-id` | Infers TVDb | Same shared converter | MediaMatch extension, not an active mNamer 2.8.0 option |
| Generic exact selection | `--provider NAME --provider-id ID` or `--candidate INDEX` | Explicit provider required | Same validation | E1 provider/namespace tests; E3 exact reviewed selection |
| `--test` | `--test` / `--dry-run` | No file mutation or post-actions | Same preview-only contract; `--apply` is rejected; Uno apply stays gated | E3 reviewed dry-run and post-action rejection; native-RID NFO smoke |
| `--apply ACTIONS` | `--apply ACTIONS` | Runs selected actions only after successful committed renames; failures are per-item results | Rejected before mutation; native post-actions remain gated | Terminal post-actions require the `mediamatch` CLI. A future reviewed-plan post-action design is pending; unknown/unavailable actions still fail with redaction before processing |
| `--no-guess` | Same long option | Direct apply requires selection or reviewed plan; dry-run, test and save-plan may omit selection | Same validation | `--action test` is a non-mutating preview for the no-guess rule |
| `--no-overwrite` | Same long option; no-clobber is mandatory | Cannot disable no-clobber | Cannot disable no-clobber | E2/E3 occupied-destination preservation |
| `--no-cache` | Invocation-local cache bypass | Does not delete cache | Does not delete cache | E3 provider-cache bypass; native scope is source-reviewed |
| `--clear-cache` | `cache clear` | Explicit clear, with failures reported | Same command/service | E3 real cache clear/failure; no equivalent root alias is claimed |
| `--config-dump` | Root `--config-dump` or `config dump` | Redacted effective defaults/file/profile configuration | Same command and redaction | E3/E6 configuration cases |
| `--config-ignore` | Same long option | Defaults for this invocation; explicit flags still apply | Invocation-local defaults without changing GUI settings | E4 real scope disposal and overlapping-snapshot checks; cache bypass remains separate |
| `--config-path`, ancestor config discovery | `--config-path FILE`; nearest `.mediamatch.json`, then home | Implemented for reusable command defaults and the existing stable settings keys | Same resolution and invocation-local settings | E6 foundation tests; explicit presence prevents defaults from overriding explicit flags |
| API-key settings | `config set omdb_api_key`, `tmdb_api_key`; shared encrypted store | Implemented | Supported settings keys, with redaction | E3 production configuration/encryption cases; no embedded upstream key is copied |
| `api_key_tvmaze` | No key needed or transmitted to the public TVMaze API | Keyless TVMaze | Keyless TVMaze | Live TVMaze acceptance; obsolete key setting is not reproduced |

The settings inventory covers all fields declared in `setting_store.py:36-355`.
Two important 2.8.0 reconciliations: `argument.py:80-85` rejects TVDb IDs, and
`setting_store.py:443-450` rejects removed TVDb configuration. MediaMatch's TVDb
support is additional functionality. mNamer `replace_before` acts on parsed
metadata. MediaMatch now follows that ordering while keeping physical source
identity and canonical provider-returned metadata separate.

Evidence keys name executable cases, not blanket coverage:

- **E1:** [shared command tests](../tests/MediaMatch.Commands.Tests/MediaMatchCommandLineTests.cs):
  `InvokeAsync_ArgvAndQuotedConsoleInput_ProduceEquivalentRequest`,
  `InvokeAsync_ExternalIdOnly_InfersCanonicalProvider`,
  `InvokeAsync_RenameHits_IsRejectedBeforeExecution`,
  provider-only selection, diagnostics, and namespace/regex/Unicode/UNC cases.
- **E2:** [native executor tests](../tests/MediaMatch.App.Tests/Services/ApplicationCommandExecutorTests.cs):
  detection/language scope, candidate limits, config-ignore defaults, batch
  authorization, exact reviewed apply, occupied destinations and ambiguity.
- **E3:** [production CLI tests](../tests/MediaMatch.CLI.Tests/Commands/ProductionEntrypointTests.cs):
  `RenameMNamersOptions_ProduceDryRunOnlyContainedScenePaths`,
  `ConfigIgnoreAndDump_UseDefaultsAndRedactPersistedSecrets`,
  `ReadmeExamples_NonemptyOfflineFixtures_DetectPreviewAndListConfiguration`,
  cache, per-media output, exact selection and reviewed-plan cases.
- **E4:** Native `InvokeAsync_MediaOverride_UsesResolvedMediaPatternAndRootThroughNativeParser`
  and CLI `RenameMediaOverride_UsesDistinctConfiguredPatternAndRootThroughProductionEntryPoint`
  assert exact destinations through the real preview engine, but deliberately
  supply matching metadata. They do not prove provider-domain lookup.
  `ExecuteAsync_ConfigIgnorePreviewExceptionOrCancellation_DisposesInstrumentedScope`
  and `ConcurrentInvocationSnapshots_DisposeNestedScopesBeforeEachFlowReturns`
  check disposal and values inside overlapping invocation flows.
- **E5:** [matching tests](../tests/MediaMatch.Application.Tests/Pipeline/MatchingPipelineTests.cs)
  cover transformed provider queries for automatic, provider-only and explicit
  candidate selection. [preview tests](../tests/MediaMatch.Application.Tests/Services/RenamePreviewServiceTests.cs)
  cover raw identity and isolated dot/extension replacement boundaries.
  `RenameReplaceBefore_ProductionProcessUsesTransformedFnAndPreservesNfoSource`
  and `ExecuteAsync_ReplaceBefore_PassesRulesToRealPreviewAndLeavesRawSource`
  exercise the actual CLI process and native parser/preview respectively.
- **E6:** [configuration parser/resolver tests](../tests/MediaMatch.Commands.Tests/ConfigurationFoundationRegressionTests.cs)
  and [production configuration tests](../tests/MediaMatch.CLI.Tests/Commands/ConfigurationFoundationProcessTests.cs)
  cover colon/response syntax, strict JSON error categories, home fallback,
  exact persisted values, redaction and profile protection. A real CLI/NFO
  dry-run proves explicit movie format and directory flags win over file and
  profile values without changing media, configuration or the journal.
  The native nested-response test distinguishes invocation CWD from process
  CWD and has retained mutation-red/restored-green evidence. The CLI nested
  response test is a positive smoke only, not a CWD discriminator.

## Parsed replacements and configuration files

Before-replacements run in order on parsed release strings and the inferred
series title before provider lookup. They do not rewrite template text, numeric
season/episode identity, the physical source path or local sidecar lookup.
Provider-returned canonical metadata remains authoritative. `{fn}` transforms
only the raw filename stem; `{file}`, `{ext}` and `{extension}` retain raw
identity. `ReleaseInfo.OriginalFileName` is a transformed metadata label, not a
physical path or the source of the `{fn}` binding.

Configuration files accept `replace_before` and `replace_after` as JSON objects
whose property names are regex SEARCH values and whose string values are
REPLACEMENT values. Object SEARCH values are carried as structured
`(search, replace)` pairs, so regex constructs and literal text containing `=`
are represented without reinterpretation. Existing arrays and strings using
`SEARCH=REPLACEMENT` remain accepted. On the command line, each argument is
split at its first unescaped `=`; an encoded regex form such as `\x3D` remains
accepted in SEARCH. The persisted settings reader accepts existing string
rules and preserves them on unrelated updates; changed rules are serialized
as structured objects whenever a string form would be ambiguous.

Configuration precedence is explicit file, otherwise nearest ancestor
`.mediamatch.json` (including the invocation directory), otherwise a home file.
A selected file overlays fresh defaults, **not** the persisted profile. With no
file, the shared persisted profile is used. `--config-ignore` bypasses both
sources. Explicit command options win. This is a settings-file foundation:
reusable command defaults such as language, recursion, filters, media, action
and replacement lists are implemented at the reviewed `a4af890` source.
Explicit presence is retained so explicit command options win over defaults.

Files are strict flat JSON with supported settings keys and command-default keys
for `config get/list/set`; unknown or duplicate normalized keys, unsupported value types,
invalid cache duration and malformed JSON are errors. File-supplied credentials
are plaintext input, although display and errors redact values; do not commit
credential-bearing configuration files. API keys written with `config set`
still use the shared encrypted store.

Relative configuration paths and output roots resolve against the command's
invocation directory, not the selected configuration file's directory.
Response files, including nested `@file` includes, also resolve against the
invocation directory, not the containing response file's directory. Blank and
`#` comment lines are skipped and quoted arguments are supported. Recursive
includes and nesting beyond 32 files fail with exit 2.

`config set` writes the persisted store only. When a discovered file shadows
it, the command warns that effective reads still use the file. A malformed
discovered file blocks the command; explicit-file and ignore modes cannot be
combined with `config set`. Configuration isolation does not clear the shared
metadata cache; use `--no-cache` when an uncached lookup is required.

## Retained safety contract

The safety requirements recorded in [#42](https://github.com/swigerb/MediaMatch/issues/42)
preserve the existing no-clobber/reviewed-plan contract. They do not approve
unimplemented non-safety capabilities:

- MediaMatch never copies mNamer's bundled movie-service credential. Configure
  `omdb_api_key` or `tmdb_api_key` in the shared encrypted settings store.
- Overwrite remains prohibited. Use a new output path, remove the conflicting
  destination explicitly, or rely on the failed result.
- Ambiguous candidates are not auto-applied. Batch mode fails or previews them
  for review; `--hits` bounds match and rename candidates returned or offered
  for review and does not authorize a candidate.
- Applying saved work uses exact reviewed-plan identities and destinations.
  `--plan` cannot be combined with pattern, provider, filter, language or
  mutation overrides, including post-actions. The terminal CLI runs post-actions
  only after direct committed work; preview, save-plan and reviewed-plan modes
  never run them. Native post-actions are rejected pending a reviewed-plan
  post-action design.
- Cache bypass and explicit `cache clear` are separate operations. `--no-cache`
  never deletes shared persistent entries.

## Unapproved preview restrictions

The reviewed source has the following retained restrictions; they are not
waived parity differences:

- Rename hits may be limited for review with `--hits`; unresolved candidates must still be selected.
- Native console rename mutation is restricted to reviewed plans. Windows
  supports applying an exact reviewed plan with confirmation or `--yes`;
  unreviewed direct apply is refused on every native host. Linux and macOS
  native rename mutation remains unavailable.
- Native post-actions are gated pending an approved reviewed-plan post-action
  design. Use the terminal `mediamatch` CLI for current post-action execution.
- Full native/CLI parity and the `match` migration decision remain incomplete.
- Configured `movie_api`/`episode_api` defaults are provider-only selection,
  not identity authority. Without `--media`, each file now routes to the
  configured provider for its detected domain (source `36e3df3`); files whose
  domain has no configured route, including Music, stay on unrouted automatic
  lookup. Because the selection is provider-only, a plain applying `rename`
  with these defaults is refused with exit 2 until an exact ID or candidate is
  given; `--dry-run`, `--action test` and `--save-plan` still preview, and
  `--config-ignore` bypasses the defaults. Exact IDs or candidates that match
  no file's route produce a per-file no-match or failure rather than a guess.
- Native Windows 11 keyboard, Narrator, High Contrast, external-provider, and
  native installation gates are not waived.

Revision `a4af890c72b4cfa9b68b5397db4d88267190d5ef` includes reviewed GUI source
`d2215483a46f9ab2f53a01d03ba1e638b7ed23fa` and source-approved UI
`6d8f6215b595643148ac855a66c924e39a5d0c5d`. It adds forced-media and parsed-query
corrections, TMDb domain preservation, reusable command defaults with explicit
presence, and structured replacement rules. Source approval is not native
Windows 11 keyboard, Narrator, High Contrast, or external-provider acceptance.

The explicit approval or deprecation of the `match` semantic migration remains
separately tracked. Documenting `scan`/`--detect-only` here does not claim that
the migration itself has received approval.

## Automation envelope and exit codes

`--format json` and `--json` emit the same camelCase envelope:
`command`, `status`, `exitCode`, `items`, `errors`, and `message`. Diagnostics go
to standard error; redirected JSON output contains no ANSI control sequences.
`--quiet` suppresses progress and routine status but not result data or failures.

| Exit code | Meaning |
|---:|---|
| `0` | Success |
| `1` | Operational or partial/total execution failure |
| `2` | Invalid command, provider/ID combination, configuration or unsupported option for the selected host |
| `130` | Cancellation |

## Standalone publish

The companion executable has no WinUI, Uno, Windows App SDK, GUI, or
Spectre.Console.Cli dependency.

```powershell
dotnet publish src\MediaMatch.CLI -c Release -r win-x64 --self-contained false
dotnet publish src\MediaMatch.CLI -c Release -r win-arm64 --self-contained false
dotnet publish src\MediaMatch.CLI -c Release -r linux-x64 --self-contained false
dotnet publish src\MediaMatch.CLI -c Release -r linux-arm64 --self-contained false
dotnet publish src\MediaMatch.CLI -c Release -r osx-x64 --self-contained false
dotnet publish src\MediaMatch.CLI -c Release -r osx-arm64 --self-contained false
```

Framework-dependent archives retain the runtime identifier in their artifact
name and require the matching .NET 11 runtime. The CLI does not add a Windows
App SDK or Windows desktop-runtime dependency. Clean-machine native execution
evidence is recorded separately from cross-publish success. The cross-platform
workflow publishes RID-named archives for Windows, Linux, and macOS x64/ARM64;
cross-publishing an RID is not runtime proof for Windows/Linux ARM64 or macOS
x64. Native x64 smoke evidence and macOS arm64 smoke enablement are separate
gates; the exact-source results below identify what actually ran.

## Current candidate source

Source `34807d6dfbdc236258721cd15500c9199e0c75cd` remains a historical
source-approved command checkpoint. Its full local solution run passed 1,707
tests with 3 skipped and 0 failures. Source approval and that historical count
do not establish the later reviewed source or authorize a release.

The reviewed composed source is
`a4af890c72b4cfa9b68b5397db4d88267190d5ef`. Pinned acceptance evidence from nine
TRX files passed 1,788 tests with 3 skipped and 0 failures. The parent App
Release x64 build had 0 errors and 5 Pivot warnings.

Caller-native argv-domain QA is approved and integrated at
`5591e63bf4bebf76874a5bd41d60dcc435f887ee`: actual `InvokeAsync` TMDb episode
calls are accepted and IMDb episode conflicts are rejected through the shared
parser/native path. The composed focused evidence passed Commands 67/67 and
App 318/318 in retained session-local evidence; it is not a full-suite
recount. Native UI, mixed-provider routing, and full regex representability
remain unapproved or restricted.

## Packaged preview.5 source

Source `df30d37769e1952b03a1a58adb2d22803885e960` is the integrated review
source for preview.5. The approved toolchain uses .NET SDK `11.0.101`, runtime
`11.0.1`, Windows App SDK `2.7.0`, and System.CommandLine `3.0.1`. PR #40
remains open against `master`; source commits are not merges or public-release
evidence.

The final full suite at this source passed 1,651 tests with 3 skipped and
0 failures. Independent repeat logs confirmed that count; use the full project
logs for evidence because suite TRX filenames were overwritten per project.
Both stabilized flaky tests passed 15 repeated runs each. Live default TVMaze
CLI acceptance passed 1/1. A live Matrix Wikidata lookup resolved canonical
QID `Q83495` for 1999; explicit `Q83495` save-plan, dry-run and apply all exited
0 with destination hashes and a committed undo journal verified. This run did
not perform a real Matrix undo, and it provides no provider quota or credential
evidence.

Corrected native pane/host source received source approval and signed-off host
changes, but that approval is not completion of [#43](https://github.com/swigerb/MediaMatch/issues/43)
or [#45](https://github.com/swigerb/MediaMatch/issues/45). Native Windows 11
console keyboard, Narrator and High Contrast acceptance remains blocked/
unverified, and macOS shortcut acceptance remains unverified. Uno apply remains
gated. The current-candidate table above includes later changes that are not
present in this package; neither checkpoint establishes complete native/CLI parity.
The numeric GUI recovery dialog does not accept Wikidata QIDs.

The [Windows CI run](https://github.com/swigerb/MediaMatch/actions/runs/49173415186)
and all 13 [Cross-Platform Build jobs](https://github.com/swigerb/MediaMatch/actions/runs/49173415141) succeeded at source
`df30d37769e1952b03a1a58adb2d22803885e960`. The logs directly verify native
reviewed-NFO plan/dry-run/byte-preserving move on win-x64, linux-x64 and
osx-arm64; native Linux/macOS file and folder picker-to-preview; browser
picker; and six unexpired CLI artifacts. Win-x64/Linux-x64/osx-arm64 artifact
smoke is hosted evidence. Win/Linux ARM64 and osx-x64 remain cross-publish-only.
[UX run `49173415136`](https://github.com/swigerb/MediaMatch/actions/runs/49173415136)
failed at the fail-closed gate and remains BLOCKED, not
approval of native human acceptance.

Historical run `49170234252` at `dbb837b` was also fully successful and
directly confirmed native Linux GTK and macOS AppKit file and folder
picker-to-preview, browser picker, all six CLI RID artifacts, and native
osx-arm64 help/scan/config smoke.

## Historical verification at commit 6f2e685

On 2026-12-13, framework-dependent Release publish completed for `win-x64`,
`linux-x64`, and `osx-arm64`. The Windows x64 artifact ran natively with
isolated settings and log directories and passed `--help`,
`scan --json`, and `config check --quiet --json`; both JSON envelopes reported
exit code 0. Linux and macOS were cross-published only and were not natively
executed on their target operating systems.

The same revision passed 14 shared command tests, 67 CLI tests, 680 Application
tests, and 285 Infrastructure tests. Live TVMaze network/apply acceptance is
separate opt-in evidence and is not represented by these offline results.
