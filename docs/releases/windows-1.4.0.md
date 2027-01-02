# Media Match 1.4.0

> **Using 1.3.0 from GitHub?** Choose **Check for updates** in **Settings**, then **Update now** and **Restart now**. Versions before 1.3.0 can't update from inside the app, so install 1.4.0 yourself once. The Microsoft Store updates the Store edition.

This release fixes what we found while using the app every day: clearer Rename rows and buttons, a Help page with a walkthrough, a better Episodes grid and a tidier **Settings** page.

## Get started with Help

- **Help** in the navigation pane has short articles that you can search.
- **Start the walkthrough** shows you around in 11 steps without changing your files. On a new installation, it starts when Media Match first opens. Press **Esc** to close it.

## Rename

- **Easier rows.** The new name sits next to the original file, and text is centered in every row. Each row shows **Fix match…** and a remove button, and the status is larger and easier to read.
- **Poster preview.** Point at a poster to see a larger preview card.
- **Safe file names.** A row stays checked when only a character in the title was changed to make a valid file name, and the note about it is shown in full.
- **Remove and start over.** The new **Remove** menu takes the checked files off the list (**Ctrl+Delete**) or clears the whole list (**Ctrl+Shift+Delete**). Nothing is deleted from disk.
- **Clear buttons.** **Test Plan**, the file action (**Move**, **Copy** and the others) and **More options (…)** look and act like buttons. Each file action explains what it does, and **Presets** sits on the same row as **Add files**.
- **Tooltips everywhere.** Point at any control or menu item on the Rename page to see what it does.

## Episodes and Subtitles

- **Episodes** shows more details for each series in the search results and lists the episodes of the selected series in a grid. Sort it by any column, filter it, and choose the columns you want with **Columns**. Media Match remembers your choice.
- **Subtitles** has a **Cancel** button (**Esc**) for a slow or large search. The results found so far stay in the list.

## Settings and appearance

- **Font size** in **Settings** now changes the text on every screen, including **Episodes** and **Subtitles**.
- Message bars follow a switch between the light and dark themes right away.
- Each provider under **Providers** says whether it is **Free** or **Paid**. Point at the label for details. Every provider there is free. Under **AI suggestions**, OpenAI and Azure OpenAI are paid and Ollama is free.
- The API key boxes and their buttons line up, and the Movie, Series and Anime pattern boxes are the same width. Narrow windows move the boxes below their labels instead of cutting them off.
- **Naming style** shows which style is active. Choosing a style shows a message under the styles that says it is now active.
- The bottom of the window shows your Media Match version and where it came from, such as Microsoft Store. Select it to open **About**.

## Fixes

- A helper tool path that points at a file that isn't a Windows program no longer makes Windows show "Unsupported 16-Bit Application" and wait for a click. Media Match reports that the tool couldn't start.
- The **Subtitles** tooltip in **Settings** now says that a free OpenSubtitles key allows 5 downloads a day, as [OpenSubtitles documents](https://opensubtitles.tawk.help/article/about-the-api) for apps that don't sign in.

See the [changelog](https://github.com/swigerb/MediaMatch/blob/main/CHANGELOG.md) for details.

## Windows 11 downloads

Choose **x64** or **ARM64**. Run `Setup.exe` to install or update, or extract the portable ZIP to a new folder and run `Media Match.exe`.

**GitHub downloads are unsigned**, so SmartScreen may warn you. Verify your download against `SHA256SUMS.txt` (x64) or `SHA256SUMS.win-arm64.txt` (ARM64). The [Microsoft Store](https://apps.microsoft.com/detail/9PCSMGZFZ92Q) edition is signed by Microsoft.

### Prove a download is genuine

Every file in this release has a signed build record, which proves that the Media Match repository built it. To check a file, install the [GitHub CLI](https://cli.github.com), sign in with `gh auth login` and run:

```powershell
gh attestation verify .\FILENAME --repo swigerb/MediaMatch
```
