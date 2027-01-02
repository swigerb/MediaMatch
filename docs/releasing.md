# How to cut a release

A Media Match release ships one commit to two places:

- **GitHub Releases:** the unsigned Velopack installer, portable ZIPs and updates for x64 and ARM64, plus the CLI. WinGet and Homebrew follow from it.
- **Microsoft Store:** the `.msixupload` package and the store listing in five languages.

Work lands on `dev`. A release is a pull request from `dev` into `main`, and the release workflows build only from `main`. Nothing uploads to Partner Center or publishes a GitHub release by itself: you do those two steps by hand at the end.

**Every Store submission needs a green WACK.** The Windows App Certification Kit runs on both architectures of the exact upload as part of the Store build (step 5). Submit only an upload whose WACK jobs passed.

This page is the checklist. The details behind each step are in:

- [Windows release packaging](../scripts/release/README.md): what the Windows workflow checks and builds.
- [Submit Media Match to the Microsoft Store](distribution/store-submission.md): every Partner Center page.
- [Microsoft Store listing](distribution/store-listing.md): why the listing says what it says.
- [Facts behind the process](#facts-behind-the-process), at the end of this page: why the workflows work the way they do.

The commands use PowerShell and the [GitHub CLI](https://cli.github.com). `<v>` is the new version, such as `1.4.0`.

## 1. Finish `dev`

1. Merge every pull request that should ship into `dev` and wait for its checks.
2. Choose the version. Use a minor version (`1.4.0`) for new features and a patch version (`1.3.1`) for fixes only. A stable release has no label such as `-preview`.

## 2. Prepare the release on `dev`

Make one branch from `dev`, with one commit named `Prepare Media Match <v>`. It changes these files:

| File | Change |
| --- | --- |
| `Directory.Build.props` | `Version` `<v>`, `AssemblyVersion` and `FileVersion` `<v>.0` |
| `src/MediaMatch.App/Package.appxmanifest` | `Identity Version="<v>.0"` |
| `src/MediaMatch.App/app.manifest` | `assemblyIdentity version="<v>.0"` |
| `docs/releases/windows-<v>.md` | New. The GitHub release text. The workflow stops if it is missing. Copy the last one for its download and verification sections. |
| `CHANGELOG.md` | A `## [<v>](docs/releases/windows-<v>.md)` section at the top |
| `README.md` | The "What's new" link |
| `site/privacy.html` | The effective date, at the `RELEASE DATE` comment. Use the day you merge into `main`, because that merge publishes the page. |
| `store-submission/listing-imports/<v>/MediaMatch-<v>-store-listing/` | New. The Store listing folder (see below). |
| `docs/distribution/store-listing.md` | The listing folder path and the "What's new" row |
| `docs/distribution/store-submission.md`, `scripts/release/README.md` | The version in the example commands |

`VelopackBrandingTests` fail if the three version numbers disagree.

### The Store listing folder

Partner Center imports the whole listing from one folder: a CSV and the PNG screenshots it names.

1. Copy the previous version's folder to `store-submission/listing-imports/<v>/MediaMatch-<v>-store-listing/`.
2. Rename the CSV to `MediaMatch-<v>-listing-import.csv`. Keep it UTF-8 with a byte order mark and CRLF line endings. Edit it with a CSV library or Excel, not by hand, because the cells contain line breaks and quotes.
3. In every `DesktopScreenshot` cell, change the folder name at the start of the path to `MediaMatch-<v>-store-listing/`.
4. Replace the `ReleaseNotes` row in all five languages (en-us, de-de, es-es, fr-fr and ja-jp). Write one short line per change, and leave out what only the GitHub version has, such as **Update now**. Partner Center shows it as "What's new in this version" and allows 1,500 characters.
5. If a screen in a screenshot changed, retake it at 1920 × 1080 with fictional media. If you can't retake it now, say in `store-listing.md` which ones are out of date and keep a GitHub issue open for the retake (for 1.4.0, [#402](https://github.com/swigerb/MediaMatch/issues/402)). A listing-only update in Partner Center can replace screenshots later without a new package.
6. Check the folder:

   ```powershell
   .\scripts\release\Test-StoreListingFolder.ps1 -Folder store-submission\listing-imports\<v>\MediaMatch-<v>-store-listing
   ```

### Build, test and merge

```powershell
$env:MEDIAMATCH_SETTINGS_DIR = "$env:TEMP\MediaMatch-tests\settings"
$env:MEDIAMATCH_LOG_DIR = "$env:TEMP\MediaMatch-tests\logs"
dotnet build src\MediaMatch.App\MediaMatch.App.csproj -p:Platform=x64
dotnet test
```

Open the pull request into `dev` and merge it when its checks pass.

## 3. Ship `dev` to `main`

```powershell
gh pr create --repo swigerb/MediaMatch --base main --head dev --title "Ship Media Match <v>" --body "Ships Media Match <v>. See docs/releases/windows-<v>.md."
```

Wait for **Overall Gate Evaluation**, which `main` requires, and the other checks. Then merge with a merge commit, never a squash, so `dev` and `main` keep a shared history:

```powershell
gh pr merge <number> --repo swigerb/MediaMatch --merge
```

The merge publishes `site/privacy.html` to `https://swigerb.github.io/MediaMatch/privacy.html`. Open the page and check the date.

## 4. Build the release

Start both workflows from `main`. They build the same commit.

```powershell
gh workflow run release-windows.yml --repo swigerb/MediaMatch --ref main -f create_draft=true -f prerelease=false
gh workflow run store-package.yml --repo swigerb/MediaMatch --ref main -f store_version=<v>.0
gh run list --repo swigerb/MediaMatch --branch main --event workflow_dispatch --limit 4
```

- **Windows Release Candidate** (`release-windows.yml`) takes 15 to 40 minutes. It builds the CLI on Linux and macOS, builds and verifies both Windows channels, and creates a **private draft** release `v<v>` with the text from `docs/releases/windows-<v>.md`.
- **Store upload package** (`store-package.yml`) takes about 20 minutes. It builds the Store files (about 5 minutes), puts them in the workflow artifact `store-assets-<run ID>`, and then runs the two WACK jobs at the same time (about 12 minutes).

Watch a run with `gh run watch <run-id> --repo swigerb/MediaMatch`. macOS jobs are sometimes cancelled or time out for lack of runners. Rerun only the failed jobs with `gh run rerun <run-id> --repo swigerb/MediaMatch --failed`.

## 5. Check the WACK results

The Microsoft Store requires the Windows App Certification Kit (WACK) to pass on the package you upload, so it must pass on every Store release. You don't install or run it yourself. **Store upload package** runs it on both architectures of its own upload, in the jobs **WACK / WACK x64** and **WACK / WACK arm64** ([`store-wack.yml`](../.github/workflows/store-wack.yml)).

```powershell
gh run view <Store upload package run ID> --repo swigerb/MediaMatch
```

- **Both WACK jobs passed:** WACK found only the known results below. Go on to step 6.
- **A WACK job failed in the step "Compare the report with the known WACK results":** WACK found something new. The job summary lists it as **New:** with WACK's own messages. Don't submit this upload. Fix the cause on `dev` and release again. Only if Microsoft documents the result as acceptable, add it to [`store-wack-baseline.json`](../scripts/release/store-wack-baseline.json) with the reason, in a pull request.
- **A WACK job failed in an earlier step** (download, install, or WACK wrote no report): that's the runner, not the app. Rerun it with `gh run rerun <run ID> --repo swigerb/MediaMatch --failed`.

Each WACK job keeps its evidence for 30 days in the artifact `wack-<arch>-<run ID>`: the full XML report, the summary as JSON and Markdown, and the install logs. Download them with `gh run download <run ID> --repo swigerb/MediaMatch --pattern 'wack-*'`.

To test an upload that a run built earlier, for example one from before WACK was part of the build, start WACK on its own:

```powershell
gh workflow run store-wack.yml --repo swigerb/MediaMatch --ref main -f store_run_id=<Store upload package run ID>
```

### Known WACK results

WACK has given the same result since 1.0.1.0: December's 1.0.1.0 runs and the 1.4.0 upload. The Store certified 1.0.0.0 with the same two findings, plus an optional test 58 failure that 1.0.1.0 fixed, and has certified every version since. WACK's overall result is **WARNING**, because of two tests; all the others pass. A newer kit (10.0.28000) gives the same result.

| Test | Result | Why it doesn't stop a submission |
| --- | --- | --- |
| 88 Blocked executables | FAIL, optional | It lists references to process-launch APIs in the app, the .NET runtime and the Windows App SDK, and the word `bash` in the shell completion code. Media Match opens folders and links through the shell and runs the helper tools you configure; it starts no blocked program. Optional tests don't fail certification. |
| 92 DPI awareness | WARNING | WACK can't read the .NET app host and then reports "not DPI aware". `app.manifest` declares PerMonitorV2, and the app runs per-monitor aware. |

[`store-wack-baseline.json`](../scripts/release/store-wack-baseline.json) holds this list; the WACK jobs fail on anything else.

## 6. Make the Store folder

Download the Store artifact of the run whose WACK jobs passed, check it and put the two things Partner Center needs in one folder:

```powershell
$v = '<v>'
$run = '<Store upload package run ID>'
$work = "$env:TEMP\MediaMatch-$v-store-artifact"
$handoff = "$env:USERPROFILE\Downloads\MediaMatch-$v-Store"
gh run download $run --repo swigerb/MediaMatch --name "store-assets-$run" --dir $work
$sums = Get-ChildItem $work -Recurse -Filter SHA256SUMS.store.txt | Select-Object -First 1
Get-Content $sums.FullName | ForEach-Object {
    $hash, $name = $_ -split '\s+\*?', 2
    $file = Join-Path $sums.DirectoryName $name
    if ((Get-FileHash $file -Algorithm SHA256).Hash -ne $hash) { throw "Checksum mismatch: $name" }
}
New-Item -ItemType Directory -Path $handoff -Force | Out-Null
Copy-Item (Join-Path $sums.DirectoryName "MediaMatch-$v.0.msixupload") $handoff
Expand-Archive (Join-Path $sums.DirectoryName "MediaMatch-$v-store-listing.zip") -DestinationPath $handoff
.\scripts\release\Test-StoreListingFolder.ps1 -Folder "$handoff\MediaMatch-$v-store-listing"
```

The folder then holds:

```text
MediaMatch-<v>-Store\
  MediaMatch-<v>.0.msixupload
  MediaMatch-<v>-store-listing\
    MediaMatch-<v>-listing-import.csv
    screenshots\*.png
```

## 7. Submit to the Microsoft Store

In [Partner Center](https://partner.microsoft.com/en-US/dashboard/products/9PCSMGZFZ92Q/overview), choose **Start update** on Media Match. Then:

1. **Packages:** upload `MediaMatch-<v>.0.msixupload` and check that x64 and ARM64 are both listed.
2. **Store listings:** choose **Import listings > Import folder** and select the `MediaMatch-<v>-store-listing` folder. Check the "What's new" text and screenshots in each language, then save.
3. Leave the other pages as they are unless something changed. [Submit Media Match to the Microsoft Store](distribution/store-submission.md) covers them.
4. Choose **Submit for certification**.

## 8. Publish on GitHub

When **Windows Release Candidate** has finished successfully, check the draft:

```powershell
gh release view v<v> --repo swigerb/MediaMatch --json isDraft,isPrerelease,targetCommitish,assets --jq '{isDraft, isPrerelease, targetCommitish, assets: [.assets[].name]}'
git rev-parse origin/main
```

`targetCommitish` must be the `main` commit you shipped, and the assets must include `Setup.exe`, the portable ZIP, the packages and `SHA256SUMS` files for `win-x64` and `win-arm64`, plus the CLI archives. A published release can't receive files, so publish only after the run has finished:

```powershell
gh release edit v<v> --repo swigerb/MediaMatch --draft=false --latest
gh workflow run winget-publish.yml --repo swigerb/MediaMatch --ref main -f release_tag=v<v>
```

`winget-publish.yml` checks the published files, updates the Homebrew tap and prepares the WinGet manifests.

## 9. Afterwards

- In a GitHub install of the previous version, choose **Check for updates** in **Settings**, then **Update now** and **Restart now**, and check that the version in the footer changes.
- When certification passes, the Store edition updates by itself. If it fails, Partner Center says why. Fix it on `dev` and ship a patch version.
- The workflows never change a published release. To fix a mistake, ship a new version. See [Immutable releases](../scripts/release/README.md#immutable-releases) before you turn on release immutability, which also locks the tag.
- Only `dev` and `main` stay on GitHub. Merged pull request branches are deleted automatically.

## Facts behind the process

These were each learned the hard way. The workflow files repeat them as comments where they apply.

### WACK

- **Never run WACK on your own Windows profile.** WACK installs the package. If the profile has Media Match from the Store, a test copy with the same identity replaces it, and removing the test copy deletes the app's settings and history. The GitHub-hosted runner that `store-wack.yml` uses is discarded after the job, together with its test certificate and the install.
- **WACK needs a Windows 11 client.** The `windows-11-arm` runner is one. Reports from Windows Server images such as `windows-2025` are not valid. Both architectures are tested on `windows-11-arm`; x64 runs under emulation.
- **The runner image has no WACK.** On ARM64, `winsdksetup /features OptionId.WindowsAppCertificationKit` installs nothing, so the workflow downloads an offline layout of Microsoft's Windows SDK 10.0.26100 installer and installs only the three x64 App Certification Kit MSIs. Installing the x86 set as well puts both into one folder and breaks WACK with "Failed to load AppxPackaging.dll".
- **The upload is unsigned.** Microsoft signs it after certification. Windows installs only signed packages, so the workflow signs a copy with a throwaway certificate whose subject is the Store publisher. That copy never leaves the runner and is never uploaded.
- **The app needs the Windows App Runtime framework.** Since 1.0.1 the package depends on it instead of carrying it. The workflow takes Microsoft's signed framework MSIX from the `Microsoft.WindowsAppSDK.Runtime` NuGet package version that the app references (`tools/MSIX/win10-x64` or `win10-arm64`; the `win10-arm64ec` copy is not validly signed).
- **On `windows-11-arm` the Widgets app holds the ARM64 framework open.** Installing the framework and the app together fails with `0x80073D02`, so the workflow installs the framework first with `-ForceApplicationShutdown`.
- **`appcert reset`** clears a WACK state that stops it writing a report. The workflow uses it once, on the disposable runner only.

### Builds and artifacts

- `store-assets-<run ID>` holds `MediaMatch-<v>.0.msixupload` (for Partner Center), `MediaMatch-<v>.0.msixbundle` (the same packages without symbols), `MediaMatch-<v>-store-listing.zip`, `store-build-evidence.json` and `SHA256SUMS.store.txt`.
- `store-build-evidence.json` is the build ledger: the source commit, the reserved identity and the SHA-256 of every file. It names each architecture's MSIX as it is named inside the bundle, for example `MediaMatch.App_<v>.0_x64.msix`.
- The Store build doesn't need a GitHub release and doesn't attach anything to one.
- Both release workflows build only from `main`. The identity for the Store upload comes from the `MEDIAMATCH_STORE_*` repository variables.
- `release-windows.yml` stops if `docs/releases/windows-<v>.md` is missing, and uses it as the draft's text.
- Release immutability is off. A published release still can't receive files, so publish only after **Windows Release Candidate** has finished.

### Workflows and branches

- A workflow can be started with `gh workflow run` only when its file is on the default branch, `dev`. The run then uses the files of the branch you pass with `--ref`, normally `main`.
- Don't use temporary branches or workflows for release checks: everything the release needs can be started from `main`. A push to another branch, such as `tmp/...`, starts only workflows whose `push` trigger matches that branch. Today that's only `sync-squad-labels.yml` and `windows-storage.yml`, and only when their paths change.
- Squad's `release-process` and `versioning-policy` skills describe how the Squad tool itself is released. They don't apply to Media Match, which has no `insider` or `preview` branch. `squad upgrade` brings back placeholder workflows that this repository deleted; [CLAUDE.md](../CLAUDE.md) says which.
