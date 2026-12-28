# Media Match 1.2.0

## Rename

- **One card for each rename.** See the poster or media type, the source file, the new name, the active action and the status together. A conflict offers **Edit filename** and **Skip** first and the other choices under **Resolve**.
- **Line up episodes yourself.** After you send episodes to **Rename**, move files and episodes independently: drag either side of a card, use its move button, or press Alt+Up or Alt+Down. Episodes without a file stay visible.
- **Several episodes in one file.** The name has the full range and every title, such as `S01E01-E03 - Pilot & Cat's in the Bag & ...`.
- **Mixed batches.** Rename movies, TV episodes and anime together when they have different library folders. The batch is reviewed, applied and undone as a whole.
- **More pattern tokens:** `{tmdbid}`, `{imdbid}`, `{tvdbid}`, `{tvmazeid}`, `{vf}`, `{vc}`, `{ac}`, `{channels}` and `{edition}`. A missing ID is left out together with its label.
- **Suggest available name** fills in the next free name when the one you typed is taken.

## Companion files and folders

- Subtitles, metadata and artwork are renamed only with the video they really belong to. A file that could belong to two videos stays where it is. Turn this off with **Subtitles, metadata and artwork** in **Settings**.
- **Remove empty source folders** in **Settings** clears the folders that a move leaves empty. It's off by default, and undo recreates them.

## Providers

- Anime lookups with AniList work again, and a provider that doesn't answer in time no longer stops the match.
- **Settings** shows when a provider's last lookup failed. A rejected key that isn't saved has one clear status.
- The local IMDb index card shows what it is doing and asks before it stops. It also says whether an installed index is kept.
- **Subtitles** asks for the OpenSubtitles key as soon as you open it.

## Easier to read

- Failures are explained in your language, without command-line options.
- Dialogs, match cards and long buttons wrap at large text sizes instead of being cut off.

The CLI has the same naming, companion file and mixed batch features, with `--companions` and `--remove-empty-folders`. See the [changelog](https://github.com/swigerb/MediaMatch/blob/main/CHANGELOG.md) for details.

## Windows 11 downloads

Choose **x64** or **ARM64**. Run `Setup.exe` to install or update, or extract the portable ZIP to a new folder and run `Media Match.exe`. GitHub builds are unsigned, so SmartScreen may warn you. Verify your download against `SHA256SUMS.txt` (x64) or `SHA256SUMS.win-arm64.txt` (ARM64).

The Microsoft Store manages updates for the Store edition. Only that edition registers the File Explorer command.
