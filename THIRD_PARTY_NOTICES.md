# Third-Party Notices

This file records third-party packages and notice obligations MediaMatch has
identified. It does not grant rights, replace upstream license text, or treat
MIT as a license for third-party dependencies.

## First-party license

The maintainer selected the MIT License for first-party MediaMatch code and
documentation. The authoritative text is [LICENSE](LICENSE). The package license
expression and About/site/package declarations align to MIT for first-party
metadata. This does not license dependency, vendor, asset, or provider content.

## Direct runtime packages in the Windows application

The following are direct package references with exact resolved versions and
locally verifiable NuGet `.nuspec` metadata. License expressions and upstream
project URLs are retained; they are attribution references, not relicensing.

| Package | Version | Declared license | Source and license reference |
|---|---:|---|---|
| CommunityToolkit.Mvvm | 8.4.2 | MIT | [source](https://github.com/CommunityToolkit/dotnet) / [license](https://licenses.nuget.org/MIT) |
| Microsoft.Extensions.Hosting | 11.0.1 | MIT | [source](https://dot.net/) / [license](https://licenses.nuget.org/MIT) |
| Microsoft.Windows.SDK.BuildTools | 10.0.28000.1721 | See upstream license | [project](https://aka.ms/WinSDKProjectURL) / [license](https://aka.ms/WinSDKLicenseURL) |
| Microsoft.WindowsAppSDK | 1.8.260416003 | See package `license.txt` | [source](https://github.com/microsoft/windowsappsdk) / [package license](https://aka.ms/deprecateLicenseUrl) |
| OpenTelemetry.Extensions.Hosting | 1.15.3 | Apache-2.0 | [source](https://opentelemetry.io/) / [license](https://licenses.nuget.org/Apache-2.0) |
| OpenTelemetry.Instrumentation.Http | 1.15.1 | Apache-2.0 | [source](https://opentelemetry.io/) / [license](https://licenses.nuget.org/Apache-2.0) |
| OpenTelemetry.Instrumentation.Runtime | 1.15.1 | Apache-2.0 | [source](https://opentelemetry.io/) / [license](https://licenses.nuget.org/Apache-2.0) |
| Serilog.Extensions.Hosting | 11.0.1 | Apache-2.0 | [source](https://github.com/serilog/serilog/tree/main/src/Serilog.Extensions.Hosting) / [license](https://licenses.nuget.org/Apache-2.0) |
| Serilog.Sinks.Debug | 3.0.0 | Apache-2.0 | [source](https://github.com/serilog/serilog-sinks-debug) / [license](https://licenses.nuget.org/Apache-2.0) |
| Serilog.Sinks.File | 7.0.0 | Apache-2.0 | [source](https://github.com/serilog/serilog-sinks-file) / [license](https://licenses.nuget.org/Apache-2.0) |
| Velopack | 1.2.0 | MIT | [source](https://github.com/velopack/velopack) / [license](https://licenses.nuget.org/MIT) |

Direct application and infrastructure dependencies also include Scriban 7.2.3
(BSD-2-Clause), `System.IO.Hashing` 11.0.1 (MIT),
`Microsoft.Extensions.Caching.Memory` 11.0.1 (MIT),
`Microsoft.Extensions.Http` 11.0.1 (MIT),
OpenTelemetry 1.15.3 and OpenTelemetry.Api 1.15.3 (Apache-2.0),
Serilog 4.2.0 and Serilog sink/enriching packages (Apache-2.0), and
`System.Security.Cryptography.ProtectedData` 11.0.1 (MIT). Their upstream project
and license URLs are available from the corresponding NuGet package metadata.

## Packaging obligations

- Preview.2 includes the MIT `LICENSE.txt`, but the repository has not yet
  verified a complete third-party notice bundle in the installed payload.
- WindowsAppSDK package metadata requires its own `license.txt` and `NOTICE.txt`;
  the Windows SDK Build Tools license is separate and has no SPDX expression in
  the resolved `.nuspec`.
- Apache-2.0 dependencies require the applicable upstream license and
  `NOTICE`/attribution terms to be retained. MIT and BSD dependencies require
  their copyright and permission notices where redistributed.
- Uno/WinUI, fonts, icons, images, provider assets, and build-tool content require
  package/source-level rights review before a public cross-platform or GUI claim.
- Existing third-party notices must be retained; no package may be presented as
  MIT licensed merely because MediaMatch is MIT licensed.

## First-party and repository asset inventory

The following repository assets have commit provenance, but no third-party
source/license instrument is recorded in the repository for them:

| Asset | Repository provenance | Rights status |
|---|---|---|
| `site/assets/media-match-logo.jpg` | Added in commit `a35fcf8ee035cf527ff8debed0d2bb284602ad9a` as branded site content | Source and third-party reuse rights not documented; no authorization asserted |
| `site/assets/media-match-mark.png` | Added in commit `a35fcf8ee035cf527ff8debed0d2bb284602ad9a` as branded site content | Source and third-party reuse rights not documented; no authorization asserted |
| `src/MediaMatch.App/Assets/MediaMatch_Logo.png` | Added in commit `968b2707ea8fe29c3dfaee8012ea197a721e68d3` | Commit records a branded logo; no third-party source/license instrument or font-source record is documented |
| `src/MediaMatch.App/Assets/AppIcon.ico` and Square/Store/Wide/Splash variants | Generated from `MediaMatch_Logo.png` in commit `0718ac88d42c20fc70da58513ef0def3e8755a96` | Traceable as repository-generated derivatives, but the underlying logo rights remain unverified |

The repository does not record a third-party font, stock image, or icon license
for the branded assets above. They must not be described as licensed or
public-domain assets until their source and terms are established.

## Clean-room boundary

The implementation must not claim or imply reuse, relicensing, or authorization
of third-party source or assets. If rights to an asset cannot be established,
the precise source and license terms must be recorded instead of presenting it
as authorized MediaMatch content.
