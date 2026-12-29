using System.Text.Json;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.Services;

/// <summary>A finished new file in the watched folder.</summary>
/// <param name="Path">The full path.</param>
/// <param name="Length">The size when the download was found to be finished.</param>
/// <param name="LastWriteTimeUtc">The write time when the download was found to be finished.</param>
/// <param name="NeedsReview">
/// Whether the file must never be renamed automatically, because it was seen before in another state or
/// parts of it are still empty.
/// </param>
public sealed record WatchedFile(string Path, long Length, DateTime LastWriteTimeUtc, bool NeedsReview);

/// <summary>The outcome of one look at the watched folder.</summary>
/// <param name="IsAvailable">Whether the folder could be read; a disconnected drive can come back.</param>
/// <param name="Files">Every finished file that has not been handled yet.</param>
public sealed record FolderScan(bool IsAvailable, IReadOnlyList<WatchedFile> Files);

/// <summary>
/// Finds new media files in one folder and waits until their download has finished. It looks at the
/// folder repeatedly instead of using change events, because those get lost on network folders, during
/// sleep and when a drive is disconnected. Files that were there when watching began, and files that
/// were handled, are remembered on disk. Not safe for concurrent calls.
/// </summary>
public sealed class FolderWatcher
{
    /// <summary>The time between two looks at the folder.</summary>
    public static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(30);

    /// <summary>How long a file must stay the same, while it is being watched, to count as finished.</summary>
    public static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(60);

    // A file system may round write times, and FAT drives shift them by an hour with daylight saving.
    private static readonly TimeSpan TimeTolerance = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RecentWrite = TimeSpan.FromMinutes(10);
    private const int ForgetMissingAfterDays = 90;

    // Download apps keep one of these beside, or at the end of, the name of an unfinished file.
    private static readonly string[] PartialSuffixes =
    [
        ".part", ".partial", ".crdownload", ".download", ".opdownload", ".!qb", ".!ut", ".!bt", ".bc!",
        ".aria2", ".tmp", ".temp", ".filepart", ".unconfirmed", ".dtapart", ".jc!", ".st"
    ];

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly EnumerationOptions Enumeration = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        // Links could lead out of the folder or in circles. Offline files are only in the cloud:
        // reading them would download them.
        AttributesToSkip = FileAttributes.System | FileAttributes.Hidden |
            FileAttributes.ReparsePoint | FileAttributes.Offline
    };

    private readonly string _statePath;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Dictionary<string, Tracked> _tracked = new(PathComparer);
    private State? _state;
    private DateTimeOffset _lastScan;

    /// <summary>Initializes a new instance of the <see cref="FolderWatcher"/> class.</summary>
    /// <param name="statePath">The file that remembers which files were handled.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Optional logger for diagnostics.</param>
    public FolderWatcher(string statePath, TimeProvider? time = null, ILogger<FolderWatcher>? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(statePath);
        _statePath = statePath;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<FolderWatcher>.Instance;
    }

    /// <summary>Gets or sets the planned time between two looks, which tells a pause such as sleep apart.</summary>
    public TimeSpan Interval { get; set; } = ScanInterval;

    /// <summary>Looks at the folder once.</summary>
    /// <param name="folder">The watched folder.</param>
    /// <param name="renamed">
    /// The paths where Media Match itself put a file or put one back, with the size of the file if known.
    /// Those files are not new.
    /// </param>
    public FolderScan Scan(string folder, IReadOnlyDictionary<string, long?> renamed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(renamed);
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

        List<FileInfo> media;
        HashSet<string> names;
        try
        {
            var directory = new DirectoryInfo(folder);
            if (!directory.Exists)
                return Unavailable();

            media = [];
            names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in directory.EnumerateFiles("*", Enumeration))
            {
                if (MediaFileDiscovery.IsVideoOrMusic(file.Name) && !IsIgnored(folder, file.FullName))
                    media.Add(file);
                else if (PartialSuffixes.Any(suffix => file.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
                    names.Add(file.FullName);
            }

            // A drive that disappears during the look would make files seem to be gone.
            directory.Refresh();
            if (!directory.Exists)
                return Unavailable();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogInformation(ex, "The watched folder can't be read now");
            return Unavailable();
        }

        var now = _time.GetUtcNow();
        // Time that passed during sleep says nothing about a download that sleep interrupted.
        var elapsed = now - _lastScan;
        if (elapsed < TimeSpan.Zero || elapsed > Interval * 2)
        {
            elapsed = TimeSpan.Zero;
            foreach (var (path, unsettled) in _tracked.Where(pair => pair.Value.Ready is null).ToArray())
                _tracked[path] = unsettled with { StableFor = TimeSpan.Zero };
        }

        _lastScan = now;
        _state ??= Load();
        if (_state is null || !PathComparer.Equals(_state.Folder, folder))
        {
            _tracked.Clear();
            _state = Begin(folder, media, names, now);
            Save();
            return new FolderScan(true, []);
        }

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var changed = false;
        var present = new HashSet<string>(PathComparer);
        var ready = new List<WatchedFile>();
        foreach (var file in media)
        {
            try
            {
                var path = file.FullName;
                present.Add(path);
                if (_state.Files.TryGetValue(path, out var handled) && handled.Matches(file))
                {
                    changed |= handled.Seen != today;
                    _state.Files[path] = handled with { Seen = today };
                    _tracked.Remove(path);
                    continue;
                }

                if (renamed.TryGetValue(path, out var length) && (length ?? file.Length) == file.Length)
                {
                    _state.Files[path] = Handled.From(file, today);
                    _tracked.Remove(path);
                    changed = true;
                    continue;
                }

                // Windows updates the folder's copy of the size late, so ask for the file itself.
                file.Refresh();
                if (!file.Exists)
                    continue;

                if (!_tracked.TryGetValue(path, out var tracked) || !tracked.Matches(file) ||
                    HasPartialMarker(path, names) || file.Length == 0)
                {
                    _tracked[path] = new Tracked(file.Length, file.LastWriteTimeUtc, TimeSpan.Zero, null);
                    continue;
                }

                tracked = tracked with { StableFor = tracked.StableFor + elapsed };
                if (tracked.Ready is null && tracked.StableFor >= SettleTime &&
                    TryCheckContent(path, file.Length, out var hasEmptyParts))
                {
                    tracked = tracked with
                    {
                        Ready = new WatchedFile(
                            path, file.Length, file.LastWriteTimeUtc, handled is not null || hasEmptyParts)
                    };
                }

                _tracked[path] = tracked;
                if (tracked.Ready is { } finished)
                    ready.Add(finished);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // One unreadable file must not hide the others. The next look tries again.
                _logger.LogDebug(ex, "Could not look at a file in the watched folder");
            }
        }

        foreach (var path in _tracked.Keys.Where(path => !present.Contains(path)).ToArray())
            _tracked.Remove(path);
        // A reverted rename brings a file back, so a missing file is remembered for a while.
        foreach (var (path, entry) in _state.Files
                     .Where(pair => pair.Value.Seen.AddDays(ForgetMissingAfterDays) < today && !present.Contains(pair.Key))
                     .ToArray())
        {
            _state.Files.Remove(path);
            changed = true;
        }

        if (changed)
            Save();
        return new FolderScan(true, ready);
    }

    /// <summary>Remembers files, so that they aren't offered again unless they change.</summary>
    public void MarkHandled(IEnumerable<WatchedFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (_state is null)
            return;

        var today = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
        foreach (var file in files)
        {
            _state.Files[file.Path] = new Handled(file.Length, file.LastWriteTimeUtc, today);
            _tracked.Remove(file.Path);
        }

        Save();
    }

    /// <summary>Gets the paths where completed and reverted renames left a file, for <see cref="Scan"/>.</summary>
    public static IReadOnlyDictionary<string, long?> GetRenamedPaths(IEnumerable<UndoEntry> journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        var paths = new Dictionary<string, long?>(PathComparer);
        foreach (var entry in journal.Where(entry =>
                     !entry.IsAddedFile &&
                     entry.State is not (UndoEntryState.Failed or UndoEntryState.RolledBack)))
        {
            if (entry.State != UndoEntryState.Undone)
                paths[Path.GetFullPath(entry.NewPath)] = entry.DestinationLength;
            // After a move, a file at the old path is a new download.
            if (entry.State != UndoEntryState.Committed || entry.Action != RenameAction.Move)
                paths[Path.GetFullPath(entry.OriginalPath)] = entry.DestinationLength;
        }

        return paths;
    }

    /// <summary>
    /// Forgets the folder. When watching starts again, the files that are there by then are not new.
    /// </summary>
    public void Reset()
    {
        _state = null;
        _tracked.Clear();
        _lastScan = default;
        try
        {
            File.Delete(_statePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not reset the watched folder");
        }
    }

    /// <summary>Gets whether a finished file is still the same and nothing is writing to it.</summary>
    public static bool IsStillFinished(WatchedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        try
        {
            var current = new FileInfo(file.Path);
            return current.Exists &&
                current.Length == file.Length &&
                IsSameTime(current.LastWriteTimeUtc, file.LastWriteTimeUtc) &&
                !HasPartialMarker(file.Path) &&
                TryCheckContent(file.Path, file.Length, out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Gets whether a file that goes along with a video, such as a subtitle, looks finished. Such files
    /// aren't followed from look to look, so this relies on the last write being a while ago.
    /// </summary>
    public bool IsCompanionFinished(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists &&
                _time.GetUtcNow().UtcDateTime - file.LastWriteTimeUtc >= SettleTime &&
                !HasPartialMarker(path) &&
                TryCheckContent(path, file.Length, out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private FolderScan Unavailable()
    {
        // A download can have been cut off, so every file has to settle again.
        _tracked.Clear();
        _lastScan = default;
        return new FolderScan(false, []);
    }

    private static State Begin(string folder, List<FileInfo> media, HashSet<string> partial, DateTimeOffset now)
    {
        var state = new State { Folder = folder };
        foreach (var file in media)
        {
            var isDownloading = HasPartialMarker(file.FullName, partial) ||
                now.UtcDateTime - file.LastWriteTimeUtc < RecentWrite &&
                !TryCheckContent(file.FullName, file.Length, out _);
            if (!isDownloading)
                state.Files[file.FullName] = Handled.From(file, DateOnly.FromDateTime(now.UtcDateTime));
        }

        return state;
    }

    private static bool IsIgnored(string folder, string path)
    {
        var relative = Path.GetRelativePath(folder, path);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileNameWithoutExtension(parts[^1]);
        return parts[..^1].Any(part =>
                part.StartsWith("_UNPACK_", StringComparison.OrdinalIgnoreCase) ||
                part.StartsWith("_FAILED_", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("sample", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("samples", StringComparison.OrdinalIgnoreCase)) ||
            name.Equals("sample", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("-sample", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".sample", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasPartialMarker(string path, HashSet<string> partial) =>
        partial.Count > 0 && PartialNames(path).Any(partial.Contains);

    private static bool HasPartialMarker(string path) => PartialNames(path).Any(File.Exists);

    // Both "Movie.mkv.part" and Firefox's older "Movie.part" mean that Movie.mkv isn't finished.
    private static IEnumerable<string> PartialNames(string path) =>
        PartialSuffixes.SelectMany(suffix => new[] { path + suffix, Path.ChangeExtension(path, suffix) });

    /// <summary>
    /// Opens the file in a way that fails while anything can still write to it, and samples it for empty
    /// parts: some download apps reserve the full size first and fill it in any order.
    /// </summary>
    private static bool TryCheckContent(string path, long expectedLength, out bool hasEmptyParts)
    {
        const int Samples = 16;
        hasEmptyParts = false;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0);
            if (stream.Length != expectedLength)
                return false;

            var buffer = new byte[4096];
            if (expectedLength < buffer.Length * Samples)
                return true;

            for (var sample = 0; sample < Samples && !hasEmptyParts; sample++)
            {
                stream.Position = (expectedLength - buffer.Length) / (Samples - 1) * sample;
                stream.ReadExactly(buffer);
                hasEmptyParts = buffer.AsSpan().IndexOfAnyExcept((byte)0) < 0;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsSameTime(DateTime left, DateTime right)
    {
        var difference = (left - right).Duration();
        return difference <= TimeTolerance ||
            (difference - TimeSpan.FromHours(1)).Duration() <= TimeTolerance;
    }

    private State? Load()
    {
        try
        {
            if (!File.Exists(_statePath))
                return null;
            var saved = JsonSerializer.Deserialize<State>(File.ReadAllBytes(_statePath));
            return saved is { Folder.Length: > 0, Files: not null }
                ? new State { Folder = saved.Folder, Files = new(saved.Files, PathComparer) }
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // Starting over is safe: every file that is there now counts as known.
            _logger.LogWarning(ex, "Could not read the state of the watched folder; starting over");
            return null;
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_statePath))!);
            var temporary = _statePath + ".tmp";
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(_state));
            File.Move(temporary, _statePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The files stay known until the app closes.
            _logger.LogWarning(ex, "Could not save the state of the watched folder");
        }
    }

    private sealed class State
    {
        public string Folder { get; set; } = string.Empty;

        public Dictionary<string, Handled> Files { get; set; } = new(PathComparer);
    }

    private sealed record Handled(long Length, DateTime LastWriteTimeUtc, DateOnly Seen)
    {
        public static Handled From(FileInfo file, DateOnly seen) => new(file.Length, file.LastWriteTimeUtc, seen);

        public bool Matches(FileInfo file) =>
            Length == file.Length && IsSameTime(LastWriteTimeUtc, file.LastWriteTimeUtc);
    }

    private sealed record Tracked(long Length, DateTime LastWriteTimeUtc, TimeSpan StableFor, WatchedFile? Ready)
    {
        // While a download runs, even a tiny change counts.
        public bool Matches(FileInfo file) => Length == file.Length && LastWriteTimeUtc == file.LastWriteTimeUtc;
    }
}
