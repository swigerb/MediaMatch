# Media Match 1.3.0

> **Using 1.2.0 or earlier from GitHub?** Install 1.3.0 yourself once. Those versions can't update from inside the app. The Microsoft Store updates the Store edition.

## Match and rename

- **Watch a folder.** Choose your downloads folder in **Settings**. While Media Match is open or minimized, it matches new files once they have finished downloading and tells you when they are ready to review. **Rename confident matches automatically** is off by default, and you can revert those renames in **History**.
- **See matches as they arrive.** A large folder fills in row by row, and up to four files are matched at once.
- **Rename songs** that have a title, artist and album in their tags. They go to their own **Music folder**. To identify other songs by their sound, install Chromaprint (`fpcalc`) and add your free AcoustID key under **Music** in **Settings**.
- **AI suggestions.** Files that match nothing can have a **Suggest a match** button. It is off by default, sends only the file name, and shows only titles that a metadata provider confirms.
- **Keep matching when a service is down.** Media Match skips it for a short time, names it and goes on with the others.
- **Files with their own NFO or XML file** are matched without going online.

## Look after your library

- **Find missing episodes** on the **Episodes** page lists the aired episodes that your TV library lacks.
- **Save posters, backgrounds and NFO files** beside renamed videos, with names that Plex, Jellyfin and Kodi use. Files that already exist are never replaced, and **History** can remove the added ones.
- **Refresh Plex and Jellyfin** after each rename. Connect them under **Media servers** in **Settings**.
- **Exact subtitles.** Subtitles made for your exact video file come first and are marked.

## Features that need your own key or tool

Everything else works without them.

| Feature | What you need |
|---|---|
| Posters and backgrounds | Your own TMDB API key |
| Subtitles | A free OpenSubtitles API key |
| AI suggestions | An OpenAI or Azure OpenAI key, which may cost money, or Ollama |
| Plex and Jellyfin refresh | A Plex token or a Jellyfin API key |
| Songs identified by sound | Chromaprint (`winget install AcoustID.Chromaprint`) and a free AcoustID key |
| Video details, such as `{resolution}`, and thumbnails | FFmpeg, found by itself or chosen under **Helper tools** in **Settings** |

## Update from inside the app

The GitHub installer and the portable ZIP can now update themselves. For every version after this one, choose **Check for updates** in **Settings**, then **Update now** and **Restart now**. Media Match downloads only what changed when it can. Your settings, history and keys stay.

Updates come from this repository over HTTPS and are checked against the release's published SHA-256 values. They have no publisher signature, and the app doesn't check the signed build record described below.

## File Explorer menu in every download

- **GitHub installer:** select files or folders in File Explorer, right-click and choose **Show more options > Open in Media Match**. Setup adds the command and uninstalling removes it.
- **Portable ZIP:** turn on **File Explorer menu** in **Settings** to add the same command.
- Prefer a shorter menu? Turn off **File Explorer menu** in **Settings**. Later installers keep your choice.

The Microsoft Store edition still has the command in the main right-click menu.

## Smaller and faster

The app opens about a quarter to a third sooner, and the x64 portable ZIP is about 20 MB smaller.

The command line has the same song naming, missing episodes, artwork and media server features. See the [changelog](https://github.com/swigerb/MediaMatch/blob/main/CHANGELOG.md) for details.

## Windows 11 downloads

Choose **x64** or **ARM64**. Run `Setup.exe` to install or update, or extract the portable ZIP to a new folder and run `Media Match.exe`.

**GitHub downloads are unsigned**, so SmartScreen may warn you. Verify your download against `SHA256SUMS.txt` (x64) or `SHA256SUMS.win-arm64.txt` (ARM64). The [Microsoft Store](https://apps.microsoft.com/detail/9PCSMGZFZ92Q) edition is signed by Microsoft.

### Prove a download is genuine

Every file in this release has a signed build record, which proves that the Media Match repository built it. To check a file, install the [GitHub CLI](https://cli.github.com), sign in with `gh auth login` and run:

```powershell
gh attestation verify .\FILENAME --repo swigerb/MediaMatch
```
