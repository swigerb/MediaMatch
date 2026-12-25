# Media Match 1.1.2

- **Review match** shows each candidate's year, network, country, status and poster after an automatic match, so shows with the same name are easy to tell apart.
- **Local IMDb index** updates show two steady progress bars: one for the download and one for indexing. Screen readers announce each 10% of the download and each indexing stage instead of every update. Keyboard focus stays on the index buttons when you start, cancel or finish an update.
- Screen readers announce when files finish loading, are removed or are cleared on **Rename**, and when a match finishes.
- On **Subtitles**, **Use Loaded Files** and **Use source folder** are available only when they can act, and screen readers explain why. The download hint is no longer repeated when it hasn't changed.
- Loading hundreds of files is faster and no longer freezes the window.
- **Settings** shows each provider key's saved status and last test result as colored status pills, and the provider cards take less space.
- The OpenSubtitles key test no longer reports every key as valid. It checks the key without using one of your downloads.
- After each subtitle download, Media Match shows how many OpenSubtitles downloads you have left. At the daily limit it says so instead of showing a generic error. Without an OpenSubtitles account login, the limit is 100 downloads a day.
- OpenSubtitles downloads no longer fail when the subtitle's file name has no extension. Subtitles are always saved as SubRip (`.srt`).
- **Rename** has a **Clear list** command under **More options** that removes every file from the list. Your files aren't changed.
- The GitHub builds now follow your Windows display language in English, German, Spanish, French and Japanese, like the Store edition.

## Windows 11 downloads

Choose **x64** or **ARM64**. Run `Setup.exe` to install or update, or extract the portable ZIP to a new folder and run `Media Match.exe`. GitHub builds are unsigned, so SmartScreen may warn you. Verify your download against `SHA256SUMS.txt` (x64) or `SHA256SUMS.win-arm64.txt` (ARM64).

The Microsoft Store manages updates for the Store edition. Only that edition registers the File Explorer command.
