# MediaMatch command compatibility

The terminal executable and native command pane use the same `MediaMatch.Commands`
System.CommandLine tree. The CLI remains a standalone Spectre.Console host; the
pane supplies its own structured output and interaction adapters.

## Help discovery

Both hosts accept `help` as an alias for root `--help` and
`help <valid-command>` as an alias for `<command> --help`. These aliases use
the existing help action, produce equivalent output and exit 0, and never
dispatch the target command. An unknown target exits 2 with a valid-command
list. `--help` and `<command> --help` remain supported unchanged. Only the
first token is treated as the help alias, so `scan help` and `rename help`
continue to treat `help` as a path argument.

This is the help-discoverability portion of the host contract tracked by
[#43](https://github.com/swigerb/MediaMatch/issues/43) and
[#47](https://github.com/swigerb/MediaMatch/issues/47); it does not claim
completion of unrelated parity or native acceptance work.

Interactive `rename --plan` asks you to confirm the plan filename, action, file
count and a sample change. Declining leaves the files unchanged and returns
exit code 130 (cancelled). Batch mode still requires explicit `--yes`.

## Revision provenance

| Revision | Role | Evidence boundary |
|---|---|---|
| `8fdc7ba414836104c7a31fcdb2f88d7d1e7468c8` | Published CI evidence checkpoint | CI run 49187568308 and CrossPlatform run 49187568245 succeeded. UX run 49187568249 failed at the fail-closed gate and remains BLOCKED. |
| `e166e7fb4c88bc61198df651bff968f96964a323` | Candidate T integration tip and native-retest runbook source (historical) | Contains the `0.3.0-preview.10` identity and merged fix wave plus the pinned Candidate T retest criteria. Native acceptance remains pending. |
| `a4af890c72b4cfa9b68b5397db4d88267190d5ef` | Current reviewed source checkpoint (historical), descended from published 8fd through the review chain | Includes reviewed GUI source `d2215483a46f9ab2f53a01d03ba1e638b7ed23fa` and source-approved UI `6d8f6215b595643148ac855a66c924e39a5d0c5d`, forced-media and parsed-query fixes, TMDb domain preservation, command defaults with explicit presence, and structured replacement rules. The pinned composed set passed 1,788 tests with 3 skipped and 0 failures. Parent App Release x64 build had 0 errors and 5 Pivot warnings. |
| `df30d37769e1952b03a1a58adb2d22803885e960` | Immutable preview.5 package source | Produces the unsigned private 0.3.0-preview.5 candidate only. It is not installed or published and does not contain later source changes. |
| `34807d6dfbdc236258721cd15500c9199e0c75cd` | Historical source-approved command checkpoint | 1,707 tests passed, 3 skipped and 0 failed in that historical run. It is not a full-suite claim for later revisions or a package certificate. |

Revision `8bbc8a0135b41659f547cf95b97a198fd04c73c8` was UX-rejected for tertiary
help text at 3.30:1 Light and is superseded by the later reviewed
`a4af890c72b4cfa9b68b5397db4d88267190d5ef` source. The 66 focused checks passed
and 1 live check was skipped; that result belongs to the rejected intermediate
source and is not release evidence.

## Scan and match migration

The terminal, native console, Windows preview and portable preview share one
rename planner. Companions use their primary file's media type. Explicit
patterns and roots override per-media options, then the selected preset, then
the saved defaults. Without a configured root, each file stays in its source
folder. Independent previews can show separate destinations, but a single
reviewed batch cannot mix roots, in-place and redirected files, or an explicit
per-media destination with an implicit one. Choose one `--output-root` or split
the batch. Symlink and reflink actions remain desktop-only; the CLI does not
silently substitute a different operation.

`scan` is the compatibility command for the pre-migration `match` behavior: it
detects file media type without metadata lookup. `match` now performs metadata
lookup and returns resolved provider, provider ID, year, confidence and
`applyReady`. Existing scripts that only need detection can replace `match` with
`scan`, or keep the command name and pass `--local-only`. `--legacy` and
`--detect-only` remain compatibility aliases. These invocation-only switches
cannot be persisted as command defaults. Any of them combined with provider
selection is a usage error (exit 2).

## Accepted native behavior changes

The accepted native behavior in revision
`69f756e1675a9fbf268e3bd741c73bc0e63ba141` differs from the earlier host
contract in these documented ways:

- Native `match` reports analysis confidence in `confidence`; this is not
  provider match confidence.
- Native result item keys are camelCase (`isMatch`, for example), and items
  expose both `file`/`path` and `type`/`mediaType` aliases.
- Native `config dump` emits a `[{key, value, secret}]` array instead of a
  key-to-value object.
- Native subtitle processing continues after a provider failure, returns any
  successful partial results, and exits with code 1 when an error occurred.
- Native `scan` performs file analysis rather than only name detection.
- Native provider names are lowercased.
- A native rename dry-run can return exit code 0 for an ordinary unresolved
  preview. An explicit provider that lacks configuration or cannot handle the
  requested kind is different: both hosts report a configuration error (exit 2)
  for `match` and `rename`, including dry-runs.

## mNamer settings mapping

This is a capability inventory for the command source based on
`25c014be1846d970cc83ae08223be22abf0c573c` plus the T1 completion work. The
pinned mNamer 2.8.0 sources are
[settings and directives](https://github.com/jkwill87/mnamer/blob/f352733508631e793ec5355121fd2c98b3faff35/mnamer/setting_store.py),
[argument handling](https://github.com/jkwill87/mnamer/blob/f352733508631e793ec5355121fd2c98b3faff35/mnamer/argument.py)
and [target processing](https://github.com/jkwill87/mnamer/blob/f352733508631e793ec5355121fd2c98b3faff35/mnamer/target.py).
The older wiki is not authoritative where these disagree.

Use an explicit MediaMatch verb (`scan`, `match` or `rename`) and the canonical
spelling below. mNamer short/compact aliases such as `-b`, `--movieapi` and
`--nocache` are not literal compatibility promises. Format strings use
MediaMatch template syntax, not Python format strings.

`P` below is the fully qualified, data-driven acceptance added by the Flash
track: `MediaMatch.App.Tests.Services.ParityVectorsTests.ParityVectors_CliAndNativeProduceSameRequestExitAndEnvelope`.
Each status has `P` or an explicit difference/rationale; supported behavior is
not inferred from help text.

| mNamer capability | MediaMatch mapping | Status | Acceptance or documented difference |
|---|---|---|---|
| Targets | Repeat `--path` or positional paths after a verb | Supported | `P`; `MediaMatch.Commands.Tests.MediaMatchCommandLineTests.InvokeAsync_ArgvAndQuotedConsoleInput_ProduceEquivalentRequest` |
| `--batch` / `-b` | `--batch` / `--non-interactive` | Supported-with-difference | Both hosts suppress candidate prompts. Reviewed native or terminal plan apply still requires `--yes`; this is the retained safety contract, not an mNamer authorization waiver. `MediaMatch.App.Tests.Services.ApplicationCommandExecutorTests.ExecuteAsync_ReviewedPlanBatchWithoutYes_DoesNotMutate` |
| `--lower` / `-l` | `rename --lower` | Supported | `P`; `MediaMatch.CLI.Tests.Commands.ProductionEntrypointTests.RenameMNamersOptions_ProduceDryRunOnlyContainedScenePaths` |
| `--recurse` / `-r` | `--recursive` / `--recurse` | Supported | `P`; `MediaMatch.CLI.Tests.Commands.ProductionEntrypointTests.ReadmeCliExample_ProductionEntrypoint_ParsesAndBehavesOffline` |
| `--scene` / `-s` | `rename --scene` | Supported | `P`; `MediaMatch.CLI.Tests.Commands.ProductionEntrypointTests.RenameMNamersOptions_ProduceDryRunOnlyContainedScenePaths` |
| `--verbose` / `-v` | `--verbose` | Supported-with-difference | Both hosts emit a redacted invocation and effective-configuration summary; MediaMatch does not reinterpret it as a provider/global log-level switch. `MediaMatch.Commands.Tests.MediaMatchCommandLineTests.InvokeAsync_Verbose_EmitsTypedDiagnosticWithoutChangingResult` |
| `--hits` | `match --hits` / `rename --hits` | Supported-with-difference | mNamer defaults to 5; MediaMatch defaults to 10 because existing review workflows rely on that bound. Explicit values and configured defaults use the same candidate cap on both hosts. `MediaMatch.Commands.Tests.MediaMatchCommandLineTests.InvokeAsync_RenameHits_IsPreservedForCandidateBound` |
| `--ignore` | Repeat `--ignore REGEX` | Supported-with-difference | MediaMatch accepts repeatable bounded .NET regexes rather than mNamer's space/nargs form. `MediaMatch.Commands.Tests.MediaMatchCommandLineTests.InvokeAsync_MalformedIgnoreRegex_ReturnsUsageWithoutExecution` |
| `--language` | `--language CODE` / `--lang` | Supported | `P`; `MediaMatch.App.Tests.Services.ApplicationCommandExecutorTests.ExecuteAsync_DetectOnlyWithLanguageAndQuiet_UsesDetectionScopeWithoutLookup` |
| `--mask` | `--mask GLOB[,;GLOB...]` | Supported-with-difference | MediaMatch accepts glob include patterns and comma, semicolon or line separators; mNamer normalizes media extensions. `P` covers this canonical form |
| `--no-guess` | Same long option | Supported-with-difference | Batch/direct application requires an exact ID/candidate or reviewed plan; dry-run, test and save-plan remain non-mutating review paths. `MediaMatch.CLI.Tests.Commands.ProductionEntrypointTests.RenameJson_NoGuessActionTest_IsNonMutatingPreviewWithoutExactSelection` |
| `--no-overwrite` | Same long option | Supported-with-difference | No-clobber is mandatory on both hosts and cannot be disabled; the option is accepted as an explicit assertion. `MediaMatch.App.Tests.Services.ApplicationCommandExecutorTests.ExecuteAsync_ReviewedPlanDestinationExists_PreservesBothFiles` |
| `--no-style` | Same long option | Supported-with-difference | The terminal host disables Spectre ANSI styling. The native console already emits unstyled structured `ConsoleEntry` values, so there is no terminal style surface to toggle. `MediaMatch.Commands.Tests.MediaMatchCommandLineTests.InvokeAsync_ArgvAndQuotedConsoleInput_ProduceEquivalentRequest` |
| `--movie-api` | Same option, `TMDb` or `OMDb` | Supported-with-difference | Provider-only rename is review-only until an exact candidate/ID is selected, preserving MediaMatch's no-guess mutation gate. `P` |
| `--movie-directory` | Same option | Supported | `P`; `MediaMatch.CLI.Tests.Commands.ProductionEntrypointTests.RenameMediaOverride_UsesDistinctConfiguredPatternAndRootThroughProductionEntryPoint` |
| `--movie-format` | Same option | Supported-with-difference | Uses MediaMatch Scriban/template bindings instead of Python braces. `P`; `MediaMatch.CLI.Tests.Commands.ConfigurationFoundationProcessTests.RenameExplicitMovieFormatAndDirectoryOverrideConfiguredAndProfile` |
| `--episode-api` | Same option, `TVMaze` or MediaMatch `TVDb` extension | Supported-with-difference | `TVMaze` is the upstream 2.8.0 route; `TVDb` remains an explicitly supported MediaMatch extension. `P` |
| `--episode-directory` | Same option | Supported | `P`; `MediaMatch.CLI.Tests.Commands.ProductionEntrypointTests.RenameMediaOverride_UsesDistinctConfiguredPatternAndRootThroughProductionEntryPoint` |
| `--episode-format` | Same option | Supported-with-difference | Uses MediaMatch Scriban/template bindings instead of Python braces. `P` |
| `--version` / `-V` | Root `--version` | Supported-with-difference | The shared System.CommandLine root reports the MediaMatch assembly/package version, not the mNamer Python package version. |
| `--clear-cache` | `cache clear` | Supported-with-difference | The operation is a named command rather than a root directive, avoids deleting cache for ordinary `--no-cache`, and reports partial-clear failures. `MediaMatch.CLI.Tests.Commands.ProductionEntrypointTests.CacheClear_ProductionEntryPoint_RemovesPersistentMetadataButPreservesMedia` |
| `--config-dump` | Root `--config-dump` or `config dump` | Supported | `P`; `MediaMatch.CLI.Tests.Commands.ProductionEntrypointTests.ConfigIgnoreAndDump_UseDefaultsAndRedactPersistedSecrets` |
| `--config-ignore` | Same option | Supported | `P`; `MediaMatch.App.Tests.Services.ApplicationCommandExecutorTests.ExecuteAsync_ConfigIgnorePreviewExceptionOrCancellation_DisposesInstrumentedScope` |
| `--config-path` | Same option plus ancestor/home discovery | Supported | `P`; `MediaMatch.Commands.Tests.ConfigurationFoundationRegressionTests.ResolveAsync_ExplicitNearestAndHomePrecedence_UsesSyntheticPaths` |
| `--id-imdb` | `--id-imdb` | Supported | `P`; `MediaMatch.Commands.Tests.MediaMatchCommandLineTests.InvokeAsync_ExternalIdOnly_InfersCanonicalProvider`. The `--imdb-id` alias listed previously does not exist (`MediaMatchCommandLine.cs` registers only `--id-imdb`); see Proposed CLI-1 |
| `--id-tmdb` | `--id-tmdb` | Supported | `P`; `MediaMatch.Commands.Tests.MediaMatchCommandLineTests.InvokeAsync_ExplicitEpisodeTmdbIdArgv_IsAccepted`. No `--tmdb-id` alias exists; see Proposed CLI-1 |
| `--id-tvmaze` | `--id-tvmaze` | Supported | `P`; `MediaMatch.Commands.Tests.MediaMatchCommandLineTests.InvokeAsync_ExternalIdOnly_InfersCanonicalProvider`. No `--tvmaze-id` alias exists; see Proposed CLI-1 |
| Historical `--id-tvdb` | `--id-tvdb` | Supported-with-difference | mNamer 2.8.0 deliberately rejects TVDb IDs; MediaMatch retains TVDb as an additional provider. `P` documents the extension rather than claiming 2.8.0 compatibility. No `--tvdb-id` alias exists |
| `--no-cache` | Same option | Supported-with-difference | Bypasses cache reads/writes for one invocation; it never clears persistent entries. `MediaMatch.CLI.Tests.Commands.ProductionEntrypointTests.NoCache_ParsedCommand_ReachesProviderCacheWithoutReplacingIt` |
| `--media` | `auto`, `movie`, `episode`, `series`, `tv`, or `music` | Supported-with-difference | `movie`/episode aliases control detection, provider domain, pattern and output root on both hosts. `music` names songs from their tags, or by their sound when `fpcalc` and an AcoustID key are set up; songs go to `music_root`. `MediaMatch.App.Tests.Services.ApplicationCommandExecutorTests.InvokeAsync_MediaOverride_UsesResolvedMediaPatternAndRootThroughNativeParser`; `MediaMatch.CLI.Tests.Commands.ProductionEntrypointTests.RenameMediaOverride_UsesDistinctConfiguredPatternAndRootThroughProductionEntryPoint` |
| `--test` | `rename --test` / `--dry-run` / `--action test` | Supported-with-difference | It performs a non-mutating preview and rejects post-actions; terminal/GUI reviewed-plan safety rules still apply. `MediaMatch.CLI.Tests.Commands.ProductionEntrypointTests.RenameJson_DryRunRejectsPostActions` |
| `replace_before` config | `--replace-before SEARCH=REPLACEMENT` or typed JSON object | Supported-with-difference | Transform runs on parsed release metadata before provider selection, never on raw physical identity or canonical provider metadata. `P`; `MediaMatch.Application.Tests.Pipeline.MatchingPipelineTests` replacement-query cases |
| `replace_after` config | `--replace-after SEARCH=REPLACEMENT` or typed JSON object | Supported | `P`; `MediaMatch.CLI.Tests.Commands.ProductionEntrypointTests.RenameMNamersOptions_ProduceDryRunOnlyContainedScenePaths` |
| `api_key_omdb` / `api_key_tmdb` | `config set omdb_api_key` / `tmdb_api_key` | Supported-with-difference | Keys use the shared encrypted settings store and are never bundled or revealed by default. `MediaMatch.CLI.Tests.Commands.ProductionEntrypointTests.ConfigCommands_TvdbPinIsEncryptedAndRedactedByDefault` |
| `api_key_tvmaze` | No configuration key | Not supported | TVMaze is keyless and no key is transmitted. Reproducing the obsolete setting would create a misleading credential with no provider behavior. |
| Legacy generic `--api` / `api` setting | `--movie-api`, `--episode-api`, or `--provider` | Not supported | The 2.8.0 CLI uses domain-specific APIs, and a single generic route is ambiguous for mixed movie/episode invocations. `P` asserts the supported domain-specific request instead. |

The inventory covers every field declared in mNamer `setting_store.py:36-355`.
It also records the older wiki-only `--api` and TVDb rows so a stale row cannot
be mistaken for an untracked requirement. Upstream `argument.py:80-85` and
`setting_store.py:443-450` intentionally reject TVDb; MediaMatch's TVDb route is
an extension, not a claim that mNamer 2.8.0 still supports it.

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

`ffprobe_path`, `ffmpeg_path` and `fpcalc_path` hold the full paths of helper tools on this
computer. Save them with `config set`, which first checks that the program
works, or in **Settings**. A configuration file can't contain them. An empty
value, or a selected configuration file, finds the tool automatically: first in
the absolute folders on `PATH`, then in the standard install folders. A saved
location that no longer works counts as a missing tool.

`acoustid_user_key` holds your free key from
[acoustid.org](https://acoustid.org/api-key), which identifying songs by sound
needs besides `fpcalc`. `acoustid_api_key` replaces the application key built
into Media Match. `music_root` is the output folder for songs; when it is empty,
songs stay in their own folder.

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

## Reviewed rename plans and in-place parity

`--save-plan` and `--plan` are real `rename` options only. A command such as
`match --save-plan plan.json` or `match --plan plan.json` is rejected rather
than being reinterpreted as a rename. The supported save flow is:

```console
MediaMatch.CLI rename <paths> --dry-run --save-plan reviewed-plan.json
MediaMatch.CLI rename --plan reviewed-plan.json
MediaMatch.CLI rename --plan reviewed-plan.json --yes
```

`--dry-run` is recommended while inspecting a save, but `--save-plan` itself is
always non-mutating. Plan application still requires confirmation or `--yes`
outside interactive mutation, and it uses the exact saved source and
destination paths after source checksums and destination occupancy are
revalidated. Preview options are not merged into a reviewed plan at apply
time.

When no output root is configured or passed, terminal `rename`, GUI rename and
the native Command Console all use in-place planning: template directories are
ignored and the evaluated filename stays beside each source file. Files in
several parent folders produce one contained plan rooted at their common
source root; companion files retain the same parent. An explicit `--output`,
movie/episode directory or preset output folder remains authoritative and
preserves the generated directory structure. Supplying an explicit root is
therefore the way to request organization into folders.

Movies, episodes and anime can share one batch even when their output roots
differ. Every item keeps its own root and pattern, must stay inside that root,
and the whole batch is one plan that rolls back and undoes together. When only
one of the roots is configured, the other media type stays beside its source.

`rename` adds adjacent subtitles, `.nfo`/`.xml` metadata and artwork to their
video. A name counts as a companion when it equals the video's name or adds
only language, subtitle-flag or artwork qualifiers, such as `.en.forced`,
`.pt-BR.sdh` or `-poster`. `--companions false` adds none; companions passed as
explicit paths still follow their video. `--remove-empty-folders` removes
folders that a completed move left empty, only below the folders passed as
paths and never those folders themselves, nonempty folders or links. Both
default to the shared `rename_companions` and `remove_empty_folders` settings,
are stored in a saved plan and can't be combined with `--plan`.

Media Match checks each companion's own destination. For example, if
`Movie.mkv` already exists but `Movie.en.srt` doesn't, only the video reports
an occupied path. The GUI blocks the pair until you resolve the conflict.
CLI apply stops the entire plan before moving any files. In the GUI, **Edit
filename** and **Choose folder** on a subtitle row change the video's name or
folder, and the subtitle keeps its own suffix, such as `.en.srt`. If a source
file goes missing, the GUI blocks its pair without reporting a destination
conflict.

Default native console match output is formatted for reading, for example
`[MATCHED] old.mkv -> Title (2026) (TMDb #123)`. JSON remains available only
when `--json` or `--format json` is requested and retains the documented
machine contract.

Confirmed session `undo` is atomic at the CLI pre-flight boundary. Before any
entry is mutated, every selected destination is checked for existence,
recorded identity, original-path conflicts, and symbolic-link or reparse-point
traversal. Any failure exits 1 and emits a per-entry JSON diagnosis without
changing files. If an unexpected I/O failure still occurs after pre-flight,
the command exits 1 and reports any partial state explicitly in its result;
GUI undo behavior remains unchanged.

## Accepted differences and ongoing safety gates

[D-Q1](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7830384890)
approves the documented host differences in this section and in the
accepted-native-behavior and mNamer-mapping tables above. These accepted
differences do not waive the retained safety restrictions below.

### Accepted differences

- Native Windows behavior may differ in console presentation and in host-native
  options where the tables above mark a supported-with-difference mapping.
- Native dry-run behavior and mNamer-compatible option mappings follow the
  documented contracts, including
  [D6](https://github.com/swigerb/MediaMatch/issues/54#issuecomment-7737824158)
  `match` semantics.
- Symlink and reflink rename actions are desktop-only. The shared command tree
  (terminal CLI and native console) accepts `move`, `copy`, `hardlink`,
  `clone`, and `test`. This is a [1.1 implementation decision (E7)](https://github.com/swigerb/MediaMatch/issues/54#issuecomment-7982606856),
  not part of D-Q1.

### Ongoing safety gates

The following restrictions remain in effect and are not waived by
[D-Q1](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7830384890):

- Rename hits may be limited for review with `--hits`; unresolved candidates must still be selected.
- Native console rename mutation is restricted to reviewed plans. Windows
  supports applying an exact reviewed plan with confirmation or `--yes`;
  unreviewed direct apply is refused on every native host. Linux and macOS
  native rename mutation remains unavailable.
- Native post-actions are gated pending an approved reviewed-plan post-action
  design. Use the terminal CLI (`MediaMatch.CLI`) for current post-action execution.
- Full native/CLI parity remains incomplete.
  [D6](https://github.com/swigerb/MediaMatch/issues/54#issuecomment-7737824158)
  makes unified Tier 0-3 lookup the approved default `match` behavior;
  filename-only compatibility remains opt-in and does not remove mutation or
  provider-safety gates.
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

Maintainer decision
[D6](https://github.com/swigerb/MediaMatch/issues/54#issuecomment-7737824158)
makes unified Tier 0-3 lookup the default `match`
behavior. Filename-only compatibility is opt-in through `--local-only` /
`--legacy`; the earlier `--detect-only` spelling remains supported.

## Automation envelope and exit codes

`-o json` (also `--output-format json`, `--format json`, and `--json`) emits a
camelCase envelope: `command`, `status`, `exitCode`, `items`, `errors`, and
`message`. `-o json-compact` prints the same envelope on one line, and
`MEDIAMATCH_OUTPUT=table|json|json-compact` sets the default format; a flag
wins. Diagnostics go to standard error; redirected JSON output contains no ANSI
control sequences. `--quiet` suppresses progress and routine status but not
result data or failures. `status` is `success` for exit 0, `cancelled` for exit
130, and `error` or `partial` for failures. A mixed rename preview reports
`partial` and exit 1; inspect per-file warnings even if `errors` is empty.
The envelope, `info`, `context get`, and audit-line
JSON Schemas live in `tests/MediaMatch.CLI.Tests/E2E/Schemas`; see
[CLI for agents](cli-for-agents.md) for the full reference.

| Exit code | Meaning |
|---:|---|
| `0` | Success |
| `1` | Operational or partial/total execution failure |
| `2` | Invalid command, provider/ID combination, configuration or unsupported option for the selected host |
| `130` | Cancellation |

Exit code 3 for a partial apply was considered for #56 and is not adopted;
partial failure remains exit 1.

## Undo

The shared `undo` command is available in the terminal CLI and embedded
console:

```text
undo --list
undo --last
undo <session-id>
```

All forms preview by default and never mutate files. Add `--yes` (alias `-y`
or `--confirm`) with `--last` or a session ID to apply the selected undo.
`--last` targets the newest undoable operation; a session ID targets all
undoable entries in that session. `history list` shows the same session IDs as
batch IDs. In the terminal CLI, an interactive preview offers to apply
(default No). In batch mode (`--batch`, `--non-interactive`, `--no-input`
or saved `batch=true`), `undo --last` requires confirmation and otherwise
exits 2 before reading the journal. Use `undo --list` for read-only inspection.
JSON or redirection alone still allows a preview with the default settings.
Undoing a session that is already undone succeeds without changes.
`--list` cannot be combined with `--yes`. Invalid or conflicting target
selectors exit 2. Missing journal entries and unsafe or partial undo operations
exit 1; cancellation exits 130. With `require_confirm_noninteractive` enabled,
`undo` without `--yes` exits 2 when it cannot prompt instead of previewing.

`--format json` and `--json` return one camelCase item per selected journal
entry, including `entryId`, `sessionId`, `original`, `newPath`, `state`,
`preview`, `applied`, `succeeded`, and the operation `message`. Each applied
undo appends an `undo` line to `rename-audit.jsonl`.

## GUI capability parity and xbox/cli ergonomics

> **Status:** the rows marked Implemented are available in the terminal CLI
> through the shared `MediaMatch.Commands` tree and are pinned by the
> process-level suite in `tests/MediaMatch.CLI.Tests/E2E` (#60). Successful
> `subtitle` searches, `index update` and `upgrade` use offline service tests
> rather than the packaged process. See the [1.1 choices for E1-E8](https://github.com/swigerb/MediaMatch/issues/54#issuecomment-7982606856).
> The native console shares the command handlers but not
> the terminal's environment overrides or path inference. Rows marked Deferred are not
> scheduled. None of these rows change the retained safety contract;
> [D-Q1](https://github.com/swigerb/MediaMatch/issues/138#issuecomment-7830384890)
> differences still apply.
> The design reference is
> [xbox/cli](https://github.com/xbox/cli) (`docs/commands.md`,
> `docs/safety.md`, `docs/commands/context.md`, `docs/cli-for-agents.md`,
> `docs/installation.md`). Where a convention conflicts with a MediaMatch
> contract, the MediaMatch contract wins. The agent-facing reference is
> [CLI for agents](cli-for-agents.md).

### GUI capabilities and their CLI equivalents

| ID | GUI capability | CLI | Status |
|---|---|---|---|
| CLI-1 | External-ID entry | Canonical `--id-imdb`, `--id-tmdb`, `--id-tvdb`, `--id-tvmaze` only; no `--imdb-id`-style aliases | Decided: canonical spellings only (#56) |
| CLI-2 | Undo the last batch (Home) | `undo --list`, `undo --last`, and `undo <session-id>` with preview-first `--yes` application; `history list` shows the session IDs | Implemented ([D6](https://github.com/swigerb/MediaMatch/issues/54#issuecomment-7737824158), #56) |
| CLI-3 | History: browse, export, revert, clear | `history list [--limit]`, `history show <batch-id>`, `history export [--export-format json\|csv] [--to <new-file>]`, `history clear [--yes]` over the shared `RenameHistoryService` batch grouping; revert is `undo <batch-id>` | Implemented (#56) |
| CLI-4 | Symlink and reflink rename actions | `--action` and `rename_action` accept `move`, `copy`, `hardlink`, `clone`, and `test` | Host difference: symlink and reflink stay desktop-only ([#54 E7](https://github.com/swigerb/MediaMatch/issues/54#issuecomment-7982606856), #55) |
| CLI-5 | Subtitle download | `subtitle` searches; `subtitle download --path <video> --lang <code> --file-id <id> --to <folder>` with `--dry-run` or `--yes` | Implemented (#56) |
| CLI-6 | Series and episode browser | Read-only `lookup movie\|series\|episodes`; `missing <folder>` lists the episodes a library lacks | Implemented (#56) |
| CLI-7 | Format editor with live preview | Offline `template test <expression> [--sample movie\|episode\|music\|<file-name>]` | Implemented (#56) |
| CLI-8 | Preset editor | `preset list` and `preset show <name>` (read-only) | Implemented (#56) |
| CLI-9 | Checksum and SFV verification | None | Deferred (P3, outside #55-#60) |
| CLI-10 | Media-info inspector | `scan` detection only | Deferred (P3, outside #55-#60) |
| CLI-11 | Product command name in help | Help, usage, and root-level JSON errors show `mediamatch` on every host | Implemented (#56) |

### Shared-logic extraction

In the development version, `RenameCommand`, `ApplicationCommandExecutor`,
`HomeViewModel` and `PortableHomePageCoordinator` resolve targets through
`IRenameRequestPlanner`. The command hosts share exact candidate selection.
The desktop history page and terminal use `IRenameHistoryService` for grouping,
JSON/CSV export and clearing. History retains reverted entries with their
recorded action and `undone` state; undo selection excludes them.
`IProviderCatalog` exposes capabilities from the
existing registry; music and subtitles are not video `--db` choices. Application
also owns reviewed-unit replacement and sequential subtitle downloads.

The local `rename-audit.jsonl` records the batch ID, event, host, version,
filenames, actions and outcomes. It omits directories and masks credential
assignments. Filenames can still be personal. The log rotates before a write
would exceed 10 MiB and keeps five older generations. Clearing History removes
undo entries, not the audit files. To delete those files, close all hosts and
remove `rename-audit*.jsonl` beside `undo.json`.

The CLI and direct desktop builds share `IReleaseFeed`, `ReleaseVersion`
and `GitHubReleaseFeed`. Store builds use the Microsoft Store for updates.

### Command ergonomics (xbox/cli design bar)

| Area | xbox/cli convention | MediaMatch design | Status |
|---|---|---|---|
| Output flag | `--output terminal\|json\|json-compact\|table`, `-o`, env var | `-o`/`--output-format table\|json\|json-compact` plus `MEDIAMATCH_OUTPUT`; a flag wins. `--format`/`--json` remain aliases. `rename --output` stays an alias of `--output-root` and warns on standard error in table mode | Implemented (E1, #56) |
| Confirmation | `--confirm`/`--yes`/`-y` are one flag; non-terminal mutation refuses without it | `--confirm` is an alias of `--yes`/`-y`. The reviewed-plan contract is unchanged. Opt-in `require_confirm_noninteractive` (default `false`) refuses a non-interactive direct `rename` apply and an unconfirmed `undo` with exit 2. `--no-input` is an alias of `--batch` | Implemented (E2, #56) |
| Exit codes | 0/1/130 plus command-specific codes; usage errors exit 1 | **Keep 0/1/2/130.** Exit 130 always reports status `cancelled`. Code 3 for a partial apply is not adopted | Decided (E5) |
| Agent skill | Root `--skill` prints an embedded SKILL.md of about 3 KB | `mediamatch --skill` prints the embedded guide (at most 4 KiB, no ANSI): dry-run, then save-plan, then plan apply, the JSON envelope, exit codes, and `undo`. Every example is parsed by tests; [CLI for agents](cli-for-agents.md) mirrors it | Implemented (#58) |
| Context | `context get\|set\|unset\|key list`; flag > env > saved | `context` is a curated view over existing settings keys (provider, format, roots, action, language) plus `media_dir`. Precedence is flag, `MEDIAMATCH_<KEY>`, saved context, then default. `clear` means `unset --all`. No profiles in 1.x | Implemented (E3, #57) |
| Audit log | Optional local audit log | Append-only `rename-audit.jsonl` beside `undo.json` (schema 1: batch ID, event, host, version, items, exit code), rotated at 10 MiB with five generations | Implemented (E4, #57) |
| Completion | `completion bash\|zsh\|fish\|powershell` | The same four shells through a hidden `__complete` command, with value completion for actions, media, providers, shells, and context keys | Implemented (#58) |
| Info and upgrade | `info`; `upgrade --check\|--install` via WinGet or Homebrew, detected from the install path | `info` (version, commit, runtime, RID, install method, settings/log/journal/audit paths, links; no secrets). `upgrade --check` reads GitHub Releases. `upgrade` prints the install-specific command (WinGet `swigerb.MediaMatch`, Homebrew `swigerb/tap/mediamatch`, Store, or manual download) and never installs itself | Implemented (#58); `--install` not adopted |
| Distribution | Standalone binary and package managers | Self-contained ReadyToRun `mediamatch` for `win-x64`, `win-arm64`, `osx-arm64`, `linux-x64`, checksums, verified `install.sh`, WinGet manifests and Homebrew formula. See [CLI distribution](distribution/cli.md). | Build implemented; catalog publication pending (#59) |

The existing framework-dependent archives retain `MediaMatch.CLI` and
require the .NET 11 runtime. Both forms show `mediamatch` in help and usage.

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
Windows/Linux ARM64 remain cross-publish-only. The macOS x64 CLI leg runs its
native smoke on `macos-26-intel`; the macOS arm64 leg retains its existing
native smoke. The exact-source results below identify what actually ran for
each reviewed revision.

## Historical candidate sources

Candidate S and Candidate T are historical private validation candidates.
Candidate T was the private `0.3.0-preview.10` package based on a prior merged
fix wave. It did not establish a native Windows 11 acceptance verdict, and
preparing 1.0.0 source does not change that evidence boundary. Candidate
references in this document are not release or acceptance claims.

Source `34807d6dfbdc236258721cd15500c9199e0c75cd` remains a historical
source-approved command checkpoint. Its full local solution run passed 1,707
tests with 3 skipped and 0 failures. Source approval and that historical count
do not establish the later candidate source or authorize a release.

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
gated. The revision-provenance table above includes later changes that are not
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

For isolated CLI and desktop testing, set `MEDIAMATCH_SETTINGS_DIR` and
`MEDIAMATCH_LOG_DIR` to disposable absolute directories before launching the
process. The settings override covers shared persistent data, including the
metadata cache, local IMDb index, protected credentials, and undo journal.
The log override selects the directory used by rolling logs. Relative paths
remain working-directory-relative for CLI compatibility. Null, empty, and
whitespace-only values use the normal platform defaults.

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
