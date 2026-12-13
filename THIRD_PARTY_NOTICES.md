# Third-party notices

MediaMatch's [MIT license](LICENSE) applies to first-party code and documentation.
It does not relicense dependencies, platform components, tools, or third-party
assets. Keep upstream license, copyright, and NOTICE files intact.

## Package-source licenses

The files in [THIRD_PARTY_LICENSES](THIRD_PARTY_LICENSES) preserve the upstream
texts from the resolved NuGet packages listed below. These files, not a rewritten
summary of MIT, BSD, or Apache terms, are the applicable license references.

| Package | Version | Retained source files |
|---|---|---|
| CommunityToolkit.Mvvm | 8.4.2 | [License.md](THIRD_PARTY_LICENSES/CommunityToolkit.Mvvm-8.4.2-License.md), [ThirdPartyNotices.txt](THIRD_PARTY_LICENSES/CommunityToolkit.Mvvm-8.4.2-ThirdPartyNotices.txt) |
| Microsoft.WindowsAppSDK | 1.8.260416003 | [license.txt](THIRD_PARTY_LICENSES/Microsoft.WindowsAppSDK-1.8.260416003-license.txt), [NOTICE.txt](THIRD_PARTY_LICENSES/Microsoft.WindowsAppSDK-1.8.260416003-NOTICE.txt) |
| OpenTelemetry | 1.15.3 | [LICENSE.TXT](THIRD_PARTY_LICENSES/OpenTelemetry-1.15.3-LICENSE.TXT), [THIRD-PARTY-NOTICES.TXT](THIRD_PARTY_LICENSES/OpenTelemetry-1.15.3-THIRD-PARTY-NOTICES.TXT) |
| OpenTelemetry.Api | 1.15.3 | [LICENSE.TXT](THIRD_PARTY_LICENSES/OpenTelemetry.Api-1.15.3-LICENSE.TXT), [THIRD-PARTY-NOTICES.TXT](THIRD_PARTY_LICENSES/OpenTelemetry.Api-1.15.3-THIRD-PARTY-NOTICES.TXT) |

This is a partial, version-specific inventory, not proof of complete notice
coverage for a publish output. Dependency upgrades require refreshing it against
the resolved and redistributed package graph, including transitive dependencies,
self-contained runtimes, and applicable platform notices.

Other direct dependencies currently include Microsoft.Extensions packages,
System.IO.Hashing, System.Security.Cryptography.ProtectedData, and Velopack
(MIT); Scriban (BSD-2-Clause); and Serilog and OpenTelemetry components
(Apache-2.0). Their package-specific copyright and license/NOTICE files must be
included when their code is redistributed. The Windows SDK Build Tools have
separate [license terms](https://aka.ms/WinSDKLicenseURL); a build-only dependency
is not automatically part of the shipped application.

## Distribution status

- Preview.2 contains the authoritative first-party `LICENSE.txt`. That existing
  draft package has not been modified by this inventory.
- The next publish output must include the notices required by its actual
  redistributed components. The files above alone do not establish completeness.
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
