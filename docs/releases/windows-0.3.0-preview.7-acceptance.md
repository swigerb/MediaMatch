# Media Match 0.3.0-preview.7 acceptance checklist

This checklist is for maintainer evidence that an agent cannot obtain. It
does not record a pass, and it does not claim that any issue is closed.
Complete each applicable section on the supplied revision, then report the
evidence in a comment on the listed issue.

Use disposable media and isolated settings for all runs. Never paste API keys,
tokens, passwords, authorization headers or credential-bearing URLs into
issue comments, screenshots, logs or JSON. Replace real values with
`<REDACTED>` before capture.

## Revision and evidence setup

- Record the exact commit: `22e64666867cf8277d726772877dc7d54b4efcd2` is the
  preview.7 branch base, not evidence that the candidate under test is built
  from that commit.
- Candidate installer: `<SETUP_PATH>`
- Setup SHA-256: `<SHA256>`
- Test Windows version/build: `<WINDOWS_VERSION_AND_BUILD>`
- Test account type: maintainer-owned, consented host account
- Evidence directory: `<EVIDENCE_DIRECTORY>`
- Issue comment format: state "PASS", "FAIL" or "BLOCKED", the exact revision,
  commands or UI path used, observed result, and links or attached artifacts.
  Attach no secrets.

## Native installed-preview setup

The Velopack `Setup.exe` is unsigned. Windows Sandbox is blocked by this
machine's Application Control policy; the blocked result is:
`"An Application Control policy has blocked this file"`. Do not attempt to
change policy or security controls. Native testing requires explicit
maintainer consent to install the unsigned preview on the Windows 11 host.

Before installing:

1. Back up `%LOCALAPPDATA%\MediaMatch\settings.json`, if it exists.
2. Verify `<SHA256>` against the SHA-256 of `<SETUP_PATH>`.
3. Confirm the installer and test revision with the maintainer.
4. Install `<SETUP_PATH>` with the per-user Velopack setup.
5. Launch the installed app.

To uninstall, use **Settings > Apps > Installed apps**, find Media Match, and
select **Uninstall**. Settings remain at
`%LOCALAPPDATA%\MediaMatch\settings.json`. Startup and application logs are
under `%LOCALAPPDATA%\MediaMatch\logs`; redact credentials and secrets before
retaining or reporting an excerpt.

Do not remove the settings backup during testing. Restore or quarantine the
backup only after the run and only if the maintainer approves.

## One ordered native walkthrough

Run the native issues in this order when possible. Use fresh disposable files
and, where isolation is needed, a disposable Windows profile.

### 1. [Issue #11: Apply the exact GUI rename preview and selected file action](https://github.com/swigerb/MediaMatch/issues/11)

Steps:

1. Launch the installed preview.
2. Add at least three known episode files to a disposable source directory.
3. Match and review the preview. Select Copy for one pass and Test for a
   no-mutation pass; do not use production media.
4. Compare every source/destination pair in the preview with the resulting
   disk destination after Apply.
5. Record whether Apply makes an additional metadata/provider lookup.
6. Repeat with a three-episode copy plan and distinct reviewed names.

Pass criteria copied from the issue:

- Introduce/use one approved immutable plan of source, destination, identity
  and action shared by UI and executor.
- Apply only selected, approved items, without rematching or reformatting.
- Assert preview destinations equal actual disk destinations and apply makes
  no extra provider searches.
- Test makes zero filesystem changes; Copy preserves sources; three episodes
  retain three distinct approved names.
- Exercise the GUI after #5 is resolved; linked-source tests alone are
  insufficient.

Evidence:

- Before/after directory inventory.
- Screenshot of the reviewed plan and applied result.
- Source/destination hash comparison.
- Log or trace excerpt showing provider lookup count, with secrets redacted.

Report in a comment on **#11**.

### 2. [Issue #16: Preserve unrelated settings and prevent destructive recovery](https://github.com/swigerb/MediaMatch/issues/16)

Steps:

1. Restore a test settings file containing Plex/Jellyfin/LLM/preset and theme
   sections.
2. Change only the theme in Settings and save.
3. Confirm unrelated and unknown fields remain.
4. Create a separately locked copy of `settings.json`, open the app, and
   attempt save/retry through the installed GUI.
5. Create a corrupt copy and launch once, then examine whether corrupt data is
   preserved or quarantined and whether save failure is reported.
6. Repeat two independent settings updates and interrupt a save once.

Pass criteria copied from the issue:

- Use a synchronized read-modify-write/update contract that preserves
  untouched and unknown fields.
- Seed presets and all integration sections, change only theme, and assert
  those sections survive.
- Surface read/decrypt/lock failures; preserve or quarantine corrupt data
  instead of replacing it silently with defaults.
- Test concurrent independent updates and interrupted writes without losing
  sections.
- Make save success/failure messaging match persisted results.

Evidence:

- Settings file before and after, with credentials removed or redacted.
- Lock/retry and corrupt-file screenshots.
- Log excerpts for read/decrypt/lock failures.
- Save success/failure dialog text.

Report in a comment on **#16**.

### 3. [Issue #25: Redact provider credentials from logs and CLI configuration output](https://github.com/swigerb/MediaMatch/issues/25)

Steps:

1. Use only synthetic marker secrets, for example
   `MEDIAMATCH_SYNTHETIC_SECRET_MARKER`, never real credentials.
2. Trigger a captured 429 and 503 from a controlled provider fixture or
   proxy.
3. Open `LogViewerDialog` and search for the marker.
4. Run real provider error/exception paths that are available with synthetic
   configuration.
5. Exercise config set/get/list and CLI output if that provider shape is
   available.

Pass criteria copied from the issue:

- Centralize structured URL redaction; prefer host/path without sensitive
  query values.
- Mask secrets by default in config set/get/list and errors; any reveal
  operation must be explicit.
- Use synthetic marker secrets in captured 429/503/config-command tests and
  assert their absence from every output sink.
- Ensure exception logging and the in-app viewer cannot bypass redaction.

Evidence:

- `LogViewerDialog` screenshot.
- Log text before and after redaction.
- CLI stdout/stderr/config text, with the synthetic marker removed.
- Confirm the real provider exception shape is represented and redacted.

Report in a comment on **#25**.

### 4. [Issue #29: Make naming templates valid, per-media and idempotent](https://github.com/swigerb/MediaMatch/issues/29)

Steps:

1. Configure an explicit library/output root and a per-media template.
2. Organize owned disposable representative media once.
3. Run the same organization against the resulting paths again.
4. Verify shipped movie and episode defaults against the real expression engine.
5. Test an unknown or missing required token and an invalid custom template.

Pass criteria copied from the issue:

- Use an explicit library/output root and the configured per-media template.
- First execution organizes correctly; the second execution is a no-op.
- Migrate existing defaults to the actual supported token syntax and validate
  bindings, not only template grammar.
- Every shipped default produces a valid contained destination for
  representative media.
- Preview uses the real engine and settings; unknown/missing required tokens
  produce actionable errors.
- Build on #10 containment and the shared approved-plan contract rather than
  adding another template engine.

Evidence:

- Screenshot of configured templates and preview.
- Before/after directory inventories.
- Second-run inventory unchanged.
- Invalid-template error text.

Report in a comment on **#29**.

### 5. [Issue #35: First-run Home, workflow and theme states](https://github.com/swigerb/MediaMatch/issues/35)

Steps:

1. Start from a fresh test profile.
2. Compare footer/About version with the exact package build.
3. Test visible **Add files**, **Add folder**, Match and Apply states.
4. Run Add files → Match → Review → Apply guidance.
5. Verify icon-only commands have labels/tooltips and automation names.
6. Set unavailable native actions to their disabled states.
7. Repeat in typical and narrow windows, Light, Dark and High Contrast.

Pass criteria copied from the issue:

- The version displayed in the footer and About comes from the built/packaged
  version (e.g. `0.3.0-preview.2`).
- A labeled, accessibly named primary **Add files** command (plus an Add folder
  option) is visible on first run. The empty state offers it directly.
- Match is disabled until files are loaded. Apply is disabled until rows are
  reviewed, with a visible hint explaining why.
- A clear step indicator or guidance for Add files → Match → Review → Apply.
- Icon-only commands get visible labels or tooltips plus
  `AutomationProperties.Name`.
- Unavailable actions (#20) remain visible but disabled, with friendly
  tooltip/InfoBar text shown only when relevant.
- Compact, adaptive Fluent layout at typical and narrow widths; keyboard
  focus and names work; light/dark/high contrast are legible.
- No change to exact reviewed-plan safety (#11, #18) or to the disabled native
  actions (#20).

Evidence:

- Screenshots of first run, workflow states and narrow layout.
- Light/Dark/High Contrast screenshots.
- UI Automation or Narrator text capture.
- Keyboard Tab/Enter evidence.

Report in a comment on **#35**.

### 6. [Issue #37: Rendered titlebar branding](https://github.com/swigerb/MediaMatch/issues/37)

Steps:

1. Launch the installed app.
2. Capture the rendered titlebar, taskbar icon and installer splash separately.
3. Test titlebar drag, caption buttons, navigation toggle and keyboard
   activation.
4. Repeat in Light, Dark and High Contrast.

Pass criteria copied from the issue:

- Replace the stale product glyph in the app chrome with the existing approved
  M mark.
- Keep correct aspect ratio, crisp rendering, theme/high-contrast legibility
  and accessible naming.
- Preserve titlebar drag regions, caption buttons, navigation toggle and
  keyboard interaction.
- Keep technical package/update identity unchanged; user-facing name remains
  "Media Match".
- Verify the real rendered titlebar, distinguishing it from the already-correct
  taskbar icon and installer splash.

Evidence:

- Full-resolution screenshots of the titlebar in every theme.
- Drag/caption/navigation recording or written OS/UI evidence.
- Automation name capture.

Report in a comment on **#37**.

### 7. [Issue #39: Explorer folder drag and drop](https://github.com/swigerb/MediaMatch/issues/39)

Steps:

1. Drag a folder containing supported media onto the empty Home surface.
2. Repeat onto the populated source list.
3. Test mixed files/folders, duplicate paths and unsupported/empty input.
4. Test any splash, overlay or other target that can intercept Explorer drops.

Pass criteria copied from the issue:

- Reproduce or trace the actual Home drag/drop event and folder-discovery
  path; record the observed cause.
- Dropping a folder from Explorer loads supported media using the same
  discovery rules as Add folder.
- Cover mixed files/folders, duplicate paths, unsupported/empty input, and
  actionable failures where relevant to the discovered defect.
- Both the empty surface and populated source list accept intended drops; no
  overlay silently intercepts them.
- Preserve UI responsiveness, accessibility, cancellation and exact
  reviewed-plan safety.
- Add focused production-path regression coverage and record real
  installed-app verification separately from headless tests.

Evidence:

- Screen recording of empty, populated and mixed drop cases.
- Source inventory before/after.
- Screenshot or log for unsupported/empty input.
- Overlay target capture.

Report in a comment on **#39**.

### 8. [Issue #44: Native console fonts, themes and accessibility](https://github.com/swigerb/MediaMatch/issues/44)

Steps:

1. Open the native command pane in Light, Dark and native High Contrast.
2. Inspect minimum/narrow, default and maximized layouts and display scaling.
3. Test keyboard focus, Tab order, Enter execution, Up/Down history, Clear,
   Copy Output and pane collapse.
4. Run Narrator across severity, filename diffs, toolbar actions and progress.
5. Exercise a 10,000-event synthetic stream if the pane is present.

Pass criteria copied from the issue:

- A reusable native `UserControl`/equivalent XAML pane appears in all three
  desktop shells. No WebView2, HTML/xterm.js, embedded terminal, PTY or shell
  process; use Uno/WinUI controls and Fluent 2 theme resources.
- Output uses a virtualized `ListView` or `ItemsRepeater`, with
  selectable/copyable structured entries for info, warnings, errors, progress
  and old-to-new filename diffs. Distinguish severity and differences with
  text/icons as well as color; filenames retain exact readable/copyable
  values.
- Use Cascadia Mono where installed and an explicit, verified native
  monospace fallback on macOS/Linux. Theme resources support Light/Dark and
  native high-contrast/accessibility settings; no hardcoded theme-only
  foreground/background combinations.
- Input is an accessible `AutoSuggestBox` or `TextBox`: Enter requests
  execution, Up/Down navigates bounded in-session command history without
  destroying the current draft, and toolbar actions provide Clear, Copy Output
  and Toggle Visibility. No accidental duplicate execute event from keyboard
  plus binding.
- Clear removes only console output, not files, operation history, saved plans,
  undo records or command execution. Copy Output produces plain text without
  markup/ANSI and excludes/redacts secrets. Command history must not retain
  credential-setting values in plaintext; no new persistent history without
  explicit design/consent.
- The ViewModel accepts asynchronous structured entries and batches collection
  updates on the UI dispatcher without blocking the UI thread. A 10,000-event
  synthetic run exercises virtualization, documented bounded retention/
  truncation and final-result delivery; completion/errors are not silently
  lost. Preserve scroll position when the user scrolls away, and auto-follow
  only when appropriate.
- Busy/cancel/completed/error presentation is explicit; collapsing the pane
  does not silently terminate an operation or discard its result.
  Unsubscribe/dispose subscriptions on host teardown; no stale callbacks or
  cross-window history leakage.
- Keyboard focus is restored predictably when opening/closing; input, output
  and toolbar have accessible names, AutomationIds and correct tab order.
  Narrator/VoiceOver/available Linux accessibility can identify severity and
  diffs without color.
- Unit tests cover history/draft navigation, clear/copy/redaction, retention
  and event ordering. Native visual/keyboard evidence covers Light/Dark,
  narrow/minimum window, scaling and high contrast on supported hosts; mocked
  ViewModel tests alone do not close native criteria.

Evidence:

- Screenshots and UI Automation tree excerpts for each theme and size.
- Narrator or accessibility transcript.
- Recording of keyboard focus and Enter/Up/Down behavior.
- 10,000-event log or screenshot plus bounded-retention result.

Report in a comment on **#44**.

### 9. [Issue #46: Console and GUI shared mutation boundary](https://github.com/swigerb/MediaMatch/issues/46)

Steps:

1. Use an owned disposable media file in an isolated test profile.
2. Open the native console by navigation and by the documented keyboard
   shortcut.
3. Run `scan`, then a live metadata `match`, then a `dry-run`.
4. Review the exact old and new names, progress and operation result.
5. Use explicit reviewed approval to apply the result.
6. Compare the filesystem inventory and undo result with the terminal
   `mediamatch` host using the same inputs.
7. Try repeated Enter, simultaneous console/GUI mutation requests and host
   teardown; hiding the pane must not cancel work.
8. Toggle the pane closed and reopened with the keyboard. Confirm input
   receives focus on open and the prior control receives focus on close.
9. Verify the shortcut does not collide with existing Home accelerators,
   especially `Ctrl+Z`, and remains collision-free on macOS conventions.

Pass criteria copied from the issue:

- Enter executes a parsed input string through #43's shared
  System.CommandLine contract and existing DI services. Do not spawn the
  companion CLI, cmd/PowerShell/bash, a PTY or any web terminal; do not
  duplicate parsing or call a separate file-renaming implementation.
- Stream ordered structured output/progress/results asynchronously into #44's
  ViewModel through dispatcher-safe batching. Parsing, HTTP, scanning,
  hashing and file operations never run synchronously on the UI thread;
  errors and cancellation are visible, not swallowed in `async void`
  handlers.
- Define an invocation-local working directory, effective configuration and
  provider selection. Quoted Windows/POSIX paths, Unicode and `--` handling
  match companion argv behavior. Relative paths must not depend on hidden
  process-global CWD changes; no arbitrary shell evaluation or executable
  escape hatch.
- Wire interactive candidate selection and mutation confirmation via the shared
  interaction interface. Console and ordinary GUI operations reuse the same
  exact reviewed plan, identity checks, companion units, containment/no-clobber,
  journal and undo services. A command is not allowed to bypass the GUI's
  unresolved platform/provider safety gates.
- Serialize conflicting mutations across console and GUI, not just inside the
  pane. Repeated Enter cannot start duplicate operations; busy/queued/rejected
  state is explicit. Cancellation and host shutdown propagate cooperatively
  and preserve truthful partial/rollback/journal results. Hiding the pane alone
  does not cancel work.
- Add a discoverable menu/navigation toggle and a documented platform-
  appropriate keyboard shortcut, checked for collisions with existing Home
  accelerators (including Ctrl+Z) and macOS conventions. Opening focuses
  input; closing restores prior focus; no keyboard trap or command-history
  navigation conflict.
- Console Clear/Copy/history actions have the presentation-only behavior in
  #44. Credential-setting input is not echoed into history/logs/copy output;
  existing sanitized diagnostics are retained without exposing raw provider
  tokens.
- Register the shared command dispatcher and host adapters in Windows, Linux
  and macOS composition roots. Dispose/cancel subscriptions on teardown;
  reopening the pane does not duplicate handlers or output. Preserve existing
  app launch, navigation, datasource and settings behavior.
- A native walkthrough executes scan -> live metadata match -> dry-run ->
  explicit reviewed apply on disposable files, shows exact old/new names and
  progress, and verifies filesystem/undo outcomes. Compare the same inputs
  with the terminal host. Windows native evidence and Uno platform evidence are
  separate; startup or mocked VM tests are insufficient.

Evidence:

- Installed-Windows 11 screen recording from scan through apply and undo.
- Screenshot or text capture of exact old/new names and progress.
- Before/after directory inventory and file hash comparison.
- Terminal `mediamatch` output for the same inputs.
- Repeated-Enter, concurrent-mutation, cancellation and teardown log excerpts.
- Keyboard focus and accelerator-collision recording.

Report in a comment on **#46**.

### 10. Authorized UX audit gate

Run the gate only as an authorized UX / Designer Reviewer on native Windows 11.
Use the scope and output contract in
`.github/agents/ux-designer-reviewer.agent.md` and the capture workflow in
`.github/hooks/scripts/ux-audit-ci-capture.ps1`.

Required dimensions:

- Light and Dark.
- Default size.
- Minimum effective window size `520x640`.
- Maximized.
- Keyboard focus order and focus indication.
- Narrator.
- Native High Contrast.
- Contrast, clipping, overlap and unreachable controls.

The reviewer result must be a single schema-v1 JSON object. It is a pass only
when `reviewer.verdict` is exactly `SIGNED_OFF`. The full `verdict` must not
be substituted for the reviewer verdict.

Evidence:

- `result.json` in the schema-v1 shape.
- `findings.md`, if retained.
- Screenshots for every theme and dimension.
- UI Automation and keyboard/Narrator evidence.
- Any `BLOCKED` or `NOT_SIGNED_OFF` findings and exact visual-tree elements.

Report the review result and evidence in a comment on **#35** and the
other issue whose native UI criterion it verifies. The UX audit gate does not
close issues on its own.

## External evidence

These runs require credentials, live services, special hardware or maintainer
authorization. Record a skip as `BLOCKED / not run`; do not convert unit,
fixture or hosted-server evidence into a pass.

### [Issue #46: Uno Linux/macOS console mutation gate](https://github.com/swigerb/MediaMatch/issues/46)

Run this separate Uno native walkthrough on Linux and macOS.

Exact steps:

1. Launch the Uno desktop head.
2. Open and close the console with pointer and keyboard controls.
3. Enter a parseable scan or dry-run command.
4. Attempt a mutation or apply command.
5. Confirm the platform gate rejects or disables mutation truthfully.
6. Verify no host-side mutation occurs, no shell process is spawned and no
   terminal emulation is used.

This evidence establishes Uno gate behavior only. It is not evidence that
cross-platform mutation is enabled.

Pass criteria copied from the issue:

- Enter executes a parsed input string through #43's shared
  System.CommandLine contract and existing DI services.
- Console and ordinary GUI operations reuse the exact reviewed-plan and safety
  contracts and cannot bypass unresolved platform/provider gates.
- Add an accessible pane toggle and restore focus without a keyboard trap.
- Register and dispose the shared dispatcher and host adapters in Linux and
  macOS composition roots.
- Native Uno platform evidence is separate from Windows native evidence;
  startup or mocked VM tests are insufficient.

Evidence: Linux/macOS OS and runtime version, screenshots or recordings of the
gate/disabled state, console output, directory inventory unchanged and
keyboard/focus capture. Report in a comment on **#46**.

### [Issue #18: Live independent real-world calibration](https://github.com/swigerb/MediaMatch/issues/18)

Exact steps:

1. Independently source a near-match corpus; do not use only the issue
   examples.
2. Calibrate thresholds against real-world title/year/season/episode candidates.
3. Run missing-season, wrong-season, unrelated-title and year-mismatch cases.
4. Preserve manual disambiguation as an explicit approval action.

Pass criteria copied from the issue:

- Require supported season/episode identity and rank movie candidates using
  actual title/year evidence.
- Separate suggested/ambiguous results from apply-ready results; a warning
  alone must not authorize a rename.
- Missing season, wrong-season same episode, unrelated title and year mismatch
  never mutate files in fresh regression tests.
- Build an independently authored near-match corpus and calibrate thresholds;
  do not simply hard-code the examples' scores.
- Preserve manual user-approved disambiguation as an explicit action.

Evidence: corpus and provenance, live calibration output, source/destination
inventory and mutation counts. Report in a comment on **#18**.

### [Issue #22: Live-provider JSON shapes](https://github.com/swigerb/MediaMatch/issues/22)

Exact steps:

1. Run production `rename --format json --dry-run` against live providers.
2. Exercise success, partial failure, zero-result and total failure.
3. Verify stdout/stderr separation and exit codes.

Pass criteria copied from the issue:

- Emit valid machine-readable stdout for zero-result, success, partial and
  failure JSON paths; route logs/progress to stderr.
- Define meaningful exit codes and validate/implement/remove unsupported
  flags and modes.
- Post-actions execute only when explicitly requested and supported; do not
  silently ignore `--apply`.
- Subtitle commands resolve real configured providers and show actionable
  unavailable/configuration errors.
- Test the production entry point with offline fixtures and parse stdout,
  rather than asserting fragments of printed text.

Evidence: exact command lines with credentials omitted, captured stdout and
stderr, parser output and exit codes. Report in a comment on **#22**.

### [Issue #23: Credentialed OpenSubtitles quota](https://github.com/swigerb/MediaMatch/issues/23)

Exact steps:

1. Use an authorized credentialed test account.
2. Exercise supported language codes, format fallback, safe destination and
   existing-file behavior.
3. Verify authenticated and anonymous quota behavior as applicable.
4. Never include the credential or a download URL containing one.

Pass criteria copied from the issue:

- Use provider-supported language codes and explicit format-to-extension
  mapping.
- Fall back to validated file/download metadata when format is missing or
  empty.
- Choose and contain the destination explicitly; preserve existing files and
  language/forced variants.
- Use realistic wire fixtures for file ID, download count and extension; `.srt`
  filenames work with empty format.
- Reject provider filename separators/path escapes with real temporary-file
  tests.
- Verify supported anonymous/authenticated quota behavior before implementing
  login/token handling; do not rely on conflicting documentation annotations.

Evidence: provider response summary with secrets removed, quota response,
destination inventory, safe variant names and log excerpt. Report in a
comment on **#23**.

### [Issue #26: Live AniDB requirements](https://github.com/swigerb/MediaMatch/issues/26)

Exact steps:

1. Record current AniDB API/wiki requirements and response behavior.
2. Confirm configured/unconfigured provider selection.
3. Verify title-ID indexing and registered-client numeric-ID lookup.
4. Repeat a live endpoint request only if current requirements permit it.

Pass criteria copied from the issue:

- Use explicit supported/configured-provider selection rather than relying on
  registration order.
- Respect user-selected TMDb/TVDB/datasource choices and hide unsupported menu
  entries.
- Unconfigured AniDB makes zero requests.
- Implement title-to-ID indexing and registered-client ID lookup before
  enabling AniDB title matching; verify current provider requirements.
- Add production-DI tests for provider selection, unsupported status and
  title-index fixtures.

Evidence: endpoint/status summary, unconfigured request count, provider
selection screenshot and live response shape with secrets redacted. Report in
a comment on **#26**.

### [Issues #41 and #48: Live fresh-profile CLI and preview.7 GUI](https://github.com/swigerb/MediaMatch/issues/41)

For issue #41 and #48, use separate owned disposable settings and files.

Exact steps:

1. Create a fresh no-key profile.
2. Run `Breaking.Bad.S01E01.1080p.mkv` through TVMaze.
3. Review exact show/season/episode/title and destination.
4. Apply the reviewed plan and verify bytes and committed undo.
5. Run `The.Matrix.1999.1080p.mkv` through the legitimate Wikidata or
   authorized movie path.
6. Apply into an initially absent output root and verify bytes and journal.
7. Install preview.7 and repeat a TV and, where legitimately authorized,
  movie walkthrough in the installed GUI.

For #41, pass criteria copied from the issue:

- Implement TVMaze through existing episode-provider, cache and HTTP contracts;
  preserve complete identity/provenance and fail-closed matching.
- A fresh no-credential profile can use TVMaze from production CLI and GUI
  without changing existing user provider choices.
- Provider selection, exact-ID behavior, configuration reporting and
  attribution are consistent.
- Focused HTTP-fixture regressions cover identity, ambiguity and relevant
  error paths.
- A live production lookup, reviewed plan and actual rename of an owned
  disposable TV file prove the exact show/season/episode/title, destination,
  unchanged bytes and persisted undo identity. Clearly distinguish synthetic
  fixture bytes from actual television content.
- Verify and document mNamer's default TV/movie behavior without exposing or
  reusing its embedded credentials.
- Exercise an actual movie rename through a legitimate supported path,
  explicitly distinguishing live-provider lookup from local NFO/XML metadata.
  Do not claim keyless online movie support without evidence and authorized
  provider access.
- Run an installed GUI walkthrough after the new provider is packaged;
  startup alone is not acceptance.

For #48, pass criteria copied from the issue:

- Add an unauthenticated Wikidata `IMovieProvider` using the documented
  `wbsearchentities` and `wbgetentities` APIs (no SPARQL dependency), an
  identifiable User-Agent per Wikimedia policy, bounded `429`/`Retry-After`
  handling, connection reuse and `MetadataCache` caching.
- Accept only film-type entities; require release-year agreement when the
  filename provides a year; match title against labels, aliases and `P1476`;
  never auto-apply an ambiguous or year-less multi-candidate result.
- Map title, year, Wikidata QID (provider ID), IMDb ID (`P345`) and TMDb movie
  ID (`P4947`) when present; tolerate missing, multilingual, deprecated-rank
  and qualifier-bearing claims.
- Wire automatic movie datasource selection to use Wikidata when no keyed
  movie provider is configured, plus explicit GUI and CLI selection; show CC0
  source attribution in-app.
- Recorded-fixture tests cover the Matrix disambiguation, same-title
  different-year, missing year, non-film items, missing claims and HTTP
  failure/backoff; an opt-in live test is reported as skipped, not passed,
  when disabled.
- Fresh-profile production CLI: `The.Matrix.1999.mkv` previews to
  `The Matrix (1999).mkv` from Wikidata with zero configured keys, and an
  explicit reviewed apply into an initially absent output root succeeds with
  identical bytes and a committed undo journal.

Evidence: live CLI output, provider attribution, before/after hashes,
directory inventory, screenshot of GUI reviewed plan, undo record and
log/response excerpt with secrets removed. Report in comments on **#41** and
**#48**.

### [Issue #20: ReFS volume clone validation](https://github.com/swigerb/MediaMatch/issues/20)

Exact steps:

1. Obtain a real ReFS volume.
2. Run the OS-guarded real temporary-file hardlink tests and the `[ReFsFact]`
   tests.
3. Exercise clone success and duplicate behavior.
4. Confirm volume/drive probes are nonthrowing and diagnostics are actionable.
5. Complete #12-equivalent overwrite/rollback safety before treating clone
   support as enabled.

Pass criteria copied from the issue:

- Specify the correct `...W` exports and marshalling.
- Add OS-guarded real temporary-file hardlink success/duplicate tests and
  nonthrowing volume/drive-type probes.
- Surface actionable diagnostics rather than silently hiding native binding
  failures.
- Validate actual ReFS cloning on a suitable runner before claiming support.
- **Land #12 first or together:** unblocking native operations must not expose
  clone overwrite/rollback data loss.

Evidence: runner OS/volume type, `[ReFsFact]` command and result, clone
inventory/hash evidence and native diagnostic excerpt. Report in a comment
on **#20**.

### [Issue #38: Partner Center identity and WACK](https://github.com/swigerb/MediaMatch/issues/38)

Exact steps:

1. Inspect PodWin's actual Store packaging and publisher configuration.
2. Reserve/associate a distinct Media Match product identity under the
   maintainer's MightyB publisher.
3. Replace `Package.appxmanifest` placeholders only with an authorized,
   inspectable identity.
4. Build and validate Store-compatible packaging.
5. Run WACK/certification in an approved environment.
6. Stop before submission or publication until concrete artifact/listing
   approval.

Pass criteria copied from the issue:

- Inspect PodWin's actual Store packaging and publisher configuration plus
  current Microsoft Store requirements.
- Reuse verified publisher information where appropriate, but reserve/
  associate a distinct Media Match product identity; never reuse PodWin's
  app/product ID.
- Prepare and validate Store-compatible packaging, capabilities, versioning
  and update behavior without regressing the separately distributed Velopack
  channel.
- Identify exact Partner Center product-specific fields, listing/privacy/
  certification requirements and credentials-free user actions still needed.
- Produce an inspectable candidate and record build/package validation, with
  native/certification gaps explicit.
- Do not submit or publicly publish a listing/package until the concrete
  artifact/listing is approved.

Evidence: Partner Center reservation summary, distinct identity fields,
signed/unsigned package candidate hash, WACK report, manifest diff and listing
privacy/certification checklist. Redact credentials and account data. Report
in a comment on **#38**.

### [Issue #45: Clean-machine smoke on six RIDs](https://github.com/swigerb/MediaMatch/issues/45)

Exact revision:

1. Pin the exact revision and archive hashes from the preview.7 build.
2. Start on clean Windows x64, Windows ARM64, Linux x64, Linux ARM64,
   macOS x64 and macOS ARM64 machines or approved disposable environments.
3. Run help, version, an offline scan/dry-run and an authorized apply against
   NFO/XML or other explicit disposable metadata.
4. Confirm the CLI runs without the GUI/Velopack/Store app installed.

Pass criteria copied from the issue:

- The existing executable consumes #43's exact command definitions, aliases
  and validation. Support the approved scan/match separation and full mNamer
  inventory from #42 without losing current MediaMatch-only features such as
  saved reviewed plans, actions, cache/config/subtitle commands and journal
  safety.
- No parser/validation duplication remains in the CLI adapter. Remove
  Spectre.Console.Cli-only registration after migration; use
  System.CommandLine help/parsing and Spectre.Console strictly for rendering/
  interaction. Keep dependencies deterministic and update license
  inventory/notices for additions/removals.
- Interactive output includes readable old/new side-by-side dry-run tables,
  metadata lookup progress and actionable errors. Candidate choice/
  confirmation uses the shared host interaction contract; dry-run never
  renames or performs post-actions.
- `--json` is a documented alias/extension of current `--format json`,
  preserves existing envelope compatibility, emits only valid
  machine-readable output to stdout, and sends diagnostics to stderr.
  `--quiet` suppresses routine progress/status but not failures; define/test
  its combination with JSON. Redirected output is free of ANSI/control
  sequences.
- Batch/noninteractive use never hangs for input, silently guesses an
  ambiguous identity, or reports success after partial/total failure.
  Preserve exit 0/1/2 meanings; explicitly document and test cancellation
  status/code rather than relying on parser defaults. Invalid arguments fail
  before side effects.
- Windows and POSIX shells can supply paths containing spaces, quotes,
  Unicode and trailing separators; preserve the shell-extension argument
  contract from #27 and run its real parser vectors. Shared command execution
  uses an invocation-local working directory, not a GUI or process-global
  side effect.
- Publish/install/run the companion without WinUI/Uno/Windows App SDK or the
  GUI installed on Windows, macOS and Linux. Verify Windows x64/ARM64,
  macOS x64/ARM64 and Linux x64/ARM64 artifact policy (native execution
  evidence where available; do not equate cross-publish with runtime proof).
  Include reproducible archive/package names, notices, runtime requirements
  and clean-machine help/version/scan/dry-run/rename smoke.
- Keep standalone CLI distribution independent of Velopack and Store GUI lanes;
  optional bundling must not introduce a GUI runtime dependency. Update
  terminal-only installation/automation documentation and examples, including
  reviewed-plan authorization, recursion, providers, JSON and meaningful
  failure handling.
- Live TVMaze disposable-file rename and an authorized movie-provider or
  explicitly identified NFO/XML workflow are demonstrated. Do not reuse
  mNamer credentials or describe offline metadata as live movie lookup.

Evidence: RID matrix table, exact archive names/hashes, OS/runtime versions,
command output, JSON envelope, stdout/stderr, hash/inventory and undo/journal
identity. Report in a comment on **#45**.

## Maintainer decisions

### [Issue #34: Roadmap](https://github.com/swigerb/MediaMatch/issues/34)

The maintainer must decide continuation versus atomic rollback and independent
clone versus hardlink fallback. The issue also requires an explicit position
on R1-R6 rather than treating every candidate as approved.

Pass criteria copied from the issue:

- R1: interactive disambiguation and provider-ID override.
- R2: companion subtitle/NFO/artwork units.
- R3: shared filtering and template ergonomics.
- R4: date-based episodes and bounded folder hints.
- R5: persistent metadata/HTTP cache.
- R6: portable reviewed plan/apply automation.

Decision evidence: maintainer comment listing approved items, rejected items,
defer-to-later items and safety/rollback decisions. Report in a comment on
**#34**.

### [Issue #43: `match` default and detection-only migration](https://github.com/swigerb/MediaMatch/issues/43)

The autonomous decision is:

- `match` keeps metadata lookup as the default.
- Detection-only behavior is available through `scan` and
  `match --detect-only`.
- Existing scripts and automation retain an approved compatibility or
  deprecation path.

Pass criteria copied from the issue:

- A single, pinned stable **System.CommandLine** command tree defines `scan`,
  `match`, `rename`, provider selection, recursion, dry-run, help and the
  existing config/cache/subtitle/reviewed-plan capabilities. Both hosts
  construct/invoke this same contract; no duplicate host-specific validators.
- Explicitly decide and test migration of current `match` (detection) to the
  requested scan/match separation. Existing scripts, `--format json`,
  exact-provider selection, `--save-plan`, `--plan --yes` and shell argv retain
  behavior or have a maintainer-approved compatibility/deprecation path.
- Define host-neutral `IConsoleOutput`/progress and interaction contracts with
  strongly typed information, warning, error, progress, old/new path diff and
  completion events; include operation correlation, ordering and structured
  result/exit status. Adapt existing scan/batch progress instead of creating
  competing business workflows.
- Async execution propagates cancellation and failures. No `Environment.Exit`,
  global Console redirection, process-global CWD mutation or blocking UI calls.
  Interactive selection/confirmation is a host abstraction; unattended mode
  never reads stdin or silently picks an ambiguous candidate.

Evidence: maintainer confirmation of the decision, help text, command vectors
and compatibility/deprecation text. Report in a comment on **#43**.

### [Issue #47: Parity rows requiring native, external or maintainer evidence](https://github.com/swigerb/MediaMatch/issues/47)

Complete each row with the matching native/external/decision evidence before
closing #47. Minimum evidence groups:

1. Command parity and real companion argv vectors.
2. Filesystem inventory, byte, journal and rollback evidence.
3. Live TVMaze evidence and explicitly identified live/movie or NFO/XML evidence.
4. Native console Light/Dark, narrow/minimum, scaling and High Contrast evidence.
5. Narrator/VoiceOver/Linux accessibility evidence.
6. Installed Windows scan/match/dry-run/apply parity and keyboard/focus evidence.
7. Uno Linux/macOS truthful mutation-gate evidence.
8. Clean terminal-only package evidence on each supported RID.
9. Independent code and UX signoff.

The issue pass criteria copied above include:

- Turn every entry in #42's mNamer inventory into a tested mapping/alias or a
  maintainer-approved documented difference.
- Drive the same command vectors through real companion argv and in-app string
  tokenization/dispatcher.
- Prove machine-readable stdout has only the documented JSON schema.
- Exercise bytes, companion units, output roots, collisions, stale plans,
  cancellation/rollback and durable undo.
- Demonstrate live TVMaze and explicit movie provenance.
- Complete Hockney VM/lifecycle tests and Kobayashi native UX reviews.
- Verify clean terminal packages and release license payloads.
- Link independent Keaton architecture/code and Kobayashi UX signoff.

Evidence: a signed-off evidence index linking #11, #20, #22, #23, #26, #35,
#38, #41, #44, #45 and #48 results plus maintainer decisions. Report in a
comment on **#47**.

### [Issue #42: Epic closure](https://github.com/swigerb/MediaMatch/issues/42)

Close #42 only after every child is approved or explicitly closed:

- #43 shared command contract.
- #44 native pane.
- #45 companion CLI.
- #46 in-process integration.
- #47 final QA.

Epic pass criteria copied from the issue:

- One System.CommandLine contract serves both hosts with equivalent verbs,
  aliases, flags, validation, cancellation and results.
- The native pane meets the requested output/input/actions/theming/
  virtualization and keyboard requirements on Windows, macOS and Linux,
  without web/terminal emulation.
- The migrated existing CLI runs without the GUI installed; provides rich
  previews/progress, stable exit codes, `--quiet` and `--json`/existing JSON
  compatibility, and noninteractive automation.
- The full mNamer matrix is accounted for, including provider/ID/config/
  formatting features and explicit safety differences.
- Automated contract/safety tests plus live-provider disposable-file and native
  accessibility evidence meet child criteria; missing
  credentials/platform access are reported, not passed.
- CLI artifacts, install/use documentation, notices and supported
  architecture/runtime matrices are verified independently of Velopack/Store
  GUI distribution.
- Independent Keaton architecture/code and Kobayashi UX reviews approve the
  final integrated behavior before 1.0 signoff.

Evidence: child issue closure links and final native/external evidence index.
Report in a comment on **#42**.

## Reporting template

Use this format in each issue comment:

```text
Status: PASS | FAIL | BLOCKED
Revision:
Installed candidate SHA-256:
Windows/macOS/Linux and version/build:
Steps performed:
Pass criteria result:
Evidence captured:
Secrets redacted: YES
Remaining blocker:
```

Do not attach settings, tokens, account identifiers or real API keys.

## Open questions

- Confirm the preview.7 installer path and SHA-256.
- Confirm whether preview.7 has a valid `LogViewerDialog` synthetic-marker
  build.
- Confirm whether the native UX audit can run in a maintainer-consented
  Windows 11 environment rather than a hosted runner.
- Confirm whether real ReFS and credentialed provider accounts are available.
- Confirm whether the #45 clean-machine matrix has native machines for all six
  RIDs or only cross-published artifacts.
