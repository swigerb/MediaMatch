# Media Match 1.0.0 for Windows

Media Match 1.0.0 (Windows package version `1.0.0.0`) provides native Windows 11
desktop installers and portable ZIPs for x64 and ARM64. The installers and ZIPs
are unsigned. This release also carries the Microsoft Store upload package and
listing folder that the owner submits through Partner Center; the Store build is
not available to customers until Microsoft certifies and publishes it.

## Supported scope

This release covers the Windows 11 x64 and native ARM64 WinUI 3 GUI plus the
cross-platform CLI. The macOS and Linux GUI heads remain preview, and their Home
**Rename** action is disabled. The Windows shell extension is not included in this
package scope.

The CLI is not included in Setup. At the release tag, build it from source with
SDK `11.0.101` by using the framework-dependent commands in
[Standalone publish](https://github.com/swigerb/MediaMatch/blob/v1.0.0/docs/cli-command-parity.md#standalone-publish) or the
README [Distribution](https://github.com/swigerb/MediaMatch/blob/v1.0.0/README.md#distribution) section. It requires the
.NET 11 runtime and the whole published folder. Run `MediaMatch.CLI.exe` on
Windows or `./MediaMatch.CLI` on Unix. The `win-arm64` and `linux-arm64` CLI
targets are build-only; this release does not provide prebuilt archives for
them.

## Install and upgrade

This release provides two native Windows installers under the same technical
package identity, `MediaMatch.Desktop`:

- `MediaMatch.Desktop-win-x64-Setup.exe` uses the stable `win-x64` channel.
- `MediaMatch.Desktop-win-arm64-Setup.exe` uses the stable `win-arm64` channel.

Each architecture also has a portable ZIP,
`MediaMatch.Desktop-win-x64-Portable.zip` and
`MediaMatch.Desktop-win-arm64-Portable.zip`. A portable ZIP needs no installer:
extract it to a folder you can write to and run `Media Match.exe`. The app is
self-contained. Settings and history still live under `%LOCALAPPDATA%\MediaMatch\`;
set `MEDIAMATCH_SETTINGS_DIR` and `MEDIAMATCH_LOG_DIR` to keep them elsewhere.
Delete the folder to remove the app. Portable builds are unsigned and are checked
against the same checksum files as the installers.

Use the installer or ZIP matching the device architecture. To switch
architectures, uninstall the existing Media Match desktop package before
installing the other architecture. Updates are manual: download and run the new
installer, or extract the new ZIP over a fresh folder. Media Match does not check
for updates in the app.

Windows SmartScreen may show **Windows protected your PC** because the installer
is unsigned. Check the installer's SHA-256 against the checksum file published
with this release: `SHA256SUMS.txt` for the x64 files or
`SHA256SUMS.win-arm64.txt` for the ARM64 files. In PowerShell, run
`Get-FileHash .\<file name>` and compare the hash with the line for that
file (letter case does not matter). If the hashes match and you trust the
file, choose **More info > Run anyway**. If Smart App Control is on, Windows
blocks unsigned apps; Media Match does not ask you to turn it off.

## Microsoft Store

The Store package (`MediaMatch-1.0.0.0.msixupload`), the Partner Center listing
folder (`MediaMatch-1.0.0-store-listing.zip`) and their checksums are attached to
this release by the Store upload workflow for the owner's convenience. They are
for the owner's Partner Center submission, not for installation. After Microsoft
certifies and publishes the listing, the Store build is updated by the Store. The
Store and direct builds do not update each other, and switching between them has
not been tested. See
[Submit Media Match to the Microsoft Store](https://github.com/swigerb/MediaMatch/blob/v1.0.0/docs/distribution/store-submission.md).

## Also included

This release also includes same-file identity detection (#190), focus recovery
after cancelling Match or failing to revert History (#191), and the inline Home
conflict row as the only conflict interface (#195).

## Known limitations

- OMDb lookup requires an API key from the user.
- [Issue #20](https://github.com/swigerb/MediaMatch/issues/20) remains deferred:
  real-volume hardlink, ReFS/clone, and native drive-detection acceptance are
  future work.
- [Issue #38](https://github.com/swigerb/MediaMatch/issues/38) stays open until
  the Microsoft Store listing is certified and live.
- Conflicts are resolved through the inline conflict row on Home. The row requires
  a usable filename/folder resolution or Skip; unresolved conflicts block Apply.
  There is no separate File Conflict dialog.
- Same-file detection includes Windows volume/file identity and Unix device/inode
  identity where supported, with normalized path comparison as fallback
  ([#190](https://github.com/swigerb/MediaMatch/issues/190)).
- The #29 output-root boundary affects mixed movie/TV inputs only when their
  resolved output roots differ. In-place inputs and inputs with the same
  resolved root are valid. When movie and TV output locations differ, use the
  CLI's `--output <path>` option or choose a GUI preset with one common output
  folder.
- This release does not promise WinGet, Homebrew, NAS or shell-extension
  distribution.

## Test evidence

The owner waived the independent native Windows 11 acceptance sign-off for 1.0
on 22 December 2026 and recorded the decision in
[MAINTAINER-DECISIONS.md](https://github.com/swigerb/MediaMatch/blob/v1.0.0/docs/validation/MAINTAINER-DECISIONS.md).
The sign-off was waived, not passed. Every other hosted check (build, all test
suites and the cross-platform builds) passed on the release commit, and the
release workflow built and round-trip verified the Windows packages from that
exact commit.

A Windows App Certification Kit 10.0.26100.7705 diagnostic of the
reserved-identity Store packages on a hosted Windows 11 client found no failed
required test in either the x64 or the ARM64 package (21 of 24 tests passed).
The two optional findings are duplicate type GUIDs in the Windows App SDK
metadata files and references to process-launch APIs, which the app uses to
open folders and links. The one warning concerns DPI awareness that the app
manifest does declare (`PerMonitorV2`). Partner Center runs its own
certification on submission.

- [Owner decisions and the 1.0 waiver](https://github.com/swigerb/MediaMatch/blob/v1.0.0/docs/validation/MAINTAINER-DECISIONS.md)
- [Independent native Windows 11 acceptance gate (#138)](https://github.com/swigerb/MediaMatch/issues/138)
- [Native Windows ARM64 installer evidence and Snapdragon checklist](https://github.com/swigerb/MediaMatch/issues/210)
- [ARM64 native installer packaging](https://github.com/swigerb/MediaMatch/pull/212)
- [Candidate U native retest runbook](https://github.com/swigerb/MediaMatch/blob/v1.0.0/docs/validation/candidate-u-native-retest-runbook.md)
- [Candidate V native retest delta](https://github.com/swigerb/MediaMatch/blob/v1.0.0/docs/validation/candidate-v-native-retest-delta.md)
