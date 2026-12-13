# Dependency and release validation matrix

This matrix records the evidence available at the dependency-audit review.
Passing compilation or a unit suite is not a release certification.

The servicing batch's local build, test and package evidence below is from
`477c5e224addaffb82338cc182d192227bedf13d`, before the shared-command and
keyless-provider integrations. The combined release must repeat those checks
against its final publish graph; these artifacts are not the final candidate.

| Validation | Automated evidence | Current result | Limitation |
| --- | --- | --- | --- |
| All NuGet manifests audited | `dependency-audit` in `.github/workflows/cross-platform.yml` restores every `src` and `tests` `*.csproj`, then runs `dotnet list ... --vulnerable --include-transitive` per project | Covered all 20 projects at PR #40 head `399d73aa8a8f0eb9f2a90eee44ad777e16072caf`, including Web, Linux, macOS, shell extension and probe projects excluded from the solution | This is advisory evidence for that resolved graph and the corporate feed only |
| Explicit package and SDK versions | `scripts/validation/Validate-DependencyVersions.ps1` runs in both primary CI workflows | Fails on missing, wildcard, floating, ranged or property-based direct package and MSBuild SDK versions; SDK 11.0.101 and roll-forward disable are pinned | Enforces direct versions, not lockfile byte-for-byte restore reproducibility |
| License and support review | `THIRD_PARTY_LICENSES/DIRECT_PACKAGE_POLICY.md` records all 39 direct package/SDK version pairs, including System.CommandLine 3.0.1 | Recorded; .NET runtime 11.0.1, the Xceed test-license condition and the Windows App SDK feed gap are explicit | The approved corporate feed did not provide Windows App SDK 2.7.2, so current servicing for that line remains unproven; future payloads still need graph/license reconciliation |
| Unit and integration tests | `.github/workflows/ci.yml` runs Core, Application, Infrastructure, Infrastructure.Unix, CLI, App, EndToEnd and ShellExtension test projects | 1,510 passed with SDK 11.0.101/runtime 11.0.1 on 2026-12-13; the opt-in ReFS test was intentionally skipped | Existing tests do not certify native UI, packaging, Store submission or every platform runtime |
| Windows CLI | CI builds the CLI and runs its test project | 11.0.1 self-contained win-x64 publish and packaged `--help` smoke passed on 2026-12-13 | No installed-channel or command-completion workflow is claimed |
| Native Windows GUI | CI builds Debug and Release x64; `scripts/release/smoke-windows.ps1 -ReleaseGate` is the UI automation helper | Release x64 build and Windows package builds passed on 2026-12-13 | Native preview.4 UI automation, Store install, accessibility and WACK certification were not run |
| Windows Velopack package | `scripts/release/pack-windows.ps1` and package hash/notice checks | 11.0.1 payload, full nupkg and Setup.exe package checks passed with vpk 1.2.161 on 2026-12-13 | Uses Windows App SDK 2.7.0 because the approved feed did not expose 2.7.2; package output is not a release approval |
| Microsoft Store preparation | `scripts/release/pack-store.ps1 -LocalValidation` plus `Test-StorePayload.ps1` build and inspect unsigned MSIX candidates | Distinct unsigned x64 Store-preparation MSIX passed local payload validation on 2026-12-13 | Placeholder identity, Windows App SDK 2.7.0, missing symbols tool, no WACK/install/startup, credentials, upload or public submission approval |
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
