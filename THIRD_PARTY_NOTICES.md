# Third-party notices

MediaMatch's [MIT license](LICENSE) applies to first-party code and documentation.
It does not relicense dependencies, platform components, tools, or third-party
assets. Keep upstream license, copyright, and NOTICE files intact.

## Windows package inventory

The files in [THIRD_PARTY_LICENSES](THIRD_PARTY_LICENSES) preserve the upstream
texts, not rewritten summaries of MIT, BSD, Apache, or platform terms.
[The machine-readable inventory](THIRD_PARTY_LICENSES/package-inventory.json)
records 80 package/version entries from the Windows App, Commands, and CLI dependency
graphs originally captured at upgrade commit
`02cd5ee50173e589516a5de4cb6cb50a931a1dad` and expanded for the META-02
resilience and SQLite dependencies, including the self-contained
Windows x64 runtime and Windows SDK reference pack. The runtime entry was
refreshed from a .NET 11.0.101 self-contained publish to 11.0.1. The inventory
includes direct, transitive, and build-only packages; inclusion does not imply
that every package is redistributed.

Each entry records the package's declared license and copyright metadata,
upstream repository/commit when available, and the retained license/NOTICE
filenames with SHA-256 hashes. Files come from the resolved NuGet package or its
declared upstream commit. Identical texts are shared by hash rather than copied
under every package name. Git preserves their original bytes.

The [direct package policy](THIRD_PARTY_LICENSES/DIRECT_PACKAGE_POLICY.md)
records the license basis and support disposition for every direct package
reference, including test-only dependencies not present in the Windows publish
graph. It identifies the .NET 11 STS end date and the support limitations of
third-party, tooling and file-licensed packages. It is a review record, not a
claim that every package is redistributed or independently supported.

The inventory covers Windows App SDK 2.7.2, .NET runtime 11.0.1,
Microsoft.Extensions 11.0.1/11.1.0, Microsoft.Data.Sqlite 11.0.1,
Polly 8.7.0, SQLite 3.53.4, SQLitePCLRaw 3.0.5,
OpenTelemetry 1.21.0, Serilog 4.4.2,
Scriban 7.6.1, Spectre.Console 0.57.2, System.CommandLine 3.0.1, Velopack 1.2.161, and their resolved
dependencies. The [Windows SDK terms](THIRD_PARTY_LICENSES/WindowsSDK-sdk_license.rtf)
are retained in their original RTF format from the official download referenced
by package metadata.

## Build-only WinUI analyzer

The Windows app references `Microsoft.Windows.SDK.BuildTools.WinUIAnalyzer`
0.8.0 as a `PrivateAssets=all` development dependency. Its restored nuspec
declares the MIT expression and identifies `microsoft/winappCli` commit
`e5cedcc04921f6f74535cf45668292203e439d45`. This analyzer runs during builds
and is not a shipped runtime component, so this metadata does not add an
analyzer payload to the publish notices. It is not part of the package
inventory first captured at `02cd5ee50173e589516a5de4cb6cb50a931a1dad`.

WinUIAnalyzer 0.8.0 reports WUI2003 for the existing
`MediaInfoInspectorDialog` `Pivot` and `PivotItem` controls. The restored
`Microsoft.WindowsAppSDK.WinUI` 2.7.2 reference confirms that both controls
are present in the supported WinUI API surface. The analyzer's XAML
`AdditionalFiles` diagnostics do not honor a file-scoped EditorConfig
exception in this build. WUI2003 therefore remains visible as a warning but is
excluded from warnings-as-errors; the app project does not suppress it.
No analyzer is removed, and every other WUI rule remains build-breaking under
the repository's existing warnings-as-errors policy.

## Metadata attribution

- **TVmaze** — "TV data provided by TVmaze, licensed under CC BY-SA 4.0." ([TVmaze API](https://www.tvmaze.com/api), [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/))
- **TMDB** — "This product uses the TMDB API but is not endorsed or certified by TMDB." ([TMDB](https://www.themoviedb.org/))
- **Wikidata** — "Movie data from Wikidata, available under CC0 1.0 (public domain)." ([Wikidata](https://www.wikidata.org/), [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/))
- **TheTVDB** — "Optional BYOK provider: TheTVDB. Metadata provided by TheTVDB." ([TheTVDB](https://thetvdb.com/))
- **OMDb** — "Optional BYOK provider: OMDb API." ([OMDb API](https://www.omdbapi.com/))
- **AniList** — "Anime data provided by the AniList public API." ([AniList](https://anilist.co/))
- **Jikan (MyAnimeList)** — "Anime episode data provided by Jikan, an unofficial MyAnimeList API." ([Jikan](https://jikan.moe/), [MyAnimeList](https://myanimelist.net/))
- **IMDb Non-Commercial Datasets (optional)** — "Information courtesy of IMDb (https://www.imdb.com). Used with permission for personal/non-commercial use." ([IMDb Non-Commercial Datasets](https://developer.imdb.com/non-commercial-datasets/))
- **NFO** — "Local metadata read from NFO sidecar files." ([MediaMatch](https://github.com/swigerb/MediaMatch))
- **XML** — "Local metadata read from XML sidecar files." ([MediaMatch](https://github.com/swigerb/MediaMatch))
- **AniDB** — "Metadata supplied by AniDB." ([AniDB](https://anidb.net/))

MediaMatch uses Wikidata structured data through the public Action API for
keyless movie identity. Wikidata's structured data is dedicated to the public
domain under [CC0 1.0](https://www.wikidata.org/wiki/Wikidata:Licensing).
This data-source attribution does not change the MediaMatch code license.

This Windows-specific inventory does not certify experimental Uno, NAS,
development-tool, or test-runner distributions. Refresh the inventory when
their actual release payloads or these dependency versions change.

## Distribution status

- Private candidate source `4bd36fd382b9fcb48a97b83deff4192195cc077d` is
  reconciled against the supplied publish payload and full nupkg. The full
  nupkg SHA-256 is `F5CD064FF5A4F6C839531ACFF82379DC901F6731F4F048A6F4F59F7CD9D537CB`.
  The candidate is pending native runtime approval; it is neither published nor
  approved for public release.
- The candidate publish payload contains 327 `.dll` files, 172 `.mui`
  resource files, 53 WinMD metadata files, three executables, and five PRI
  resource files. `MediaMatch.App.deps.json` establishes the resolved package
  graph; native/runtime/native-dependency presence is determined from the actual
  payload, not from build references alone.
- Candidate notices and license text are copied at exact payload bytes into
  the repository notice directory. Payload and `lib/app` nupkg copies were
  verified to match byte-for-byte for the same notice filenames.
- Preview.2 contains the authoritative first-party `LICENSE.txt`. That existing
  draft package has not been modified by this inventory.
- The next publish output must include the notices required by its actual
  redistributed components. Compare that output's resolved graph and runtime
  packs with the inventory, and verify copied notice hashes before packaging.
  This source inventory does not by itself certify a future installer.
- Preserve third-party notices rather than replacing them with MediaMatch's
  first-party license or generic license summaries.

## Metadata data source

TV series and episode metadata retrieved from the
[TVmaze public API](https://www.tvmaze.com/api) is licensed by TVmaze under
[Creative Commons Attribution-ShareAlike 4.0 International](https://creativecommons.org/licenses/by-sa/4.0/).
MediaMatch credits [TVmaze](https://www.tvmaze.com/) as the source in the
application About page and repository documentation. It uses the public,
unauthenticated endpoints and does not use TVmaze's separate premium user API.

## Song identification

Songs without complete tags are identified with [AcoustID](https://acoustid.org/),
whose data is licensed under
[Creative Commons Attribution-ShareAlike 3.0 Unported](https://creativecommons.org/licenses/by-sa/3.0/).
Song details come from the core data of [MusicBrainz](https://musicbrainz.org/),
available under [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/).
MediaMatch doesn't request MusicBrainz genres, which have a noncommercial license.

The fingerprint tool `fpcalc` from
[Chromaprint](https://github.com/acoustid/chromaprint) is not part of any
MediaMatch download. Users install it themselves, and MediaMatch runs it as a
separate program. Chromaprint as a whole is licensed under LGPL 2.1.

## Repository asset provenance

The following records identify where branded assets entered the repository.
Commit provenance does not independently establish third-party reuse rights.

| Asset | Repository provenance |
|---|---|
| `site/assets/media-match-logo.jpg` and `site/assets/media-match-mark.png` | Added in `a35fcf8ee035cf527ff8debed0d2bb284602ad9a`. UX-20 updated the logo tagline to describe matching and organization. |
| `src/MediaMatch.App/Assets/MediaMatch_Logo.png` and `assets/MediaMatch_Logo.png` | Regenerated from `site/assets/media-match-logo.jpg` for the preview.3 branding update; the replaced assets entered the repository in `968b2707ea8fe29c3dfaee8012ea197a721e68d3`. UX-20 updated the tagline to match the site logo. |
| `src/MediaMatch.App/Assets/AppIcon.ico`, `assets/MediaMatch.ico`, and Square/Store/Wide/Splash variants | Regenerated from `site/assets/media-match-mark.png` and `site/assets/media-match-logo.jpg` for the preview.3 branding update; the replaced icon set was generated in `0718ac88d42c20fc70da58513ef0def3e8755a96` |

On December 13, 2026, the maintainer confirmed that the logo and branded assets introduced with
the preview.3 artwork were created with Google Gemini and that the maintainer
owns the resulting output and distribution rights. This confirmation attributes
the assets to their creator and resolves the repository's provenance-rights
question; it is not an independent review or certification of Google's service
terms. Commit `a35fcf8ee035cf527ff8debed0d2bb284602ad9a` remains the source
asset provenance record. No separate third-party font, stock-image, or icon
rights are recorded.

## Clean-room comparison

The mNamer comparison does not authorize copying its code or assets. Any later
reuse requires a separate provenance and license review and retention of its
applicable notices.
