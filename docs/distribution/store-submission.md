# Submit Media Match to the Microsoft Store

This is the short owner runbook for a Store release. Everything before the upload is automated by
[`store-package.yml`](../../.github/workflows/store-package.yml); nothing here calls Partner Center
for you, and no GitHub release submits anything on its own. For the whole release, from `dev` to the
Partner Center upload, follow [How to cut a release](../releasing.md).

## What the automation produces

A manual run of **Store upload package** on `main` builds the unsigned x64 and ARM64 MSIX files,
bundles them, publishes these assets as the workflow artifact `store-assets-<run ID>`, and then runs
the Windows App Certification Kit on both architectures
([`store-wack.yml`](../../.github/workflows/store-wack.yml)). Every file gets a signed build record
that `gh attestation verify <file> --repo swigerb/MediaMatch` checks:

| File | Use |
| --- | --- |
| `MediaMatch-<version>.msixupload` | The package to upload in Partner Center (bundle plus both symbol packages). |
| `MediaMatch-<version>.msixbundle` | The same bundle without symbols. WACK tests the packages inside it. |
| `MediaMatch-<version>-store-listing.zip` | The listing folder: one CSV and the PNG screenshots. Unzip it before importing. |
| `store-build-evidence.json` | The build ledger: source commit, run, identity and SHA-256 of every file. |
| `SHA256SUMS.store.txt` | Checksums of everything above. |

The same listing folder is committed under
[`store-submission/listing-imports`](../../store-submission/listing-imports), so you can also import it
straight from a checkout.

## One-time setup

1. In Partner Center open **Media Match > Product management > Product identity** and copy the
   package name, publisher (`CN=...`), publisher display name, package family name and Store ID.
2. Store them as repository variables. They are public identifiers, not secrets:

   ```powershell
   gh variable set MEDIAMATCH_STORE_PACKAGE_NAME           --body '<Package/Identity/Name>'
   gh variable set MEDIAMATCH_STORE_PUBLISHER              --body 'CN=<Package/Identity/Publisher>'
   gh variable set MEDIAMATCH_STORE_DISPLAY_NAME           --body 'Media Match'
   gh variable set MEDIAMATCH_STORE_PUBLISHER_DISPLAY_NAME --body '<Package/Properties/PublisherDisplayName>'
   gh variable set MEDIAMATCH_STORE_PACKAGE_FAMILY_NAME    --body '<Package family name>'
   gh variable set MEDIAMATCH_STORE_ID                     --body '<12-character Store ID>'
   ```

3. Run the workflow. The build recomputes the package family name from the name and publisher and
   stops on a mismatch, so a mistyped value cannot produce an uploadable package.

   ```powershell
   gh workflow run store-package.yml --repo swigerb/MediaMatch --ref main -f store_version=1.4.0.0
   ```

## Before you submit

1. Set the effective date in [`site/privacy.html`](../../site/privacy.html) (search for `RELEASE DATE`)
   before `dev` goes to `main`, and check the published page afterwards.
2. Check that the **WACK / WACK x64** and **WACK / WACK arm64** jobs of the Store upload package run
   passed. Every
   Store submission needs this. [How to cut a release](../releasing.md#5-check-the-wack-results)
   says how to read a failure and lists the two known results.

## Submit

1. Use the `.msixupload` from that run, and no other build. Verify the listing ZIP against
   `SHA256SUMS.store.txt` and unzip it.
2. In Partner Center open [Media Match](https://partner.microsoft.com/en-US/dashboard/products/9PCSMGZFZ92Q/overview) and choose **Start update** or resume the existing draft. Do not create a new product.
3. **Packages:** upload `MediaMatch-<version>.msixupload`. Confirm that x64 and ARM64 are both listed.
   The first submission used `1.0.0.0`; never overwrite it with a diagnostic build.
4. **Store listings:** keep English (United States) and add German (Germany), Spanish (Spain),
   French (France) and Japanese (Japan). Confirm the language columns match the export.
   Choose **Import listings > Import folder** and select the unzipped `MediaMatch-<version>-store-listing`
   folder (for example `MediaMatch-1.4.0-store-listing`). Check each description, ten shared English screenshots and translated captions before saving.
5. **Properties:** category **Utilities & tools** (no subcategory needed). Select **Yes** for access
   to personal information: paths can contain names and online lookup providers see the IP address.
   Privacy policy URL
   `https://swigerb.github.io/MediaMatch/privacy.html`, website `https://github.com/swigerb/MediaMatch`,
   support contact `https://github.com/swigerb/MediaMatch/issues`. System requirements: Windows 11,
   x64 or ARM64; leave hardware minimums at their defaults. Do not tick "tested to meet accessibility
   guidelines" (no independent accessibility sign-off exists for 1.0).
   From 1.3.0, tick the declaration that the product uses live generative AI, because of the optional
   AI suggestions ([Store Policy 11.16](https://learn.microsoft.com/windows/apps/publish/store-policies)).
6. **Pricing and availability:** Free, all markets, public and discoverable, "Publish as soon as it
   passes certification". No free trial, sale or in-app purchases.
7. **Age ratings:** choose the app (not game) questionnaire and answer from what the app does. It has
   no chat, user-to-user content, ads, purchases, gambling, web browser or location sharing; it reads
   and renames local files and looks up film and TV metadata (titles, episode names, posters) from
   public providers. These answers normally produce the lowest rating (IARC 3+, ESRB Everyone).
   If the questionnaire asks about generative AI, answer yes: the optional AI suggestions return a title
   that a metadata provider must confirm before the app shows it.
8. **Submission options:** paste the restricted-capability explanation and the reviewer notes from
   [the listing guide](store-listing.md), then submit for certification.

After certification, verify a clean Store install and an update from 1.0.0.0, including settings and
history retention on x64 and ARM64. The Store and GitHub builds do not update each other.
