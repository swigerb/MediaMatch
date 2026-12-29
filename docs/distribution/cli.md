# Self-contained CLI distribution

Starting with v1.1.1, each [GitHub release](https://github.com/swigerb/MediaMatch/releases)
attaches these self-contained archives, `install.sh` and `SHA256SUMS`. Since
v1.1.2 the `swigerb/tap` Homebrew tap carries the same archives; the WinGet
listing needs separate catalog approval (step 6). The 1.0 release
did not use this lane.

| Platform | Release archive (replace `VERSION` with the number, without `v`) | Command |
|---|---|---|
| Windows x64 | `MediaMatch-CLI-VERSION-win-x64.zip` | `mediamatch.exe` |
| Windows ARM64 | `MediaMatch-CLI-VERSION-win-arm64.zip` | `mediamatch.exe` |
| Linux x64 (glibc) | `MediaMatch-CLI-VERSION-linux-x64.tar.gz` | `mediamatch` |
| macOS Apple silicon | `MediaMatch-CLI-VERSION-osx-arm64.tar.gz` | `mediamatch` |

These builds bundle the .NET runtime and use ReadyToRun, not Native AOT.
They still need the OS dependencies for .NET 11, including ICU on Linux,
and writable space for native library extraction. Keep the license and notice
files. Only the published apphost changes name. For this transition release,
the six framework-dependent CI archives still use `MediaMatch.CLI[.exe]`
and require .NET 11 and the entire folder. `MediaMatch.CLI.dll` keeps its
assembly name. The new archives do not install a second command under the old
name. For Linux ARM64 and Intel Macs, use the framework-dependent build.

## Verify and install a published version

Download the archive and `SHA256SUMS` from **the same release**. Compare its
SHA-256 with the exact filename in `SHA256SUMS` before extracting. For example,
on Windows use `Get-FileHash -Algorithm SHA256 -LiteralPath <archive>`.
Extract the ZIP into a new directory and run `.\mediamatch.exe --version`.
Add that directory to your user PATH if you want to use `mediamatch` elsewhere.
Checksums detect changes to the downloaded bytes; a checksum file from the same
source does not independently authenticate a release. From v1.3.0, prove the
origin of any release file with its signed build record:
`gh attestation verify <file> --repo swigerb/MediaMatch`.

On Linux x64 and Apple silicon, download `install.sh` and `SHA256SUMS` from
the release, inspect the script and verify it first. Replace the example tag
with an available stable tag:

```sh
grep '  install\.sh$' SHA256SUMS | shasum -a 256 -c - &&
  sh install.sh v1.1.1
"$HOME/.local/bin/mediamatch" --version
```

The installer uses HTTPS, requires a single matching SHA-256 entry, and
checks the archive before unpacking it or replacing a command. It installs
`$HOME/.local/bin/mediamatch` and the notices under
`$HOME/.local/share/mediamatch/<tag>`. Set `MEDIAMATCH_PREFIX=/usr/local`
only if you already have write access there. Add the prefix's `bin` directory
to PATH yourself. To upgrade, rerun a verified installer with a new tag.
To uninstall, remove the command and the corresponding versioned notices;
your settings and logs remain separate.

Homebrew users can install from the `swigerb/tap` tap. Homebrew 6 asks you
to [trust](https://docs.brew.sh/Tap-Trust) the formula first:

```sh
brew tap swigerb/tap
brew trust --formula swigerb/tap/mediamatch
brew install swigerb/tap/mediamatch
```

After WinGet catalog approval, Windows users can run
`winget install --id swigerb.MediaMatch --exact` (portable `mediamatch` alias).
Upgrade through the same package manager. Don't mix the installer with a
package-manager installation on the same PATH.

## Build and release gates

1. `.github/workflows/cross-platform.yml` keeps the framework-dependent QA
   matrix and separately calls the read-only `cli-packages.yml`. The latter
   builds on four native runners and checks the apphost, notice inventory and
   hashes after extraction. It runs `--version`, `--help` and a JSON scan with
   isolated settings, logs and bundle extraction, empty runtime search paths
   and no `dotnet` on PATH. Every archive must also return a successful
   `info -o json` envelope with the expected version, commit, native RID,
   self-contained runtime and absolute settings, logs, journal and audit paths.
   Each native job sets `MEDIAMATCH_E2E_EXECUTABLE` to the extracted command
   and runs the offline CLI process suite against that exact archive before
   upload. The test harness uses the SDK, not the packaged application.
   Linux also runs in a runtime-dependencies-only
   container. Hosted Windows and macOS images have preinstalled runtimes; the
   release verification in step 5 removes them before it runs the published
   archives.
   The Windows and Linux packages are also checked on their own, so a missing
   macOS runner doesn't delay them. `assemble` still needs the macOS package,
   and the release can't publish without it.
2. Copy the per-RID byte size and median of 11 warm `--help` launches from
   the job summaries to the release PR. Windows x64 fails if its median
   exceeds 120% of the interleaved framework-dependent baseline. See the
   [local measurements and AOT decision](cli-aot.md).
3. Inspect `cli-distribution`: `assets/` contains four archives, `install.sh`
   and `SHA256SUMS`; the other directories contain WinGet manifests and the
   updated Homebrew formula. The formula selects the native archive and its
   pinned hash for macOS ARM64 or Linux x64. Homebrew derives the version
   from the release URL. For a stable release, **Windows Release Candidate**
   (`release-windows.yml`) calls the same workflow first, then puts `assets/`
   in the draft with the Windows files and signs a build record for each file.
   CI validates WinGet and runs `brew audit --strict`
   in a fresh local tap on the disposable macOS runner. Homebrew 6 requires
   [explicit trust](https://docs.brew.sh/Tap-Trust) for that staged formula
   only, not for the whole tap. Both Unix tests route the installer's HTTP
   requests to the built assets, execute the installed command, and prove a
   corrupt download cannot replace an existing command.
4. The SDK's macOS ad hoc signature is not a Developer ID signature. For
   trusted distribution, sign the final apphost **before** archiving with a
   Developer ID Application identity, hardened runtime, timestamp and reviewed
   .NET JIT entitlements. Notarize a ZIP containing the signed binary using
   `xcrun notarytool submit ... --wait`. Check `codesign --verify --strict`
   and `spctl --assess --type execute` on a clean Mac. Don't bypass Gatekeeper.
   Signing credentials and notarization aren't configured here. Homebrew and
   `install.sh` downloads don't get the quarantine attribute, so Gatekeeper
   doesn't block the ad hoc signed command they install; a browser download
   of the archive does. Rebuild the
   archives, checksums and manifests together after any byte change.
5. Only after approval and publication of a matching stable tag, dispatch
   **Winget Publish** (`winget-publish.yml`) explicitly with `release_tag`.
   It rechecks the commit and published state, verifies the build record of
   every published file, and fails unless the tag regenerates `install.sh` and
   `SHA256SUMS`. It builds nothing and never changes the release. It works for
   v1.3.0 and later, because older releases have no build records. The Store
   and desktop updater lanes are independent.
   It then commits the generated formula to `swigerb/homebrew-tap` with the
   `HOMEBREW_TAP_DEPLOY_KEY` secret, a write deploy key for that repository
   only. The update refuses to downgrade the tap or replace a different formula
   for the same version, and it leaves an identical formula unchanged.
   Next the run calls **CLI release verification** (`cli-release-verify.yml`),
   which you can also dispatch alone for an existing release. It checks the
   published `SHA256SUMS` and fails unless the tag regenerates it, the WinGet
   manifests and the Homebrew formula from the published bytes. On Windows
   x64, Windows ARM64, Linux x64 and macOS ARM64 runners with every .NET
   installation removed, it runs the published archive (`--version`,
   `info -o json`, a live `upgrade --check` and a live
   `index update --accept-terms`). It then installs through WinGet from the
   local manifest, `install.sh` and Homebrew, requires the matching
   `installMethod`, and uninstalls the WinGet and Homebrew packages.
   On macOS it installs from the published `swigerb/tap` and fails if the
   tap's formula differs from the one regenerated from the published bytes.
6. WinGet catalog publication is a separate, reviewed step. Submit the
   verified `winget-manifests` version directory from that run to
   `microsoft/winget-pkgs`.
