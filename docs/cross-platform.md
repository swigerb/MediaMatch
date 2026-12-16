# Cross-Platform Strategy

## Status

The Uno heads remain **experimental**. Cross-platform compilation, dependency
auditing, dependency injection, and automated startup/preview checks are CI gates.
They do not establish release readiness.

Native file- and folder-picker round trips and rename preview are automated with
Debug-only test hooks. A successful metadata-provider match from a real platform
selection still needs to pass. These heads remain experimental until the
supporting behavior and release evidence are independently reviewed.

## Supported Uno stack

All Uno heads use the Uno 7 single-project SDK:

| Project | Target | Host |
|---|---|---|
| `MediaMatch.App.Linux` | `net11.0-desktop` | Skia X11/Linux Framebuffer |
| `MediaMatch.App.macOS` | `net11.0-desktop` | Skia macOS/AppKit |
| `MediaMatch.App.Web` | `net11.0-browserwasm` | Skia browser WebAssembly |

`global.json` pins:

- .NET SDK `11.0.101`
- `Uno.Sdk` `7.0.22`, which resolves the supported Uno runtime packages to `7.0.65`

Uno 7 removed Mac Catalyst, so macOS uses `net11.0-desktop`; the macOS CI job does
not install an unconstrained `maccatalyst` workload. Browser CI pins the
`wasm-tools` workload set to `11.0.101`.

## Dependency auditing

`.github/workflows/cross-platform.yml` restores and audits every project under
`src` and `tests`, including the heads excluded from `MediaMatch.slnx`. The audit
includes direct and transitive packages and fails if NuGet reports a vulnerable
package.

The Linux Uno 7 graph resolves `Tmds.DBus.Protocol` and
`Tmds.DBus.Generator` to `0.92.0`, outside the affected ranges documented by
GHSA-xrw6-gwf8-vvr9. There is no `NU1903` suppression.

## Platform composition

Linux and macOS register shared infrastructure first and Unix infrastructure
second. This ordering makes `AesFileEncryption`, `UnixHardLinkHandler`,
`UnixNetworkPathDetector`, and `CopyFallbackCloneService` the selected
implementations instead of allowing Windows registrations to shadow them.

The browser head intentionally omits Unix infrastructure and uses
`BrowserSettingsEncryption`. Browser settings and uploads are sandboxed and must
not be described as equivalent to native file-system access.

## Automated checks

The cross-platform workflow runs:

- all-project direct/transitive vulnerability audit;
- shared Core, Application, and Infrastructure builds and tests;
- Linux and macOS Uno 7 builds;
- Linux and macOS Release startup/DI/temporary-file preview smoke tests;
- Linux and macOS native file/folder picker-to-preview smoke tests using
  Debug-only app hooks;
- six-RID CLI publish and artifact jobs, with native smoke on win-x64,
  linux-x64, osx-x64, and osx-arm64;
- a browser WebAssembly build with the pinned workload;
- a Chrome-driven browser picker-to-preview smoke test.

The native smoke launches the real Debug head, waits for Uno to open the platform
picker, selects a temporary local file and folder through the operating-system
UI, and calls the production rename-preview service with the returned file path.
Linux drives the GTK XDG desktop-portal implementation under Xvfb, verifies
that the FileChooser portal is exported on the private D-Bus session, and
requires each driven dialog's owning executable to be
`xdg-desktop-portal-gtk`. macOS
drives AppKit's native open panel through accessibility UI events. The smoke
hook is compiled only in Debug builds, so it is absent from Release artifacts.
It does not activate picker controls through the rendered Home toolbar or
verify a successful remote metadata match.

The separate Release startup smoke still launches the shipped Release build
and resolves the production DI/preview graph. Native picker hooks are Debug-only;
the existing explicitly enabled Release startup hook is retained.

The browser smoke runs against the published static payload. It forces Uno's
upload fallback, selects a real temporary `.mkv`, clicks the rendered Upload and
Preview controls through mapped automation IDs, and verifies the accessible
preview result. The gate accepts only the expected
`No match found from any provider` result for its synthetic sample; a
`Preview failed:` result exits nonzero. It proves picker-to-pipeline
integration, but not a successful remote metadata match.

## macOS toolchain

The macOS gate uses the `macos-26` runner and explicitly selects Xcode `26.6`.
The job fails if that exact Xcode application is unavailable or reports a
different version. Mac Catalyst is intentionally absent because Uno 7's desktop
target provides macOS support through Skia and AppKit. The runner/Xcode
combination comes from the [GitHub macOS 26 image manifest](https://github.com/actions/runner-images/blob/main/images/macos/macos-26-Readme.md),
which lists Xcode 26.6 at `/Applications/Xcode_26.6.app`.

## Remaining release validation

The integrated-source results below satisfy the recorded CI startup/picker
checks. Before declaring the Uno heads release-ready:

1. Repeat the committed cross-platform workflow when the source changes.
2. Capture successful metadata-provider matches from native selections.
3. Complete native accessibility and platform packaging acceptance.
4. Keep rename apply disabled in the Uno heads until the clone/undo safety gates
   are independently accepted.

## Integrated source status

Source `df30d37769e1952b03a1a58adb2d22803885e960` retains macOS arm64 native
smoke enabled and all 13 [Cross-Platform Build jobs](https://github.com/swigerb/MediaMatch/actions/runs/49173415141)
succeeded. Hosted logs verify
reviewed-NFO plan/dry-run/byte-preserving move on native win-x64, linux-x64,
and osx-arm64; native Linux/macOS file and folder picker-to-preview; and browser
picker automation.

Six-RID cross-publishing is build/package evidence, not native runtime proof.
Windows ARM64 and Linux ARM64 remain cross-publish-only. The osx-x64 CLI leg
runs natively on `macos-26-intel`, while osx-arm64 retains its existing native
runner and smoke. Native NFO and picker evidence applies only to its tested
runners and workflows, not to full GUI rename or accessibility acceptance.

Historical run `49170234252` at `dbb837b` is fully successful evidence for
native Linux GTK and macOS AppKit file and folder picker-to-preview, browser
picker automation, all six CLI RID artifacts, and native osx-arm64 help,
scan and config smoke. Native Windows 11 keyboard, Narrator and High Contrast
acceptance and macOS shortcut acceptance remain blocked/unverified. Keep Uno
rename apply gated until the independent native and safety gates are accepted.
