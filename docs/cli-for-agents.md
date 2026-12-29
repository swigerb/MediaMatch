<!-- The sections before "Reference" are src/MediaMatch.Commands/SKILL.md, which `mediamatch --skill` prints. A test keeps them identical; edit SKILL.md first. -->

# mediamatch for agents

mediamatch matches movie, TV, anime, and music files to metadata and renames them.
Prefer JSON over parsing tables. Help, completion scripts, and this guide are text.

## Safe workflow

1. Inspect without changing files:
   ```
   mediamatch scan ./incoming --recursive -o json
   mediamatch match ./incoming --recursive -o json
   ```
2. Pick an identity when a match is ambiguous (read-only):
   ```
   mediamatch lookup movie "Blade Runner 2049" --year 2017 -o json
   mediamatch lookup series "Breaking Bad" -o json
   ```
3. Write a reviewed plan, read it, then apply exactly that plan:
   ```
   mediamatch rename ./incoming --dry-run -o json
   mediamatch rename ./incoming --save-plan plan.json -o json
   mediamatch rename --plan plan.json --dry-run -o json
   mediamatch rename --plan plan.json --yes -o json
   ```
   Review the dry-run destinations before applying. Use only trusted plans.
   Changed sources are refused. The operation checksum is not a signature.
4. Preview the last operation or undo by batch:
   ```
   mediamatch history list -o json
   mediamatch undo --last -o json
   mediamatch undo <batch-id> -o json
   mediamatch undo <batch-id> --yes -o json
   ```
   In batch mode, use `undo --list` to inspect; `undo --last` requires `--yes` (exit 2 otherwise).
   Undo refuses (exit 1) when a renamed file changed.
   `undo --last` targets one operation. Use a batch ID for a repeatable undo.

Use --dry-run for a quick preview. Never use --yes to rename without a reviewed plan.

## JSON envelope

`-o json` (alias `--format json`, `--json`) prints one object; `-o json-compact` prints it
on one line. `MEDIAMATCH_OUTPUT=json` sets the default; a flag wins.

```
{"command":"rename","status":"success","exitCode":0,"items":[...],"errors":[],"message":null}
```

`status` is success, error, partial, or cancelled. Partial results are not success.
A top-level `warnings` array appears only when an online service that isn't responding was
skipped; it doesn't change the exit code. Read `errors` and per-file `warnings` in `items`; redact private paths in reports.

## Exit codes

| Code | Meaning | Agent action |
|---|---|---|
| 0 | Success | Continue. |
| 1 | Operational failure (provider, file system, undo refused) | Read errors; do not retry blindly. |
| 2 | Usage or configuration error | Fix the arguments. |
| 130 | Cancelled | Stop. |

## Non-interactive use

Pass `--batch` (alias `--no-input`) so no prompt is shown. Set context defaults
instead of repeating flags:

```
mediamatch context key list -o json
mediamatch context set provider.episode tvmaze
mediamatch context get -o json
mediamatch config set require_confirm_noninteractive true
```

Precedence is flag, then `MEDIAMATCH_<KEY>` environment variable, then context, then the
built-in default. With `require_confirm_noninteractive` enabled, direct non-interactive applies and undos without
--yes exit 2.

## Discovery

```
mediamatch --help
mediamatch rename --help
mediamatch providers list -o json
mediamatch template test "{n} ({y})" --sample movie
mediamatch info -o json
mediamatch completion bash
```

Saved plans, applies, and undo attempts are logged to `rename-audit.jsonl` beside
`undo.json` (see the paths in `info`). Previews do not log mutations.

## Reference

This guide describes the development CLI, not the published 1.0 release.
Environment overrides and default input paths apply to the terminal CLI.
Pass explicit paths and options in the desktop console.

### Output formats

| Spelling | Effect |
|---|---|
| `-o table`, `--output-format table`, `--format table` | Human-readable output (the default). |
| `-o json`, `--format json`, `--json` | One indented JSON envelope on standard output. |
| `-o json-compact` | The same envelope on one line. |
| `MEDIAMATCH_OUTPUT=table\|json\|json-compact` | Default format for every command. |

A flag wins over `MEDIAMATCH_OUTPUT`. An invalid flag value or, when no flag
is given, an invalid `MEDIAMATCH_OUTPUT` exits 2. JSON output has no ANSI
styling; diagnostics and warnings go to standard error. `rename --output` is a
deprecated spelling of `rename --output-root`; in table mode it prints a
deprecation warning on standard error.

Envelope `status` is `success` for exit 0 and `cancelled` for exit 130.
Nonzero failures return `error` or, for mixed results, `partial`. For example,
a rename preview with matched and unmatched files exits 1 and can have an
empty `errors` array. Check `success` and `warnings` on each row. The contract is
pinned by JSON Schemas in
[`tests/MediaMatch.CLI.Tests/E2E/Schemas`](../tests/MediaMatch.CLI.Tests/E2E/Schemas):
`envelope`, `info`, `context-get`, and `audit-line`.

### Context

`context` is a curated view over saved settings. It holds no credentials.

| Key | Settings key | Environment override |
|---|---|---|
| `provider.movie` | `movie_api` | `MEDIAMATCH_PROVIDER_MOVIE` |
| `provider.episode` | `episode_api` | `MEDIAMATCH_PROVIDER_EPISODE` |
| `format.movie` | `movie_pattern` | `MEDIAMATCH_FORMAT_MOVIE` |
| `format.episode` | `series_pattern` | `MEDIAMATCH_FORMAT_EPISODE` |
| `root.movie` | `movies_root` | `MEDIAMATCH_ROOT_MOVIE` |
| `root.episode` | `series_root` | `MEDIAMATCH_ROOT_EPISODE` |
| `media_dir` | `media_dir` | `MEDIAMATCH_MEDIA_DIR` |
| `action` | `rename_action` | `MEDIAMATCH_ACTION` |
| `language` | `language` | `MEDIAMATCH_LANGUAGE` |

Precedence is command-line flag, then environment override, then saved
context, then the built-in default. Environment overrides are validated like
saved values (an invalid value exits 2) and are never saved. `context get`
reports each value's `source`: `environment`, `context`, or `default`.
`media_dir` supplies the path for `scan`, `match`, and preview or direct
`rename` when no path is given; it never changes a reviewed `--plan` apply.
`context clear` is `context unset --all`.

### Confirmation and non-interactive use

- `--yes`, `-y`, and `--confirm` are one flag on `rename --plan`, `undo`,
  `history clear`, `subtitle download`, and `index remove`.
- `--batch` (aliases `--non-interactive` and `--no-input`) never prompts.
  In batch mode `undo --last` requires confirmation even with default settings.
  Use `undo --list` to inspect the journal. JSON output or redirection alone
  disables prompts but keeps the 1.x preview unless strict confirmation is enabled.
- Without prompts, `history clear` requires `--yes` (exit 2), and
  `index remove` without `--yes` is cancelled (exit 130). Declining the
  `rename --plan`, `history clear`, or `index remove` prompt exits 130;
  declining the `undo` prompt leaves a preview (exit 0).
- `require_confirm_noninteractive` defaults to `false`. When it is `true`, a
  direct `rename` apply exits 2 under `--batch`, redirection, or JSON output.
  `--dry-run`, `--action test`, `--save-plan`, and `--plan … --yes` still work.
  `undo` without `--yes` exits 2 instead of previewing when it cannot prompt.
- `--save-plan` reports validation failures with exit 2. If a source or output
  folder traverses a symbolic link or reparse point, verify the real location
  and preview it directly before saving. A refused save writes no plan.
- A reviewed plan is refused (exit 2) when a
  source changed after it was written, a destination leaves the output root,
  or `--yes` is missing when no prompt is possible. New schema 2 plans also
  check the ordered file operations, including in-root destination edits.
  Plans with several output roots or empty-folder cleanup use schema 3, which
  also records and checks the root of each item and the cleanup boundaries. Schema 1 plans from 1.0 have no operations checksum. Neither format
  authenticates the creator. Regenerate plans instead of editing them.

### Subtitles

Search with `mediamatch subtitle --path <video> --lang en -o json`. Use the
numeric OpenSubtitles `fileId` from a result, not a URL:

```
mediamatch subtitle download --path <video> --lang en --file-id 123 --to <folder> --dry-run
mediamatch subtitle download --path <video> --lang en --file-id 123 --to <folder> --yes
```

The search looks for subtitles made for the exact video file first, then by its
name. Prefer results with `exactMatch: true`, which are listed first: their
timing should fit. Searching uses none of the daily downloads.

Preview is offline and checks the request, not availability. After confirmation,
the CLI searches again, requires one matching ID and language, and saves to the
existing folder without overwriting. Each download uses one of the OpenSubtitles
daily downloads (100 without an account login). The result's `remainingDownloads`
shows how many are left, or is `null` if the provider didn't say. At the limit,
the command fails with exit code 1 and a daily-limit error.

### History and undo

```
mediamatch history list [--limit <n>] -o json
mediamatch history show <batch-id> -o json
mediamatch history export [--export-format json|csv] [--to <new-file>]
mediamatch history clear --yes
```

A batch ID is the undo session ID. History and exports retain reverted files
until you clear history. Check `undoableCount` in `history list` and the
per-file `state` (`undone` after a successful revert) in `history show`.
`history export` writes standard output
unless `--to` names a new file; it never overwrites. Repeating an undo of a
batch that is already undone succeeds and changes nothing. Undo refuses (exit
1) to move a file that changed after the rename.

### Audit log

Each plan, apply, and undo appends one JSON line (schema 1) to
`rename-audit.jsonl` in the settings directory:

```
{"schema":1,"ts":"…","batchId":"…","event":"apply","host":"cli","cliVersion":"1.0.0","items":[{"from":"Movie.2020.mkv","to":"Movie (2020).mkv","action":"move","result":"applied"}],"exitCode":0}
```

- `event` is `plan`, `apply`, or `undo`. `host` is `cli`, `console`, or `gui`.
- `result` is `planned`, `unmatched`, `applied`, `failed`, `undone`, or `refused`.
- `from` and `to` are file names; directories are not recorded.
- `batchId` matches `history` and `undo`.
- At 10 MiB the file rotates to `rename-audit.1.jsonl`, keeping five
  generations.
- An audit write failure never changes the rename or undo outcome.

### Lookup, templates, and presets

These commands are read-only:

```
mediamatch lookup movie "<title>" [--year <yyyy>] [--provider <id>] [--hits <n>]
mediamatch lookup series "<title>" [--provider <id>] [--hits <n>]
mediamatch lookup episodes <series-id> --provider <id> [--season <n>]
mediamatch missing <folder> [--provider tmdb|tvdb|tvmaze] [--series-id <id>] [--order airdate|dvd|absolute] [--specials] [--to <new-file>] [--export-format json|csv]
mediamatch template test "<template>" [--sample movie|episode|music|<file-name>]
mediamatch preset list
mediamatch preset show "<name>"
```

`template test` needs no network. An invalid template exits 2.

`missing` compares the videos in a library folder, including subfolders, with each show's
episode list:

- Episodes that haven't aired are left out. Specials are left out unless you pass `--specials`.
- A file that holds several episodes counts for each of them. Files named by date or by absolute
  number are recognized.
- `--order` states the order that the file names follow. Only TheTVDB has DVD order.
- Each show has a `status`: `complete`, `hasGaps`, `notIdentified`, `noEpisodeList`,
  `numberingMismatch` or `serviceUnavailable`. Only `hasGaps` lists missing episodes. A `note`
  explains anything to check, such as `unmatchedFiles` that fit no episode.
- If the service doesn't answer, the show is `serviceUnavailable`, never missing, and the command
  exits 1 with status `partial` or `error`.
- If the wrong show is found, add the year or an ID such as `{tvdb-81189}` to its folder name, or
  check that folder alone with `--provider` and `--series-id`.
- `--to` saves the list as JSON or CSV. It never overwrites a file.

### Completion

| Shell | Install |
|---|---|
| bash | `mediamatch completion bash > ~/.local/share/bash-completion/completions/mediamatch` |
| zsh | `mediamatch completion zsh > "${fpath[1]}/_mediamatch"` |
| fish | `mediamatch completion fish > ~/.config/fish/completions/mediamatch.fish` |
| PowerShell | Add `mediamatch completion powershell \| Out-String \| Invoke-Expression` to `$PROFILE` |

Scripts call the hidden `mediamatch __complete` command, which completes
commands, options, actions, media types, providers, presets, shells, and context keys.

### Info and upgrade

`mediamatch info -o json` reports version, commit, host, runtime, RID,
self-contained state, install method, executable path, and the settings, log,
undo-journal, and audit-log paths. It never prints secrets.

`mediamatch upgrade --check` reports whether a newer GitHub release exists
(exit 0 either way; exit 1 when the check fails). `mediamatch upgrade` adds
the install-specific next step. It never installs anything itself:

| Install method | Instruction |
|---|---|
| WinGet | `winget upgrade --id swigerb.MediaMatch --exact` |
| Homebrew | `brew upgrade swigerb/tap/mediamatch` |
| Microsoft Store | Update from the Store app. |
| Script | Verify and review `install.sh`, then run `sh install.sh vX.Y.Z` for the published version. |
| Development build | Pull and rebuild from source. |
| Other | Download the latest release and replace the executable. |

### End-to-end tests

`tests/MediaMatch.CLI.Tests/E2E` runs the real process against an isolated
profile and media tree. All HTTP(S) proxies point at a loopback listener that
counts and refuses connections, so offline commands assert zero network
attempts.

```
dotnet test tests/MediaMatch.CLI.Tests --filter "FullyQualifiedName~MediaMatch.CLI.Tests.E2E"
```

- `MEDIAMATCH_E2E_EXECUTABLE=<absolute path>` runs the same suite against an
  extracted `mediamatch` executable instead of the build output.
- `MEDIAMATCH_E2E_UPDATE_SNAPSHOTS=1` records changed exit 1 and 2 messages in
  `E2E/Snapshots/error-messages.json`. Review the diff before committing.
- Every command from the command tree needs a success and a failure case.
  The published process covers refusal or failure for `subtitle`, `index update`
  and `upgrade`. Source CI also runs `Category=OfflineCliService` for their
  success paths through the CLI parser, handlers and JSON output with simulated
  HTTP or index services. Those cases do not certify live services.
- Ctrl+C (exit 130) is covered in-process; a declined confirmation covers exit
  130 at process level.
