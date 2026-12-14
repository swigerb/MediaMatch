# Media Match 0.3.0-preview.6

**Private Windows 11 x64 test candidate toward 1.0.0. Not a stable release,
public release upload, Microsoft Store submission or native-UI sign-off.**

## Install and identify the candidate

Compare the supplied installer SHA-256 with the exact handoff for this build.
No installer hash or source SHA is recorded in this draft. The exact
preview.6 package source, full nupkg, portable ZIP and Setup.exe will be added
when the parent handoff supplies them.

Preview.6 retains the private, unsigned Velopack test-candidate boundary.
The filename, installed version and runtime payload must be confirmed from the
actual package. Do not reuse preview.5's hash or source as preview.6 evidence.

## Changes proposed for preview.6

These changes are from the reviewed source and remain conditional on the final
committed preview.6 package source.

- The reviewed source includes the approved QID GUI changes and media/default
  fixes for forced media, parsed queries, TMDb provider-domain preservation,
  command defaults with explicit presence, and shared object-replacement
  rejection.
- Caller-native argv-domain QA is integrated at
  `5591e63bf4bebf76874a5bd41d60dcc435f887ee`. It approved TMDb episode ID
  acceptance and IMDb episode conflict rejection through the shared
  parser/native path. The pinned composed evidence passed Commands 67/67 and
  App 318/318; it is not a full-suite result.
- The reviewed composed source evidence at `a4af890c72b4cfa9b68b5397db4d88267190d5ef`
  passed 1,788 tests with 3 skipped
  and 0 failures. This count is source evidence, not package or native-UI
  acceptance.
- Mixed automatic `movie_api`/`episode_api` provider routing remains under
  separate implementation follow-up and is not claimed in this candidate.

## Focused local checks

Use disposable copies, not your library or only a backup.

1. Confirm the exact installed version and source identity supplied for this
   package. Compare the supplied installer SHA-256 before running it.
2. Test TMDb episode IDs in the native and CLI paths. Confirm TMDb episode
   identity is accepted without moving to a movie or search fallback.
3. Test an IMDb episode ID where the provider domain conflicts through the CLI
   or native console argv path. Confirm the shared parser/native path rejects it
   before execution; this is not a GUI-dialog test.
4. Test the approved QID GUI recovery and force-media behavior with disposable
   movie and episode inputs. Preserve explicit provider-domain boundaries.
5. Test command defaults and explicit-presence precedence for supported
   settings and command-default keys. An explicit command option must win over
   a file/default value.
6. Check Light, Dark, High Contrast, minimum window size, keyboard navigation
   and Narrator. Builds and hosted captures are not Windows 11 native-UI
   acceptance.

## Deliberate boundaries

This is not a 1.0.0 package, public release, public publication, or Microsoft
Store submission. No issue closure, merge, public updater, signing approval,
Store identity, WACK result or installer trust claim is implied.

Rename hits, native post-actions, Uno rename apply, external-provider gates,
full regex representability, `match` migration approval, ReFS copy-on-write,
Explorer shell-extension acceptance, and native Windows 11 accessibility remain
separate gates.

The preview.5 package remains immutable at
`df30d37769e1952b03a1a58adb2d22803885e960`; this note does not reuse its source
or installer evidence for preview.6.

See [Store readiness](../distribution/store-readiness.md) and
[Windows diagnostics](../../README.md#windows-startup-diagnostics).
