# How to cut a release

A Media Match release ships one commit to two places:

- **GitHub Releases:** the unsigned Velopack installer, portable ZIPs and updates for x64 and ARM64, plus the CLI. WinGet and Homebrew follow from it.
- **Microsoft Store:** the `.msixupload` package and the store listing in five languages.

Work lands on `dev`. A release is a pull request from `dev` into `main`, and the release workflows build only from `main`. Nothing uploads to Partner Center or publishes a GitHub release by itself: you do those two steps by hand at the end.

This page is the checklist. The details behind each step are in:

- [Windows release packaging](../scripts/release/README.md): what the Windows workflow checks and builds.
- [Submit Media Match to the Microsoft Store](distribution/store-submission.md): every Partner Center page.
- [Microsoft Store listing](distribution/store-listing.md): why the listing says what it says.
- [Store upload qualification](distribution/store-qualification.md): running the Windows App Certification Kit (WACK).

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
5. If a screen in a screenshot changed, retake it at 1920 × 1080 with fictional media, or say in `store-listing.md` which ones are out of date.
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
- **Store upload package** (`store-package.yml`) takes about 5 minutes. It puts the Store files in a workflow artifact.

Watch a run with `gh run watch <run-id> --repo swigerb/MediaMatch`. macOS jobs are sometimes cancelled or time out for lack of runners. Rerun only the failed jobs with `gh run rerun <run-id> --repo swigerb/MediaMatch --failed`.

## 5. Make the Store folder

Download the Store artifact, check it and put the two things Partner Center needs in one folder:

```powershell
$v = '<v>'
$run = '<Store upload package run ID>'
$work = "$env:TEMP\MediaMatch-$v-store-artifact"
$handoff = "$env:USERPROFILE\Downloads\MediaMatch-$v-Store"
gh run download $run --repo swigerb/MediaMatch --dir $work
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

Before you submit, run WACK on the bundle from the same artifact, in a separate test account or VM, as [Store upload qualification](distribution/store-qualification.md) describes. Its known warnings are listed there.

## 6. Submit to the Microsoft Store

In [Partner Center](https://partner.microsoft.com/en-US/dashboard/products/9PCSMGZFZ92Q/overview), choose **Start update** on Media Match. Then:

1. **Packages:** upload `MediaMatch-<v>.0.msixupload` and check that x64 and ARM64 are both listed.
2. **Store listings:** choose **Import listings > Import folder** and select the `MediaMatch-<v>-store-listing` folder. Check the "What's new" text and screenshots in each language, then save.
3. Leave the other pages as they are unless something changed. [Submit Media Match to the Microsoft Store](distribution/store-submission.md) covers them.
4. Choose **Submit for certification**.

## 7. Publish on GitHub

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

## 8. Afterwards

- In a GitHub install of the previous version, choose **Check for updates** in **Settings**, then **Update now** and **Restart now**, and check that the version in the footer changes.
- When certification passes, the Store edition updates by itself. If it fails, Partner Center says why. Fix it on `dev` and ship a patch version.
- The workflows never change a published release. To fix a mistake, ship a new version. See [Immutable releases](../scripts/release/README.md#immutable-releases) before you turn on release immutability, which also locks the tag.
