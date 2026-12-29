# Media Match 1.2.1

## File Explorer menu in every download

- **GitHub installer:** select files or folders in File Explorer, right-click and choose **Show more options > Open in Media Match**. Setup adds the command and uninstalling removes it.
- **Portable ZIP:** turn on **File Explorer menu** in **Settings** to add the same command.
- Prefer a shorter menu? Turn off **File Explorer menu** in **Settings**. Later installers keep your choice.

The Microsoft Store edition still has the command in the main right-click menu.

## Update from inside the app

The GitHub installer and the portable ZIP can now update themselves. In **Settings**, choose **Check for updates**, then **Update now**. Media Match downloads only what changed when it can, usually a few MB instead of more than 100 MB. Choose **Restart now** when you're ready. Your settings, history and keys stay.

**Coming from 1.2.0 or earlier?** Those versions don't have the button, so install this version yourself once. Later versions can then update from inside the app.

Updates come from this repository over HTTPS and are checked against the release's published SHA-256 values. They have no publisher signature, and the app doesn't check the signed build record described below.

## Windows 11 downloads

Choose **x64** or **ARM64**. Run `Setup.exe` to install or update, or extract the portable ZIP to a new folder and run `Media Match.exe`. GitHub builds are unsigned, so SmartScreen may warn you. Verify your download against `SHA256SUMS.txt` (x64) or `SHA256SUMS.win-arm64.txt` (ARM64).

### Prove a download is genuine

Every file in this release has a signed build record, which proves that the Media Match repository built it. To check a file, install the [GitHub CLI](https://cli.github.com), sign in with `gh auth login` and run:

```powershell
gh attestation verify .\FILENAME --repo swigerb/MediaMatch
```

The Microsoft Store manages updates for the Store edition.
