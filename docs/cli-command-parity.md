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

| mNamer capability | MediaMatch command |
|---|---|
| `--batch` | `--batch` / `--non-interactive`; reviewed-plan apply also requires `--yes` |
| `--verbose` | `--verbose` |
| `--hits` | `--hits <COUNT>`; limits emitted candidates without authorizing the first candidate |
| `--no-style` | `--no-style` |
| Interactive selection | `--provider` plus `--candidate <INDEX>` or a provider ID; ambiguous batch work remains unapplied |
| Help/version | System.CommandLine `--help` and `--version` |
| `--recurse` | `--recursive` / `--recurse` |
| `--ignore` | `--ignore <REGEX>`; repeat for multiple bounded regular expressions |
| `--mask` | `--mask <GLOB[,GLOB...]>` |
| Explicit paths | Repeat `--path` or pass positional paths |
| Media override | `--media auto|movie|episode|series|tv|music` |
| `--lower` | `--lower` on generated path segments |
| `--scene` | `--scene` on generated path segments |
| `--language` | `--language <CODE>`; applied through invocation-local provider context |
| Movie/episode format | `--movie-format <PATTERN>`, `--episode-format <PATTERN>` |
| Movie/episode output directory | `--movie-directory <PATH>`, `--episode-directory <PATH>` |
| `replace_before` | `--replace-before SEARCH=REPLACEMENT`; `SEARCH` is a bounded regular expression applied to the template |
| `replace_after` | `--replace-after SEARCH=REPLACEMENT`; applied to generated path segments |
| `--movie-api tmdb|omdb` | `--movie-api <REGISTERED-NAME>`; `TMDb` and `OMDb` are registered |
| `--episode-api tvmaze|tvdb` | `--episode-api <REGISTERED-NAME>`; accepted names come from the runtime provider catalog |
| `--id-imdb` | `--id-imdb <tt...>` with `--movie-api OMDb` |
| `--id-tmdb` | `--id-tmdb <ID>` with a TMDb movie/episode provider |
| `--id-tvdb` | `--id-tvdb <ID>` with TVDb |
| `--id-tvmaze` | `--id-tvmaze <ID>` with TVMaze when that provider is integrated |
| `--test` / `--dry-run` | `--test` / `--dry-run`; no file or post-action executes |
| `--no-guess` | Requires exact provider identity or a reviewed plan for direct apply |
| `--no-overwrite` | Accepted; no-clobber is mandatory and cannot be disabled |
| `--no-cache` | Invocation-local cache bypass; it never clears shared cache entries |
| `--config-dump` | Root `--config-dump` or `config dump`; secrets remain masked unless `--reveal` is explicit |
| `--config-ignore` | Ignores persisted workflow/provider configuration for this invocation |
| `config` | Existing `config set|get|list|check|recovery show` commands |

## Intentional safety differences

- MediaMatch never copies mNamer's bundled movie-service credential. Configure
  `omdb_api_key` or `tmdb_api_key` in the shared encrypted settings store.
- TVMaze is accepted as a registered, keyless provider; no TVMaze API key is
  requested or transmitted.
- Overwrite remains prohibited. Use a new output path, remove the conflicting
  destination explicitly, or rely on the failed result.
- Ambiguous candidates are not auto-applied. Batch mode fails or previews them
  for review; `--hits` only controls display.
- Applying saved work uses exact reviewed-plan identities and destinations.
  `--plan` cannot be combined with pattern, provider, filter, language or
  mutation overrides.
- Cache bypass and explicit `cache clear` are separate. `--no-cache` never deletes
  shared persistent entries.

## Automation envelope and exit codes

`--format json` and `--json` emit the same camelCase envelope:
`command`, `status`, `exitCode`, `items`, `errors`, and `message`. Diagnostics go
to standard error; redirected JSON output contains no ANSI control sequences.
`--quiet` suppresses progress and routine status but not result data or failures.

| Exit code | Meaning |
|---:|---|
| `0` | Success |
| `1` | Operational or partial/total execution failure |
| `2` | Invalid command, provider/ID combination or configuration |
| `130` | Cancellation |

## Standalone publish

The companion executable has no WinUI, Uno, Windows App SDK, GUI, or
Spectre.Console.Cli dependency.

```powershell
dotnet publish src\MediaMatch.CLI -c Release -r win-x64 --self-contained false
dotnet publish src\MediaMatch.CLI -c Release -r linux-x64 --self-contained false
dotnet publish src\MediaMatch.CLI -c Release -r osx-arm64 --self-contained false
```

Framework-dependent archives retain the runtime identifier in their artifact
name and require the matching .NET 11 desktop runtime. Clean-machine native
execution evidence is recorded separately from cross-publish success. The
cross-platform workflow publishes RID-named archives for Windows, Linux, and
macOS x64/ARM64 and repeats native x64 smoke on its matching Windows/Linux
runners.

## Verification at commit 6f2e685

On 2026-12-13, framework-dependent Release publish completed for `win-x64`,
`linux-x64`, and `osx-arm64`. The Windows x64 artifact ran natively with
isolated settings and log directories and passed `--help`,
`scan --json`, and `config check --quiet --json`; both JSON envelopes reported
exit code 0. Linux and macOS were cross-published only and were not natively
executed on their target operating systems.

The same revision passed 14 shared command tests, 67 CLI tests, 680 Application
tests, and 285 Infrastructure tests. Live TVMaze network/apply acceptance is
separate opt-in evidence and is not represented by these offline results.
