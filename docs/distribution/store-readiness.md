# MediaMatch Microsoft Store preparation

## Status

MediaMatch is **not Store-submission ready**. The repository now has a separate
unsigned MSIX build and local payload validation, but no Microsoft or Partner
Center account is connected. The owner has reserved Media Match under MightyB;
do not reserve a second product. Do not upload, publish, or associate a package
until the owner confirms this product's exact identity values.

The Velopack route remains separate. `scripts\release\pack-windows.ps1`
publishes the per-user `MediaMatch.Desktop` installer under `win-x64-preview`
for prerelease versions and `win-x64` for label-less stable versions. The
Store route never enables `MediaMatchVelopack`, excludes the Velopack
package reference, and does not run `VelopackApp.Build().Run()`. Microsoft
Store owns updates for the MSIX channel; future Velopack direct updates must
not be activated in a Store build.

## Media Match identity

The checked-in manifest is for local validation only. Obtain every production
identity field directly from Media Match's own Partner Center identity page;
do not copy or infer any value from another product.

## Partner Center values still required

Copy the following exact, case-sensitive values from the reserved Media Match
product's Partner Center identity page:

| Required value | Current state |
| --- | --- |
| Reserved display name | Pending |
| Store product ID | Pending |
| `Identity/Name` | Pending |
| `Identity/Publisher` | Pending owner confirmation |
| `Properties/PublisherDisplayName` | Pending owner confirmation |
| Package family name / publisher ID | Pending MediaMatch reservation |
| Package version for first submission | Pending; must be non-zero and end in `.0` |
| Store-supported architectures | x64 and ARM64; native qualification pending |
| Privacy policy URL | Pending |
| Listing category, screenshots, description, price, and age rating | Pending |
| `runFullTrust` certification justification | Draft required |

Do not derive an identity from the display name. The display name can be
`Media Match` while Partner Center assigns a distinct package identity.

## Build contract

The Store property group in `src\MediaMatch.App\MediaMatch.App.csproj`:

- builds a self-contained WinUI 3 MSIX for `win-x64` or `win-arm64`;
- generates release packaging without signing;
- creates unsigned architecture packages;
- excludes the Velopack package and startup hook;
- blocks simultaneous Store and Velopack properties; and
- leaves the package at `artifacts\store-local-validation` during unreserved
  validation.

Microsoft re-signs Store MSIX packages after certification. A local
development certificate is needed only for sideloading a copy for WACK;
production signing material must not be committed.

Run generic validation now, without treating the result as uploadable:

```powershell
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
`store-qualification.yml` workflow runs the same build and retains private
Actions artifacts; it does not sign, publish, or submit. Choose a fresh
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
3. Build both selected architectures in Release and create one Store bundle if
   both architectures are supported.
4. Run Windows App Certification Kit against a locally signed **copy** on a
   clean, disposable Windows 11 environment.
5. Test install, first launch, rename workflows, update UI, accessibility, and
   uninstall.
6. Provide real Store screenshots and a privacy policy URL.
7. Upload only an unsigned final artifact after owner review. The local WACK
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
