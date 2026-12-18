# Media Match 1.0.0

The repository identity is prepared for the stable 1.0.0 Windows release candidate
Candidate V. This document does not state that a package, release, publication,
native acceptance, designer sign-off, signing result, WACK result or Store
readiness exists.

## Supported scope

Candidate V covers the Windows 11 x64 and native ARM64 WinUI 3 GUI plus the
cross-platform CLI. The macOS and Linux GUI heads remain preview, and their Home
**Rename** action is disabled. The Windows shell extension and Microsoft Store
distribution are not included in this package scope.

The CLI is not included in Setup. At the release tag, build it from source with
SDK `11.0.101` by using the framework-dependent commands in
[Standalone publish](https://github.com/swigerb/MediaMatch/blob/v1.0.0/docs/cli-command-parity.md#standalone-publish) or the
README [Distribution](https://github.com/swigerb/MediaMatch/blob/v1.0.0/README.md#distribution) section. It requires the
.NET 11 runtime and the whole published folder. Run `MediaMatch.CLI.exe` on
Windows or `./MediaMatch.CLI` on Unix. `win-arm64` and `linux-arm64` are
build-only; no prebuilt CLI archives are promised.

## Windows packages and upgrade

Candidate V provides two native Windows installers under the same technical
package identity, `MediaMatch.Desktop`:

- `MediaMatch.Desktop-win-x64-Setup.exe` uses the stable `win-x64` channel.
- `MediaMatch.Desktop-win-arm64-Setup.exe` uses the stable `win-arm64` channel.

Use the installer matching the device architecture. Both packages are unsigned
(D-Q7), and manual upgrade is required (D-Q4); in-app update checks are not
implemented.

The installer is unsigned, so Windows SmartScreen or Smart App Control can
warn. Do not install a certificate or bypass that warning. To switch
architectures, uninstall the existing MediaMatch desktop package before installing
the other architecture. Cross-architecture replacement is not claimed here.

Candidate V also carries fixes for same-file identity (#190), focus recovery
after cancellation/revert (#191), and removal of the unreachable conflict dialog
in favor of the inline Home conflict row (#195). The native retest run in
`docs/validation/candidate-v-native-retest-delta.md` determines whether those
fixes receive architecture-specific acceptance.

## Known limitations and evidence boundaries

- Candidate S separated first-run onboarding from Home navigation (F-04), so
  clean-install acceptance must verify the two states independently.
- Diagnostics retain the informational product version with optional
  `+<commit>` metadata (F-05). A package must be checked against that stable
  contract, not a numeric file-version-only expectation.
- Console timings from Candidate S include driver launch and sampling overhead
  (F-06); they do not establish application latency acceptance.
- A real OMDb key was not available for Candidate S, so configured Episodes and
  candidate behavior remain unverified (F-10).
- [Issue #20](https://github.com/swigerb/MediaMatch/issues/20) remains deferred:
  real-volume hardlink, ReFS/clone, and native drive-detection acceptance are
  post-1.0 work.
- [Issue #38](https://github.com/swigerb/MediaMatch/issues/38) remains deferred:
  Microsoft Store publication, Partner Center identity, and WACK are post-1.0 work.
- Conflicts are resolved through the inline conflict row on Home. The row requires
  a usable filename/folder resolution or Skip; unresolved conflicts block Apply.
  There is no separate File Conflict dialog
  ([#195](https://github.com/swigerb/MediaMatch/issues/195)).
- Same-file detection includes Windows volume/file identity and Unix device/inode
  identity where supported, with normalized path comparison as fallback
  ([#190](https://github.com/swigerb/MediaMatch/issues/190)).
- Focus recovery after Match cancellation and History revert has source and
  headless coverage, including a failed-revert path
  ([#191](https://github.com/swigerb/MediaMatch/issues/191)).
- The #29 output-root boundary affects mixed movie/TV inputs only when their
  resolved output roots differ. In-place inputs and inputs with the same
  resolved root are valid. The CLI remedy is `--output <path>`; a GUI preset can
  supply a common output folder. GUI behavior is from `HomeViewModel.cs`;
  `ProductionEntrypointTests` covers the CLI behavior.
- WinGet, Homebrew, NAS, Store, and shell-extension distribution are not
  promised by this package scope.

## Verification

The 1.0.0 stable identity is preparation, not acceptance evidence. Consult the
immutable supporting documents and verify the exact source and package before
release:

- Candidate S and Candidate T references are historical only; no result from
  them is represented as 1.0 acceptance.
- [Candidate U native retest runbook](https://github.com/swigerb/MediaMatch/blob/v1.0.0/docs/validation/candidate-u-native-retest-runbook.md)
  ([#196](https://github.com/swigerb/MediaMatch/pull/196)).
- [Candidate V native retest delta](https://github.com/swigerb/MediaMatch/blob/v1.0.0/docs/validation/candidate-v-native-retest-delta.md)
  for the x64 PC and Snapdragon ARM64 Surface Laptop sign-off pair.
- [Native Windows ARM64 installer evidence and Snapdragon checklist (#210)](https://github.com/swigerb/MediaMatch/pull/210).
- [Independent native Windows 11 acceptance gate (#138)](https://github.com/swigerb/MediaMatch/issues/138)
