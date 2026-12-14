# Media Match 0.3.0-preview.7

**Private Windows 11 x64 test candidate toward 1.0.0. Not a stable release,
public release upload, Microsoft Store submission or native-UI sign-off.**

## Install and verify the candidate

Compare the supplied installer, package, portable archive and source revision
before installing or testing:

- Setup.exe SHA-256: `ED71E2934D508131E8B379387707B755B4736A38FA353512BC2930246B9E3AEB`
- Full nupkg SHA-256: `8E08A4106690DA92BBE2366E409F6F78FCF368202144A1EAC7410E02E0449E4C`
- Portable ZIP SHA-256: `EBFB3914B07A7F3774BB9D2CD17FDC108CA5CF9F5879BCF98F5EF0BDD13DC0C5`
- Setup.exe size: `114871388` bytes
- Build commit: `3e412475cc3a4e80928d4401ab50de70ff85a8df`

Use disposable media and isolated settings. The preview.7 package and all
hashes must be confirmed against the exact coordinator handoff. Do not reuse
preview.6 hashes or source evidence.

Preview.7 retains the private, unsigned Velopack test-candidate boundary.
Windows Sandbox deployment is blocked by Application Control; normal installs
on a Windows 11 host need maintainer consent for the unsigned installer.
Normal installs of earlier previews worked.

Native acceptance is separate from source and build evidence. Follow
[Windows 0.3.0-preview.7 acceptance](windows-0.3.0-preview.7-acceptance.md).
It does not record a pass and does not claim that any issue is closed.

## Changes in preview.7

Changes merged via PR #49 (merge `180e4161d22771536ea2983bd863d91aa2b1b20e`)
and PR #50 (merge `b3f9d332d5f8af7432795f5bce7d843e044f3efc`). Final build commit = `3e412475cc3a4e80928d4401ab50de70ff85a8df`.

- NTFS case-only renames now apply instead of being skipped. A rename from
  `movie.mkv` to `Movie.mkv`, or another casing-only change, uses a temporary
  step and preserves the casing in undo, rollback and interrupted recovery.
  Identity checks fail closed when the case-only move cannot be verified
  (#30).
- `rename --no-guess --action test` provides a non-mutating preview.
  `rename --hits N` caps the candidates offered for review at the requested
  value, defaults to 10, and inherits the configured value. It never authorizes
  a candidate. The native console prompts even when one unresolved candidate
  remains.
- CLI post-actions (`--apply`) use one shared service and run only after
  renames commit. Per-item failures are reported and exit 1; they do not trigger
  rollback. Cancellation propagates through the mutation boundary. Unknown
  actions are redacted in output. Native console `--apply` remains refused,
  and unreviewed in-app apply remains refused. Native in-app mutation stays
  reviewed-plan-only.
- Configured `movie_api`/`episode_api` routing is available for automatic mixed
  batches, with provider routing selected per detected file. The follow-up
  routing commit `36e3df3`, merged via PR #40, remains provider-only: applying a
  provider-only rename requires an exact ID or reviewed candidate. Dry-run,
  test and saved-plan previews remain available.
- Clone operations do not clobber existing targets. Deterministic concurrent
  clone race tests cover the no-clobber boundary (#12).
- Regression tests confirm wrong-season and unrelated-title candidates are not
  approved (no source change was needed). They remain unapproved and must not
  authorize a rename (#18).
- CLI and native JSON responses expose `candidates` as an array in every
  candidate-bearing envelope. HTTP exception messages and AcoustID/MusicBrainz
  exception logs are credential-redacted (#22, #25; native log viewer
  acceptance remains pending).
- Replacement rules support `=` in patterns via regex escapes (e.g. `\x3D`),
  name the failing rule and exit 2 when a legacy rule fails at use. A raw `=`
  is still the key/value separator. Settings keys are case-insensitive while
  writes use canonical keys.
- CI dependency/packaging matrix verifies all 9 test projects and CLI publishes
  (#6).
- Template safety requires strict supported tokens, contained destinations,
  sanitization warnings and a discardable optional disc segment (#29). This
  remains under human acceptance: music is not apply-ready in 1.0
  (merged via PR #50).
- Uno desktop command smoke is implemented for source build coverage (#46);
  native Windows 11 and Uno runtime walkthroughs remain separate acceptance
  (merged via PR #50).
- CLI and native console commands share result projections and 38 parity
  vectors. JSON, `--batch` and redirected output never prompt for a candidate.
  An unresolved ambiguous rename exits 1, and applying a reviewed `--plan`
  without `--yes` in a non-interactive mode exits 2. The documented native
  differences in `docs/cli-command-parity.md` still need maintainer approval
  (#43, #45, #47; merged via PR #50).
- File-name safety, journal and rollback coverage now includes real temporary
  files, output-root rechecking, interrupted 150-file batch recovery, cancelled
  undo, corrupt-journal preservation and identity fail-close behavior (#10,
  #15, #30). README CLI examples run through the production entry point with
  outcome assertions (#32).
- UX audit capture now reports real minimum and maximized dimensions,
  `capturedDimensions` evidence and the main-window HWND. These harness
  improvements are CI-only and do not establish native Windows 11 sign-off.

## Focused local checks

Use disposable copies, not your library or only a backup.

1. Confirm the exact installed version and source identity supplied for this
   package. Compare all supplied SHA-256 values before running the installer.
2. Test a casing-only rename with disposable NTFS files. Confirm Apply, undo,
   rollback and interrupted recovery all retain the requested casing.
3. Run `rename --no-guess --action test`. Confirm that it previews without
   mutation and that no candidate is authorized.
4. Run `rename --hits N` with values below and above the available candidates.
   Confirm the review list is capped, the configured default is inherited, and
   the native console prompts for a single unresolved candidate.
5. Test CLI `--apply` post-actions after committed renames. Confirm successful
   and failing items are reported, failure exits 1 without rollback, and
   cancellation is propagated. Confirm unknown actions are redacted.
6. Test native console `--apply` and unreviewed in-app apply. Confirm both
   remain refused.
7. Test configured automatic provider routing with disposable movie and episode
   inputs. Confirm provider-only review and exact-ID/candidate authorization
   remain separate from dry-run, test and saved-plan previews.
8. Check file-safety, journal and README command regressions against disposable
   files and isolated settings.
9. Test template sanitization warnings with titles containing `..` or `CON`.
10. Verify multi-disc music naming stays contained and is not presented as
    apply-ready.
11. Run `match --format json` and confirm one clean JSON envelope with
    `candidates` represented as arrays for success and failure paths.
12. Run a legacy replacement rule that fails at use and confirm the error names
    the rule and exits 2.
13. Run an ambiguous `rename --format json --dry-run` and confirm exit 1 with
    no prompt. Run `rename --plan <file> --batch` without `--yes` and confirm
    exit 2 with a "requires --yes" message and unchanged files.
14. Treat built and hosted evidence as source evidence, not Windows 11 native-UI
    acceptance.

## Deliberate boundaries

This is not a 1.0.0 package, public release, public publication or Microsoft
Store submission. No issue closure, merge, public updater, signing approval,
Store identity, WACK result or installer trust claim is implied.

The following decisions are autonomous and can be overridden:

- `match` keeps metadata lookup as its default (#43).
- Native in-app mutations remain reviewed-plan-only.
- Post-actions are CLI-only until a reviewed-plan post-action design exists.
- #30 retains per-item apply with best-effort reverse rollback.
- Clone never falls back to a hard link; it makes an independent no-clobber
  copy (#12).

## Known limitations

- Uno rename apply, external-provider gates, ReFS copy-on-write, Explorer
  shell-extension acceptance and native Windows 11 accessibility remain separate
  gates.
- Native `--apply`, unreviewed in-app apply and native UX acceptance remain
  separate from the CLI post-action implementation.
- Live settings, subtitles and checksum native acceptance remain open.
- Windows Sandbox deployment is blocked by Application Control; normal installs
  on a Windows 11 host need maintainer consent for the unsigned installer.
  Normal installs of earlier previews worked.
- Native acceptance requires evidence under
  `docs/releases/windows-0.3.0-preview.7-acceptance.md`; no native pass is
  claimed in this document.

See [Store readiness](../distribution/store-readiness.md) and
[Windows diagnostics](../../README.md#windows-startup-diagnostics).
