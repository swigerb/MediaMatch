using System.Collections.Concurrent;
using System.Diagnostics;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Paths;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;

namespace MediaMatch.App.Services;

/// <summary>The state of folder watching, as Settings shows it.</summary>
public enum FolderWatchStatus
{
    Off,
    Watching,

    /// <summary>The folder or its drive can't be reached now; watching goes on when it is back.</summary>
    FolderUnavailable,

    /// <summary>Another Media Match window does the watching.</summary>
    WatchedElsewhere
}

/// <summary>New results of the watched folder since the last look.</summary>
/// <param name="Waiting">All files that wait for a review.</param>
/// <param name="Renamed">The files that this look renamed automatically.</param>
public sealed record FolderWatchNews(int Waiting, int Renamed);

/// <summary>
/// Watches the chosen folder while the app is open. New files are matched and wait for a review; confident
/// matches are renamed only if the user turned that on. Events are raised on a background thread.
/// </summary>
public sealed class FolderWatchService : IAsyncDisposable, IDisposable
{
    private const int MaxAttempts = 4;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);

    private readonly ISettingsRepository _settingsRepository;
    private readonly IUndoService _undo;
    private readonly IWatchedFileProcessor _processor;
    private readonly MediaMatchPaths _paths;
    private readonly TimeProvider _time;
    private readonly ILogger<FolderWatchService> _logger;
    private readonly FolderWatcher _watcher;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, WatchedFile> _acknowledged = new(PathComparer);
    private readonly Dictionary<string, Evaluation> _evaluations = new(PathComparer);
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private FileStream? _lock;
    private Task _loop = Task.CompletedTask;
    private FolderWatchSettings _settings = new();
    private DateTime? _settingsStamp;
    private DateTime? _journalStamp;
    private IReadOnlyDictionary<string, long?> _renamed = new Dictionary<string, long?>();
    private volatile IReadOnlyList<WatchedFile> _waiting = [];

    /// <summary>Initializes a new instance of the <see cref="FolderWatchService"/> class.</summary>
    public FolderWatchService(
        ISettingsRepository settingsRepository,
        IUndoService undo,
        IWatchedFileProcessor processor,
        MediaMatchPaths paths,
        ILogger<FolderWatchService> logger,
        TimeProvider? time = null)
    {
        _settingsRepository = settingsRepository;
        _undo = undo;
        _processor = processor;
        _paths = paths;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _watcher = new FolderWatcher(Path.Combine(paths.SettingsDirectory, "folder-watch.json"), _time);
    }

    /// <summary>Occurs when <see cref="Status"/> or <see cref="Waiting"/> may have changed.</summary>
    public event Action? Changed;

    /// <summary>Occurs when a look found files to review or renamed some.</summary>
    public event Action<FolderWatchNews>? NewsArrived;

    /// <summary>Occurs when this window begins to watch, before it handles any files.</summary>
    public event Action? WatchingStarted;

    /// <summary>Gets or sets the files on the Rename page, which the user already works on.</summary>
    public Func<Task<IReadOnlyCollection<string>>>? FilesInUse { get; set; }

    /// <summary>Gets the state of watching.</summary>
    public FolderWatchStatus Status { get; private set; }

    /// <summary>Gets the new files that wait for a review.</summary>
    public IReadOnlyList<WatchedFile> Waiting => _waiting;

    /// <summary>Starts watching in the background, now or as soon as the user turns it on.</summary>
    public void Start() => _loop = Task.Run(RunAsync);

    /// <summary>Applies changed settings without waiting for the next look.</summary>
    public void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // A look is already due.
        }
    }

    /// <summary>Takes files off the list, because the user reviews or dismisses them.</summary>
    public void Acknowledge(IEnumerable<WatchedFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        foreach (var file in files)
            _acknowledged[file.Path] = file;
        _waiting = _waiting.Where(file => !_acknowledged.ContainsKey(file.Path)).ToArray();
        Changed?.Invoke();
        Wake();
    }

    /// <summary>Stops watching. A rename that is under way is finished or left to the undo journal.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAny(_loop, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        if (!await _gate.WaitAsync(TimeSpan.Zero).ConfigureAwait(false))
            return;
        try
        {
            SaveAcknowledged();
        }
        finally
        {
            ReleaseLock();
            _gate.Release();
        }
    }

    /// <summary>Stops without waiting for a look that is under way.</summary>
    public void Dispose()
    {
        _stop.Cancel();
        ReleaseLock();
    }

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            var timer = Stopwatch.StartNew();
            await LookAsync(_stop.Token).ConfigureAwait(false);
            // A folder that takes long to read, such as a large network folder, is read less often.
            var pause = timer.Elapsed * 20;
            _watcher.Interval = pause > FolderWatcher.ScanInterval ? pause : FolderWatcher.ScanInterval;
            try
            {
                await _wake.WaitAsync(_watcher.Interval, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Looks at the folder once and handles what is new.</summary>
    internal async Task LookAsync(CancellationToken ct = default)
    {
        var news = default(FolderWatchNews);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            news = await LookCoreAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // Watching must survive anything a single look runs into.
            _logger.LogWarning(ex, "Could not check the watched folder");
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke();
        if (news is not null)
            NewsArrived?.Invoke(news);
    }

    private async Task<FolderWatchNews?> LookCoreAsync(CancellationToken ct)
    {
        await ReloadSettingsAsync(ct).ConfigureAwait(false);
        if (!_settings.Enabled || string.IsNullOrWhiteSpace(_settings.Folder))
        {
            TurnOff();
            return null;
        }

        var isNew = _lock is null;
        if (!TryTakeLock())
        {
            Status = FolderWatchStatus.WatchedElsewhere;
            _waiting = [];
            return null;
        }

        if (isNew)
            WatchingStarted?.Invoke();

        SaveAcknowledged();
        await ReloadRenamedPathsAsync().ConfigureAwait(false);
        var scan = _watcher.Scan(_settings.Folder, _renamed);
        Status = scan.IsAvailable ? FolderWatchStatus.Watching : FolderWatchStatus.FolderUnavailable;
        if (!scan.IsAvailable)
        {
            _waiting = [];
            return null;
        }

        // The window can be closing, and then its thread never answers.
        var inUse = FilesInUse is null
            ? []
            : (await FilesInUse().WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false)).ToHashSet(PathComparer);
        var used = scan.Files.Where(file => inUse.Contains(file.Path)).ToArray();
        if (used.Length > 0)
            _watcher.MarkHandled(used);

        foreach (var path in _evaluations.Keys.Where(path => !File.Exists(path)).ToArray())
            _evaluations.Remove(path);
        var candidates = scan.Files.Except(used).ToArray();
        var now = _time.GetUtcNow();
        var due = candidates
            .Where(file => !_evaluations.TryGetValue(file.Path, out var known) || known.File != file || known.RetryAt <= now)
            .ToArray();
        var added = 0;
        var renamed = 0;
        if (due.Length > 0)
        {
            var settings = await _settingsRepository.LoadAsync(ct).ConfigureAwait(false);
            var results = await _processor.ProcessAsync(due, _watcher, settings, ct).ConfigureAwait(false);
            var handled = new List<WatchedFile>();
            foreach (var (file, result) in due.Zip(results))
            {
                switch (result)
                {
                    case WatchedFileResult.NotFinished:
                        _evaluations.Remove(file.Path);
                        break;
                    case WatchedFileResult.Renamed:
                        renamed++;
                        handled.Add(file);
                        break;
                    case WatchedFileResult.NothingToDo:
                        handled.Add(file);
                        break;
                    default:
                        var attempts = _evaluations.TryGetValue(file.Path, out var known) && known.File == file
                            ? known.Attempts + 1
                            : 1;
                        var retry = result == WatchedFileResult.ServiceUnavailable && attempts < MaxAttempts;
                        _evaluations[file.Path] = new Evaluation(
                            file, attempts, retry ? now + RetryDelay * attempts : null);
                        if (!retry)
                            added++;
                        break;
                }
            }

            if (handled.Count > 0)
            {
                _watcher.MarkHandled(handled);
                foreach (var file in handled)
                    _evaluations.Remove(file.Path);
            }
        }

        _waiting = candidates
            .Where(file => _evaluations.TryGetValue(file.Path, out var known) && known.File == file &&
                known.RetryAt is null && !_acknowledged.ContainsKey(file.Path))
            .ToArray();
        return added > 0 && _waiting.Count > 0 || renamed > 0
            ? new FolderWatchNews(_waiting.Count, renamed)
            : null;
    }

    private void TurnOff()
    {
        Status = FolderWatchStatus.Off;
        _waiting = [];
        _acknowledged.Clear();
        _evaluations.Clear();
        // Files that arrive while watching is off are not new when it is turned on again.
        if (TryTakeLock())
            _watcher.Reset();
        ReleaseLock();
    }

    private void SaveAcknowledged()
    {
        var files = _acknowledged.Values.ToArray();
        if (files.Length == 0)
            return;
        _watcher.MarkHandled(files);
        foreach (var file in files)
        {
            _evaluations.Remove(file.Path);
            _acknowledged.TryRemove(new(file.Path, file));
        }
    }

    private async Task ReloadSettingsAsync(CancellationToken ct)
    {
        // Another Media Match window can change the settings too.
        var stamp = GetStamp(_paths.SettingsFilePath);
        if (_settingsStamp == stamp && stamp is not null)
            return;
        _settings = (await _settingsRepository.LoadAsync(ct).ConfigureAwait(false)).FolderWatch;
        _settingsStamp = stamp;
    }

    private async Task ReloadRenamedPathsAsync()
    {
        var stamp = GetStamp(_paths.UndoJournalPath);
        if (_journalStamp == stamp && stamp is not null)
            return;
        _renamed = FolderWatcher.GetRenamedPaths(
            await _undo.GetJournalAsync(includeUndone: true).ConfigureAwait(false));
        _journalStamp = stamp;
    }

    private static DateTime? GetStamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? file.LastWriteTimeUtc : null;
    }

    // File Explorer opens a new window for each selection; only one of them may watch and rename.
    private bool TryTakeLock()
    {
        if (_lock is not null)
            return true;
        try
        {
            Directory.CreateDirectory(_paths.SettingsDirectory);
            _lock = new FileStream(
                Path.Combine(_paths.SettingsDirectory, "folder-watch.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void ReleaseLock()
    {
        _lock?.Dispose();
        _lock = null;
    }

    private sealed record Evaluation(WatchedFile File, int Attempts, DateTimeOffset? RetryAt);
}
