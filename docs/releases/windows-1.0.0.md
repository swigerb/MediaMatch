# Media Match 1.0.0 for Windows

Media Match 1.0.0 provides native Windows 11 desktop installers for x64 and
ARM64. Both installers are unsigned.

## Supported scope

This release covers the Windows 11 x64 and native ARM64 WinUI 3 GUI plus the
cross-platform CLI. The macOS and Linux GUI heads remain preview, and their Home
**Rename** action is disabled. The Windows shell extension and Microsoft Store
distribution are not included in this package scope.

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

Use the installer matching the device architecture. To switch architectures,
uninstall the existing Media Match desktop package before installing the other
architecture. Updates are manual: download and run the new installer. Media
Match does not check for updates in the app.

Windows SmartScreen may show **Windows protected your PC** because the installer
is unsigned. Check the installer's SHA-256 against the `SHA256SUMS` file
published with this release. If the hashes match and you trust the installer,
choose **More info > Run anyway**. If Smart App Control is on, Windows blocks
unsigned apps; Media Match does not ask you to turn it off.

This release also includes same-file identity detection (#190), focus recovery
after cancelling Match or failing to revert History (#191), and the inline Home
conflict row as the only conflict interface (#195).

## Known limitations

- OMDb lookup requires an API key from the user.
- [Issue #20](https://github.com/swigerb/MediaMatch/issues/20) remains deferred:
  real-volume hardlink, ReFS/clone, and native drive-detection acceptance are
  future work.
- [Issue #38](https://github.com/swigerb/MediaMatch/issues/38) remains deferred:
  Microsoft Store publication and identity are future work.
- Conflicts are resolved through the inline conflict row on Home. The row requires
  a usable filename/folder resolution or Skip; unresolved conflicts block Apply.
  There is no separate File Conflict dialog.
- Same-file detection includes Windows volume/file identity and Unix device/inode
  identity where supported, with normalized path comparison as fallback
  ([#190](https://github.com/swigerb/MediaMatch/issues/190)).
- After you cancel Match or a History revert fails, keyboard focus returns to a
  usable review, History, Revert or search control instead of the title-bar
  navigation controls
  ([#191](https://github.com/swigerb/MediaMatch/issues/191)).
- The #29 output-root boundary affects mixed movie/TV inputs only when their
  resolved output roots differ. In-place inputs and inputs with the same
  resolved root are valid. When movie and TV output locations differ, use the
  CLI's `--output <path>` option or choose a GUI preset with one common output
  folder.
- This release does not promise WinGet, Homebrew, NAS, Store or shell-extension
  distribution.

## Test evidence

- [Independent native Windows 11 acceptance gate (#138)](https://github.com/swigerb/MediaMatch/issues/138)
- [Native Windows ARM64 installer evidence and Snapdragon checklist](https://github.com/swigerb/MediaMatch/issues/210)
- [ARM64 native installer packaging](https://github.com/swigerb/MediaMatch/pull/212)
- [Candidate U native retest runbook](https://github.com/swigerb/MediaMatch/blob/v1.0.0/docs/validation/candidate-u-native-retest-runbook.md)
- [Candidate V native retest delta](https://github.com/swigerb/MediaMatch/blob/v1.0.0/docs/validation/candidate-v-native-retest-delta.md)
