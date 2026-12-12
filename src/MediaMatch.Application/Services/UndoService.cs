using System.Text.Json;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.Services;

/// <summary>
/// Maintains a rolling journal of rename operations in %LOCALAPPDATA%/MediaMatch/undo.json.
/// Supports undoing the most recent operations by reversing the file moves.
/// </summary>
public sealed class UndoService : IUndoService
{
    private const int MaxEntries = 100;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly IFileSystem _fileSystem;
    private readonly ILogger<UndoService> _logger;
    private readonly string _journalPath;
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="UndoService"/> class.
    /// </summary>
    /// <param name="fileSystem">The file system abstraction for move operations.</param>
    /// <param name="logger">Optional logger instance.</param>
    /// <param name="journalPath">Optional custom path for the undo journal file.</param>
    public UndoService(
        IFileSystem fileSystem,
        ILogger<UndoService>? logger = null,
        string? journalPath = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        _fileSystem = fileSystem;
        _logger = logger ?? NullLogger<UndoService>.Instance;

        _journalPath = journalPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MediaMatch",
            "undo.json");
    }

    /// <inheritdoc />
    public async Task RecordAsync(IReadOnlyList<UndoEntry> entries)
        => await RecordAsync(entries, Guid.NewGuid(), default).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task RecordAsync(
        IReadOnlyList<UndoEntry> entries,
        Guid sessionId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0) return;

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var journal = await LoadJournalAsync().ConfigureAwait(false);
            var effectiveSessionId = sessionId == Guid.Empty ? Guid.NewGuid() : sessionId;
            journal.AddRange(entries.Select(entry => entry with
            {
                EntryId = entry.EntryId == Guid.Empty ? Guid.NewGuid() : entry.EntryId,
                SessionId = effectiveSessionId,
                DestinationLength = entry.DestinationLength ??
                    _fileSystem.GetFileArtifactIdentity(entry.NewPath)?.Length,
                DestinationLastWriteTimeUtc = entry.DestinationLastWriteTimeUtc ??
                    _fileSystem.GetFileArtifactIdentity(entry.NewPath)?.LastWriteTimeUtc
            }));

            // Keep only the most recent MaxEntries
            if (journal.Count > MaxEntries)
            {
                journal = journal.Skip(journal.Count - MaxEntries).ToList();
            }

            await SaveJournalAsync(journal).ConfigureAwait(false);
            _logger.LogInformation("Recorded {Count} undo entries ({Total} total)", entries.Count, journal.Count);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<int> UndoAsync(int count = 1, CancellationToken ct = default)
    {
        if (count <= 0) return 0;

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var journal = await LoadJournalAsync().ConfigureAwait(false);
            if (journal.Count == 0) return 0;

            int toUndo = Math.Min(count, journal.Count);
            int undone = 0;
            var failedIndexes = new HashSet<int>();
            var succeededIndexes = new HashSet<int>();

            try
            {
                // Undo from most recent backwards
                for (int i = journal.Count - 1; i >= journal.Count - toUndo; i--)
                {
                    ct.ThrowIfCancellationRequested();
                    if (TryUndoEntry(journal[i]).Success)
                    {
                        undone++;
                        succeededIndexes.Add(i);
                    }
                    else
                        failedIndexes.Add(i);
                }
            }
            catch (OperationCanceledException)
            {
                await SaveJournalAsync(journal
                    .Where((_, index) => !succeededIndexes.Contains(index))
                    .ToList()).ConfigureAwait(false);
                throw;
            }

            // Keep failed entries in the journal so they can be retried; remove only successful ones.
            var remaining = new List<UndoEntry>(journal.Count);
            for (int i = 0; i < journal.Count; i++)
            {
                bool wasInRange = i >= journal.Count - toUndo;
                if (!wasInRange || failedIndexes.Contains(i))
                    remaining.Add(journal[i]);
            }
            await SaveJournalAsync(remaining).ConfigureAwait(false);

            return undone;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<int> UndoAsync(Guid sessionId, CancellationToken ct = default)
        => (await UndoSessionAsync(sessionId, ct).ConfigureAwait(false)).SucceededCount;

    /// <inheritdoc />
    public async Task<UndoSessionResult> UndoSessionAsync(
        Guid sessionId,
        CancellationToken ct = default)
    {
        if (sessionId == Guid.Empty)
            throw new ArgumentException("Session id is required.", nameof(sessionId));

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var journal = await LoadJournalAsync().ConfigureAwait(false);
            var selected = journal
                .Select((entry, index) => (entry, index))
                .Where(candidate => candidate.entry.SessionId == sessionId)
                .OrderByDescending(candidate => candidate.index)
                .ToList();

            var failedIndexes = new HashSet<int>();
            var succeededIndexes = new HashSet<int>();
            var results = new List<UndoEntryResult>(selected.Count);
            try
            {
                foreach (var (_, index) in selected)
                {
                    ct.ThrowIfCancellationRequested();
                    var result = TryUndoEntry(journal[index]);
                    results.Add(result);
                    if (result.Success)
                        succeededIndexes.Add(index);
                    else
                        failedIndexes.Add(index);
                }
            }
            catch (OperationCanceledException)
            {
                await SaveJournalAsync(journal
                    .Where((_, index) => !succeededIndexes.Contains(index))
                    .ToList()).ConfigureAwait(false);
                throw;
            }

            if (selected.Count > 0)
            {
                var selectedIndexes = selected
                    .Select(candidate => candidate.index)
                    .ToHashSet();
                var remaining = journal
                    .Where((_, index) =>
                        !selectedIndexes.Contains(index) || failedIndexes.Contains(index))
                    .ToList();
                await SaveJournalAsync(remaining).ConfigureAwait(false);
            }

            return new UndoSessionResult(results);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task ClearAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await SaveJournalAsync([]).ConfigureAwait(false);
            _logger.LogInformation("Undo history cleared without modifying files");
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> CanUndoAsync()
    {
        var journal = await LoadJournalAsync().ConfigureAwait(false);
        return journal.Count > 0;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UndoEntry>> GetJournalAsync()
    {
        var journal = await LoadJournalAsync().ConfigureAwait(false);
        journal.Reverse();
        return journal;
    }

    private UndoEntryResult TryUndoEntry(UndoEntry entry)
    {
        try
        {
            if (!_fileSystem.FileExists(entry.NewPath))
            {
                const string reason = "Destination is missing.";
                _logger.LogWarning("Cannot undo {Path}: {Reason}", entry.NewPath, reason);
                return Result(entry, false, reason);
            }

            if (entry.DestinationLength is not null &&
                entry.DestinationLastWriteTimeUtc is not null)
            {
                var current = _fileSystem.GetFileArtifactIdentity(entry.NewPath);
                if (current is null ||
                    current.Length != entry.DestinationLength ||
                    current.LastWriteTimeUtc != entry.DestinationLastWriteTimeUtc)
                {
                    const string reason = "Destination changed after it was created.";
                    _logger.LogWarning("Cannot undo {Path}: {Reason}", entry.NewPath, reason);
                    return Result(entry, false, reason);
                }
            }

            if (entry.Action == RenameAction.Move)
            {
                if (_fileSystem.FileExists(entry.OriginalPath))
                    return Result(entry, false, "Original path is no longer free.");

                var dir = Path.GetDirectoryName(entry.OriginalPath);
                if (!string.IsNullOrEmpty(dir))
                    _fileSystem.CreateDirectory(dir);

                _fileSystem.MoveFile(entry.NewPath, entry.OriginalPath);
                _logger.LogInformation("Undid move: {New} -> {Original}", entry.NewPath, entry.OriginalPath);
                return Result(entry, true, "Moved destination back to the original path.");
            }

            if (entry.Action is RenameAction.Copy
                or RenameAction.Hardlink
                or RenameAction.Symlink
                or RenameAction.Reflink
                or RenameAction.Clone)
            {
                if (entry.DestinationLength is null ||
                    entry.DestinationLastWriteTimeUtc is null)
                    return Result(
                        entry,
                        false,
                        "Destination identity was not recorded; unsafe to delete.");

                _fileSystem.DeleteFile(entry.NewPath);
                _logger.LogInformation(
                    "Removed {Action} destination while preserving original: {New}",
                    entry.Action,
                    entry.NewPath);
                return Result(entry, true, "Removed the unchanged destination; original preserved.");
            }

            return Result(entry, false, $"Action '{entry.Action}' is not undoable.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to undo rename for {Path}", entry.NewPath);
            return Result(entry, false, $"Undo failed: {ex.Message}");
        }
    }

    private static UndoEntryResult Result(UndoEntry entry, bool success, string reason) =>
        new(entry.EntryId, entry.OriginalPath, entry.NewPath, success, reason);

    private async Task<List<UndoEntry>> LoadJournalAsync()
    {
        try
        {
            if (!File.Exists(_journalPath))
                return [];

            var json = await File.ReadAllTextAsync(_journalPath).ConfigureAwait(false);
            return JsonSerializer.Deserialize<List<UndoEntry>>(json, JsonOptions) ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load undo journal, starting fresh");
            return [];
        }
    }

    private async Task SaveJournalAsync(List<UndoEntry> journal)
    {
        var dir = Path.GetDirectoryName(_journalPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(journal, JsonOptions);
        var tempPath = _journalPath + ".tmp";
        await File.WriteAllTextAsync(tempPath, json).ConfigureAwait(false);
        File.Move(tempPath, _journalPath, overwrite: true);
    }
}
