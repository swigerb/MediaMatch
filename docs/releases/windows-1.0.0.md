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

The Windows package uses the Velopack `win-x64` channel and technical package
identity `MediaMatch.Desktop`. The stable installer name is
`MediaMatch.Desktop-win-x64-Setup.exe`; the release notes, full package, and
portable archive must be verified together before any maintainer-approved use.

The installer is unsigned, so Windows SmartScreen or Smart App Control can
warn. Do not install a certificate or bypass that warning.

In-app update checks are not supported. To upgrade from Candidate T or another
preview, run the new Setup.exe. The preview-to-stable upgrade path still
requires a native Windows 11 maintainer check; source identity alone does not
prove that channel transition.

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
- Same-file detection still compares normalized path spelling and does not
  resolve every 8.3, junction, symlink, drive-letter/UNC, or extended-path alias
  ([#190](https://github.com/swigerb/MediaMatch/issues/190)).
- Focus-recovery behavior still has the headless test and native follow-ups
  recorded in [#191](https://github.com/swigerb/MediaMatch/issues/191).
- ReFS copy-on-write, the Windows shell extension, Store identity/certification,
  WACK, WinGet/NAS distribution, and human macOS/Linux GUI acceptance remain
  outside this held package claim.

## Verification

The 1.0.0 stable identity is preparation, not acceptance evidence. Consult the
immutable supporting documents and verify the exact source and package before
release:

- [Candidate S native-validation report](https://github.com/swigerb/MediaMatch/blob/5b12e05286192835488e67d4a74e1ab32c78f3db/docs/validation/2026-12-17-candidate-s/README.md)
- [Candidate T native retest runbook](https://github.com/swigerb/MediaMatch/blob/e166e7fb4c88bc61198df651bff968f96964a323/docs/validation/candidate-t-native-retest-runbook.md)
- [Independent native Windows 11 acceptance gate (#138)](https://github.com/swigerb/MediaMatch/issues/138)
- [Candidate T release notes](windows-0.3.0-preview.10.md)
- [Microsoft Store preparation status](../distribution/store-readiness.md)
