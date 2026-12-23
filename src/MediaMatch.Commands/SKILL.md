---
name: mediamatch
description: Identify, preview, rename, and undo media files safely with the mediamatch CLI.
---

# mediamatch for agents

mediamatch matches movie, TV, anime, and music files to metadata and renames them. Every
command supports a stable JSON envelope; prefer it over parsing tables.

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
   mediamatch rename ./incoming --save-plan plan.json -o json
   mediamatch rename --plan plan.json --yes -o json
   ```
   A plan is refused if any source file changed after it was written.
4. Undo by batch:
   ```
   mediamatch history list -o json
   mediamatch undo <batch-id> -o json
   mediamatch undo <batch-id> --yes -o json
   ```
   Without --yes, undo only previews. Undo refuses (exit 1) when a renamed file changed.

Use --dry-run for a quick preview. Never apply without a reviewed plan or --dry-run first.

## JSON envelope

`-o json` (alias `--format json`, `--json`) prints one object; `-o json-compact` prints it
on one line. `MEDIAMATCH_OUTPUT=json` sets the default; a flag wins.

```
{"command":"rename","status":"success","exitCode":0,"items":[...],"errors":[],"message":null}
```

`status` is success, error, or cancelled. Read `items`; report `errors` verbatim.

## Exit codes

| Code | Meaning | Agent action |
|---|---|---|
| 0 | Success | Continue. |
| 1 | Operational failure (provider, file system, undo refused) | Read errors; do not retry blindly. |
| 2 | Usage or configuration error | Fix the arguments. |
| 130 | Cancelled | Stop. |

## Non-interactive use

Pass `--batch` (alias `--no-input`) so no prompt is shown. Set
`mediamatch context set ...` defaults instead of repeating flags:

```
mediamatch context key list -o json
mediamatch context set provider.episode tvmaze
mediamatch context get -o json
```

Precedence is flag, then `MEDIAMATCH_<KEY>` environment variable, then context, then the
built-in default. With `require_confirm_noninteractive` enabled (`mediamatch config set
require_confirm_noninteractive true`), direct non-interactive applies and undos without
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

Every rename and undo is appended to `rename-audit.jsonl` beside `undo.json`
(see `mediamatch info` for the path). API keys are never printed.
