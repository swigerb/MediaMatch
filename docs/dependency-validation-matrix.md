# Dependency and release validation matrix

This matrix records the evidence available at the dependency-audit review.
Passing compilation or a unit suite is not a release certification.

| Validation | Automated evidence | Current result | Limitation |
| --- | --- | --- | --- |
| All NuGet manifests audited | `dependency-audit` in `.github/workflows/cross-platform.yml` restores every `src` and `tests` `*.csproj`, then runs `dotnet list ... --vulnerable --include-transitive` per project | Covered all 20 projects at PR #40 head `399d73aa8a8f0eb9f2a90eee44ad777e16072caf`, including Web, Linux, macOS, shell extension and probe projects excluded from the solution | This is advisory evidence for that resolved graph and the corporate feed only |
| Explicit package and SDK versions | `scripts/validation/Validate-DependencyVersions.ps1` runs in both primary CI workflows | Fails on missing, wildcard, floating, ranged or property-based direct package and MSBuild SDK versions; SDK roll-forward is disabled | Enforces direct versions, not lockfile byte-for-byte restore reproducibility |
| License and support review | `THIRD_PARTY_LICENSES/DIRECT_PACKAGE_POLICY.md` records all 38 direct package/SDK version pairs | Recorded; known Xceed test-license condition and Windows App SDK patch-service caveat are explicit | Package support claims are not vendor SLAs; future payloads still need graph/license reconciliation |
| Unit and integration tests | `.github/workflows/ci.yml` runs Core, Application, Infrastructure, Infrastructure.Unix, CLI, App, EndToEnd and ShellExtension test projects | Automated in Windows CI | Existing tests do not certify native UI, packaging, Store submission or every platform runtime |
| Windows CLI | CI builds the CLI and runs its test project | Build and automated tests exist | No in-process/current-release CLI startup or packaged `--help` smoke in CI |
| Native Windows GUI | CI builds Debug and Release x64; `scripts/release/smoke-windows.ps1 -ReleaseGate` is the UI automation helper | Build exists; earlier preview install/startup evidence is recorded separately | No preview.4 native UI, Store install, accessibility or WACK certification is claimed here |
| Windows Velopack package | `scripts/release/pack-windows.ps1` and package hash/notice checks | Packaging path exists and earlier preview packaging evidence exists | Not rerun for this dependency-only change |
| Microsoft Store preparation | `scripts/release/pack-store.ps1 -LocalValidation` plus `Test-StorePayload.ps1` build and inspect unsigned MSIX candidates | Distinct unsigned Store package contract exists | No final product identity, credentials, WACK, install/startup, upload or public submission approval is claimed |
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
