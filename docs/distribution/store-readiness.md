# MediaMatch Microsoft Store preparation

## Status

**Microsoft Store (MSIX), published by `MightyB`, is the official Windows
distribution channel for Media Match.** The maintainer recorded this decision
in [#38](https://github.com/swigerb/MediaMatch/issues/38) and has reserved the
app name in Partner Center under `MightyB`. Do not reserve or create another
product.

[Media Match 1.0.0.0](https://apps.microsoft.com/detail/9PCSMGZFZ92Q) is live.
On December 24, 2026, the public catalog listed x64 and ARM64. Certification
of that submission does not qualify the localized 1.1.1.0 update. Track
installed upgrade and retention checks in [#38](https://github.com/swigerb/MediaMatch/issues/38).

MediaMatch's Store upload is built by
[`store-package.yml`](../../.github/workflows/store-package.yml), and the Partner
Center listing (text, screenshots and captions) is committed as an import
folder; see [Submit Media Match to the Microsoft Store](store-submission.md).
The owner supplies the exact Product identity values of the reserved Media
Match product as repository variables and performs the Partner Center steps:
uploading the `.msixupload`, importing the listing, properties, age rating,
pricing and submission. Hosted builds do not include the native
installed-validation and WACK gate described below; that optional self-hosted
gate can still be run before upload, and Microsoft certification runs its own
checks ([#246](https://github.com/swigerb/MediaMatch/issues/246),
[#247](https://github.com/swigerb/MediaMatch/issues/247),
[#248](https://github.com/swigerb/MediaMatch/issues/248)). Do not upload,
publish, or associate a package until the owner confirms those identity values
and approves the submission.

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
| Store architectures | x64 and native ARM64 in one bundle; native installed validation is not part of the hosted build ([#246](https://github.com/swigerb/MediaMatch/issues/246), [#247](https://github.com/swigerb/MediaMatch/issues/247)) |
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

Microsoft re-signs Store MSIX packages after certification. A local
development certificate is needed only for sideloading a copy for WACK;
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

After the owner supplies the exact Media Match identity, use a clean checkout
of the reviewed commit and run the private qualification build:

```powershell
.\scripts\release\pack-store-bundle.ps1 `
    -ExpectedPackageName '<Partner Center Identity/Name>' `
    -ExpectedPublisher '<Partner Center Identity/Publisher>' `
    -ExpectedVersion '<Major.Minor.Build.0>' `
    -ExpectedDisplayName '<reserved Media Match display name>' `
    -ExpectedPublisherDisplayName '<PublisherDisplayName>' `
    -ExpectedPackageFamilyName '<Media Match package family name>' `
    -StoreId '<Media Match Store ID>' `
    -SourceSha '<full reviewed commit SHA>' `
    -BuildRun '<unique local build-run identifier>' `
    -PdbCmfPath '<installed Hostx64\x64\mspdbcmf.exe>' `
    -ArtifactRoot '<new output directory>'
```

The workflow supplies the Actions run ID automatically; local builds must
provide an explicit unique build-run identifier. The source manifest remains
a placeholder. Each reserved build generates its
own manifest from the supplied inputs, compiles both architectures, bundles
them, and verifies the hashes of the embedded packages and bundle. The manual
`store-qualification.yml` workflow builds from integrated `main`, runs installed WACK
on native x64 and ARM64, and promotes only the verified original upload to a private
handoff. See the [release gate](store-qualification.md#release-gate). A local build
is not release evidence. No signing material, native reports or packages are uploaded
as public Actions artifacts; the workflow does not publish or submit. Choose a fresh
`-ArtifactRoot` for each build; existing output is never deleted.

The package family name is checked against the supplied package name and
publisher using the Windows package identity API. The Store ID remains
owner-supplied and must be compared with Partner Center; the owner must also
confirm the version is increasing. Symbol generation requires the installed
Visual C++ `Hostx64\x64\mspdbcmf.exe`; pass its full path when the .NET
build does not discover it automatically. Resolve the Store symbol requirements
before treating an upload as submission-ready.
The qualification builder currently requires one `.appxsym` from each
architecture and includes both in the upload; missing symbols stop upload
creation rather than being treated as a successful qualification.
The installed Visual C++ tool produced both x64 and ARM64 symbol packages in
placeholder local builds; these are not evidence of a reserved-identity build.

`Test-StorePayload.ps1` rejects PodWin's product identity, signatures, updater content,
architecture mismatches, unexpected capabilities, non-final version shapes,
and missing required payload files. Reserved mode rejects the placeholder
package name and requires a `CN=<GUID>` publisher even when the expected
arguments match the placeholder. The explicit placeholder is allowed only
by `pack-store.ps1 -LocalValidation` (validator `-AllowUnreservedIdentity`).

Placeholder local-validation packages are never submission candidates. Neither
identity confirmation nor WACK and native qualification is implied by a
successful build. The Windows Desktop minimum is Windows 11 build 22000;
runtime support still needs confirmation on the actual target machines.

## Manifest and certification scope

The final package declares only `runFullTrust`. The Store justification should
explain that MediaMatch is a desktop media-renaming application and needs
full-trust access to local media paths and its configured tools. The app
currently has no code usage supporting the removed `systemAIModels`
capability, so it must not be declared.

Before a real submission:

1. Confirm that every app claim, privacy statement, and declared capability
   matches the final binary.
2. Confirm the package's supported Windows floor on actual clean machines.
3. Build once from the integrated release SHA, including both architectures in one
   unsigned upload **before** native tests; record the upload and package hashes.
4. Install, launch and run Windows App Certification Kit on the two native Windows 11
   disposable targets using test-signed copies of those exact package payloads.
5. Test install, first launch, rename workflows, update UI, accessibility, and
   uninstall.
6. Provide real Store screenshots and a privacy policy URL.
7. Submit only the promoted unsigned `.msixupload`, after comparing its SHA-256
   with the successful gate and obtaining owner approval. Do not rebuild it. The local WACK
   signature and certificate are never submitted.
8. Complete certification, age rating, agreements, and publication in Partner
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
privacy policy for a packaged WinUI desktop app, local package/WACK testing,
and Microsoft Store-managed update delivery.
