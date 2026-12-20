# Media Match Microsoft Store listing draft

> **Draft, not a live listing.** The Microsoft Store is the planned official
> Windows channel; the name is reserved under MightyB. Nothing here authorizes
> submission or publication. The owner must approve the copy against the exact
> qualified package and complete the outstanding fields.

This field map uses [PodWin's field map](https://github.com/swigerb/PodWin/blob/cc67fcd44274252971e03188270d204d3ee9aaee/docs/distribution/store-listing.md)
as a structural reference only. Do not copy its product identity, URLs, or
claims.

## Listing fields

| Field | Draft or decision |
| --- | --- |
| Product name | Media Match — confirm the exact reserved display name in Partner Center. |
| Publisher display name | MightyB — confirm for this product. |
| Package identity, Store ID, PFN and version | Owner confirmation required; see [Store readiness](store-readiness.md#confirm-the-reserved-product-identity). Do not infer values. |
| Short description | Review and organize media filenames with metadata-assisted matching. |
| Description | Media Match helps you review and rename media files on Windows. Select files, match titles against available metadata sources, review proposed names, and apply changes you confirm. Undo is available for recorded rename operations when the original paths remain available. Online matching depends on the selected provider and network; some providers require your own credentials. |
| Features | Media file matching; proposed-name review; confirmed rename operations; recorded rename history and undo; keyless TVMaze episode and Wikidata movie lookup; local NFO/XML matching. Confirm each against the submission package. |
| Category | Suggested: Utilities and tools, if available in Partner Center; owner to confirm the exact category and any subcategory. |
| Search terms | media organizer; file renamer; movie; TV; metadata. Owner to confirm. |
| Listing language | English draft; confirm supported UI and listing languages against the exact package. No other localization is claimed. |
| Windows requirement | Windows 11 is the intended supported desktop target; native acceptance remains pending. The current manifest declares `Windows.Desktop` minimum `10.0.17763.0`; this is not proof of support on earlier Windows. Confirm the final package floor and actual supported systems. |
| Architectures | x64 and native ARM64 planned, subject to package qualification and owner approval ([#246](https://github.com/swigerb/MediaMatch/issues/246), [#247](https://github.com/swigerb/MediaMatch/issues/247)). |
| Support URL | Candidate: [public GitHub issue tracker](https://github.com/swigerb/MediaMatch/issues). The repository and issue tracker are public; owner must confirm this is the support channel and monitor it. Never post private media, paths, logs or credentials in a public issue. |
| Privacy policy URL | Not established. The [draft policy](store-privacy-policy.md) is not an approved or published policy URL. Owner must review, publish at an accessible stable URL, and verify it before submission. |
| Price, markets, audience, discoverability, schedule | Owner decisions; do not assume Partner Center defaults are approved. |
| Age rating | Owner completes the rating questionnaire truthfully for the final package; no rating is asserted here. |
| Artwork and screenshots | Owner-approved Media Match artwork and real screenshots of the exact packaged app are pending. Confirm usage rights, required logos and current [packaged-app image requirements](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msix/screenshots-and-images). |

Use synthetic media and fictional paths for screenshots. Include representative
selection, review and undo views only if those views work in the qualified
package. Remove names, personal files, paths, keys and unreleased features. Do
not reuse another product's screenshots.

## Restricted capability explanation

Draft for owner and certification review: Media Match is a desktop media file
organizer. It needs `runFullTrust` to access the local media paths the user
selects and perform the requested file operations. Users review and confirm
renames; the app records supported operations for undo. Verify this explanation
and all declared capabilities against the final binary and Microsoft's current
requirements. Do not claim `systemAIModels`.

## Reviewer notes draft

Adapt these steps only after testing the exact submission package on the target
architectures. No account or API key should be needed for the keyless flow.

1. Use a disposable folder containing a synthetic, empty file named
   `Breaking.Bad.S01E01.1080p.mkv`; do not use personal media.
2. Launch Media Match, add the file and match as a TV episode using TVMaze
   with network access. The result depends on provider availability.
3. Review the proposed name. Confirm the file is unchanged before applying,
   then explicitly apply the rename.
4. Open rename history and undo the operation. Confirm the original name is
   restored. Keep the folder writable and avoid path collisions.

If the provider is unavailable, the match is ambiguous, or the package differs
from these steps, record the result and correct the notes before submission.
AI, music workflows and native acceptance are not release-wide qualified; do
not present them as guaranteed listing features. Store and GitHub builds do not
update one another; migration and coexistence have not been qualified.

## Owner release gate

The owner reviews the listing, policy, privacy URL, screenshots, age rating,
price, markets and timing; confirms the product identity, exact package
versions and hashes; and reviews qualification evidence from #246 and #247.
Only after explicit approval may the owner manually complete the
[MSIX submission](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msix/create-app-submission)
and private account and agreement steps. No GitHub release triggers submission.
After certification and owner-authorized publication, verify the real public
product URL, publisher, installation and Store updates before adding a Store
link or badge to install guidance.
