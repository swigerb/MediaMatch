# Build the unsigned Media Match Store package (#246)

**The name is already reserved under MightyB. Do not reserve another product.**
The reviewed values in `scripts/release/store-identity.json` are deliberately
empty. The manifest in source is a local-validation template, not an upload
identity. Do not edit it to associate a product or copy identifiers from PodWin.

## What the owner supplies

In a reviewed commit, copy the exact **nonsecret** values from the existing
Media Match [product identity](https://learn.microsoft.com/windows/apps/publish/view-app-identity-details):
reserved display name, package name, publisher, publisher display name, package
family name and Store ID. Set `version` to the approved `Major.Minor.Build.0`;
set `previousVersion` to the highest prior Store version (explicit `0.0.0.0`
for a confirmed first submission). The family name must match the name and
publisher. The version must increase. These are consistency checks, not a way
to discover a reservation or prove ownership. No account, secret or certificate
is used.

## Run from a fresh checkout on Windows x64

Use PowerShell 7, Git, the SDK selected by `global.json` and access to the
repository's approved NuGet feed. Supply the **reviewed full commit SHA**,
not a moving branch. Start with no old intermediates under `src`; choose a
new, private output directory outside source or under ignored `artifacts`.

```powershell
# Before approval: same two Release builds and archive round trip, placeholders only.
.\scripts\release\pack-store-upload.ps1 -SourceSha <reviewed-sha> -LocalValidation

# After approval, in a fresh checkout: fails before restore/output if identity is missing.
.\scripts\release\pack-store-upload.ps1 -SourceSha <reviewed-sha>
```

Default output: `artifacts\store-review\<run-id>\output`. Only a successful
reserved run produces `MediaMatch.msixupload`; a rehearsal produces
`LOCAL-VALIDATION-ONLY.zip` and a distinctly named placeholder bundle. Never
submit a rehearsal or use a directory without its final `verification.json`
as evidence. Store build versioning is
independent of Velopack. `pack-store.ps1 -LocalValidation -RuntimeIdentifier
win-x64` (or `win-arm64`) remains the fast single-package diagnostic.

Both builds use `pack-store.ps1` with a staged manifest. The local template is
never overwritten. The pinned Windows SDK MakeAppx combines the two packages.
Verification reopens the wrapper, compares the enclosed bundle to the SDK
output by SHA-256, then compares each embedded package to its original build.
It checks the bundle's identity, version and exact member list, the native PE
apphosts, runtime targets, assets, license/notices and absence of direct updates.
Keep `verification.json` with the two packages, bundle and wrapper: it records
the run, SHA, identity, versions and four digests without machine paths.

The Store-only qualification floor is Windows 11 24H2 (build 26100), the
app's compile target, rather than advertising Windows 10 1809 on the strength
of a project minimum. This is a conservative packaging bound, **not** a
clean-machine runtime result. The self-contained app declares only
`runFullTrust` for its desktop file renaming and configured local tools.
The CLI and unsigned `MediaMatch.Desktop` update channels do not consume this configuration.

**Symbols:** the review upload deliberately omits `.appxsym`. Microsoft's
[manual upload format](https://learn.microsoft.com/windows/msix/package/packaging-uwp-apps#create-your-app-package-upload-file-manually)
permits this; no Store symbol-based crash analytics will be available. The
SDK symbol target is disabled explicitly, so a missing `mspdbcmf.exe` cannot
silently change the upload. If symbols are required later, review the public
PDB toolchain and change the archive allowlist and tests together.

The manual `store-package.yml` check runs the same command and records only
verification metadata in the Actions summary. This is a **public** repository:
it does not upload binaries as Actions artifacts, attach them to a release or
send them to Partner Center. Use the local command to retain private outputs.
