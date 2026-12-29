# Folder watching

Settings > **Watch a folder** matches new files in one folder and queues them for review. This page lists the rules that changes to it must keep.

## When it runs

- Only while Media Match is open, also when it is minimized. There is no background service. Files that arrive while the app is closed are found the next time it opens.
- **Start with Windows** opens the app minimized. The GitHub version uses the current user's `Run` key; the Store version uses the startup task in `Package.appxmanifest`.
- Several windows can be open, but only the one that holds `folder-watch.lock` watches.
- Windows desktop app only.

## Finding finished files

`FolderWatcher` looks at the folder every 30 seconds, and less often when a look takes long. It doesn't use change events, because they get lost on network folders, during sleep and when a drive is disconnected.

- Files that are there when watching begins are not new.
- A file is finished after it stayed the same for 60 seconds of watching. Time asleep doesn't count, and after a disconnected drive the wait starts again.
- A file waits while a partial marker such as `.part`, `.crdownload` or `.aria2` is beside it, or while another program can write to it.
- A file with empty parts, or one that was handled before and changed since, can only be reviewed. It is never renamed automatically.
- Hidden, linked and online-only files, samples, and the `_UNPACK_` and `_FAILED_` folders are skipped.
- A download app that writes into the final name and pauses for more than a minute, closes the file and leaves no marker can't be told from a finished download, except by its empty parts. Settings asks users to turn on a separate extension for unfinished files.

`folder-watch.json` in the settings directory remembers handled files. The undo journal tells which files Media Match itself renamed or put back.

## Automatic renames

Off by default. A video is renamed without a review only when it and all files that go along with it have a confident match without warnings, the new names are free, and nothing changed since the match. Everything else waits for a review.

Each video is its own operation, so a failure affects only that video, and each can be reverted on its own in History. When a metadata service is down, matching is tried up to four times before the file is queued without a match.
