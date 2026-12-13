# MediaMatch command compatibility

The terminal executable and native command pane use the same `MediaMatch.Commands`
System.CommandLine tree. The CLI remains a standalone Spectre.Console host; the
pane supplies its own structured output and interaction adapters.

## Scan and match migration

`scan` is the compatibility command for the pre-migration `match` behavior: it
detects file media type without metadata lookup. `match` now performs metadata
lookup and returns resolved provider, provider ID, year, confidence and
`applyReady`. Existing scripts that only need detection can replace `match` with
`scan`, or keep the command name and pass `--detect-only`.

## mNamer settings mapping

This is a capability inventory for **MediaMatch source `df30d37`**, not a
declaration of completed parity. The pinned mNamer 2.8.0 sources are
[settings and directives](https://github.com/jkwill87/mnamer/blob/f352733508631e793ec5355121fd2c98b3faff35/mnamer/setting_store.py),
[argument handling](https://github.com/jkwill87/mnamer/blob/f352733508631e793ec5355121fd2c98b3faff35/mnamer/argument.py)
and [target processing](https://github.com/jkwill87/mnamer/blob/f352733508631e793ec5355121fd2c98b3faff35/mnamer/target.py).
The older wiki is not authoritative where these disagree.

Use an explicit MediaMatch verb (`scan`, `match` or `rename`) and the canonical
spelling below. mNamer's short/compact aliases, such as `-b`, `--movieapi` and
`--nocache`, are not promised as literal aliases. Format strings must use
MediaMatch's template syntax rather than copying Python format strings.

| mNamer capability | MediaMatch mapping | Terminal at df30d37 | Native at df30d37 | Evidence or remaining acceptance |
|---|---|---|---|---|
| Targets | Repeat `--path` or positional paths after a verb | Implemented | Implemented, invocation-local CWD | E1 path/quoted-input tests; E2 scan test |
| `--batch` | `--batch` / `--non-interactive` | No unattended prompts; reviewed apply requires `--yes` | Same authorization rule | E2 batch-without-yes; E3 reviewed-plan authorization |
| `--verbose` | `--verbose` | Accepted, no extra detail | Accepted, no extra detail | Unimplemented; no passing behavior case |
| `--hits` | `match --hits <COUNT>` | Limits candidate output; rename always rejects it with exit 2 | Same match limit and rename rejection | E1 rename-hits rejection; E2 candidate limit |
| `--no-style` | `--no-style` | Disables Spectre ANSI styling | Structured XAML output has no terminal ANSI styling | Source behavior; no dedicated styling-equivalence case |
| Interactive selection | `--provider` with `--candidate` or exact ID; native selection dialog | Implemented | Implemented | E2 ambiguous selection; E3 exact selection |
| Help/version | `--help`, `--version` | Implemented | Same command tree | Native-RID CLI smoke; installed pane interaction still unverified |
| `--recurse` | `--recursive` / `--recurse` | Implemented | Implemented | E1 request equivalence; E3 README process example |
| `--ignore` | Repeat `--ignore <REGEX>` | Bounded regex filtering | Bounded regex filtering | E1 malformed regex; E3 before-mutation rejection; complete filter parity not yet demonstrated |
| `--mask` | `--mask <GLOB[,GLOB...]>` | Implemented | Implemented | Shared discovery source; dedicated cross-host filter case still needed |
| `--media` | Values: `auto`, `movie`, `episode`, `series`, `tv`, `music` | Passed to matching and rename pattern/root selection | Scan/match honor it; rename pattern/root selection still uses detected type | Native rename override is a source gap, not an approved difference |
| `--lower`, `--scene` | Same long options on rename | Transform generated path segments | Exit 2 | E3 scene/contained dry run; native behavior incomplete |
| `--language` | `--language <CODE>` / `--lang` | Invocation-local provider language | Match honors it; rename returns exit 2 | E2 language scope; native rename incomplete |
| `movie_format`, `episode_format` | `--movie-format`, `--episode-format` | Implemented | Implemented for detected type | Pattern-selection source; exact cross-host equivalence coverage still needed |
| Per-type directories | `--movie-directory`, `--episode-directory` | Implemented | Implemented for detected type | E3 per-media configuration; native override/equivalence gaps remain |
| `replace_before` | `--replace-before SEARCH=REPLACEMENT` | Rewrites template text, not parsed metadata | Exit 2 | **Semantic gap:** mNamer transforms parsed string metadata before provider selection (`target.py:240-249`) |
| `replace_after` | `--replace-after SEARCH=REPLACEMENT` | Rewrites generated path segments | Exit 2 | E3 contained scene-path case; native behavior incomplete |
| `movie_api` | `--movie-api` with `TMDb` or `OMDb` | Requires an exact ID/candidate; provider-only search returns exit 2 | Same shared restriction | E1 provider-without-selection rejection is evidence of the gap, not parity |
| `episode_api` | `--episode-api` with `TVMaze` or `TVDb` | Same selection requirement | Same selection requirement | TVDb is a MediaMatch extension; 2.8.0 removed it |
| `--id-imdb`, `--id-tmdb`, `--id-tvmaze` | Those options or `--imdb-id`, `--tmdb-id`, `--tvmaze-id` | Infer OMDb, TMDb or TVMaze respectively | Same shared converter | E1 canonical provider inference and namespace tests |
| Historical `--id-tvdb` | `--id-tvdb` / `--tvdb-id` | Infers TVDb | Same shared converter | MediaMatch extension, not an active mNamer 2.8.0 option |
| Generic exact selection | `--provider NAME --provider-id ID` or `--candidate INDEX` | Explicit provider required | Same validation | E1 provider/namespace tests; E3 exact reviewed selection |
| `--test` | `--test` / `--dry-run` | No file mutation or post-actions | Preview only; Uno apply stays gated | E3 reviewed dry-run and post-action rejection; native-RID NFO smoke |
| `--no-guess` | Same long option | Direct apply requires selection or reviewed plan; preview/save may omit selection | Rejects a missing selection even for preview/save | No-guess preview validation differs between hosts; not full parity |
| `--no-overwrite` | Same long option; no-clobber is mandatory | Cannot disable no-clobber | Cannot disable no-clobber | E2/E3 occupied-destination preservation |
| `--no-cache` | Invocation-local cache bypass | Does not delete cache | Does not delete cache | E3 provider-cache bypass; native scope is source-reviewed |
| `--clear-cache` | `cache clear` | Explicit clear, with failures reported | Same command/service | E3 real cache clear/failure; no equivalent root alias is claimed |
| `--config-dump` | Root `--config-dump` or `config dump` | Redacted defaults/persisted configuration | Same command; native secret redaction applies | E3 config dump; E2 default-config handling |
| `--config-ignore` | Same long option | Defaults for this invocation | Only config get/list/dump honor it; other commands return exit 2 | E2/E3 config-ignore cases; native execution scope incomplete |
| `--config-path`, ancestor config discovery | No equivalent file-selection/discovery feature | Missing; profile environment variables are not hierarchical config parity | Missing | Source work or explicit approval still required |
| API-key settings | `config set omdb_api_key`, `tmdb_api_key`; shared encrypted store | Implemented | Supported settings keys, with redaction | E3 production configuration/encryption cases; no embedded upstream key is copied |
| `api_key_tvmaze` | No key needed or transmitted to the public TVMaze API | Keyless TVMaze | Keyless TVMaze | Live TVMaze acceptance; obsolete key setting is not reproduced |

The settings inventory covers all fields declared in `setting_store.py:36-355`.
Two important 2.8.0 reconciliations: `argument.py:80-85` rejects TVDb IDs, and
`setting_store.py:443-450` rejects removed TVDb configuration. MediaMatch's TVDb
support is additional functionality. mNamer `replace_before` acts on parsed
metadata, whereas the current MediaMatch template rewrite does not reproduce
that capability.

Evidence keys name executable cases, not blanket coverage:

- **E1:** [shared command tests](../tests/MediaMatch.Commands.Tests/MediaMatchCommandLineTests.cs):
  `InvokeAsync_ArgvAndQuotedConsoleInput_ProduceEquivalentRequest`,
  `InvokeAsync_ExternalIdOnly_InfersCanonicalProvider`,
  `InvokeAsync_RenameHits_IsRejectedBeforeExecution`,
  `InvokeAsync_ProviderWithoutExactSelection_IsRejectedUnattended`, and the
  namespace/regex/Unicode/UNC cases.
- **E2:** [native executor tests](../tests/MediaMatch.App.Tests/Services/ApplicationCommandExecutorTests.cs):
  detection/language scope, candidate limits, config-ignore defaults, batch
  authorization, exact reviewed apply, occupied destinations and ambiguity.
- **E3:** [production CLI tests](../tests/MediaMatch.CLI.Tests/Commands/ProductionEntrypointTests.cs):
  `RenameMNamersOptions_ProduceDryRunOnlyContainedScenePaths`,
  `ConfigIgnoreAndDump_UseDefaultsAndRedactPersistedSecrets`,
  `ReadmeExamples_NonemptyOfflineFixtures_DetectPreviewAndListConfiguration`,
  cache, per-media output, exact selection and reviewed-plan cases.

## Retained safety contract

The safety requirements recorded in [#42](https://github.com/swigerb/MediaMatch/issues/42)
preserve the existing no-clobber/reviewed-plan contract. They do not approve
unimplemented non-safety capabilities:

- MediaMatch never copies mNamer's bundled movie-service credential. Configure
  `omdb_api_key` or `tmdb_api_key` in the shared encrypted settings store.
- Overwrite remains prohibited. Use a new output path, remove the conflicting
  destination explicitly, or rely on the failed result.
- Ambiguous candidates are not auto-applied. Batch mode fails or previews them
  for review; `--hits` controls emitted match candidates only and does not
  authorize a candidate.
- Applying saved work uses exact reviewed-plan identities and destinations.
  `--plan` cannot be combined with pattern, provider, filter, language or
  mutation overrides.
- Cache bypass and explicit `cache clear` are separate operations. `--no-cache`
  never deletes shared persistent entries.

## Unapproved preview restrictions

The df30d37 implementation has the following omissions or restrictions; they are
not approved parity differences:

- `--verbose` is accepted but emits no additional behavior.
- Native lower/scene/replacement rewriting and rename language return exit 2;
  per-type templates and directories already exist, but rename media override
  and full cross-host equivalence remain incomplete.
- `--config-ignore` works natively only for config get/list/dump.
- `--no-guess` preview/save validation is stricter in the native host.
- Parsed-metadata `replace_before` semantics and explicit/hierarchical config
  file selection are missing.
- Native post-action execution and Uno rename apply remain gated.
- Full native/CLI parity and GUI Wikidata QID entry are not complete.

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

## Integrated source status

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
gated. The table distinguishes explicit exit-2 rejections from the remaining
rename media-override omission; neither is complete native/CLI parity.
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
