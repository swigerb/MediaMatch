# Dependency and release validation matrix

This matrix records the evidence available at the dependency-audit review.
Passing compilation or a unit suite is not a release certification.

The integrated preview.5 evidence is from
`df30d37769e1952b03a1a58adb2d22803885e960`. Earlier standalone CLI packaging
and Store-preparation evidence remains identified with servicing source
`477c5e224addaffb82338cc182d192227bedf13d`; it does not certify the newer
candidate. A source change requires fresh graph and execution evidence.

Later product source `34807d6dfbdc236258721cd15500c9199e0c75cd` passed
1,707 local tests with 3 skipped and 0 failures. Subsequent configuration
regressions passed 62 targeted cases after integration. These are source
results, not a replacement package, dependency audit or native acceptance.
The [Windows CI run at documentation checkpoint 4a41104](https://github.com/swigerb/MediaMatch/actions/runs/49184790820)
passed; its [UX gate](https://github.com/swigerb/MediaMatch/actions/runs/49184790894)
still failed closed with `BLOCKED`.

| Validation | Automated evidence | Current result | Limitation |
| --- | --- | --- | --- |
| All NuGet manifests audited | `dependency-audit` in `.github/workflows/cross-platform.yml` restores every `src` and `tests` `*.csproj`, then runs `dotnet list ... --vulnerable --include-transitive` per project | [Run 49173415141](https://github.com/swigerb/MediaMatch/actions/runs/49173415141) at df30d37 reported no vulnerable packages for all 22 projects, including heads and probe projects excluded from the solution | This is advisory evidence for that resolved graph and the configured sources, not a guarantee of no vulnerabilities |
| Explicit package and SDK versions | `scripts/validation/Validate-DependencyVersions.ps1` runs in both primary CI workflows | Fails on missing, wildcard, floating, ranged or property-based direct package and MSBuild SDK versions; SDK 11.0.101 and roll-forward disable are pinned | Enforces direct versions, not lockfile byte-for-byte restore reproducibility |
| License and support review | `THIRD_PARTY_LICENSES/DIRECT_PACKAGE_POLICY.md` records direct package/SDK versions, including System.CommandLine 3.0.1 | Recorded inventory: 62 entries, 100 recorded package/license hashes, 113 deterministic pins across 23 manifests plus `global.json`, and all 56 external dependencies accounted for. WebView2Projection is byte-matched to the licensed package. .NET runtime 11.0.1 and Windows App SDK 2.7.0 are explicit | The approved corporate feed did not provide Windows App SDK 2.7.2, so future payloads still need graph/license reconciliation |
| Unit and integration tests | `.github/workflows/ci.yml` runs Core, Application, Commands, Infrastructure, Infrastructure.Unix, CLI, App, EndToEnd and ShellExtension test projects | Packaged preview.5 source `df30d37769e1952b03a1a58adb2d22803885e960`: 1,651 passed, 3 skipped, 0 failed; 15-repeat stress runs passed both stabilized flaky tests. The opt-in ReFS test was intentionally skipped | Existing tests do not certify native UI, packaging, Store submission or every platform runtime |
| Windows CLI | CI builds the CLI and runs its test project | Servicing source 477c5e2: 11.0.1 self-contained win-x64 publish and packaged help. At df30d37: hosted native win-x64 reviewed-NFO plan/dry-run/byte-preserving move passed | No installed-channel or command-completion workflow is claimed |
| Native Windows GUI | CI builds Debug and Release x64; `scripts/release/smoke-windows.ps1 -ReleaseGate` is the UI automation helper | Corrected pane/host source received source approval; Windows Server Light/Dark captures and static audit passed. The separate CLI NFO smoke is not GUI evidence | UX run `49173415136` failed at the fail-closed gate and remains BLOCKED. Native preview.5 keyboard, Narrator, High Contrast, Store install, accessibility and WACK certification remain unverified |
| Windows Velopack package | `scripts/release/pack-windows.ps1` and package hash/notice checks | df30d37: preview.5 11.0.1 payload, full nupkg, portable ZIP and Setup.exe passed package checks with vpk 1.2.161; executable source stamp and retained license hashes were verified | Unsigned, not installed or published. Uses Windows App SDK 2.7.0 because the approved feed did not expose 2.7.2; package output is not a release approval |
| Microsoft Store preparation | `scripts/release/pack-store.ps1 -LocalValidation` plus `Test-StorePayload.ps1` build and inspect unsigned MSIX candidates | Servicing source 477c5e2: distinct unsigned x64 Store-preparation MSIX passed local payload validation on 2026-12-13 | Placeholder identity, Windows App SDK 2.7.0, missing symbols tool, no WACK/install/startup, credentials, upload or public submission approval |
| Linux startup | `.github/workflows/cross-platform.yml` builds the Linux head and runs the runtime smoke under D-Bus/Xvfb | Automated and recorded for the audited head | Does not cover a native physical desktop, accessibility or package install |
| macOS startup | The cross-platform workflow builds the macOS head with pinned Xcode and runs the runtime smoke | Automated and recorded for the audited head | Does not cover signing, notarization, installation or accessibility |
| Web publish/startup | The workflow publishes WASM and runs a browser picker-to-preview smoke | Automated and recorded for the audited head | Browser automation does not certify every browser, native picker or accessibility behavior |
| Shell extension | CI builds and tests `MediaMatch.ShellExtension` | Automated build and tests exist | Explorer registration, install and real context-menu integration are not release-certified |
| NAS CLI publish/package | `.github/workflows/nas-build.yml` publishes and verifies configured NAS RIDs and copied notices | Release-triggered path exists | Not run for an unpublished dependency-audit candidate |
| ReFS block cloning | Opt-in `WindowsNativeInteropTests.FileCloneService_OnConfiguredReFs...` test runs through production `FileCloneService` and requires `CoW` | Skipped when `MEDIAMATCH_REFS_TEST_ROOT` is absent; no coordinator/local ReFS evidence is claimed | Requires an existing externally prepared ReFS directory; maintainer steps are in `docs/refs-validation.md` |

## Honest release boundary

This batch proves source compilation, selected automated runtime smokes, exact
direct versions and the direct/transitive advisory audit at the recorded
revision. It does not prove Store certification, a final native Windows
acceptance matrix, release installation, signing/notarization, WACK, accessibility
certification or actual ReFS block-clone behavior until their explicit gates run.
