# Windows release packaging

Run the default Windows 11 x64 Velopack packaging route from PowerShell at the repository root:

```powershell
.\scripts\release\pack-windows.ps1
```

The script restores through `https://packagefeedproxy.microsoft.io/nuget/v3/index.json`, publishes
an unpackaged self-contained WinUI payload and selects the Velopack channel from the shared
`<Version>` property in `Directory.Build.props`. Versions with a prerelease label use
`win-x64-preview`; label-less stable versions use `win-x64`. The `1.4.0` identity
therefore uses `artifacts\1.4.0\publish\win-x64`, `artifacts\1.4.0\velopack`, and stable
`win-x64` artifact names when a package is built.

Pass `-RuntimeIdentifier win-arm64` to produce the separate native ARM64 channel
(`win-arm64-preview` for prereleases or `win-arm64` for stable versions). The default invocation
and x64 artifact names remain unchanged. The ARM64 path performs a PE scan after publish,
after packaging, and on the generated installer; every native executable must report ARM64
machine `0xAA64`, while architecture-neutral managed IL is accepted. For GitHub releases, run
both architectures with separate `-ArtifactRoot` values and upload the resulting release assets
to the same release.

Release notes are selected as `docs\releases\windows-<Version>.md`; the packaging route fails
before restore when that file is absent. Store packaging keeps the numeric four-part
`Package.appxmanifest` identity and verifies that its major/minor/patch prefix matches the shared
MSBuild version in placeholder local-validation mode. Reserved Store builds
instead require the owner-confirmed Store version supplied to
`scripts\release\pack-store-bundle.ps1`; see `docs\distribution\store-readiness.md`.

`-Version` is optional, but when supplied it must exactly match the project property; a mismatch
stops before restore or publish. `-ArtifactRoot` can isolate validation output outside the default
release directory. `-RuntimeIdentifier` accepts `win-x64` or `win-arm64` and defaults to `win-x64`.
The package ID remains `MediaMatch.Desktop`.

The Velopack package ID remains `MediaMatch.Desktop` for upgrade compatibility. The friendly
package, shortcut, executable, and installer title is `Media Match`. The installer owns only
`%LOCALAPPDATA%\MediaMatch.Desktop`. Application settings, logs, cache, and undo data continue to
use `%LOCALAPPDATA%\MediaMatch`, outside the directory Velopack removes during uninstall.
Because both architectures share a package ID, uninstall an x64 package before switching to
ARM64 (or vice versa) until the cross-architecture replacement path has native evidence.

The package uses the newer cyan/blue/purple M artwork from `site/assets`. The M mark is embedded
in the executable and package icon; the full site logo is used as installer splash artwork. The
native Velopack Setup.exe also receives a branded progress color and friendly application
title. It is a per-user splash/progress installer, not a multi-step wizard. Velopack 1.2.161's
`--instWelcome`, `--instLicense`, `--instReadme`, and `--instConclusion` apply to its optional
machine-wide MSI bootstrapper, not this Setup.exe. Those switches are deliberately not passed.
Changing to MSI would require a separate installation/upgrade design and native evaluation;
the current route preserves the existing per-user upgrade identity. The MIT license and notices
remain included in the installed payload.

The script expects `dotnet.exe` under `$env:ProgramFiles\dotnet` and `vpk.exe` under
`$env:USERPROFILE\.dotnet\tools`. Both paths can be overridden with `-DotNetPath` and `-VpkPath`.
The `vpk` major/minor/build version must exactly match the pinned `Velopack` package reference;
the script stops before restore or publish when the tool and library differ. The File Explorer
menu DLL also needs the Visual Studio C++ tools for the target architecture.

Release builds leave out the .NET debugging files (`createdump`, `mscordaccore`, `mscordbi`, and
`Microsoft.DiaSymReader.Native`), and framework text for languages the app does not offer. Packaging
fails if they return, or if the text for an offered language is missing. When you add a language to
`Strings`, also add it to `MediaMatch.App.csproj` and to `Assert-NoLeftoverFrameworkFiles` in
`pack-windows.ps1`.

The app is published with ReadyToRun (precompiled code) for a faster start, except for
`Microsoft.Windows.SDK.NET.dll`, which would add about 9 MB. Trimming stays off for WinUI/CsWinRT
runtime compatibility. The Velopack route does
not remove or modify the MSIX manifest; the existing MSIX route remains the default. The installer
is unsigned and may trigger a Windows SmartScreen warning. Do not install certificates or bypass
that warning.

The root `LICENSE`, `THIRD_PARTY_NOTICES.md`, and every file under `THIRD_PARTY_LICENSES` are copied
verbatim into the publish payload. Packaging fails if any source is missing, if a published file
hash differs from its source, or if the corresponding Velopack `lib\app` entry is absent or changed.
The same fail-closed notice checks apply to Windows CLI ZIP and NAS package inputs.

The license file is first-party MIT metadata, not a third-party notice bundle. Every release still
requires a payload-derived third-party notice inventory: package references, build-only tools,
runtime DLLs, Windows App SDK components, and any separately licensed assets must be classified
before distribution. Do not treat build-tool packages or private analysis tools as redistributed
components, and do not claim missing upstream license text is available.

## Release workflow

The Windows candidate workflow is manual-only and draft-only. First merge the intended changes
onto `main`, then dispatch the workflow for that commit:

```powershell
gh workflow run release-windows.yml --repo swigerb/MediaMatch --ref main `
  -f source_sha=<full-integrated-main-sha> -f create_draft=true -f prerelease=false
```

Omit `source_sha` to use the exact SHA of the dispatched `main` ref. If it is supplied, it must be
a full SHA that exactly matches the dispatched ref; the workflow never accepts an arbitrary ref.
The checkout has credential persistence disabled. One trusted job runs dependency, build, serial
test and packaging gates. Set `create_draft=false` for a local-only package and round-trip
verification; this path performs no GitHub release operation.

The direct channel (the Velopack Setup installers, portable ZIPs, update feeds and checksums for
`win-x64` and `win-arm64`) does not depend on Microsoft Store qualification. The Store evidence
inputs are optional and must be supplied together:

```powershell
  -f store_wack_run_id=<successful-store-actions-run-id> -f store_upload_sha256=<64-hex-upload-digest>
```

When they are supplied, GitHub must report the matching `store-qualification.yml` workflow, SHA,
build, both successful native WACK jobs and the exact digest-named promotion job in the same
attempt. The workflow checks this before building and again immediately before creating a draft.
Supplying only one of the two inputs fails. The Store upload itself is produced separately by
[`store-package.yml`](#store-upload-package).

Set `create_draft=true` to continue through the Releases API only after the local package is
verified. Release discovery lists every release, including drafts, across all pages and fails
closed on API errors, duplicate tags, an existing draft or a published release. The tag is checked
separately. Existing drafts are never deleted or replaced, and release upload never uses clobber
mode.

For a stable draft, the workflow first runs `cli-packages.yml` for the same commit. The Windows job
starts only when every CLI check has passed, so a missing macOS runner delays the draft instead of
leaving it incomplete; re-run the failed jobs. The four CLI archives, `install.sh` and `SHA256SUMS`
are checked and placed beside the Windows files. Prerelease drafts contain only the Windows files,
because the WinGet and Homebrew metadata accepts stable versions only.

From 1.3.0, a stable release also has a small update (`*-delta.nupkg`) from the newest published
stable release for each architecture. `Get-PreviousWindowsPackages.ps1` downloads the previous full
packages and requires their build records. `Complete-SmallUpdate.ps1` applies each small update with
Velopack's own updater and requires exactly the files of the new package. Previews, and the first
release that can update itself, have no small update.

- Keep every published stable release and its files. The app needs each small update in between, and
  otherwise downloads the full package.
- Publish versions in order. The workflow refuses a version that isn't newer than the published one.
- `release-verification*.json` is part of the update: the app compares a version built from small
  updates with its `payloadFiles`.

`scripts\validation\Test-InAppUpdate.ps1` updates an installed and a portable copy through the buttons
in **Settings**, as a temporary Windows user. `New-InAppUpdateTest.ps1` makes the files it needs, and
`ci.yml` runs both on x64.

Before the draft is created, `actions/attest` signs one build record that covers every release file.
After the download, `Assert-BuildAttestation.ps1` requires each file to have a record from this
workflow and the exact source SHA.

Windows binaries remain local to that single job: the original Velopack filenames are uploaded to a
newly created draft (prerelease or stable, as selected), downloaded back with the same job token,
and compared by filename, size, SHA-256 and payload manifest. The workflow verifies the release
identity, target SHA, exact tag, draft/prerelease flags and exact asset set before and after
transfer. Because GitHub's release listing is eventually consistent, post-mutation checks poll for
at most 120 seconds only while the draft is absent or the uploaded asset set is still a strict
subset. Other observed changes fail immediately. The upload and download commands use the same bound
and retry only an explicit `release not found` response. Its installer remains `NotSigned`; the
inner application ProductVersion must include the exact source SHA.

The workflow deliberately has no code signing, Store, WinGet or publication step. The original-name
Velopack installer is verified as `NotSigned`; Windows Smart App Control or SmartScreen can block an
unsigned installer. The workflow also does not launch the GUI on the hosted runner because that
runner is not native Windows 11 designer sign-off.

## Cutting a stable release

The whole release, from the last merge to the Partner Center upload, is in
[How to cut a release](../../docs/releasing.md). This section covers the Windows workflow's rules.

The stable path remains default-OFF. The normal workflow inputs still select a prerelease. A
label-less stable version must be prepared separately and dispatched with `prerelease=false`;
`prerelease=true` is rejected for a label-less version, and `prerelease=false` is rejected for a
version with a prerelease label.

1. Prepare the stable version and its `docs\releases\windows-<Version>.md` notes in the held
   release lane. Set the effective date on `site/privacy.html` (search for `RELEASE DATE`) before `dev`
   goes to `main`, because that merge publishes the page. Explain the unsigned SmartScreen warning. Builds from 1.3.0
   update themselves on request; older ones need the installer.
2. Dispatch the Windows candidate workflow for the exact source SHA with `create_draft=true` and
   `prerelease=false`. The workflow creates a private draft containing both the unchanged
   `win-x64` channel and the separate `win-arm64` channel (Setup installer, portable ZIP,
   full package, small update, update feeds and checksums for each); it never publishes it.
3. Confirm the local and downloaded-candidate verification results, the exact tag and source SHA,
   the expected draft/non-prerelease flags, and the release asset set.
4. Obtain independent code review and the required native maintainer checks, including the
   preview-to-stable and ARM64-native paths. Resolve pending D-Q3 (no automatic NAS/WinGet),
   D-Q5 (stable `win-x64` channel), and D-Q7 (unsigned installer) decisions.
5. Before publishing, verify that the draft target still matches the approved integrated source.
   The maintainer publishes the verified draft by hand only after all required gates pass, for
   example `gh release edit v1.4.0 --draft=false --latest`. Wait for a green workflow run first: a
   published release can't receive missing files. To include the Store or NAS packages, dispatch
   `store-package.yml` or `nas-build.yml` with `release_tag` from the same `main` commit while the
   release is still a draft. `winget-publish.yml` remains a separate explicit dispatch after
   publication.

After independent review, any native Windows 11 sign-off, and maintainer approval, publish the draft
from the GitHub Releases page or with an explicit maintainer command. Publishing does not trigger
Homebrew or WinGet automation. The maintainer must explicitly dispatch `winget-publish.yml` with the
label-less stable release tag. It verifies the published files, updates the Homebrew tap and prepares
the WinGet manifests; it never changes the release.
The release workflow never performs that transition or dispatch. Roll back an unwanted candidate
before publication by deleting that specific draft release manually. The workflow does not perform
deletion or mutate an existing release.

### Immutable releases

No workflow changes a release after publication, so **Settings > General > Releases > Enable release
immutability** can stay on. It protects only releases published after it is turned on. GitHub then
locks the tag and every file, so a mistake needs a new version: a deleted immutable release never
frees its tag name. Release notes can still be edited.

## Store upload package

`.github/workflows/store-package.yml` builds the Microsoft Store upload on a hosted Windows runner.
It is separate from the direct release so a Store problem never blocks the GitHub release.

| Trigger | What it builds |
| --- | --- |
| `pull_request` touching the Store packaging inputs | A placeholder-identity bundle (`-LocalValidation`) and a validation of the listing folder. Not uploadable. |
| `workflow_dispatch` on `main` | The unsigned x64 and ARM64 MSIX files, the `.msixbundle`, the `.msixupload` (bundle plus both `.appxsym` symbol packages), the zipped listing folder and `SHA256SUMS.store.txt`. |

The reserved Store identity comes from repository variables (Partner Center > Media Match >
Product identity). These are public identifiers, not secrets; the run fails early and names any
that are unset:

```powershell
gh variable set MEDIAMATCH_STORE_PACKAGE_NAME           --body '<Package/Identity/Name>'
gh variable set MEDIAMATCH_STORE_PUBLISHER              --body 'CN=<Package/Identity/Publisher GUID>'
gh variable set MEDIAMATCH_STORE_DISPLAY_NAME           --body '<Package/Properties/DisplayName>'
gh variable set MEDIAMATCH_STORE_PUBLISHER_DISPLAY_NAME --body '<Package/Properties/PublisherDisplayName>'
gh variable set MEDIAMATCH_STORE_PACKAGE_FAMILY_NAME    --body '<Package family name>'
gh variable set MEDIAMATCH_STORE_ID                     --body '<12-character Store ID>'
gh workflow run store-package.yml --repo swigerb/MediaMatch --ref main -f store_version=1.4.0.0
```

`pack-store-bundle.ps1` recomputes the package family name from the supplied name and publisher and
refuses a mismatch, so a mistyped value cannot produce a package. The optional `release_tag` input
attaches the assets to that GitHub release (the only job with `contents: write`). The release must
still be a draft that targets the dispatched commit. A separate job signs a build record for every
Store file. The
workflow never calls Partner Center: uploading the `.msixupload` and importing the listing remain
manual owner steps, described in [Store submission](../../docs/distribution/store-submission.md).

`scripts\release\Test-StoreListingFolder.ps1 -Folder <listing folder>` validates a Partner Center
**Import folder** package before it ships: exactly one root `.csv` with the exported
`Field,ID,Type (Type),default,en-us` header, only `.csv` and `.png` files, image paths that start
with the root folder name, the documented length and size limits, a caption for every screenshot
and no orphan images.

## Visual evidence in Windows Sandbox

The visual harness starts a fresh disposable Windows Sandbox, maps the published payload and release
scripts read-only, and maps the output folder read-write. It refuses to launch MediaMatch on the host,
requires an empty output directory, and refuses to continue when a Sandbox guest is already running.

```powershell
.\scripts\release\sandbox-visual.ps1 `
  -PayloadDirectory C:\path\to\artifacts\publish\win-x64 `
  -OutputDirectory .\artifacts\preview.2\screenshots\before
```

For each Light, Dark, and High Contrast theme, the guest captures the main window at 1366x768 and
800x700 effective pixels, its measured minimum size, and maximized. The requested sizes are
converted using the app window's reported DPI, and `completion.json` records the guest scale.
Each requested-size PNG has a companion JSON file containing the UI Automation control-view
sequence of keyboard-focusable controls, each control's AutomationId/name/help text, and its
enabled state. The JSON also records the empty-state Match/Apply state and visible workflow
guidance.

The harness makes one keyboard-focus attempt per run at Light 1366x768: it activates the app,
clicks the `WorkflowGuidanceBar` client area once, and sends Tab. Separate focus-ring PNGs are
captured only if that single attempt reaches `AddFilesButton` and `RenameActionSelector`;
otherwise the exact focus step and observed control are recorded without substituting a UIA-only
image. It also makes one native file-picker attempt with three empty `.mkv` files in guest temp,
recording the failing picker step or saving a loaded-files PNG and UIA JSON when successful. It
does not match files or use provider keys. XAML binding failures are reported as `not captured`
until the harness can attach a debug-output listener.

High Contrast is enabled through the guest's Windows accessibility state and the run fails if that
state cannot be confirmed. `completion.json` is written only after all theme and window-state
captures succeed.

## Preview.3 upgrade test plan

Run this plan only inside a fresh Windows Sandbox after receiving the final source commit SHA. Map
the preserved preview.2 and candidate preview.3 release directories read-only and a result directory
read-write; never use the host profile or the user's installed application.

1. Record the source SHA and verify the preserved preview.2 `Setup.exe` SHA-256 is
   `02886C636BE7EF183326C4304E78C0418B1DE725AFA04D814739CAE354742EA6`. Stop on any mismatch.
2. Install preview.2 from that `Setup.exe`. In `%LOCALAPPDATA%\MediaMatch`, write deterministic
   sentinel `settings.json` and `undo.json` files with unique text, then hash both files and record
   the hashes.
3. Install preview.3 `Setup.exe` over preview.2. Before launch, confirm that the two sentinel hashes
   are unchanged.
4. Extract the preview.3 `*-win-x64-preview-full.nupkg`. Generate SHA-256 manifests for every
   file under `lib\app` and for the installed current payload under
   `%LOCALAPPDATA%\MediaMatch.Desktop`, allowing only Velopack's expected control files outside
   `lib\app`. Every packaged payload path and hash must match; specifically require `LICENSE.txt`.
5. Launch the installed current `MediaMatch.App.exe` in the guest and run:

   ```powershell
   .\scripts\release\smoke-windows.ps1 `
     -ExePath "$env:LOCALAPPDATA\MediaMatch.Desktop\current\MediaMatch.App.exe" `
     -ReleaseGate
   ```

6. Run `sandbox-visual.ps1` against a published preview.3 payload mapped read-only, and retain all
   PNG, tab-order, and completion JSON files as after evidence.
7. Uninstall MediaMatch from the guest. Verify `%LOCALAPPDATA%\MediaMatch.Desktop` no longer exists
   and verify the `settings.json` and `undo.json` hashes still exactly match the recorded sentinels.
8. Record the preview.2/preview.3 installer hashes, package hash, source SHA, payload-manifest hash,
   UIA result, High Contrast result, screenshot paths, and sentinel before/after hashes in the
   release evidence.

## Windows UI smoke test

Run the UI smoke helper only in Windows Sandbox (`$env:USERNAME` is `WDAGUtilityAccount`) or another
disposable profile/VM.

```powershell
.\scripts\release\smoke-windows.ps1 -ExePath C:\path\to\MediaMatch.App.exe -TimeoutSeconds 30
```

The script fails closed outside Windows Sandbox unless `-DisposableProfileAcknowledged` is passed.
That switch confirms the run uses the CURRENT user's real Windows known folders; it is not profile
isolation. Do not use it on a host profile or a machine containing real MediaMatch settings or undo data.

## UX gate validation

The repository hook `.github/hooks/ux-audit.json` runs deterministic XAML checks after edits and
records a session baseline so pre-existing dirty files are not falsely attributed to the session.
Interactive controls require an explicit `AutomationProperties.Name` or `LabeledBy` under the
MediaMatch review policy, even when they contain visible text. The static pass cannot verify
resolved bindings, accessibility peer behavior, contrast, or the live focus order.
Session-end review records the deterministic result when UI files change. The model-backed
`copilot` reviewer runs only when `MEDIAMATCH_UX_REVIEWER=1` is set; any other value, or none,
skips it. A live UI pass additionally
requires `MEDIAMATCH_UX_TARGET=sandbox` and an explicitly authorized disposable Sandbox;
otherwise shell access is denied, WinApp CLI checks remain **BLOCKED / not verified**, and no
MediaMatch process is launched by the hook worker. The reviewer retains its agent tool allowlist;
these command permissions are not a replacement for an isolated guest or the target-safety rules.

For the explicit Windows 11 validation path, reuse `sandbox-visual.ps1` against a freshly built or
published payload inside Windows Sandbox. The resulting screenshots and UI Automation evidence can
then be supplied to the **UX / Designer Reviewer** session. `windows-latest` in CI is a fail-closed
hosted capture only: it is not equivalent to native Windows 11 interactive-desktop signoff.
