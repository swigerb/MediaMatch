using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Paths;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.Services;

/// <summary>
/// Maintains an atomic, write-ahead journal of file organization operations and supports undoing them.
/// </summary>
public sealed class UndoService : IUndoService, IUndoJournalService, IDisposable
{
    private static readonly TimeSpan JournalLockTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MutationLeaseReleaseDelay = TimeSpan.FromMilliseconds(20);
    private const int MutationLeaseProbeAttempts = 10;
    private static readonly ConcurrentDictionary<Guid, byte> ActiveMutationLeases = new();
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<UndoService> _logger;
    private readonly string _journalPath;
    private readonly string _journalLockPath;
    private readonly IMutationBoundary? _mutationBoundary;
    private readonly IFileIdentityProvider? _fileIdentityProvider;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly object _mutationLeaseSync = new();
    private readonly Guid _mutationLeaseId = Guid.NewGuid();
    private MutationLease? _mutationLease;
    private bool _disposed;

    /// <summary>Initializes an undo service.</summary>
    public UndoService(
        IFileSystem fileSystem,
        ILogger<UndoService>? logger = null,
        string? journalPath = null,
        IMutationBoundary? mutationBoundary = null,
        IFileIdentityProvider? fileIdentityProvider = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        _fileSystem = fileSystem;
        _logger = logger ?? NullLogger<UndoService>.Instance;
        _mutationBoundary = mutationBoundary;
        _fileIdentityProvider = fileIdentityProvider;
        _journalPath = journalPath ?? new MediaMatchPaths().UndoJournalPath;
        _journalLockPath = _journalPath + ".lock";
    }

    /// <inheritdoc />
    public Task RecordAsync(IReadOnlyList<UndoEntry> entries) =>
        RecordAsync(entries, Guid.NewGuid());

    /// <inheritdoc />
    public async Task RecordAsync(
        IReadOnlyList<UndoEntry> entries,
        Guid sessionId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var recordable = entries
            .Where(entry => !IsSameFileDestination(
                entry.OriginalPath,
                entry.NewPath,
                entry.Action))
            .ToList();
        if (recordable.Count == 0)
            return;

        await WithJournalLockAsync(async () =>
        {
            var journal = await LoadJournalAsync().ConfigureAwait(false);
            var effectiveSessionId = sessionId == Guid.Empty ? Guid.NewGuid() : sessionId;

            foreach (var input in recordable)
            {
                var identity = _fileSystem.GetFileArtifactIdentity(input.NewPath);
                var normalized = input with
                {
                    EntryId = input.EntryId == Guid.Empty ? Guid.NewGuid() : input.EntryId,
                    SessionId = effectiveSessionId,
                    DestinationLength = input.DestinationLength ?? identity?.Length,
                    DestinationCreationTimeUtc =
                        input.DestinationCreationTimeUtc ?? identity?.CreationTimeUtc,
                    DestinationLastWriteTimeUtc =
                        input.DestinationLastWriteTimeUtc ?? identity?.LastWriteTimeUtc,
                    State = UndoEntryState.Committed,
                    StateReason = null,
                    MutationLeaseId = null
                };

                var duplicate = journal.FindIndex(existing =>
                    existing.SessionId == effectiveSessionId &&
                    PathsReferToSameFile(
                        existing.OriginalPath,
                        normalized.OriginalPath,
                        normalized.Action) &&
                    PathsReferToSameFile(
                        existing.NewPath,
                        normalized.NewPath,
                        normalized.Action) &&
                    existing.Action == normalized.Action &&
                    existing.State is UndoEntryState.Pending or UndoEntryState.Committed);

                if (duplicate >= 0)
                {
                    journal[duplicate] = normalized with
                    {
                        EntryId = journal[duplicate].EntryId,
                        DisplacedPath = input.DisplacedPath ?? journal[duplicate].DisplacedPath,
                        DisplacedSha256 =
                            input.DisplacedSha256 ?? journal[duplicate].DisplacedSha256,
                        CreatedContentSha256 =
                            input.CreatedContentSha256 ?? journal[duplicate].CreatedContentSha256,
                        CreatedDirectories =
                            input.CreatedDirectories ?? journal[duplicate].CreatedDirectories,
                        RemovedDirectories =
                            input.RemovedDirectories ?? journal[duplicate].RemovedDirectories,
                        UnitId = input.UnitId == Guid.Empty ? journal[duplicate].UnitId : input.UnitId
                    };
                }
                else
                {
                    journal.Add(normalized);
                }
            }

            await SaveJournalAsync(journal).ConfigureAwait(false);
            _logger.LogInformation(
                "Recorded {Count} committed undo entries ({Total} total)",
                recordable.Count,
                journal.Count);
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<Guid> RecordPendingAsync(
        UndoEntry entry,
        Guid sessionId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (IsSameFileDestination(
                entry.OriginalPath,
                entry.NewPath,
                entry.Action))
        {
            throw new InvalidOperationException(
                "A same-file destination is not an undoable mutation.");
        }

        if (sessionId == Guid.Empty)
            throw new ArgumentException("Session id is required.", nameof(sessionId));

        var entryId = entry.EntryId == Guid.Empty ? Guid.NewGuid() : entry.EntryId;
        EnsureMutationLease();
        await WithJournalLockAsync(async () =>
        {
            var journal = await LoadJournalAsync().ConfigureAwait(false);
            if (journal.Any(existing => existing.EntryId == entryId))
                throw new InvalidOperationException($"Undo entry '{entryId}' is already journaled.");

            journal.Add(entry with
            {
                EntryId = entryId,
                SessionId = sessionId,
                DestinationLength = null,
                DestinationCreationTimeUtc = null,
                DestinationLastWriteTimeUtc = null,
                State = UndoEntryState.Pending,
                StateReason = "Mutation pending.",
                MutationLeaseId = _mutationLeaseId
            });
            await SaveJournalAsync(journal).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);

        return entryId;
    }

    /// <inheritdoc />
    public Task CommitAsync(
        Guid entryId,
        long? destinationLength,
        DateTime? destinationLastWriteTimeUtc,
        CancellationToken ct = default,
        DateTime? destinationCreationTimeUtc = null,
        IReadOnlyList<string>? createdDirectories = null) =>
        UpdateEntryAsync(
            entryId,
            entry => entry with
            {
                DestinationLength = destinationLength,
                DestinationCreationTimeUtc = destinationCreationTimeUtc,
                DestinationLastWriteTimeUtc = destinationLastWriteTimeUtc,
                State = UndoEntryState.Committed,
                StateReason = null,
                MutationLeaseId = null,
                CreatedDirectories = createdDirectories is null
                    ? entry.CreatedDirectories
                    : [.. createdDirectories]
            },
            ct);

    /// <inheritdoc />
    public Task RecordRemovedDirectoriesAsync(
        Guid entryId,
        IReadOnlyList<string> removedDirectories,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(removedDirectories);
        return UpdateEntryAsync(
            entryId,
            entry => entry with { RemovedDirectories = [.. removedDirectories] },
            ct);
    }

    /// <inheritdoc />
    public Task MarkFailedAsync(
        Guid entryId,
        string reason,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return UpdateEntryAsync(
            entryId,
            entry => entry with
            {
                State = UndoEntryState.Failed,
                StateReason = reason,
                MutationLeaseId = null
            },
            ct);
    }

    /// <inheritdoc />
    public Task MarkRolledBackAsync(Guid entryId, CancellationToken ct = default) =>
        UpdateEntryAsync(
            entryId,
            entry => entry with
            {
                State = UndoEntryState.RolledBack,
                StateReason = "Rolled back after a later batch failure.",
                MutationLeaseId = null
            },
            ct);

    /// <inheritdoc />
    public Task MarkUndoingAsync(Guid entryId, CancellationToken ct = default)
    {
        EnsureMutationLease();
        return UpdateEntryAsync(
            entryId,
            entry => entry with
            {
                State = UndoEntryState.Undoing,
                StateReason = "Undo mutation pending.",
                MutationLeaseId = _mutationLeaseId
            },
            ct);
    }

    /// <inheritdoc />
    public Task MarkUndoneAsync(Guid entryId, CancellationToken ct = default) =>
        UpdateEntryAsync(
            entryId,
            entry => entry with
            {
                State = UndoEntryState.Undone,
                StateReason = "Undo completed.",
                MutationLeaseId = null
            },
            ct);

    /// <inheritdoc />
    public Task MarkRollbackPendingAsync(Guid entryId, CancellationToken ct = default)
    {
        EnsureMutationLease();
        return UpdateEntryAsync(
            entryId,
            entry => entry with
            {
                State = UndoEntryState.RollbackPending,
                StateReason = "Rollback mutation pending.",
                MutationLeaseId = _mutationLeaseId
            },
            ct);
    }

    /// <inheritdoc />
    public Task MarkRollbackFailedAsync(
        Guid entryId,
        string reason,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return UpdateEntryAsync(
            entryId,
            entry => entry with
            {
                State = UndoEntryState.RollbackFailed,
                StateReason = reason,
                MutationLeaseId = null
            },
            ct);
    }

    /// <inheritdoc />
    public async Task<int> UndoAsync(int count = 1, CancellationToken ct = default)
    {
        if (count <= 0)
            return 0;

        return _mutationBoundary is null
            ? await UndoCoreAsync(count, ct).ConfigureAwait(false)
            : await _mutationBoundary
                .ExecuteAsync(token => UndoCoreAsync(count, token), ct)
                .ConfigureAwait(false);
    }

    private async Task<int> UndoCoreAsync(int count, CancellationToken ct)
    {
        return await WithJournalLockAsync(async () =>
        {
            var journal = await LoadJournalAsync().ConfigureAwait(false);
            var selected = journal
                .Select((entry, index) => (entry, index))
                .Where(candidate => IsUndoable(candidate.entry.State))
                .OrderByDescending(candidate => candidate.index)
                .Take(count)
                .ToList();
            var succeeded = 0;
            var results = new List<UndoEntryResult>(selected.Count);
            // This call must release its own lease even if persisting the final state fails.
            using var mutationLease = selected.Count > 0 ? CreateMutationLease(Guid.NewGuid()) : null;

            foreach (var (entry, index) in selected)
            {
                ct.ThrowIfCancellationRequested();
                var undoing = entry with
                {
                    State = UndoEntryState.Undoing,
                    StateReason = "Undo mutation pending.",
                    MutationLeaseId = mutationLease!.Id
                };
                journal[index] = undoing;
                await SaveJournalAsync(journal).ConfigureAwait(false);

                var attempt = TryUndoEntry(undoing);
                var result = attempt.Result;
                var recovered = RefuseSameFileUndoOrReconcile(
                    undoing,
                    result,
                    attempt.MutationAttempted,
                    entry.State);
                if (recovered.State == UndoEntryState.Undone)
                    result = Result(
                        undoing,
                        true,
                        "Undo completed; the filesystem state was verified.");
                else if (result.Success)
                    recovered = recovered with
                    {
                        State = UndoEntryState.Undone,
                        StateReason = "Undo completed."
                    };
                else
                    recovered = recovered with { StateReason = result.Reason };

                results.Add(result);
                journal[index] = recovered;
                await SaveJournalAsync(journal).ConfigureAwait(false);

                if (result.Success)
                    succeeded++;
            }

            return succeeded;
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> UndoAsync(Guid sessionId, CancellationToken ct = default) =>
        (await UndoSessionAsync(sessionId, ct).ConfigureAwait(false)).SucceededCount;

    /// <inheritdoc />
    public async Task<UndoSessionResult> UndoSessionAsync(
        Guid sessionId,
        CancellationToken ct = default)
    {
        return await UndoSessionScopeAsync(
                sessionId,
                selectedEntryIds: null,
                ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<UndoSessionResult> UndoSessionAsync(
        Guid sessionId,
        IReadOnlyCollection<Guid> entryIds,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entryIds);
        var selectedEntryIds = entryIds.ToArray();
        if (selectedEntryIds.Length == 0)
            throw new ArgumentException(
                "At least one entry id is required; an empty selection never reverts a session.",
                nameof(entryIds));
        if (selectedEntryIds.Any(entryId => entryId == Guid.Empty))
            throw new ArgumentException("Entry ids must be stable identities.", nameof(entryIds));
        if (selectedEntryIds.Distinct().Count() != selectedEntryIds.Length)
            throw new ArgumentException("Entry ids must be unique.", nameof(entryIds));

        return await UndoSessionScopeAsync(
                sessionId,
                selectedEntryIds,
                ct)
            .ConfigureAwait(false);
    }

    private async Task<UndoSessionResult> UndoSessionScopeAsync(
        Guid sessionId,
        IReadOnlyCollection<Guid>? selectedEntryIds,
        CancellationToken ct)
    {
        if (sessionId == Guid.Empty)
            throw new ArgumentException("Session id is required.", nameof(sessionId));

        return _mutationBoundary is null
            ? await UndoSessionCoreAsync(
                    sessionId,
                    selectedEntryIds,
                    ct)
                .ConfigureAwait(false)
            : await _mutationBoundary
                .ExecuteAsync(
                    token => UndoSessionCoreAsync(
                        sessionId,
                        selectedEntryIds,
                        token),
                    ct)
                .ConfigureAwait(false);
    }

    private async Task<UndoSessionResult> UndoSessionCoreAsync(
        Guid sessionId,
        IReadOnlyCollection<Guid>? selectedEntryIds,
        CancellationToken ct)
    {
        return await WithJournalLockAsync(async () =>
        {
            var journal = await LoadJournalAsync().ConfigureAwait(false);
            var selected = SelectSessionEntries(
                journal,
                sessionId,
                selectedEntryIds);
            var results = new List<UndoEntryResult>(selected.Count);
            using var mutationLease = selected.Count > 0 ? CreateMutationLease(Guid.NewGuid()) : null;

            foreach (var (entry, index) in selected)
            {
                ct.ThrowIfCancellationRequested();
                var undoing = entry with
                {
                    State = UndoEntryState.Undoing,
                    StateReason = "Undo mutation pending.",
                    MutationLeaseId = mutationLease!.Id
                };
                journal[index] = undoing;
                await SaveJournalAsync(journal).ConfigureAwait(false);

                var attempt = TryUndoEntry(undoing);
                var result = attempt.Result;
                var recovered = RefuseSameFileUndoOrReconcile(
                    undoing,
                    result,
                    attempt.MutationAttempted,
                    entry.State);
                if (recovered.State == UndoEntryState.Undone)
                    result = Result(
                        undoing,
                        true,
                        "Undo completed; the filesystem state was verified.");
                else if (result.Success)
                    recovered = recovered with
                    {
                        State = UndoEntryState.Undone,
                        StateReason = "Undo completed."
                    };
                else
                    recovered = recovered with { StateReason = result.Reason };

                results.Add(result);
                journal[index] = recovered;
                await SaveJournalAsync(journal).ConfigureAwait(false);
            }

            return new UndoSessionResult(results);
        }, ct).ConfigureAwait(false);
    }

    private static List<(UndoEntry entry, int index)> SelectSessionEntries(
        List<UndoEntry> journal,
        Guid sessionId,
        IReadOnlyCollection<Guid>? selectedEntryIds)
    {
        if (selectedEntryIds is not null)
            ValidateSelectedEntryIds(journal, sessionId, selectedEntryIds);

        var selectedIds = selectedEntryIds?.ToHashSet();
        var selected = journal
            .Select((entry, index) => (entry, index))
            .Where(candidate =>
                candidate.entry.SessionId == sessionId &&
                IsUndoable(candidate.entry.State) &&
                (selectedIds is null || selectedIds.Contains(candidate.entry.EntryId)))
            .ToList();

        foreach (var candidate in selected)
        {
            if (candidate.entry.EntryId == Guid.Empty)
                throw new InvalidOperationException(
                    "The session contains an entry without a stable identity; no files were reverted.");

            if (journal.Count(entry => entry.EntryId == candidate.entry.EntryId) != 1)
                throw new InvalidOperationException(
                    $"Undo entry '{candidate.entry.EntryId}' is ambiguous in the journal; no files were reverted.");
        }

        return selected
            .OrderByDescending(candidate => candidate.index)
            .ToList();
    }

    private static void ValidateSelectedEntryIds(
        List<UndoEntry> journal,
        Guid sessionId,
        IReadOnlyCollection<Guid> selectedEntryIds)
    {
        foreach (var entryId in selectedEntryIds)
        {
            var matches = journal
                .Where(entry => entry.EntryId == entryId)
                .ToList();
            if (matches.Count != 1)
                throw new InvalidOperationException(
                    matches.Count == 0
                        ? $"Undo entry '{entryId}' is missing or stale; no files were reverted."
                        : $"Undo entry '{entryId}' is ambiguous in the journal; no files were reverted.");

            var entry = matches[0];
            if (entry.SessionId != sessionId)
                throw new InvalidOperationException(
                    $"Undo entry '{entryId}' belongs to a different session; no files were reverted.");
            if (!IsUndoable(entry.State))
                throw new InvalidOperationException(
                    $"Undo entry '{entryId}' is no longer revertible; no files were reverted.");
        }
    }

    /// <inheritdoc />
    public async Task ClearAsync(CancellationToken ct = default)
    {
        await WithJournalLockAsync(async () =>
        {
            var journal = await LoadJournalAsync().ConfigureAwait(false);
            var removed = journal.RemoveAll(entry =>
                entry.State is not UndoEntryState.Pending
                    and not UndoEntryState.Undoing
                    and not UndoEntryState.RollbackPending);
            await SaveJournalAsync(journal).ConfigureAwait(false);
            _logger.LogInformation(
                "Cleared {Count} undo history entries without modifying files; active entries were retained",
                removed);
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> CanUndoAsync()
    {
        return await WithJournalLockAsync(async () =>
        {
            var journal = await LoadJournalAsync().ConfigureAwait(false);
            return journal.Any(entry => IsUndoable(entry.State));
        }, default).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> IsSessionUndoneAsync(Guid sessionId, CancellationToken ct = default)
    {
        if (sessionId == Guid.Empty)
            return false;
        return await WithJournalLockAsync(async () =>
        {
            var journal = await LoadJournalAsync().ConfigureAwait(false);
            var session = journal.Where(entry => entry.SessionId == sessionId).ToArray();
            return session.Length > 0 &&
                session.All(entry => entry.State is UndoEntryState.Undone or UndoEntryState.RolledBack);
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<bool> IsLastOperationUndoneAsync(CancellationToken ct = default) =>
        WithJournalLockAsync(async () =>
        {
            var journal = await LoadJournalAsync().ConfigureAwait(false);
            return journal.LastOrDefault()?.State == UndoEntryState.Undone &&
                journal.All(entry => entry.State is UndoEntryState.Undone or UndoEntryState.RolledBack);
        }, ct);

    /// <inheritdoc />
    public async Task<IReadOnlyList<UndoEntry>> GetJournalAsync(bool includeUndone = false)
    {
        return await WithJournalLockAsync(async () =>
        {
            var journal = await LoadJournalAsync().ConfigureAwait(false);
            journal.RemoveAll(entry => entry.State == UndoEntryState.RolledBack ||
                (!includeUndone && entry.State == UndoEntryState.Undone));
            journal.Reverse();
            return (IReadOnlyList<UndoEntry>)journal;
        }, default).ConfigureAwait(false);
    }

    private async Task UpdateEntryAsync(
        Guid entryId,
        Func<UndoEntry, UndoEntry> update,
        CancellationToken ct)
    {
        if (entryId == Guid.Empty)
            throw new ArgumentException("Entry id is required.", nameof(entryId));

        await WithJournalLockAsync(async () =>
        {
            var journal = await LoadJournalAsync().ConfigureAwait(false);
            var index = journal.FindIndex(entry => entry.EntryId == entryId);
            if (index < 0)
                throw new InvalidOperationException($"Undo entry '{entryId}' was not found.");

            journal[index] = update(journal[index]);
            await SaveJournalAsync(journal).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    private (UndoEntryResult Result, bool MutationAttempted) TryUndoEntry(
        UndoEntry entry)
    {
        if (!IsUndoable(entry.State) && entry.State != UndoEntryState.Undoing)
            return (
                Result(
                    entry,
                    false,
                    entry.StateReason ??
                    $"Entry is {entry.State.ToString().ToLowerInvariant()} and is not undoable."),
                false);

        var mutationAttempted = false;
        try
        {
            if (IsSameFileDestination(
                    entry.OriginalPath,
                    entry.NewPath,
                    entry.Action))
            {
                return (
                    Result(
                        entry,
                        false,
                        "Entry is not undoable because source and destination are the same file; " +
                        "the file was left unchanged. Review and remove this legacy journal entry."),
                    false);
            }

            if (!_fileSystem.FileExists(entry.NewPath))
                return (Result(entry, false, "Destination is missing."), false);

            if (entry.DisplacedPath is not null)
            {
                var evidenceError = GetReplacementEvidenceError(entry);
                if (evidenceError is not null)
                    return (Result(entry, false, evidenceError), false);
            }

            if (entry.DestinationLength is not null &&
                entry.DestinationLastWriteTimeUtc is not null)
            {
                var current = _fileSystem.GetFileArtifactIdentity(entry.NewPath);
                if (current is null ||
                    current.Length != entry.DestinationLength ||
                    current.LastWriteTimeUtc != entry.DestinationLastWriteTimeUtc ||
                    entry.DestinationCreationTimeUtc is not null &&
                    current.CreationTimeUtc != entry.DestinationCreationTimeUtc)
                {
                    return (
                        Result(entry, false, "Destination changed after it was created."),
                        false);
                }
            }

            if (entry.Action == RenameAction.Move)
            {
                if (_fileSystem.FileExists(entry.OriginalPath) &&
                    (entry.DisplacedPath is not null ||
                     !CaseSafeFileMove.IsSameFile(
                         _fileSystem,
                         entry.NewPath,
                         entry.OriginalPath)))
                    return (
                        Result(entry, false, "Original path is no longer free."),
                        false);

                var dir = Path.GetDirectoryName(entry.OriginalPath);
                if (!string.IsNullOrEmpty(dir))
                    _fileSystem.CreateDirectory(dir);

                mutationAttempted = true;
                CaseSafeFileMove.Move(
                    _fileSystem,
                    entry.NewPath,
                    entry.OriginalPath,
                    entry.EntryId);
                try
                {
                    RestoreDisplaced(entry);
                }
                catch
                {
                    RestoreCreatedMoveAfterFailedUndo(entry);
                    throw;
                }
                CleanupOwnedDirectories(entry);
                return (
                    Result(entry, true, "Moved destination back to the original path."),
                    true);
            }

            if (entry.Action is RenameAction.Copy
                or RenameAction.Hardlink
                or RenameAction.Symlink
                or RenameAction.Reflink
                or RenameAction.Clone)
            {
                if (!entry.IsAddedFile && !_fileSystem.FileExists(entry.OriginalPath))
                    return (
                        Result(
                            entry,
                            false,
                            "Original source is missing; unsafe to remove the destination."),
                        false);
                if (entry.DestinationLength is null ||
                    entry.DestinationLastWriteTimeUtc is null)
                    return (
                        Result(
                            entry,
                            false,
                            "Destination identity was not recorded; unsafe to delete."),
                        false);

                if (entry.DisplacedPath is null)
                {
                    mutationAttempted = true;
                    _fileSystem.DeleteFile(entry.NewPath);
                }
                else
                {
                    var recoveryPath = GetRecoveryTemporaryPath(
                        entry.NewPath,
                        entry.EntryId);
                    if (_fileSystem.FileExists(recoveryPath))
                    {
                        return (
                            Result(
                                entry,
                                false,
                                $"Undo recovery path is occupied: {recoveryPath}"),
                            false);
                    }

                    mutationAttempted = true;
                    _fileSystem.MoveFile(entry.NewPath, recoveryPath);
                    try
                    {
                        RestoreDisplaced(entry);
                        DeleteRecoveryTemporary(entry, recoveryPath);
                    }
                    catch
                    {
                        if (!_fileSystem.FileExists(entry.NewPath) &&
                            _fileSystem.FileExists(recoveryPath))
                        {
                            _fileSystem.MoveFile(recoveryPath, entry.NewPath);
                        }
                        throw;
                    }
                }

                CleanupOwnedDirectories(entry);
                return (
                    Result(
                        entry,
                        true,
                        entry.IsAddedFile
                            ? "Removed the unchanged added file."
                            : "Removed the unchanged destination; original preserved."),
                    true);
            }

            return (
                Result(entry, false, $"Action '{entry.Action}' is not undoable."),
                false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to undo rename for {Path}", entry.NewPath);
            var reason = ex is CaseOnlyMoveRecoveryException recoveryException
                ? $"Undo failed. Temporary path retained: " +
                    $"'{recoveryException.TemporaryPath}'. {ex.Message}"
                : $"Undo failed: {ex.Message}";
            return (Result(entry, false, reason), mutationAttempted);
        }
    }

    private static UndoEntryResult Result(UndoEntry entry, bool success, string reason) =>
        new(entry.EntryId, entry.OriginalPath, entry.NewPath, success, reason);

    private void CleanupOwnedDirectories(UndoEntry entry)
    {
        if (entry.CreatedDirectories is null)
            return;

        foreach (var directory in entry.CreatedDirectories
            .Where(directory => IsDestinationAncestor(entry.NewPath, directory))
            .Select(Path.GetFullPath)
            .Distinct(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal)
            .OrderByDescending(directory => directory.Length))
        {
            try
            {
                _fileSystem.DeleteDirectoryIfEmpty(directory);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Could not remove operation-owned directory {Directory}",
                    directory);
            }
        }
    }

    private void RestoreDisplaced(UndoEntry entry)
    {
        if (entry.DisplacedPath is null)
            return;
        if (_fileSystem.FileExists(entry.NewPath))
            throw new IOException(
                $"Cannot restore displaced content because the destination is occupied: {entry.NewPath}");
        if (!_fileSystem.FileExists(entry.DisplacedPath))
            throw new IOException(
                $"Displaced content is missing: {entry.DisplacedPath}");
        if (string.IsNullOrWhiteSpace(entry.DisplacedSha256) ||
            !string.Equals(
                ComputeSha256(entry.DisplacedPath),
                entry.DisplacedSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(
                $"Displaced content changed and will not be restored: {entry.DisplacedPath}");
        }

        _fileSystem.MoveFile(entry.DisplacedPath, entry.NewPath);
    }

    private static string ComputeSha256(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string GetRecoveryTemporaryPath(string destination, Guid entryId) =>
        Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(destination))!,
            $".mediamatch-recovery-{entryId:N}{Path.GetExtension(destination)}.tmp");

    private void DeleteRecoveryTemporary(UndoEntry entry, string recoveryPath)
    {
        if (!_fileSystem.FileExists(recoveryPath))
            return;
        if (string.IsNullOrWhiteSpace(entry.CreatedContentSha256) ||
            !PathHashMatches(recoveryPath, entry.CreatedContentSha256))
        {
            return;
        }

        _fileSystem.DeleteFile(recoveryPath);
    }

    private void RestoreCreatedMoveAfterFailedUndo(UndoEntry entry)
    {
        if (_fileSystem.FileExists(entry.NewPath) ||
            !_fileSystem.FileExists(entry.OriginalPath) ||
            string.IsNullOrWhiteSpace(entry.CreatedContentSha256) ||
            !PathHashMatches(
                entry.OriginalPath,
                entry.CreatedContentSha256))
        {
            return;
        }

        _fileSystem.MoveFile(entry.OriginalPath, entry.NewPath);
    }

    private static bool IsReplacementEvidenceIntact(UndoEntry entry)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(entry.DisplacedPath) &&
                !string.IsNullOrWhiteSpace(entry.DisplacedSha256) &&
                !string.IsNullOrWhiteSpace(entry.CreatedContentSha256) &&
                PathHashMatches(entry.DisplacedPath, entry.DisplacedSha256) &&
                PathHashMatches(entry.NewPath, entry.CreatedContentSha256);
        }
        catch (Exception ex) when (ex is
            IOException or
            UnauthorizedAccessException or
            NotSupportedException)
        {
            return false;
        }
    }

    private string? GetReplacementEvidenceError(UndoEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.DisplacedPath))
            return "Replacement recovery path was not recorded; unsafe to undo.";
        if (DestinationPathSafety.PathsReferToSameLocation(
                entry.NewPath,
                entry.DisplacedPath))
        {
            return "Destination and displaced recovery paths are the same location.";
        }
        if (!_fileSystem.FileExists(entry.DisplacedPath))
            return "Displaced content is missing; unsafe to undo.";
        if (string.IsNullOrWhiteSpace(entry.DisplacedSha256) ||
            string.IsNullOrWhiteSpace(entry.CreatedContentSha256))
        {
            return "Replacement content evidence is incomplete; unsafe to undo.";
        }
        if (!PathHashMatches(entry.NewPath, entry.CreatedContentSha256))
            return "Created destination content changed; unsafe to undo.";
        if (!PathHashMatches(entry.DisplacedPath, entry.DisplacedSha256))
            return "Displaced content changed; unsafe to undo.";

        if (_fileIdentityProvider is not null)
        {
            var sameFile = _fileIdentityProvider.AreSameFile(
                entry.NewPath,
                entry.DisplacedPath);
            if (sameFile != false)
            {
                return "Destination and displaced file identity could not be separated; unsafe to undo.";
            }
        }

        if (entry.Action == RenameAction.Move &&
            _fileSystem.FileExists(entry.OriginalPath))
        {
            return "Original path is no longer free; unsafe to undo.";
        }

        return null;
    }

    private static bool PathHashMatches(string path, string expected)
    {
        try
        {
            return string.Equals(
                ComputeSha256(path),
                expected,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is
            IOException or
            UnauthorizedAccessException or
            NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsDestinationAncestor(string destination, string directory)
    {
        var current = Path.GetDirectoryName(Path.GetFullPath(destination));
        var candidate = Path.GetFullPath(directory);
        while (!string.IsNullOrEmpty(current))
        {
            if (DestinationPathSafety.PathsReferToSameLocation(current, candidate))
                return true;

            current = Path.GetDirectoryName(current);
        }

        return false;
    }

    private async Task<List<UndoEntry>> LoadJournalAsync()
    {
        List<UndoEntry> journal;
        if (!File.Exists(_journalPath))
        {
            journal = [];
        }
        else
        {
            try
            {
                var json = await File.ReadAllTextAsync(_journalPath).ConfigureAwait(false);
                journal = JsonSerializer.Deserialize(
                    json,
                    UndoJsonSerializerContext.Default.ListUndoEntry) ?? [];
            }
            catch (Exception ex) when (ex is
                IOException or
                UnauthorizedAccessException or
                JsonException)
            {
                _logger.LogError(ex, "Undo journal could not be read safely; refusing to overwrite it");
                throw new InvalidDataException(
                    $"Undo journal '{_journalPath}' is unreadable and was left unchanged.",
                    ex);
            }
        }

        var changed = false;
        for (var index = 0; index < journal.Count; index++)
        {
            var current = journal[index];
            if (IsActiveMutation(current) &&
                await IsMutationLeaseLiveAsync(current.MutationLeaseId).ConfigureAwait(false))
                continue;

            var recovered = current.State switch
            {
                UndoEntryState.Pending => ReconcilePending(current),
                UndoEntryState.Undoing => ReconcileInterruptedUndo(current),
                UndoEntryState.RollbackPending => ReconcileInterruptedRollback(current),
                _ => current
            };
            if (ReferenceEquals(recovered, current))
                continue;

            journal[index] = recovered;
            changed = true;
        }

        if (changed)
            await SaveJournalAsync(journal).ConfigureAwait(false);
        return journal;
    }

    private UndoEntry ReconcilePending(UndoEntry entry)
    {
        if (entry.DisplacedPath is not null)
            return ReconcilePendingReplacement(entry);

        if (entry.Action == RenameAction.Move &&
            CaseSafeFileMove.IsCaseOnlyRename(entry.OriginalPath, entry.NewPath))
        {
            if (DestinationPathSafety.FileExistsWithOrdinalPath(entry.NewPath))
                return CommitRecoveredMove(entry);

            if (DestinationPathSafety.FileExistsWithOrdinalPath(entry.OriginalPath))
            {
                return entry with
                {
                    State = UndoEntryState.Failed,
                    StateReason = "Mutation was not observed after interruption.",
                    MutationLeaseId = null
                };
            }

            var temporaryPath = CaseSafeFileMove.GetTemporaryPath(
                entry.NewPath,
                entry.EntryId);
            if (_fileSystem.FileExists(temporaryPath))
            {
                try
                {
                    _fileSystem.MoveFile(temporaryPath, entry.OriginalPath);
                    return entry with
                    {
                        State = UndoEntryState.Failed,
                        StateReason =
                            "Interrupted case-only rename was restored to the original path.",
                        MutationLeaseId = null
                    };
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Could not recover interrupted case-only rename from {TemporaryPath}",
                        temporaryPath);
                }
            }

            return entry with
            {
                State = UndoEntryState.Failed,
                StateReason =
                    "Interrupted case-only rename could not be reconciled safely; files require recovery.",
                MutationLeaseId = null
            };
        }

        var sourceExists = _fileSystem.FileExists(entry.OriginalPath);
        var destinationExists = _fileSystem.FileExists(entry.NewPath);

        if (destinationExists)
        {
            if (entry.Action == RenameAction.Move && sourceExists)
            {
                return entry with
                {
                    State = UndoEntryState.Failed,
                    StateReason = "Interrupted move left both source and destination; unsafe to undo.",
                    MutationLeaseId = null
                };
            }

            if (entry.Action != RenameAction.Move)
            {
                return entry with
                {
                    State = UndoEntryState.Failed,
                    StateReason =
                        "Destination appeared during an uncommitted copy-like mutation; ownership requires manual review.",
                    MutationLeaseId = null,
                    DestinationLength = null,
                    DestinationCreationTimeUtc = null,
                    DestinationLastWriteTimeUtc = null
                };
            }

            return CommitRecoveredMove(entry);
        }

        return entry with
        {
            State = UndoEntryState.Failed,
            StateReason = sourceExists
                ? "Mutation was not observed after interruption."
                : "Interrupted mutation left neither source nor destination; files require recovery.",
            MutationLeaseId = null
        };
    }

    private UndoEntry ReconcileInterruptedUndo(UndoEntry entry)
    {
        if (entry.DisplacedPath is not null)
            return ReconcileInterruptedReplacementUndo(entry);

        if (IsSameFileDestination(
                entry.OriginalPath,
                entry.NewPath,
                entry.Action))
        {
            return entry with
            {
                State = UndoEntryState.Failed,
                StateReason =
                    "Entry is not undoable because source and destination are the same file; " +
                    "the file was left unchanged.",
                MutationLeaseId = null
            };
        }

        if (entry.Action == RenameAction.Move &&
            CaseSafeFileMove.IsCaseOnlyRename(entry.OriginalPath, entry.NewPath))
        {
            if (DestinationPathSafety.FileExistsWithOrdinalPath(entry.OriginalPath))
                return entry with
                {
                    State = UndoEntryState.Undone,
                    StateReason = "Recovered completed undo after interruption.",
                    MutationLeaseId = null
                };

            if (DestinationPathSafety.FileExistsWithOrdinalPath(entry.NewPath))
                return entry with
                {
                    State = UndoEntryState.Committed,
                    StateReason = "Undo was not observed; the entry remains recoverable.",
                    MutationLeaseId = null
                };

            var temporaryPath = CaseSafeFileMove.GetTemporaryPath(
                entry.OriginalPath,
                entry.EntryId);
            if (_fileSystem.FileExists(temporaryPath))
            {
                try
                {
                    _fileSystem.MoveFile(temporaryPath, entry.OriginalPath);
                    return entry with
                    {
                        State = UndoEntryState.Undone,
                        StateReason =
                            "Recovered completed case-only undo after interruption.",
                        MutationLeaseId = null
                    };
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Could not finish interrupted case-only undo from {TemporaryPath}",
                        temporaryPath);
                }
            }

            return entry with
            {
                State = UndoEntryState.Failed,
                StateReason =
                    "Interrupted case-only undo left neither exact source nor destination path.",
                MutationLeaseId = null
            };
        }

        var sourceExists = _fileSystem.FileExists(entry.OriginalPath);
        var destinationExists = _fileSystem.FileExists(entry.NewPath);

        if (entry.Action == RenameAction.Move)
        {
            if (sourceExists && !destinationExists)
                return entry with
                {
                    State = UndoEntryState.Undone,
                    StateReason = "Recovered completed undo after interruption.",
                    MutationLeaseId = null
                };

            if (!sourceExists && destinationExists)
                return entry with
                {
                    State = UndoEntryState.Committed,
                    StateReason = "Undo was not observed; the entry remains recoverable.",
                    MutationLeaseId = null
                };

            return entry with
            {
                State = UndoEntryState.Failed,
                StateReason = sourceExists
                    ? "Interrupted undo left both source and destination."
                    : "Interrupted undo left neither source nor destination.",
                MutationLeaseId = null
            };
        }

        if (!destinationExists)
            return entry with
            {
                State = UndoEntryState.Undone,
                StateReason = "Recovered completed undo after interruption.",
                MutationLeaseId = null
            };

        return entry with
        {
            State = UndoEntryState.Committed,
            StateReason = "Undo was not observed; the entry remains recoverable.",
            MutationLeaseId = null
        };
    }

    private UndoEntry ReconcileInterruptedRollback(UndoEntry entry)
    {
        if (entry.DisplacedPath is not null)
            return ReconcileInterruptedReplacementRollback(entry);

        if (entry.Action == RenameAction.Move &&
            CaseSafeFileMove.IsCaseOnlyRename(entry.OriginalPath, entry.NewPath))
        {
            if (DestinationPathSafety.FileExistsWithOrdinalPath(entry.OriginalPath))
                return entry with
                {
                    State = UndoEntryState.RolledBack,
                    StateReason = "Recovered completed rollback after interruption.",
                    MutationLeaseId = null
                };

            if (DestinationPathSafety.FileExistsWithOrdinalPath(entry.NewPath))
                return entry with
                {
                    State = UndoEntryState.RollbackFailed,
                    StateReason =
                        "Rollback was not observed; the committed mutation remains recoverable.",
                    MutationLeaseId = null
                };

            var temporaryPath = CaseSafeFileMove.GetTemporaryPath(
                entry.OriginalPath,
                entry.EntryId);
            if (_fileSystem.FileExists(temporaryPath))
            {
                try
                {
                    _fileSystem.MoveFile(temporaryPath, entry.OriginalPath);
                    return entry with
                    {
                        State = UndoEntryState.RolledBack,
                        StateReason =
                            "Recovered completed case-only rollback after interruption.",
                        MutationLeaseId = null
                    };
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Could not finish interrupted case-only rollback from {TemporaryPath}",
                        temporaryPath);
                }
            }

            return entry with
            {
                State = UndoEntryState.RollbackFailed,
                StateReason =
                    "Interrupted case-only rollback left neither exact source nor destination path.",
                MutationLeaseId = null
            };
        }

        var sourceExists = _fileSystem.FileExists(entry.OriginalPath);
        var destinationExists = _fileSystem.FileExists(entry.NewPath);

        if (entry.Action == RenameAction.Move)
        {
            if (sourceExists && !destinationExists)
                return entry with
                {
                    State = UndoEntryState.RolledBack,
                    StateReason = "Recovered completed rollback after interruption.",
                    MutationLeaseId = null
                };

            if (!sourceExists && destinationExists)
                return entry with
                {
                    State = UndoEntryState.RollbackFailed,
                    StateReason = "Rollback was not observed; the committed mutation remains recoverable.",
                    MutationLeaseId = null
                };

            return entry with
            {
                State = UndoEntryState.RollbackFailed,
                StateReason = sourceExists
                    ? "Interrupted rollback left both source and destination."
                    : "Interrupted rollback left neither source nor destination.",
                MutationLeaseId = null
            };
        }

        if (!destinationExists)
            return entry with
            {
                State = UndoEntryState.RolledBack,
                StateReason = "Recovered completed rollback after interruption.",
                MutationLeaseId = null
            };

        return entry with
        {
            State = UndoEntryState.RollbackFailed,
            StateReason = "Rollback was not observed; the committed mutation remains recoverable.",
            MutationLeaseId = null
        };
    }

    private UndoEntry CommitRecoveredMove(UndoEntry entry)
    {
        var identity = _fileSystem.GetFileArtifactIdentity(entry.NewPath);
        return entry with
        {
            DestinationLength = identity?.Length,
            DestinationCreationTimeUtc = identity?.CreationTimeUtc,
            DestinationLastWriteTimeUtc = identity?.LastWriteTimeUtc,
            State = UndoEntryState.Committed,
            StateReason = "Recovered after an interrupted mutation.",
            MutationLeaseId = null
        };
    }

    private UndoEntry ReconcilePendingReplacement(UndoEntry entry)
    {
        var destinationExists = _fileSystem.FileExists(entry.NewPath);
        var displacedExists = _fileSystem.FileExists(entry.DisplacedPath!);
        if (destinationExists && displacedExists)
        {
            if (!IsReplacementEvidenceIntact(entry))
            {
                return entry with
                {
                    State = UndoEntryState.RollbackFailed,
                    StateReason =
                        "Interrupted replacement content does not match the reviewed bytes; both paths were retained for recovery.",
                    MutationLeaseId = null
                };
            }

            return CommitRecoveredMove(entry);
        }

        if (!destinationExists && displacedExists)
        {
            try
            {
                RestoreDisplaced(entry);
                DeleteRecoveryTemporary(
                    entry,
                    GetRecoveryTemporaryPath(entry.NewPath, entry.EntryId));
                return entry with
                {
                    State = UndoEntryState.Failed,
                    StateReason =
                        "Interrupted replacement was restored before the new destination was created.",
                    MutationLeaseId = null
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not recover interrupted replacement {EntryId}", entry.EntryId);
                return entry with
                {
                    State = UndoEntryState.Failed,
                    StateReason = $"Displaced content requires recovery: {ex.Message}",
                    MutationLeaseId = null
                };
            }
        }

        return entry with
        {
            State = UndoEntryState.Failed,
            StateReason = "Interrupted replacement could not be reconciled safely; files require recovery.",
            MutationLeaseId = null
        };
    }

    private UndoEntry ReconcileInterruptedReplacementUndo(UndoEntry entry)
    {
        var destinationExists = _fileSystem.FileExists(entry.NewPath);
        var displacedExists = _fileSystem.FileExists(entry.DisplacedPath!);
        if (destinationExists && displacedExists)
        {
            if (!IsReplacementEvidenceIntact(entry))
                return entry with
                {
                    State = UndoEntryState.Committed,
                    StateReason =
                        "Replacement undo is blocked because created or displaced bytes changed; both paths were retained.",
                    MutationLeaseId = null
                };

            return entry with
            {
                State = UndoEntryState.Committed,
                StateReason = "Replacement undo was not observed; the entry remains recoverable.",
                MutationLeaseId = null
            };
        }

        if (!destinationExists && displacedExists)
        {
            try
            {
                RestoreDisplaced(entry);
                return entry with
                {
                    State = UndoEntryState.Undone,
                    StateReason = "Recovered completed replacement undo after interruption.",
                    MutationLeaseId = null
                };
            }
            catch (Exception ex)
            {
                return entry with
                {
                    State = UndoEntryState.Failed,
                    StateReason = $"Replacement undo recovery is blocked: {ex.Message}",
                    MutationLeaseId = null
                };
            }
        }

        if (destinationExists && !displacedExists)
        {
            if (string.IsNullOrWhiteSpace(entry.DisplacedSha256) ||
                !PathHashMatches(entry.NewPath, entry.DisplacedSha256))
            {
                if (!string.IsNullOrWhiteSpace(entry.CreatedContentSha256) &&
                    PathHashMatches(entry.NewPath, entry.CreatedContentSha256))
                {
                    return entry with
                    {
                        State = UndoEntryState.Committed,
                        StateReason =
                            "Replacement undo is blocked because displaced content is missing; created bytes were retained.",
                        MutationLeaseId = null
                    };
                }

                return entry with
                {
                    State = UndoEntryState.Failed,
                    StateReason =
                        "Replacement undo completed without matching displaced bytes; recovery requires manual review.",
                    MutationLeaseId = null
                };
            }

            return entry with
            {
                State = UndoEntryState.Undone,
                StateReason = "Recovered completed replacement undo after interruption.",
                MutationLeaseId = null
            };
        }

        return entry with
        {
            State = UndoEntryState.Failed,
            StateReason = "Interrupted replacement undo could not be reconciled safely.",
            MutationLeaseId = null
        };
    }

    private UndoEntry ReconcileInterruptedReplacementRollback(UndoEntry entry)
    {
        var destinationExists = _fileSystem.FileExists(entry.NewPath);
        var displacedExists = _fileSystem.FileExists(entry.DisplacedPath!);
        if (!destinationExists && displacedExists)
        {
            try
            {
                RestoreDisplaced(entry);
                DeleteRecoveryTemporary(
                    entry,
                    GetRecoveryTemporaryPath(entry.NewPath, entry.EntryId));
                return entry with
                {
                    State = UndoEntryState.RolledBack,
                    StateReason = "Recovered completed replacement rollback after interruption.",
                    MutationLeaseId = null
                };
            }
            catch (Exception ex)
            {
                return entry with
                {
                    State = UndoEntryState.RollbackFailed,
                    StateReason = $"Replacement rollback recovery is blocked: {ex.Message}",
                    MutationLeaseId = null
                };
            }
        }

        if (destinationExists && !displacedExists)
        {
            if (string.IsNullOrWhiteSpace(entry.DisplacedSha256) ||
                !PathHashMatches(entry.NewPath, entry.DisplacedSha256))
            {
                return entry with
                {
                    State = UndoEntryState.RollbackFailed,
                    StateReason =
                        "Replacement rollback completed without matching displaced bytes; recovery requires manual review.",
                    MutationLeaseId = null
                };
            }

            return entry with
            {
                State = UndoEntryState.RolledBack,
                StateReason = "Recovered completed replacement rollback after interruption.",
                MutationLeaseId = null
            };
        }

        return entry with
        {
            State = UndoEntryState.RollbackFailed,
            StateReason = destinationExists
                ? "Replacement rollback was not observed; both new and displaced content remain."
                : "Replacement rollback could not find either destination content or displaced content.",
            MutationLeaseId = null
        };
    }

    private static bool IsUndoable(UndoEntryState state) =>
        state is UndoEntryState.Committed or UndoEntryState.RollbackFailed;

    private UndoEntry RefuseSameFileUndoOrReconcile(
        UndoEntry entry,
        UndoEntryResult result,
        bool mutationAttempted,
        UndoEntryState priorState)
    {
        if (IsSameFileDestination(
                entry.OriginalPath,
                entry.NewPath,
                entry.Action))
        {
            return entry with
            {
                State = UndoEntryState.Failed,
                StateReason = result.Reason,
                MutationLeaseId = null
            };
        }

        if (result.Success || mutationAttempted)
        {
            var recovered = ReconcileInterruptedUndo(entry);
            if (result.Success || recovered.State == UndoEntryState.Undone)
                return recovered;
        }

        // A refusal or an ambiguous failure must not masquerade as a completed undo.
        return entry with
        {
            State = priorState,
            StateReason = result.Reason,
            MutationLeaseId = null
        };
    }

    private async Task SaveJournalAsync(List<UndoEntry> journal)
    {
        var dir = Path.GetDirectoryName(_journalPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = _journalPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    journal,
                    UndoJsonSerializerContext.Default.ListUndoEntry).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, _journalPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private bool IsSameFileDestination(
        string source,
        string? destination,
        RenameAction action)
    {
        if (action is RenameAction.Hardlink or RenameAction.Symlink)
        {
            return !string.IsNullOrWhiteSpace(destination) &&
                DestinationPathSafety.PathsReferToSameLocation(
                    source,
                    destination);
        }

        return FileOrganizationNoOp.IsSameFileDestination(
            source,
            destination,
            action,
            _fileIdentityProvider,
            _logger);
    }

    private bool PathsReferToSameFile(
        string left,
        string right,
        RenameAction action)
    {
        if (action is not (RenameAction.Hardlink or RenameAction.Symlink) &&
            _fileIdentityProvider is not null &&
            File.Exists(left) &&
            File.Exists(right))
        {
            try
            {
                var sameIdentity = _fileIdentityProvider.AreSameFile(left, right);
                if (sameIdentity.HasValue)
                    return sameIdentity.Value;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "File identity comparison failed for {LeftPath} and {RightPath}; path comparison will be used",
                    left,
                    right);
            }
        }

        try
        {
            return DestinationPathSafety.PathsReferToSameLocation(left, right);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Could not safely compare {LeftPath} and {RightPath}; paths will be treated as different",
                left,
                right);
            return false;
        }
    }

    private async Task<T> WithJournalLockAsync<T>(
        Func<Task<T>> action,
        CancellationToken ct)
    {
        var lockAcquired = false;
        try
        {
            if (!await _lock.WaitAsync(JournalLockTimeout, ct).ConfigureAwait(false))
            {
                _logger.LogWarning(
                    "Timed out after {Timeout} waiting for the in-process undo journal lock",
                    JournalLockTimeout);
                throw new TimeoutException("Timed out waiting for the undo journal lock.");
            }

            lockAcquired = true;
            await using var processLock = await AcquireProcessLockAsync(ct).ConfigureAwait(false);
            return await action().ConfigureAwait(false);
        }
        finally
        {
            if (lockAcquired)
                _lock.Release();
        }
    }

    private async Task WithJournalLockAsync(
        Func<Task> action,
        CancellationToken ct)
    {
        await WithJournalLockAsync(async () =>
        {
            await action().ConfigureAwait(false);
            return true;
        }, ct).ConfigureAwait(false);
    }

    private async Task<FileStream> AcquireProcessLockAsync(CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(_journalLockPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(
                    _journalLockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.Asynchronous);
            }
            catch (IOException)
            {
                if (Stopwatch.GetElapsedTime(started) >= JournalLockTimeout)
                {
                    _logger.LogWarning(
                        "Timed out after {Timeout} waiting for the undo journal lock {Path}",
                        JournalLockTimeout,
                        _journalLockPath);
                    throw new TimeoutException(
                        $"Timed out waiting for undo journal lock '{_journalLockPath}'.");
                }

                await Task.Delay(10, ct).ConfigureAwait(false);
            }
        }
    }

    private static bool IsActiveMutation(UndoEntry entry) =>
        entry.State is UndoEntryState.Pending
            or UndoEntryState.Undoing
            or UndoEntryState.RollbackPending;

    private async Task<bool> IsMutationLeaseLiveAsync(Guid? leaseId)
    {
        if (leaseId is null)
            return false;

        if (ActiveMutationLeases.ContainsKey(leaseId.Value))
            return true;

        var leasePath = GetMutationLeasePath(leaseId.Value);
        for (var attempt = 0; attempt < MutationLeaseProbeAttempts; attempt++)
        {
            try
            {
                using var probe = new FileStream(
                    leasePath,
                    FileMode.Open,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.Asynchronous);
                return false;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return false;
            }
            catch (IOException) when (attempt < MutationLeaseProbeAttempts - 1)
            {
                await Task.Delay(MutationLeaseReleaseDelay).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return true;
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(
                    ex,
                    "Could not verify undo mutation owner lease {LeaseId}; preserving the active entry",
                    leaseId.Value);
                return true;
            }
        }

        return true;
    }

    private void EnsureMutationLease()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_mutationLeaseSync)
        {
            if (_mutationLease is not null)
                return;

            _mutationLease = CreateMutationLease(_mutationLeaseId);
        }
    }

    private MutationLease CreateMutationLease(Guid leaseId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var leasePath = GetMutationLeasePath(leaseId);
        var directory = Path.GetDirectoryName(leasePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var stream = new FileStream(
            leasePath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 1,
            FileOptions.Asynchronous);
        return new MutationLease(leaseId, stream);
    }

    private sealed class MutationLease : IDisposable
    {
        private readonly FileStream _stream;

        public MutationLease(Guid id, FileStream stream)
        {
            Id = id;
            _stream = stream;
            ActiveMutationLeases[id] = 0;
        }

        public Guid Id { get; }

        public void Dispose()
        {
            ActiveMutationLeases.TryRemove(Id, out _);
            _stream.Dispose();
        }
    }

    private string GetMutationLeasePath(Guid leaseId) =>
        Path.Combine(
            Path.GetDirectoryName(_journalPath) ?? Directory.GetCurrentDirectory(),
            "undo.leases",
            $"{leaseId:N}.lock");

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_mutationLeaseSync)
        {
            if (_disposed)
                return;

            _disposed = true;
            _mutationLease?.Dispose();
            _mutationLease = null;
        }
    }

}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(List<UndoEntry>))]
internal partial class UndoJsonSerializerContext : JsonSerializerContext;
