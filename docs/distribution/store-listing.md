# Media Match Microsoft Store listing

> [Media Match by MightyB](https://apps.microsoft.com/detail/9PCSMGZFZ92Q) is live
> in the Store. The following listing is for the proposed 1.4.0.0 update, not
> the current Store version.

The source of truth for the five listings is
`store-submission/listing-imports/1.4.0/MediaMatch-1.4.0-store-listing/`: one CSV
with `Field,ID,Type (Type),default,en-us,de-de,es-es,fr-fr,ja-jp` columns.
The listings share ten English UI screenshots under `screenshots/`, each with
localized captions. In Partner Center add the four new languages, then choose
**Store listings > Import listings > Import folder** and select that folder
(unzipped from the release asset, or straight from a checkout). The folder is
checked by `scripts\release\Test-StoreListingFolder.ps1` and by the tests in
`StoreListingFolderTests`. This page explains the choices behind each field.

The field map uses [PodWin's field map](https://github.com/swigerb/PodWin/blob/cc67fcd44274252971e03188270d204d3ee9aaee/docs/distribution/store-listing.md)
as a structural reference only. Do not copy its product identity, URLs, or
claims.

## Listing fields

| Field | Value or decision |
| --- | --- |
| Product name | Media Match — Partner Center takes the name from the package; the CSV repeats it as the title. |
| Publisher display name | MightyB — confirm against Product identity before the first upload. |
| Package identity, Store ID, PFN and version | Supplied by the owner as repository variables; see [Submit Media Match to the Microsoft Store](store-submission.md#one-time-setup). Do not infer values. |
| Short description, description, features, search terms | In the CSV. Plain text, no URLs or HTML. |
| What's new | The 1.4.0 CSV includes `ReleaseNotes` for the Help page and walkthrough, the clearer Rename rows, the **Remove** menu, the command bar buttons and tooltips, the Episodes grid, cancelling a subtitle search, **Font size** and message bars on every screen, the **Free** or **Paid** labels and aligned rows in **Settings**, and the version in the footer. It leaves out **Update now**, which only the GitHub version has. Confirm these on the installed package before submission. The screenshots and captions are the ones from 1.3.0, taken with 1.2.0. Screenshots 01 to 05, 07 and 09 show the older Rename rows, command bar and **Settings** providers; retake them in a later listing-only update. |
| Category | Suggested: Utilities and tools, if available in Partner Center; owner to confirm the exact category and any subcategory. |
| Languages | English (US), German (Germany), Spanish (Spain), French (France) and Japanese (Japan). Windows selects a supported UI language; English is the fallback. Metadata language is separate. |
| Windows requirement | Windows 11 x64 or ARM64. The Store manifest declares `Windows.Desktop` minimum `10.0.22000.0`. |
| Architectures | x64 and native ARM64 in one bundle. |
| Support URL | [Public GitHub issue tracker](https://github.com/swigerb/MediaMatch/issues). The repository and issue tracker are public; the owner must monitor it. Never post private media, paths, logs or credentials in a public issue. |
| Privacy policy URL | `https://swigerb.github.io/MediaMatch/privacy.html`, published from `site/privacy.html` when the project site deploys. The [verification notes](store-privacy-policy.md) record what the policy states and why. |
| Price, markets, audience, discoverability, schedule | Owner decisions in Partner Center. |
| Age rating | Owner completes the rating questionnaire truthfully for the final package; no rating is asserted here. |
| Artwork and screenshots | Real screenshots of the packaged app using fictional media only, at 1920 × 1080 with a caption each. The package supplies the Store logos; no logo override is set. Confirm [packaged-app image requirements](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msix/screenshots-and-images) if they change. |

Screenshots use fictional media matched offline from local NFO files, with
fictional `C:\Media` paths. They show no real titles, personal files or paths,
keys or unreleased features, and no screenshot is reused from another product.
The ten 1920 × 1080 captures, in listing order, are: Rename review (light),
Rename review (dark), Test Plan, a destination conflict, a completed batch,
History revert, the Presets menu, the Filter tool, Settings providers and the
command console. Two cosmetic quirks of the app are visible and are not edited
out: the status bar's ready count includes NFO companion files (for example
"9 source files · Ready to Move 18 files"), and History labels the mixed TV and
movie batch "TV series". Re-capture any screenshot whose app text changes before submission.

## Restricted capability explanation

Draft for owner and certification review: Media Match is a desktop media file
organizer. It needs `runFullTrust` to access the local media paths the user
selects and perform the requested file operations. Users review and confirm
renames; the app records supported operations for undo. Verify this explanation
and all declared capabilities against the final binary and Microsoft's current
requirements. Do not claim `systemAIModels`.

From 1.3.0 the package also declares a startup task (**Start with Windows**, off by default) and a
notification activator (messages about the watched folder). Neither needs another capability.

## Generative AI disclosure

[Store Policy 11.16](https://learn.microsoft.com/windows/apps/publish/store-policies) applies to the
optional AI suggestions. The description says that they use generative AI. The owner also declares
it in Partner Center. The support URL, the public issue tracker, is where users report a bad suggestion.
Suggestions are off by default, and the app shows only titles that a metadata provider confirms.

## Reviewer notes draft

Adapt these steps only after testing the exact submission package on the target
architectures. No account or API key should be needed for the keyless flow.

1. Use a disposable folder containing a synthetic, empty file named
   `Breaking.Bad.S01E01.1080p.mkv`; do not use personal media.
2. Right-click the file in Windows 11 File Explorer and select **Open in Media Match**.
   Confirm the file appears once in **Rename** without any automatic matching or changes.
   Choose **Match** to match as a TV episode using TVmaze
   with network access. The result depends on provider availability.
3. Review the proposed name. Confirm the file is unchanged before applying,
   then explicitly apply the rename.
4. Open rename history and undo the operation. Confirm the original name is
   restored. Keep the folder writable and avoid path collisions.

If the provider is unavailable, the match is ambiguous, or the package differs
from these steps, record the result and correct the notes before submission.
AI suggestions need the user's own service and are off by default, so reviewers can skip them. AI, music
workflows and native acceptance are not release-wide qualified; do not present them as guaranteed
listing features. Store and GitHub builds do not
update one another; migration and coexistence have not been qualified.

## Owner release gate

The owner reviews the listing, policy, privacy URL, screenshots, age rating,
price, markets and timing; confirms the product identity, exact package
versions and hashes against `store-build-evidence.json`; and checks that both
WACK jobs of the Store upload package run passed
([How to cut a release](../releasing.md#5-check-the-wack-results)).
Only after explicit approval may the owner manually complete the
[MSIX submission](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msix/create-app-submission)
and private account and agreement steps. No GitHub release triggers submission.
After publication verify the catalog version, installation, and the update
from 1.0.0.0 on both architectures.
