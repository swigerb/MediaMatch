# Third-party notices

MediaMatch's [MIT license](LICENSE) applies to first-party code and documentation.
It does not relicense dependencies, platform components, tools, or third-party
assets. Keep upstream license, copyright, and NOTICE files intact.

## Windows package inventory

The files in [THIRD_PARTY_LICENSES](THIRD_PARTY_LICENSES) preserve the upstream
texts, not rewritten summaries of MIT, BSD, Apache, or platform terms.
[The machine-readable inventory](THIRD_PARTY_LICENSES/package-inventory.json)
records 62 package/version entries from the Windows App and CLI dependency
graphs at upgrade commit `02cd5ee50173e589516a5de4cb6cb50a931a1dad`, including
the self-contained Windows x64 runtime and Windows SDK reference pack found in
the publish output. It includes direct, transitive, and build-only packages;
inclusion does not imply that every package is redistributed.

Each entry records the package's declared license and copyright metadata,
upstream repository/commit when available, and the retained license/NOTICE
filenames with SHA-256 hashes. Files come from the resolved NuGet package or its
declared upstream commit. Identical texts are shared by hash rather than copied
under every package name. Git preserves their original bytes.

The inventory covers Windows App SDK 2.7.0, .NET runtime 11.0.0,
Microsoft.Extensions 11.0.1, OpenTelemetry 1.21.0, Serilog 4.4.2,
Scriban 7.6.1, Spectre.Console 0.57.2, Velopack 1.2.161, and their resolved
dependencies. The [Windows SDK terms](THIRD_PARTY_LICENSES/WindowsSDK-sdk_license.rtf)
are retained in their original RTF format from the official download referenced
by package metadata.

Older Windows App SDK 1.8 and OpenTelemetry 1.15.3 notice files remain for earlier
dependency snapshots; the JSON inventory identifies the current upgrade
snapshot. This Windows-specific inventory does not certify experimental Uno,
NAS, development-tool, or test-runner distributions. Refresh the inventory when
their actual release payloads or these dependency versions change.

## Distribution status

- Preview.2 contains the authoritative first-party `LICENSE.txt`. That existing
  draft package has not been modified by this inventory.
- The next publish output must include the notices required by its actual
  redistributed components. Compare that output's resolved graph and runtime
  packs with the inventory, and verify copied notice hashes before packaging.
  This source inventory does not by itself certify a future installer.
- Preserve third-party notices rather than replacing them with MediaMatch's
  first-party license or generic license summaries.

## Repository asset provenance

The following records identify where branded assets entered the repository.
Commit provenance does not independently establish third-party reuse rights.

| Asset | Repository provenance |
|---|---|
| `site/assets/media-match-logo.jpg` and `site/assets/media-match-mark.png` | Added in `a35fcf8ee035cf527ff8debed0d2bb284602ad9a` |
| `src/MediaMatch.App/Assets/MediaMatch_Logo.png` | Added in `968b2707ea8fe29c3dfaee8012ea197a721e68d3` |
| `src/MediaMatch.App/Assets/AppIcon.ico` and Square/Store/Wide/Splash variants | Derived from the app logo in `0718ac88d42c20fc70da58513ef0def3e8755a96` |

No external source or separate font, stock-image, or icon license is recorded
for these branded assets. Maintainer confirmation of their origin and rights
remains part of the distribution review; this inventory asserts neither that
they are third-party works nor that their rights have been independently verified.

## Clean-room comparison

The mNamer comparison does not authorize copying its code or assets. Any later
reuse requires a separate provenance and license review and retention of its
applicable notices.
