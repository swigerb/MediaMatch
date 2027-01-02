# MediaMatch Microsoft Store preparation

## Status

**Microsoft Store (MSIX), published by `MightyB`, is the official Windows
distribution channel for Media Match.** The maintainer recorded this decision
in [#38](https://github.com/swigerb/MediaMatch/issues/38) and has reserved the
app name in Partner Center under `MightyB`. Do not reserve or create another
product.

[Media Match](https://apps.microsoft.com/detail/9PCSMGZFZ92Q) has been live in
the Store for x64 and ARM64 since December 24, 2026 (1.0.0.0). Every update
follows [How to cut a release](../releasing.md).

MediaMatch's Store upload is built by
[`store-package.yml`](../../.github/workflows/store-package.yml), and the Partner
Center listing (text, screenshots and captions) is committed as an import
folder; see [Submit Media Match to the Microsoft Store](store-submission.md).
The owner supplies the exact Product identity values of the reserved Media
Match product as repository variables and performs the Partner Center steps:
uploading the `.msixupload`, importing the listing, properties, age rating,
pricing and submission. Each manual build also runs the Windows App
Certification Kit (WACK) on both architectures
([`store-wack.yml`](../../.github/workflows/store-wack.yml)); submit only an
upload whose WACK jobs passed. Microsoft certification then runs its own checks.

## Distribution channels

| Channel | Role and availability | Signing | Updates |
| --- | --- | --- | --- |
| Microsoft Store MSIX (`MightyB`) | Official; 1.0.0.0 published | Microsoft signs the package after certification | Managed by the Microsoft Store |
| GitHub Releases Velopack (`MediaMatch.Desktop`) | Direct-download alternative for x64 and native ARM64 | Unsigned | On request in **Settings** from 1.3.0; earlier versions need the new `Setup.exe` |

Neither channel updates the other. Store guidance must never tell users to run
`Setup.exe` to update, and an unsigned GitHub build must never be described as
signed or Store-certified. Coexistence and switching between the two channels
have not been tested yet ([#247](https://github.com/swigerb/MediaMatch/issues/247)).

The GitHub Velopack route remains separate. `scripts\release\pack-windows.ps1`
publishes the unsigned per-user `MediaMatch.Desktop` installer for `win-x64`
and native `win-arm64`. It uses the `<RID>-preview` channel for prerelease
versions and the `<RID>` channel (`win-x64` or `win-arm64`) for label-less
stable versions, and writes `SHA256SUMS.txt` (x64) or
`SHA256SUMS.win-arm64.txt` (ARM64) next to the release files. Follow the
[download verification instructions](../../README.md#downloads).
If the installer's entry is missing or the hashes don't match, stop and don't
run the installer. A matching checksum is not a code signature. SmartScreen
may warn you, and Smart App Control may block the unsigned installer.

The Store build excludes the Velopack dependency, startup hook, background
check, update service and update view model. In **Settings > Maintenance**,
verify that **Updates** says "Microsoft Store manages updates." and **Check for
updates** is disabled. The app must not prompt you to download or restart.

## Media Match identity

The checked-in manifest is for local validation only. Obtain every production
identity field directly from Media Match's own Partner Center identity page;
do not copy or infer any value from another product.

## Confirm the reserved product identity

The Media Match app name is already reserved under `MightyB`; do not reserve
another product. The owner must confirm the exact reserved display name in
Partner Center and copy these case-sensitive values from Media Match's
[Product identity](https://learn.microsoft.com/windows/apps/publish/view-app-identity-details)
page. Supply only these non-secret values, never credentials or certificates:

| Required value | Current state |
| --- | --- |
| Exact reserved display name | `Media Match` |
| Store product ID | `9PCSMGZFZ92Q` |
| `Identity/Name` | `MightyB.MediaMatch` |
| `Identity/Publisher` | `CN=6B570D4D-EF69-4FE4-A790-CF092F7A9166` |
| `Properties/PublisherDisplayName` | `MightyB` |
| Package family name (PFN) | `MightyB.MediaMatch_d0y5j9g26c5nc` |

Do not derive an identity from the display name. The display name can be
`Media Match` while Partner Center assigns a distinct package identity.

## Submission plans and listing requirements

These are separate from the Product identity values.

| Item | Current state |
| --- | --- |
| Package version for first submission | `1.0.0.0`. Use a higher approved version with revision zero for subsequent submissions. |
| Store architectures | x64 and native ARM64 in one bundle. WACK tests both for every build. |
| Privacy policy URL | `https://swigerb.github.io/MediaMatch/privacy.html`, published with the project site from `site/privacy.html` (the [draft notes](store-privacy-policy.md) record the verification basis) |
| Listing text, screenshots and captions | Committed under `store-submission/listing-imports` and described in the [listing field map](store-listing.md). Category, price and age rating remain owner decisions in Partner Center. |
| `runFullTrust` certification justification | In the [listing field map](store-listing.md); owner confirmation required |

## Build contract

For MSIX builds on an x64 Windows host, install the Visual Studio **Desktop development
with C++** tools and Windows 11 SDK. Include the x64 compiler and **MSVC ARM64 build
tools** for the two-architecture bundle. The native File Explorer command uses the
static C++ runtime and is built for each package architecture. The unpackaged
Velopack build needs the same tools: it compiles that source as
`MediaMatch.ExplorerMenu.dll`, a separate COM class that the app registers for the
current user under **Show more options**. File Explorer leaves out per-user commands when it
runs elevated, for example when User Account Control is off for an administrator.

The Store property group in `src\MediaMatch.App\MediaMatch.App.csproj`:

- builds an MSIX for `win-x64` or `win-arm64` with a self-contained .NET runtime;
- packages `MediaMatch.ExplorerCommand.dll` as a COM surrogate for the Windows 11
  **Open in Media Match** command on files and directories, without new capabilities;
- for builds after 1.0.0.0, declares the Microsoft Windows App Runtime framework
  instead of copying its WinMD files and executables into the app package;
- generates release packaging without signing;
- creates unsigned architecture packages;
- excludes the Velopack package and startup hook;
- blocks simultaneous Store and Velopack properties; and
- leaves the package at `artifacts\store-local-validation` during unreserved
  validation.

Microsoft re-signs Store MSIX packages after certification. The WACK workflow
signs a test copy with a throwaway certificate on a disposable runner;
production signing material must not be committed.

The Store workflow checks both packages' manifest registrations and PE architecture,
then exercises the x64 DLL against Windows Shell selections without installing it.
For installed acceptance on each approved disposable Windows 11 target, check the
modern menu (not **Show more options**) with a file, a folder, and a mixed selection.
Verify that **Open in Media Match** opens Rename with the expected supported files
exactly once, no match or file change occurs, and uninstall removes the command.

Run the linked Settings tests in Store mode and check the local package.
This does not produce an upload candidate:

```powershell
dotnet test .\tests\MediaMatch.App.Tests -p:MediaMatchStore=true --filter "FullyQualifiedName~SettingsViewModelTests"
.\scripts\release\pack-store.ps1 -LocalValidation -RuntimeIdentifier win-x64
```

Only `store-package.yml` builds an upload. On a clean checkout of `main` it runs
`pack-store-bundle.ps1` with the reserved identity from the `MEDIAMATCH_STORE_*`
repository variables and the Actions run ID as the build-run identifier. The
script can run locally with the same parameters, but a local build is not a
release candidate: submit only uploads from the workflow. The source manifest
remains a placeholder. Each reserved build generates its own manifest from the
supplied inputs, compiles both architectures, bundles them, and verifies the
hashes of the embedded packages and bundle. The workflow never calls Partner
Center. A local run needs a fresh `-ArtifactRoot` each time; existing output is
never deleted.

The package family name is checked against the supplied package name and
publisher using the Windows package identity API. The Store ID remains
owner-supplied and must be compared with Partner Center; the owner must also
confirm the version is increasing. Symbol generation requires the installed
Visual C++ `Hostx64\x64\mspdbcmf.exe`; pass its full path when the .NET
build does not discover it automatically.
The builder requires one `.appxsym` from each architecture and includes both in
the upload; missing symbols stop the build.

`Test-StorePayload.ps1` rejects PodWin's product identity, signatures, updater content,
architecture mismatches, unexpected capabilities, non-final version shapes,
and missing required payload files. Reserved mode rejects the placeholder
package name and requires a `CN=<GUID>` publisher even when the expected
arguments match the placeholder. The explicit placeholder is allowed only
by `pack-store.ps1 -LocalValidation` (validator `-AllowUnreservedIdentity`).

Placeholder local-validation packages are never submission candidates, and a
successful build doesn't mean WACK passed. The Windows Desktop minimum is
Windows 11 build 22000.

## Manifest and certification scope

The final package declares only `runFullTrust`. The Store justification should
explain that MediaMatch is a desktop media-renaming application and needs
full-trust access to local media paths and its configured tools. The app
currently has no code usage supporting the removed `systemAIModels`
capability, so it must not be declared.

Before each submission, follow [How to cut a release](../releasing.md). In short:

1. Confirm that every app claim, privacy statement, and declared capability
   matches the final binary.
2. Build the upload once, from `main`, with `store-package.yml`. Never rebuild
   it after WACK has run.
3. Submit only that `.msixupload`, after the run's WACK x64 and WACK arm64 jobs
   passed. The WACK test signature and certificate are never submitted.
4. Complete certification, age rating, agreements, and publication in Partner
   Center. These steps require the owner.

## Official requirements

- [Store readiness checklist](https://learn.microsoft.com/windows/apps/publish/store-readiness-checklist)
- [Reserve an MSIX app name](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msix/reserve-your-apps-name)
- [App package requirements](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msix/app-package-requirements)
- [Code signing options](https://learn.microsoft.com/windows/apps/package-and-deploy/code-signing-options)
- [Publish a WinUI 3 app](https://learn.microsoft.com/windows/apps/package-and-deploy/publish-first-app)
- [Store package updates](https://learn.microsoft.com/windows/apps/package-and-deploy/package-updates-from-store)

The key current requirements used here are exact case-sensitive identity
matching, a four-part package version with Revision `0`, Release packages,
minimal capabilities, an unsigned MSIX upload that Microsoft re-signs, a
privacy policy for a packaged WinUI desktop app, WACK testing,
and Microsoft Store-managed update delivery.
