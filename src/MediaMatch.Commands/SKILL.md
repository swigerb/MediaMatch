---
name: mediamatch
description: Identify, preview, rename, and undo media files safely with the mediamatch CLI.
---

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
