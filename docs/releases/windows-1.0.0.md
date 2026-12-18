# Media Match 1.0.0

The repository identity is prepared for a stable 1.0.0 Windows package. This
document does not state that a package, release, publication, native acceptance,
designer sign-off, signing result, WACK result or Store readiness exists.

## Supported scope

The 1.0.0 target is the Windows 11 x64 WinUI 3 GUI plus the cross-platform CLI.
The macOS and Linux GUI heads remain preview, and their Home **Rename** action is
disabled. The Windows shell extension and Microsoft Store distribution are not
included in this package scope.

## Windows package and upgrade

The Windows package uses the stable Velopack channel `win-x64` and technical
package identity `MediaMatch.Desktop`. The installer name is
`MediaMatch.Desktop-win-x64-Setup.exe`.

The installer is unsigned, so Windows SmartScreen or Smart App Control can
warn. Do not install a certificate or bypass that warning.

In-app update checks are not implemented. Upgrade by running the new
`MediaMatch.Desktop-win-x64-Setup.exe`; no in-app update result is implied.
The preview-to-stable upgrade check is recorded on
[#138](https://github.com/swigerb/MediaMatch/issues/138) and is not guaranteed
by these notes. These notes make no settings-preserved or uninstall-first promise.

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
- [#195](https://github.com/swigerb/MediaMatch/issues/195) tracks the unreachable
  `ConflictDialog` in the affected preview scope.
- Same-file detection still compares normalized path spelling and does not
  resolve every 8.3, junction, symlink, drive-letter/UNC, or extended-path alias
  ([#190](https://github.com/swigerb/MediaMatch/issues/190)).
- Focus-recovery behavior still has the headless test and native follow-ups
  recorded in [#191](https://github.com/swigerb/MediaMatch/issues/191).
- The #29 output-root boundary requires an explicit common preset for movie and
  TV inputs: per-file patterns may be selected, but distinct output roots are
  refused; process such inputs separately or select a preset output folder.
- WinGet, Homebrew, NAS, Store, and shell-extension distribution are not
  promised by this package scope.

## Verification

The 1.0.0 stable identity is preparation, not acceptance evidence. Consult the
immutable supporting documents and verify the exact source and package before
release:

- Candidate S and Candidate T references are historical only; no result from
  them is represented as 1.0 acceptance.
- [Candidate U native retest runbook](validation/candidate-u-native-retest-runbook.md)
  is the repo-relative runbook path being added by PR #196.
- [Independent native Windows 11 acceptance gate (#138)](https://github.com/swigerb/MediaMatch/issues/138)
