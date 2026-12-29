# Media Match

Rename and organize movies, TV episodes and anime on Windows 11. Compare each original filename with its proposed name, fix mismatches and apply only the changes you approve.

[Get Media Match from the Microsoft Store](https://apps.microsoft.com/detail/9PCSMGZFZ92Q) · [GitHub downloads](https://github.com/swigerb/MediaMatch/releases/latest) · [What's new in 1.2.0](docs/releases/windows-1.2.0.md) · [Command line](#command-line)

![Rename review showing original files beside their proposed names](store-submission/listing-imports/1.2.0/MediaMatch-1.2.0-store-listing/screenshots/01-rename-review-light.png)

## Downloads

| Windows 11 edition | Install and update | File Explorer menu |
|---|---|---|
| [Microsoft Store](https://apps.microsoft.com/detail/9PCSMGZFZ92Q) | Official version by MightyB. The Store manages installation and updates. | Included |
| GitHub installer | Download the **x64** or **ARM64** `Setup.exe` from [Releases](https://github.com/swigerb/MediaMatch/releases/latest). To update, use **Update now** in **Settings**, or run the new installer. | Included, under **Show more options** |
| Portable ZIP | Extract the matching `Portable.zip` to a new folder that you can change, and run `Media Match.exe`. To update, use **Update now** in **Settings**. | Turn it on in **Settings**, under **Show more options** |

GitHub downloads are **unsigned**. In PowerShell, run `Get-FileHash .\FILENAME` and compare the result with `SHA256SUMS.txt` (x64) or `SHA256SUMS.win-arm64.txt` (ARM64) from the same release. If the hashes differ, don't run the file.

From version 1.3.0, every release file also has a signed build record. It proves that this repository's release workflow built the file. To check it, install the [GitHub CLI](https://cli.github.com), sign in with `gh auth login` and run:

```powershell
gh attestation verify .\FILENAME --repo swigerb/MediaMatch
```

Don't use a GitHub installer to update a Store installation.

### Update the GitHub version

From version 1.3.0, choose **Check for updates** in **Settings**, then **Update now** and **Restart now**. Media Match downloads only what changed when it can, and the full version otherwise. Nothing is downloaded or installed until you choose it. Your settings, history and keys stay, and a failed or cancelled update leaves your version as it was. The first update of a portable ZIP is always a full download.

Versions before 1.3.0 don't have **Update now**, so install 1.3.0 yourself once.

What the app checks before it installs an update:

- It downloads over HTTPS from this repository's GitHub releases.
- The SHA-256 of each download must match the release's update list.
- Every file of a version built from a small download must match the file list in that release.

What it doesn't check: the updates have no publisher signature, because GitHub downloads are unsigned, and the app doesn't check the signed build record. To check a build record yourself, download the files and use the command above.

Media Match follows your Windows display language: English, German, Spanish, French or Japanese. Other languages fall back to English.

## Quick start

1. Open **Rename** and drag in files or folders. Choose **Move** to rename in place or **Copy** to keep the originals. Set an output folder to organize files into a library.
2. Choose **Match**. TVmaze, Wikidata, AniList and Jikan work without API keys. Matching NFO or XML files beside your videos can supply metadata offline.
3. Review the checked rows. Use **Choose match** to compare posters, years and episode details, search by title or select a series for matching episodes. Press **F2** to edit a destination filename.
4. Choose **Test Plan** to check for conflicts without changing files, then **Apply**. To undo, open **History** and revert a session or just the files you select.

## Shell extension

Select files or folders in Windows 11 File Explorer, right-click and choose **Open in Media Match**. Rename scans subfolders and lists each supported file once. It doesn't automatically match or rename anything.

- **Microsoft Store:** the command is in the main right-click menu.
- **GitHub installer:** choose **Show more options** first, or press **Shift+F10**. Setup adds the command and uninstalling removes it. Turn it off with **File Explorer menu** in **Settings**.
- **Portable ZIP:** turn on **File Explorer menu** in **Settings**, and the command appears under **Show more options**. If you move the folder, turn it on again. Turn it off before you delete the folder.

For very large selections, select the containing folder or use smaller batches. You don't need a separate CLI or registry setup.

## More features

- **Naming:** Use Plex or Jellyfin presets, preview a custom format such as `{n} ({y})`, or save your own preset.
- **Review:** Right-click a row to change the match, edit its format or reorder files. Resolve conflicts by editing, skipping, numbering or choosing another folder.
- **Tools:** Browse episodes, find subtitles, verify checksums, filter files and export lists. Install FFmpeg for stream details and tokens such as `{resolution}`, `{vc}`, `{channels}` and `{hdr}`. Media Match finds it on your PATH, or you can choose the files under **Helper tools** in **Settings**.
- **Music:** Songs with a title, artist and album in their tags are named offline. To identify other songs by their sound, install [Chromaprint](https://acoustid.org/chromaprint) (`winget install AcoustID.Chromaprint`) and add your free [AcoustID key](https://acoustid.org/api-key) under **Music** in **Settings**. Media Match sends the sound fingerprint and length of a song, never the song itself.
- **Subtitles:** Add a free [OpenSubtitles](https://www.opensubtitles.com/en/consumers) API key in **Settings**. It allows 100 downloads a day without signing in. Subtitles made for your exact video file are listed first and marked.
- **Media servers:** Connect Plex or Jellyfin in **Settings** and turn on **Refresh after rename** to update the library after each rename.
- **Watch a folder:** Choose your downloads folder in **Settings**. While Media Match is open, also minimized, it matches new files once they have finished downloading and tells you when they are ready to review. Renaming confident matches automatically is a separate choice that is off by default, and you can revert those renames in **History**.
- **AI suggestions:** Optional and off by default. Choose OpenAI, Azure OpenAI or [Ollama](https://ollama.com) in **Settings**, then use **Suggest a match** on a file that didn't match. Media Match sends only the file name, asks you first unless Ollama runs on your PC, and shows only titles that a metadata provider confirms. OpenAI and Azure OpenAI may charge your account.
- **Shortcuts:** Press **F1** for the full list or **Ctrl+Shift+C** to open the command console.

## Command line

The CLI is separate from the desktop installer. See [installation instructions](docs/distribution/cli.md) for Windows x64 and ARM64, Linux x64 and Apple silicon. Preview a movie rename without changing any files:

```powershell
mediamatch rename --path ".\Movies" --pattern "{n} ({y})" --dry-run
```

Use `mediamatch help` to explore commands or see the [automation guide](docs/cli-for-agents.md) for saved plans, JSON output, history and shell completion.

<details>
<summary>Build from source and try the CLI</summary>

Use the [.NET 11 SDK pinned in global.json](global.json). Windows desktop builds also require the Windows SDK. See [MSIX prerequisites](docs/distribution/store-readiness.md#build-contract) for the shell extension.

```powershell
dotnet build src\MediaMatch.App\MediaMatch.App.csproj -p:Platform=x64
dotnet build src\MediaMatch.CLI
dotnet test
```

Try these commands on copies of your files. For offline matching, provide matching NFO or XML sidecars.

```powershell
dotnet run --project src\MediaMatch.CLI -- scan --path "C:\MediaMatch-Offline" --recursive --format json
dotnet run --project src\MediaMatch.CLI -- match --path "C:\MediaMatch-Offline" --recursive --json
dotnet run --project src\MediaMatch.CLI -- match --path "C:\MediaMatch-Offline" --recursive --detect-only --format json
dotnet run --project src\MediaMatch.CLI -- rename --path "C:\MediaMatch-Offline" --pattern "{n} ({y})" --dry-run --format json
dotnet run --project src\MediaMatch.CLI -- config list --format json
```

Save and inspect a plan:

```powershell
dotnet run --project src\MediaMatch.CLI -- rename --path "D:\Incoming" --output "D:\Library" --pattern "{n} ({y})" --save-plan ".\plan.json" --format json
dotnet run --project src\MediaMatch.CLI -- rename --plan ".\plan.json" --dry-run --format json
```

**This command changes files.** Run it only after reviewing the plan and confirming you trust its source.

```powershell
dotnet run --project src\MediaMatch.CLI -- rename --plan ".\plan.json" --yes --format json
```

Live-provider example: look up an exact Wikidata ID over the network.

```powershell
dotnet run --project src\MediaMatch.CLI -- match --path ".\The.Matrix.1999.mkv" --provider Wikidata --provider-id Q83495
```

</details>

<details>
<summary>Metadata providers and attribution</summary>

- [TVmaze](https://www.tvmaze.com/api): TV data provided by TVmaze, licensed under CC BY-SA 4.0. [License](https://creativecommons.org/licenses/by-sa/4.0/)
- [TMDB](https://www.themoviedb.org/): This product uses the TMDB API but is not endorsed or certified by TMDB.
- [Wikidata](https://www.wikidata.org/): Movie data from Wikidata, available under CC0 1.0 (public domain). [License](https://creativecommons.org/publicdomain/zero/1.0/)
- [TheTVDB](https://thetvdb.com/): Optional BYOK provider: TheTVDB. Metadata provided by TheTVDB.
- [OMDb](https://www.omdbapi.com/): Optional BYOK provider: OMDb API.
- [AniList](https://anilist.co/): Anime data provided by the AniList public API.
- [Jikan](https://jikan.moe/): Anime episode data provided by Jikan, an unofficial MyAnimeList API. [MyAnimeList](https://myanimelist.net/)
- [IMDb Non-Commercial Datasets](https://developer.imdb.com/non-commercial-datasets/): Information courtesy of IMDb (https://www.imdb.com). Used with permission for personal/non-commercial use.
- [AniDB](https://anidb.net/): Metadata supplied by AniDB.
- [AcoustID](https://acoustid.org/): Songs identified by sound with AcoustID, licensed under CC BY-SA 3.0. [License](https://creativecommons.org/licenses/by-sa/3.0/)
- [MusicBrainz](https://musicbrainz.org/): Song details from MusicBrainz, available under CC0 1.0 (public domain). [License](https://creativecommons.org/publicdomain/zero/1.0/)
- [MediaMatch](https://github.com/swigerb/MediaMatch): Local metadata read from NFO sidecar files. Local metadata read from XML sidecar files.

</details>

## Windows startup diagnostics

Check `%LOCALAPPDATA%\MediaMatch\logs` or, if logging failed, `%TEMP%\MediaMatch\logging-failures-<PID>.log`. Remove personal paths and filenames before [reporting a problem](https://github.com/swigerb/MediaMatch/issues). Don't share settings files or crash dumps publicly.

[Privacy policy](https://swigerb.github.io/MediaMatch/privacy.html) · [Security policy](SECURITY.md) · [MIT license](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md)
