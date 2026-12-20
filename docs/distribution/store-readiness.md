# MediaMatch Microsoft Store preparation

**Current packaging instructions:** [unsigned x64 + ARM64 build and verification](store-package-build.md)
supersedes the reservation, manifest-edit and symbol-tool instructions below.
The name is already reserved; use the existing Media Match product only.

## Status

MediaMatch is **not Store-submission ready**. The repository now has a separate
unsigned MSIX build and local payload validation, but no Microsoft or Partner
Center account is connected. Do not upload, publish, or associate a package
until the owner reserves a new MediaMatch product and confirms its exact
identity values.

The Velopack route remains separate. `scripts\release\pack-windows.ps1`
publishes the per-user `MediaMatch.Desktop` installer under `win-x64-preview`
for prerelease versions and `win-x64` for label-less stable versions. The
Store route never enables `MediaMatchVelopack`, excludes the Velopack
package reference, and does not run `VelopackApp.Build().Run()`. Microsoft
Store owns updates for the MSIX channel; future Velopack direct updates must
not be activated in a Store build.

## Verified PodWin publisher metadata

The authenticated `main` branch of `swigerb/PodWin` was inspected read-only.
Its existing Store configuration verifies these publisher-level facts:

| Field | Verified PodWin value |
| --- | --- |
| Publisher display name | `MightyB` |
| Manifest `Identity/Publisher` | `CN=6B570D4D-EF69-4FE4-A790-CF092F7A9166` |
| Publisher ID portion of PFN | `d0y5j9g26c5nc` |

These values are publisher metadata, not MediaMatch product identity. PodWin's
product name `PodWin`, package identity `MightyB.PodWin`, Store ID
`9P48Q1CXZ8KH`, and package family name
`MightyB.PodWin_d0y5j9g26c5nc` must never be copied into MediaMatch.
The same MightyB publisher GUID is valid for a separately reserved MediaMatch
product; the validation rejects PodWin's product name, not the shared publisher.

MediaMatch's manifest uses `MightyB` as the publisher display name. Its package
identity is intentionally marked pending; the owner must compare any final
`Identity/Publisher` value with MediaMatch's own Partner Center identity page,
even if it is expected to match another product in the same seller account.

## Partner Center values still required

Reserve a new **MSIX or PWA** product name in Partner Center, preferably
`Media Match`, then copy the following exact, case-sensitive values from that
MediaMatch product's identity page:

| Required value | Current state |
| --- | --- |
| Reserved display name | Pending |
| Store product ID | Pending |
| `Identity/Name` | Pending |
| `Identity/Publisher` | Pending owner confirmation |
| `Properties/PublisherDisplayName` | `MightyB` verified from PodWin |
| Package family name / publisher ID | Pending MediaMatch reservation |
| Package version for first submission | Pending; must be non-zero and end in `.0` |
| Store-supported architectures | Decide x64 only or x64 + ARM64 |
| Privacy policy URL | Pending |
| Listing category, screenshots, description, price, and age rating | Pending |
| `runFullTrust` certification justification | Draft required |

Do not derive an identity from the display name. The display name can be
`Media Match` while Partner Center assigns a distinct package identity.

## Build contract

The Store property group in `src\MediaMatch.App\MediaMatch.App.csproj`:

- builds a self-contained WinUI 3 MSIX for `win-x64` or `win-arm64`;
- generates release packaging without signing;
- creates a development package, not an upload automatically;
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

After the owner reserves MediaMatch and copies the identity exactly, update the
manifest and run:

```powershell
.\scripts\release\pack-store.ps1 `
    -ExpectedPackageName '<Partner Center Identity/Name>' `
    -ExpectedPublisher '<Partner Center Identity/Publisher>' `
    -ExpectedVersion '<Major.Minor.Build.0>' `
    -RuntimeIdentifier win-x64
```

Choose a fresh `-ArtifactRoot` for each build; existing output is never deleted.
Reserved-identity checks run before restoring, building, or creating output.

`Test-StorePayload.ps1` rejects PodWin's product identity, signatures, updater content,
architecture mismatches, unexpected capabilities, non-final version shapes,
and missing required payload files. Reserved mode rejects the placeholder
package name and requires a `CN=<GUID>` publisher even when the expected
arguments match the placeholder. The explicit placeholder is allowed only
by `pack-store.ps1 -LocalValidation` (validator `-AllowUnreservedIdentity`).

Current local preparation produced and statically validated unsigned x64 and
ARM64 candidate packages. Neither package has been installed, launch-tested,
or submitted to WACK. The prepared `1.0.0.0` package version is accepted for the
local validation contract, but the first Store submission version, identity,
and certification path have not been approved. The Windows packaging tool also
reported that `mspdbcmf.exe` was unavailable, so this environment did not
generate a symbols package; install the Windows SDK symbol packaging prerequisite
for the final submission pipeline.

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
