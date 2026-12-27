using System.Diagnostics;
using MediaMatch.Application.Expressions;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Observability;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.Services;

/// <summary>
/// Orchestrates the full rename/move workflow for media files.
/// Detects media type, matches metadata, generates new names, and applies renames
/// with rollback on failure.
/// </summary>
public sealed class FileOrganizationService : IFileOrganizationService
{
    private const string MissingReplacementDestination =
        "Replace is blocked because the reviewed destination is now missing.";

    private sealed class Replacement(string backupPath, string existingSha256, string incomingSha256)
    {
        public string BackupPath { get; } = backupPath;
        public string ExistingSha256 { get; } = existingSha256;
        public string IncomingSha256 { get; } = incomingSha256;
        public bool DisplacementAttempted { get; set; }
    }

    private readonly IRenamePreviewService _previewService;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<FileOrganizationService> _logger;
    private readonly IUndoJournalService? _undoJournal;
    private readonly ReviewedPlanExecutionGuard? _reviewedPlanGuard;
    private readonly IMutationBoundary? _mutationBoundary;
    private readonly IFileIdentityProvider? _fileIdentityProvider;
    private readonly IChecksumService? _checksumService;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileOrganizationService"/> class.
    /// </summary>
    /// <param name="previewService">The service used to generate rename previews.</param>
    /// <param name="fileSystem">The file system abstraction for rename operations.</param>
    /// <param name="logger">Optional logger instance.</param>
    /// <param name="undoJournal">Optional write-ahead journal for GUI operations.</param>
    public FileOrganizationService(
        IRenamePreviewService previewService,
        IFileSystem fileSystem,
        ILogger<FileOrganizationService>? logger = null,
        IUndoJournalService? undoJournal = null,
        ReviewedPlanExecutionGuard? reviewedPlanGuard = null,
        IMutationBoundary? mutationBoundary = null,
        IFileIdentityProvider? fileIdentityProvider = null,
        IChecksumService? checksumService = null)
    {
        ArgumentNullException.ThrowIfNull(previewService);
        ArgumentNullException.ThrowIfNull(fileSystem);

        _previewService = previewService;
        _fileSystem = fileSystem;
        _logger = logger ?? NullLogger<FileOrganizationService>.Instance;
        _undoJournal = undoJournal;
        _reviewedPlanGuard = reviewedPlanGuard;
        _mutationBoundary = mutationBoundary;
        _fileIdentityProvider = fileIdentityProvider;
        _checksumService = checksumService;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<FileOrganizationResult>> OrganizeAsync(
        IReadOnlyList<string> filePaths,
        string renamePattern,
        CancellationToken ct = default)
    {
        return OrganizeAsync(filePaths, renamePattern, RenameAction.Move, ct);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<FileOrganizationResult>> ApplyAsync(
        FileOrganizationPlan plan,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(plan.OutputRoot);
        ArgumentNullException.ThrowIfNull(plan.Items);

        if (plan.Items.Count == 0)
            return [];

        if (plan.Action == RenameAction.Test)
            return plan.Items;

        return _mutationBoundary is null
            ? await ApplyMutatingPlanAsync(plan, ct).ConfigureAwait(false)
            : await _mutationBoundary
                .ExecuteAsync(token => ApplyMutatingPlanAsync(plan, token), ct)
                .ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<FileOrganizationResult>> ApplyMutatingPlanAsync(
        FileOrganizationPlan plan,
        CancellationToken ct)
    {
        var preflight = Preflight(plan);
        if (preflight is not null)
            return preflight;

        var completed = new List<CompletedOperation>();
        var finalResults = new List<FileOrganizationResult>(plan.Items.Count);

        var entryId = Guid.Empty;
        try
        {
            for (var index = 0; index < plan.Items.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                entryId = Guid.Empty;
                var item = plan.Items[index];
                if (!item.Success || string.IsNullOrEmpty(item.NewPath))
                {
                    finalResults.Add(item);
                    continue;
                }

                if (FileOrganizationNoOp.IsSameFileDestination(
                    item,
                    plan.Action,
                    _fileIdentityProvider,
                    _logger))
                {
                    var skipped = item with
                    {
                        Warnings =
                        [
                            .. item.Warnings,
                            "Source and destination are identical - skipped",
                            FileOrganizationNoOp.Message
                        ]
                    };
                    if (CaseSafeFileMove.IsCaseOnlyRename(
                            item.OriginalPath,
                            item.NewPath))
                    {
                        skipped = skipped with
                        {
                            Warnings =
                            [
                                .. skipped.Warnings,
                                $"{plan.Action} cannot create a second entry at the same location."
                            ]
                        };
                    }

                    finalResults.Add(skipped);
                    continue;
                }

                var createdDirectories = new List<string>();
                Replacement? replacement = null;
                try
                {
                    if (_reviewedPlanGuard is not null)
                    {
                        await _reviewedPlanGuard
                            .ValidateItemAsync(plan, item, ct)
                            .ConfigureAwait(false);
                    }

                    if (!DestinationPathSafety.TryValidateDestination(
                        plan.RootFor(item), item.NewPath, out var pathError))
                        throw new IOException(pathError);
                    if (_fileSystem.DirectoryExists(item.NewPath))
                    {
                        throw new IOException(
                            $"Destination is a directory: {item.NewPath}");
                    }

                    if (item.ConflictResolution == ConflictResolution.Replace)
                    {
                        if (!_fileSystem.FileExists(item.NewPath))
                            throw new IOException(MissingReplacementDestination);

                        if (_undoJournal is null ||
                            _checksumService is null ||
                            string.IsNullOrWhiteSpace(item.ExistingDestinationSha256) ||
                            string.IsNullOrWhiteSpace(item.ReviewedSourceSha256))
                        {
                            throw new IOException(
                                "Replace is blocked because recoverability evidence is unavailable.");
                        }

                        var currentHash = await _checksumService
                            .ComputeAsync(item.NewPath, ChecksumAlgorithm.Sha256, ct: ct)
                            .ConfigureAwait(false);
                        if (!string.Equals(
                                currentHash,
                                item.ExistingDestinationSha256,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            throw new IOException(
                                "Replace blocked because the existing destination changed after review.");
                        }
                        var sourceHash = await _checksumService
                            .ComputeAsync(item.OriginalPath, ChecksumAlgorithm.Sha256, ct: ct)
                            .ConfigureAwait(false);
                        if (!string.Equals(
                                sourceHash,
                                item.ReviewedSourceSha256,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            throw new IOException(
                                "Replace blocked because the reviewed source changed after review.");
                        }

                        entryId = Guid.NewGuid();
                        var displacedPath = GetDisplacedPath(item.NewPath, entryId);
                        if (_fileSystem.FileExists(displacedPath))
                        {
                            throw new IOException(
                                "Replace is blocked because its recovery path is already occupied.");
                        }
                        replacement = new Replacement(
                            displacedPath, item.ExistingDestinationSha256, item.ReviewedSourceSha256);
                    }

                    if (_undoJournal is not null)
                    {
                        entryId = entryId == Guid.Empty ? Guid.NewGuid() : entryId;
                        var recordedEntryId = await _undoJournal.RecordPendingAsync(
                            new UndoEntry(
                                item.OriginalPath,
                                item.NewPath,
                                DateTimeOffset.UtcNow,
                                item.MediaType,
                                EntryId: entryId,
                                SessionId: plan.Id,
                                Action: plan.Action,
                                State: UndoEntryState.Pending,
                                DisplacedPath: replacement?.BackupPath,
                                DisplacedSha256: replacement?.ExistingSha256,
                                CreatedContentSha256: replacement?.IncomingSha256,
                                UnitId: item.UnitId),
                            plan.Id,
                            ct).ConfigureAwait(false);
                        if (recordedEntryId != Guid.Empty &&
                            replacement is not null &&
                            recordedEntryId != entryId)
                        {
                            throw new IOException(
                                "The journal changed the stable replacement entry identity.");
                        }
                        if (recordedEntryId != Guid.Empty)
                            entryId = recordedEntryId;
                    }

                    ct.ThrowIfCancellationRequested();
                    await ApplyRenameAsync(
                        item.OriginalPath,
                        item.NewPath,
                        plan.Action,
                        plan.RootFor(item),
                        createdDirectories,
                        entryId,
                        replacement,
                        ct).ConfigureAwait(false);

                    var identity = _fileSystem.GetFileArtifactIdentity(item.NewPath);
                    completed.Add(new CompletedOperation(
                        index,
                        item.OriginalPath,
                        item.NewPath,
                        plan.Action,
                        identity,
                        entryId,
                        createdDirectories,
                        replacement?.BackupPath,
                        replacement?.ExistingSha256,
                        replacement?.IncomingSha256));

                    if (_undoJournal is not null)
                    {
                        await _undoJournal.CommitAsync(
                            entryId,
                            identity?.Length,
                            identity?.LastWriteTimeUtc,
                            CancellationToken.None,
                            identity?.CreationTimeUtc,
                            createdDirectories).ConfigureAwait(false);
                    }

                    await VerifyCreatedDestinationAsync(
                        item.NewPath,
                        replacement?.IncomingSha256,
                        ct).ConfigureAwait(false);

                    finalResults.Add(item);
                }
                catch (OperationCanceledException)
                {
                    await RollbackAsync(completed).ConfigureAwait(false);
                    var currentCompleted = completed.Any(
                        operation => operation.EntryId == entryId);
                    try
                    {
                        if (_undoJournal is not null &&
                            entryId != Guid.Empty &&
                            !currentCompleted)
                        {
                            var restored = await RestoreDisplacedAfterFailureAsync(
                                item.NewPath, replacement).ConfigureAwait(false);
                            if (restored)
                            {
                                if (replacement is { DisplacementAttempted: true })
                                {
                                    await _undoJournal.MarkRolledBackAsync(
                                        entryId,
                                        CancellationToken.None).ConfigureAwait(false);
                                }
                                else
                                {
                                    await _undoJournal.MarkFailedAsync(
                                        entryId,
                                        "Mutation was cancelled before completion.",
                                        CancellationToken.None).ConfigureAwait(false);
                                }
                            }
                            else
                            {
                                await _undoJournal.MarkRollbackFailedAsync(
                                    entryId,
                                    "Mutation was cancelled; recovery evidence is durably retained.",
                                    CancellationToken.None).ConfigureAwait(false);
                            }
                        }
                    }
                    catch (Exception journalException)
                    {
                        _logger.LogError(
                            journalException,
                            "Failed to mark cancelled undo entry {EntryId}; cleanup will still run",
                            entryId);
                    }
                    finally
                    {
                        CleanupOwnedDirectories(createdDirectories);
                    }

                    throw;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(
                        ex,
                        "Plan {PlanId} apply failed; rolling back {CompletedCount} operations",
                        plan.Id,
                        completed.Count);
                    var rollback = await RollbackAsync(completed).ConfigureAwait(false);
                    var currentCompleted = completed.Any(
                        operation => operation.EntryId == entryId);
                    var restored = currentCompleted || await RestoreDisplacedAfterFailureAsync(
                        item.NewPath, replacement).ConfigureAwait(false);
                    CleanupOwnedDirectories(createdDirectories);
                    if (_undoJournal is not null &&
                        entryId != Guid.Empty &&
                        !currentCompleted)
                    {
                        try
                        {
                            if (!restored)
                            {
                                await _undoJournal.MarkRollbackFailedAsync(
                                    entryId,
                                    $"{DescribeMutationFailure(ex)} Recovery evidence is durably retained.",
                                    CancellationToken.None).ConfigureAwait(false);
                            }
                            else
                            {
                                if (replacement is { DisplacementAttempted: true })
                                {
                                    await _undoJournal.MarkRolledBackAsync(
                                        entryId,
                                        CancellationToken.None).ConfigureAwait(false);
                                }
                                else
                                {
                                    await _undoJournal.MarkFailedAsync(
                                        entryId,
                                        DescribeMutationFailure(ex),
                                        CancellationToken.None).ConfigureAwait(false);
                                }
                            }
                        }
                        catch (Exception journalException)
                        {
                            _logger.LogError(
                                journalException,
                                "Failed to mark undo entry {EntryId} after an interrupted mutation",
                                entryId);
                        }
                    }

                    return BuildFailureResults(
                        plan.Items,
                        index,
                        ex,
                        rollback);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }

        if (plan is { Action: RenameAction.Move, CleanupRoots.Count: > 0 })
            await RemoveEmptySourceFoldersAsync(plan.CleanupRoots, completed, finalResults).ConfigureAwait(false);

        return finalResults;
    }

    // Runs only after every move succeeded, so a rollback never has to rebuild folders.
    private async Task RemoveEmptySourceFoldersAsync(
        IReadOnlyList<string> cleanupRoots,
        IReadOnlyList<CompletedOperation> completed,
        List<FileOrganizationResult> results)
    {
        var cleaner = new EmptySourceFolderCleaner(_fileSystem, _logger);
        foreach (var cleanup in cleaner.Clean(completed.Select(operation => operation.From).ToArray(), cleanupRoots))
        {
            var operation = completed.First(candidate =>
                string.Equals(candidate.From, cleanup.Source, StringComparison.Ordinal));
            if (cleanup.Warning is not null)
            {
                results[operation.Index] = results[operation.Index] with
                {
                    Warnings = [.. results[operation.Index].Warnings, cleanup.Warning]
                };
            }

            if (_undoJournal is null || operation.EntryId == Guid.Empty || cleanup.RemovedFolders.Count == 0)
                continue;

            try
            {
                await _undoJournal.RecordRemovedDirectoriesAsync(
                    operation.EntryId,
                    cleanup.RemovedFolders,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Undo still recreates the folder of every file it moves back.
                _logger.LogWarning(ex, "Removed source folders could not be added to history");
            }
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<FileOrganizationResult>> OrganizeAsync(
        IReadOnlyList<string> filePaths,
        string renamePattern,
        RenameAction action,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(renamePattern);

        if (filePaths.Count == 0)
            return [];

        using var activity = MediaMatchTelemetry.Source.StartActivity("mediamatch.rename");
        MediaMatchTelemetry.SetTag(activity, "result.count", filePaths.Count);

        _logger.LogInformation("Organizing {FileCount} files with action={Action}", filePaths.Count, action);

        // 1. Generate preview (detect + match + template)
        var previews = await _previewService.PreviewAsync(filePaths, renamePattern, ct).ConfigureAwait(false);
        var planItems = CompanionPlanBuilder.Expand(
            previews,
            includeSubtitles: true,
            includeSidecars: true);

        // 2. Apply the reviewed previews with the selected action.
        if (action == RenameAction.Test)
        {
            _logger.LogDebug("Test mode — returning {PreviewCount} previews without applying", previews.Count);
            return planItems;
        }

        var outputRoot = GetLegacyOutputRoot(planItems);
        if (outputRoot is null)
        {
            const string error =
                "An explicit output root is required for files from multiple source directories.";
            return planItems
                .Select(preview => Failed(preview, error))
                .ToList();
        }

        return await ApplyAsync(
            new FileOrganizationPlan(Guid.NewGuid(), outputRoot, action, planItems),
            ct).ConfigureAwait(false);
    }

    private static FileOrganizationResult Failed(FileOrganizationResult item, string error) =>
        item with
        {
            Warnings = [.. item.Warnings, error],
            Success = false
        };

    private IReadOnlyList<FileOrganizationResult>? Preflight(FileOrganizationPlan plan)
    {
        var failures = plan.Items
            .Select(item =>
            {
                if (!item.Success || string.IsNullOrEmpty(item.NewPath))
                    return (item, error: string.Empty);

                if (!DestinationPathSafety.TryValidateDestination(
                    plan.RootFor(item), item.NewPath, out var error))
                    return (item, error);

                var conflictingSource = plan.Items.FirstOrDefault(candidate =>
                    !ReferenceEquals(candidate, item) &&
                    DestinationPathSafety.PathsReferToSameLocation(
                        candidate.OriginalPath,
                        item.NewPath!));
                if (conflictingSource is not null)
                    return (item,
                        error: $"Destination conflicts with another source: {item.NewPath}");

                if (item.ConflictResolution == ConflictResolution.Replace &&
                    !_fileSystem.FileExists(item.NewPath))
                {
                    return (item, error: MissingReplacementDestination);
                }

                if (_fileSystem.FileExists(item.NewPath) &&
                    !CaseSafeFileMove.IsSameFile(
                        _fileSystem,
                        item.NewPath,
                        item.OriginalPath) &&
                    !FileOrganizationNoOp.IsSameFileDestination(
                        item,
                        plan.Action,
                        _fileIdentityProvider,
                        _logger))
                {
                    if (item.ConflictResolution != ConflictResolution.Replace)
                        return (item, error: $"Destination already exists: {item.NewPath}");

                    if (_undoJournal is null ||
                        _checksumService is null ||
                        string.IsNullOrWhiteSpace(item.ExistingDestinationSha256) ||
                        string.IsNullOrWhiteSpace(item.ReviewedSourceSha256))
                    {
                        return (item,
                            error: "Replace is blocked because recoverability evidence is unavailable.");
                    }

                    var identityError = GetReplacementIdentityError(
                        item.OriginalPath,
                        item.NewPath);
                    if (identityError is not null)
                        return (item, error: identityError);
                }

                if (RequiresSameVolume(plan.Action, item.OriginalPath, item.NewPath!))
                    return (item,
                        error: $"Hardlink requires source and destination on the same volume: {item.NewPath}");

                return (item, error: string.Empty);
            })
            .ToList();

        var candidates = failures
            .Where(entry => string.IsNullOrEmpty(entry.error) &&
                entry.item.Success &&
                !string.IsNullOrEmpty(entry.item.NewPath))
            .Select(entry => entry.item)
            .ToList();
        var duplicateSources = new HashSet<FileOrganizationResult>(
            candidates.SelectMany((left, leftIndex) =>
                candidates
                    .Skip(leftIndex + 1)
                    .Where(right =>
                        DestinationPathSafety.PathsReferToSameLocation(
                            left.OriginalPath,
                            right.OriginalPath))
                    .SelectMany(right => new[] { left, right })));
        var duplicateDestinations = new HashSet<FileOrganizationResult>(
            candidates.SelectMany((left, leftIndex) =>
                candidates
                    .Skip(leftIndex + 1)
                    .Where(right =>
                        DestinationPathSafety.PathsReferToSameLocation(
                            left.NewPath!,
                            right.NewPath!))
                    .SelectMany(right => new[] { left, right })));

        var hasFailure = failures.Any(entry => !string.IsNullOrEmpty(entry.error)) ||
            duplicateSources.Count > 0 ||
            duplicateDestinations.Count > 0;
        if (!hasFailure)
            return null;

        return plan.Items.Select(item =>
        {
            var entry = failures.First(candidate => ReferenceEquals(candidate.item, item));
            if (!string.IsNullOrEmpty(entry.error))
                return Failed(item, entry.error);

            if (duplicateDestinations.Contains(item))
                return Failed(item, $"Destination is duplicated in the plan: {item.NewPath}");

            if (duplicateSources.Contains(item))
                return Failed(item, $"Source is duplicated in the plan: {item.OriginalPath}");

            return item.Success && item.NewPath is not null
                ? Failed(item, "Skipped because plan preflight failed.")
                : item;
        }).ToList();
    }

    private static string? GetLegacyOutputRoot(IReadOnlyList<FileOrganizationResult> previews)
    {
        var roots = previews
            .Where(preview => !string.IsNullOrEmpty(preview.NewPath))
            .Select(preview => Path.GetDirectoryName(Path.GetFullPath(preview.OriginalPath)))
            .Where(root => !string.IsNullOrEmpty(root))
            .Distinct(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal)
            .ToList();

        if (roots.Count == 1)
            return roots[0]!;

        return null;
    }

    private async Task ApplyRenameAsync(
        string source,
        string destination,
        RenameAction action,
        string outputRoot,
        ICollection<string> createdDirectories,
        Guid entryId,
        Replacement? replacement,
        CancellationToken ct)
    {
        if (!DestinationPathSafety.TryValidateDestination(outputRoot, destination, out var error))
            throw new IOException(error);

        EnsureOwnedDirectories(
            source,
            destination,
            outputRoot,
            createdDirectories);

        if (!DestinationPathSafety.TryValidateDestination(outputRoot, destination, out error))
            throw new IOException(error);

        if (replacement is not null)
        {
            if (!_fileSystem.FileExists(destination))
                throw new IOException(MissingReplacementDestination);
            if (_checksumService is null)
                throw new IOException("Replace is blocked because recoverability evidence is unavailable.");
            var identityError = GetReplacementIdentityError(source, destination);
            if (identityError is not null)
                throw new IOException(identityError);

            try
            {
                var currentHash = await _checksumService
                    .ComputeAsync(destination, ChecksumAlgorithm.Sha256, ct: ct)
                    .ConfigureAwait(false);
                if (!string.Equals(currentHash, replacement.ExistingSha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException(
                        "Replace blocked because the existing destination changed after review.");

                ct.ThrowIfCancellationRequested();
                // The journal reserves a path before this point, but only the move can create a backup.
                replacement.DisplacementAttempted = true;
                _fileSystem.MoveFile(destination, replacement.BackupPath);
            }
            catch (IOException ex) when (
                ex is FileNotFoundException or DirectoryNotFoundException &&
                !_fileSystem.FileExists(replacement.BackupPath) && !_fileSystem.FileExists(destination))
            {
                replacement.DisplacementAttempted = false;
                throw new IOException(MissingReplacementDestination, ex);
            }

            var displacedHash = await _checksumService
                .ComputeAsync(replacement.BackupPath, ChecksumAlgorithm.Sha256, ct: ct)
                .ConfigureAwait(false);
            if (!string.Equals(
                    displacedHash,
                    replacement.ExistingSha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                if (!_fileSystem.FileExists(destination))
                    _fileSystem.MoveFile(replacement.BackupPath, destination);
                throw new IOException(
                    "Replace blocked because displaced content changed during review.");
            }

            var sourceHash = await _checksumService
                .ComputeAsync(source, ChecksumAlgorithm.Sha256, ct: ct)
                .ConfigureAwait(false);
            if (!string.Equals(
                    sourceHash,
                    replacement.IncomingSha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException(
                    "Replace blocked because the reviewed source changed after review.");
            }
        }
        else if (_fileSystem.FileExists(destination) &&
                 !CaseSafeFileMove.IsSameFile(_fileSystem, source, destination))
        {
            throw new IOException($"Destination already exists: {destination}");
        }

        switch (action)
        {
            case RenameAction.Move:
                CaseSafeFileMove.Move(
                    _fileSystem,
                    source,
                    destination,
                    entryId);
                break;
            case RenameAction.Copy:
                _fileSystem.CopyFile(source, destination);
                break;
            case RenameAction.Hardlink:
                try
                {
                    _fileSystem.CreateHardLink(destination, source);
                }
                catch (Exception ex) when (ex is PlatformNotSupportedException or NotSupportedException)
                {
                    _logger.LogWarning(ex, "Hard links are not supported on this platform for {Source}", source);
                    throw;
                }
                break;
            case RenameAction.Symlink:
                try
                {
                    _fileSystem.CreateSymbolicLink(destination, source);
                }
                catch (Exception ex) when (ex is PlatformNotSupportedException or NotSupportedException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Symbolic link creation is not supported or not permitted for {Source}", source);
                    throw;
                }
                break;
            case RenameAction.Reflink:
                try
                {
                    await _fileSystem.CloneFileAsync(source, destination).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is PlatformNotSupportedException or NotSupportedException)
                {
                    _logger.LogWarning(ex, "Reflink (CoW clone) is not supported on this volume for {Source}; consider using Copy", source);
                    throw;
                }
                break;
            case RenameAction.Clone:
                await _fileSystem.CloneFileAsync(source, destination).ConfigureAwait(false);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, $"Unsupported rename action: {action}");
        }

    }

    private async Task VerifyCreatedDestinationAsync(
        string destination,
        string? createdContentSha256,
        CancellationToken ct)
    {
        if (createdContentSha256 is null)
            return;
        if (_checksumService is null)
            throw new IOException(
                "Replace is blocked because created content cannot be verified.");

        var destinationHash = await _checksumService
            .ComputeAsync(destination, ChecksumAlgorithm.Sha256, ct: ct)
            .ConfigureAwait(false);
        if (!string.Equals(
                destinationHash,
                createdContentSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(
                "Replace blocked because the created destination does not match the reviewed source.");
        }
    }

    private async Task<IReadOnlyList<RollbackOutcome>> RollbackAsync(
        IReadOnlyList<CompletedOperation> completed)
    {
        var outcomes = new List<RollbackOutcome>(completed.Count);
        for (int i = completed.Count - 1; i >= 0; i--)
        {
            var operation = completed[i];
            try
            {
                if (_undoJournal is not null && operation.EntryId != Guid.Empty)
                {
                    await _undoJournal.MarkRollbackPendingAsync(
                        operation.EntryId,
                        CancellationToken.None).ConfigureAwait(false);
                }

                if (!_fileSystem.FileExists(operation.To))
                {
                    if (operation.DisplacedPath is not null)
                    {
                        await RestoreDisplacedAsync(
                            operation.To,
                            operation.DisplacedPath,
                            operation.DisplacedSha256).ConfigureAwait(false);
                        await MarkRolledBackAsync(operation).ConfigureAwait(false);
                        outcomes.Add(new RollbackOutcome(
                            operation,
                            true,
                            "Replacement rolled back and prior content restored."));
                        CleanupOwnedDirectories(operation.CreatedDirectories);
                        continue;
                    }

                    if (_fileSystem.FileExists(operation.From))
                    {
                        await MarkRolledBackAsync(operation).ConfigureAwait(false);
                        outcomes.Add(new RollbackOutcome(operation, true, "Already rolled back."));
                        CleanupOwnedDirectories(operation.CreatedDirectories);
                    }
                    else
                    {
                        var reason =
                            "Rollback failed because neither source nor destination exists.";
                        await MarkRollbackFailedAsync(operation, reason).ConfigureAwait(false);
                        outcomes.Add(new RollbackOutcome(operation, false, reason));
                    }

                    continue;
                }

                if (operation.Identity is null)
                {
                    const string reason =
                        "Rollback refused because destination ownership could not be established.";
                    _logger.LogWarning("{Reason} {Destination}", reason, operation.To);
                    await MarkRollbackFailedAsync(operation, reason).ConfigureAwait(false);
                    outcomes.Add(new RollbackOutcome(operation, false, reason));
                    continue;
                }

                if (operation.DisplacedPath is not null)
                {
                    await ValidateReplacementRollbackEvidenceAsync(operation)
                        .ConfigureAwait(false);
                }

                if (operation.Action is not RenameAction.Move &&
                    !_fileSystem.FileExists(operation.From))
                {
                    const string reason =
                        "Rollback refused because the original source is missing.";
                    _logger.LogWarning("{Reason} {Source}", reason, operation.From);
                    await MarkRollbackFailedAsync(operation, reason).ConfigureAwait(false);
                    outcomes.Add(new RollbackOutcome(operation, false, reason));
                    continue;
                }

                var currentIdentity = _fileSystem.GetFileArtifactIdentity(operation.To);
                if (currentIdentity != operation.Identity)
                {
                    const string reason =
                        "Rollback refused because destination ownership changed.";
                    _logger.LogWarning("{Reason} {Destination}", reason, operation.To);
                    await MarkRollbackFailedAsync(operation, reason).ConfigureAwait(false);
                    outcomes.Add(new RollbackOutcome(operation, false, reason));
                    continue;
                }

                switch (operation.Action)
                {
                    case RenameAction.Move:
                        if (_fileSystem.FileExists(operation.From) &&
                            (operation.DisplacedPath is not null ||
                             !CaseSafeFileMove.IsSameFile(
                                 _fileSystem,
                                 operation.To,
                                 operation.From)))
                            throw new IOException(
                                $"Rollback source path is occupied: {operation.From}");

                        CaseSafeFileMove.Move(
                            _fileSystem,
                            operation.To,
                            operation.From,
                            operation.EntryId);
                        if (operation.DisplacedPath is not null)
                        {
                            try
                            {
                                await RestoreDisplacedAsync(
                                    operation.To,
                                    operation.DisplacedPath,
                                    operation.DisplacedSha256).ConfigureAwait(false);
                            }
                            catch
                            {
                                await RestoreCreatedMoveAfterFailedRollbackAsync(
                                    operation).ConfigureAwait(false);
                                throw;
                            }
                        }
                        break;
                    case RenameAction.Copy:
                    case RenameAction.Hardlink:
                    case RenameAction.Symlink:
                    case RenameAction.Reflink:
                    case RenameAction.Clone:
                        if (operation.DisplacedPath is not null)
                        {
                            var recoveryPath = GetRecoveryTemporaryPath(
                                operation.To,
                                operation.EntryId);
                            if (_fileSystem.FileExists(recoveryPath))
                            {
                                throw new IOException(
                                    $"Rollback recovery path is occupied: {recoveryPath}");
                            }

                            _fileSystem.MoveFile(operation.To, recoveryPath);
                            try
                            {
                                await RestoreDisplacedAsync(
                                    operation.To,
                                    operation.DisplacedPath,
                                    operation.DisplacedSha256).ConfigureAwait(false);
                                _fileSystem.DeleteFile(recoveryPath);
                            }
                            catch
                            {
                                if (!_fileSystem.FileExists(operation.To) &&
                                    _fileSystem.FileExists(recoveryPath))
                                {
                                    _fileSystem.MoveFile(recoveryPath, operation.To);
                                }
                                throw;
                            }
                        }
                        else
                        {
                            _fileSystem.DeleteFile(operation.To);
                        }
                        break;
                    default:
                        throw new NotSupportedException(
                            $"Cannot roll back unsupported action '{operation.Action}'.");
                }

                await MarkRolledBackAsync(operation).ConfigureAwait(false);
                CleanupOwnedDirectories(operation.CreatedDirectories);
                outcomes.Add(new RollbackOutcome(operation, true, "Rolled back."));
            }
            catch (Exception ex)
            {
                var reason = $"Rollback failed: {ex.Message}";
                _logger.LogWarning(ex, "Rollback step failed for {Entry}", operation.To);
                await MarkRollbackFailedAsync(operation, reason).ConfigureAwait(false);
                outcomes.Add(new RollbackOutcome(operation, false, reason));
            }
        }

        return outcomes;
    }

    private async Task MarkRolledBackAsync(CompletedOperation operation)
    {
        if (_undoJournal is null || operation.EntryId == Guid.Empty)
            return;

        try
        {
            await _undoJournal.MarkRolledBackAsync(
                operation.EntryId,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Disk rollback completed but journal finalization failed for {EntryId}",
                operation.EntryId);
        }
    }

    private async Task MarkRollbackFailedAsync(
        CompletedOperation operation,
        string reason)
    {
        if (_undoJournal is null || operation.EntryId == Guid.Empty)
            return;

        try
        {
            await _undoJournal.MarkRollbackFailedAsync(
                operation.EntryId,
                reason,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Rollback failure could not be persisted for {EntryId}",
                operation.EntryId);
        }
    }

    private void EnsureOwnedDirectories(
        string source,
        string destination,
        string outputRoot,
        ICollection<string> createdDirectories)
    {
        var root = Path.GetFullPath(outputRoot);
        var current = Path.GetDirectoryName(destination);
        var missing = new Stack<string>();

        while (!string.IsNullOrEmpty(current))
        {
            if (!_fileSystem.DirectoryExists(current))
                missing.Push(current);

            if (DestinationPathSafety.PathsReferToSameLocation(
                Path.GetFullPath(current),
                root))
            {
                break;
            }

            current = Path.GetDirectoryName(current);
        }

        if (missing.Count > 0 &&
            _fileSystem.FileExists(destination) &&
            !DestinationPathSafety.PathsReferToSameLocation(source, destination))
        {
            throw new IOException($"Destination already exists: {destination}");
        }

        while (missing.TryPop(out var directory))
        {
            if (_fileSystem.DirectoryExists(directory))
                continue;

            _fileSystem.CreateDirectory(directory);
            createdDirectories.Add(directory);
        }
    }

    private void CleanupOwnedDirectories(IEnumerable<string> directories)
    {
        foreach (var directory in directories
            .OrderByDescending(path => path.Length))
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

    private static IReadOnlyList<FileOrganizationResult> BuildFailureResults(
        IReadOnlyList<FileOrganizationResult> items,
        int failedIndex,
        Exception failure,
        IReadOnlyList<RollbackOutcome> rollbackOutcomes)
    {
        var rollbackByIndex = rollbackOutcomes.ToDictionary(
            outcome => outcome.Operation.Index);
        var results = new List<FileOrganizationResult>(items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            if (rollbackByIndex.TryGetValue(index, out var rollback))
            {
                results.Add(Failed(
                    items[index],
                    rollback.Succeeded
                        ? $"Completed operation rolled back after batch failure: {rollback.Reason}"
                        : rollback.Reason));
            }
            else if (index == failedIndex)
            {
                results.Add(Failed(
                    items[index],
                    $"Rename failed: {failure.Message}. Operation was not completed."));
            }
            else if (index > failedIndex)
            {
                results.Add(Failed(items[index], "Skipped due to earlier failure."));
            }
            else
            {
                results.Add(Failed(
                    items[index],
                    "Batch did not report a completed mutation."));
            }
        }

        return results;
    }

    private static string DescribeMutationFailure(Exception exception)
    {
        if (exception is CaseOnlyMoveRecoveryException recoveryException)
        {
            return
                $"Mutation failed before completion. Temporary path retained: " +
                $"'{recoveryException.TemporaryPath}'. {exception.Message}";
        }

        return $"Mutation failed before completion: {exception.Message}";
    }

    private static bool RequiresSameVolume(
        RenameAction action,
        string source,
        string destination)
    {
        if (action != RenameAction.Hardlink)
            return false;

        var sourceRoot = Path.GetPathRoot(Path.GetFullPath(source));
        var destinationRoot = Path.GetPathRoot(Path.GetFullPath(destination));
        return !string.Equals(
            sourceRoot,
            destinationRoot,
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);
    }

    private string? GetReplacementIdentityError(string source, string destination)
    {
        if (_fileIdentityProvider is null)
                return "Replace is blocked because source and destination identity cannot be established.";

        var sameFile = _fileIdentityProvider.AreSameFile(source, destination);
        if (sameFile == true)
                return "Replace is blocked because source and destination are the same file alias.";
        if (sameFile is null)
                return "Replace is blocked because source and destination identity is unavailable.";

        return null;
    }

    private static string GetDisplacedPath(string destination, Guid entryId) =>
        Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(destination))!,
            $".mediamatch-replace-{entryId:N}{Path.GetExtension(destination)}.bak");

    private static string GetRecoveryTemporaryPath(string destination, Guid entryId) =>
        Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(destination))!,
            $".mediamatch-recovery-{entryId:N}{Path.GetExtension(destination)}.tmp");

    private async Task<bool> RestoreDisplacedAfterFailureAsync(
        string destination,
        Replacement? replacement)
    {
        if (replacement is not { DisplacementAttempted: true })
            return true;

        var displacedPath = replacement.BackupPath;
        var displacedSha256 = replacement.ExistingSha256;
        if (!_fileSystem.FileExists(displacedPath))
        {
            if (_checksumService is null ||
                string.IsNullOrWhiteSpace(displacedSha256) ||
                !_fileSystem.FileExists(destination))
            {
                return false;
            }

            try
            {
                var destinationHash = await _checksumService
                    .ComputeAsync(
                        destination,
                        ChecksumAlgorithm.Sha256)
                    .ConfigureAwait(false);
                return string.Equals(
                    destinationHash,
                    displacedSha256,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        try
        {
            await RestoreDisplacedAsync(
                destination,
                displacedPath,
                displacedSha256).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Replace failed and displaced content at {DisplacedPath} requires recovery",
                displacedPath);
            return false;
        }
    }

    private async Task RestoreCreatedMoveAfterFailedRollbackAsync(
        CompletedOperation operation)
    {
        if (_fileSystem.FileExists(operation.To) ||
            !_fileSystem.FileExists(operation.From) ||
            _checksumService is null ||
            string.IsNullOrWhiteSpace(operation.CreatedContentSha256))
        {
            return;
        }

        var createdHash = await _checksumService
            .ComputeAsync(
                operation.From,
                ChecksumAlgorithm.Sha256)
            .ConfigureAwait(false);
        if (string.Equals(
                createdHash,
                operation.CreatedContentSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            _fileSystem.MoveFile(operation.From, operation.To);
        }
    }

    private async Task ValidateReplacementRollbackEvidenceAsync(
        CompletedOperation operation)
    {
        if (_checksumService is null ||
            string.IsNullOrWhiteSpace(operation.DisplacedPath) ||
            string.IsNullOrWhiteSpace(operation.DisplacedSha256) ||
            string.IsNullOrWhiteSpace(operation.CreatedContentSha256))
        {
            throw new IOException(
                "Rollback refused because replacement recovery evidence is incomplete.");
        }

        if (DestinationPathSafety.PathsReferToSameLocation(
                operation.To,
                operation.DisplacedPath))
        {
            throw new IOException(
                "Rollback refused because destination and displaced paths are the same location.");
        }

        if (_fileIdentityProvider is not null &&
            _fileSystem.FileExists(operation.DisplacedPath))
        {
            var sameFile = _fileIdentityProvider.AreSameFile(
                operation.To,
                operation.DisplacedPath);
            if (sameFile != false)
            {
                throw new IOException(
                    "Rollback refused because destination and displaced file identity could not be separated.");
            }
        }

        var createdHash = await _checksumService
            .ComputeAsync(
                operation.To,
                ChecksumAlgorithm.Sha256)
            .ConfigureAwait(false);
        if (!string.Equals(
                createdHash,
                operation.CreatedContentSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(
                "Rollback refused because the created destination changed.");
        }

        if (!_fileSystem.FileExists(operation.DisplacedPath))
            throw new IOException(
                $"Rollback refused because displaced content is missing: {operation.DisplacedPath}");
        var displacedHash = await _checksumService
            .ComputeAsync(
                operation.DisplacedPath,
                ChecksumAlgorithm.Sha256)
            .ConfigureAwait(false);
        if (!string.Equals(
                displacedHash,
                operation.DisplacedSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(
                "Rollback refused because displaced content changed.");
        }
    }

    private async Task RestoreDisplacedAsync(
        string destination,
        string displacedPath,
        string? expectedSha256)
    {
        if (_checksumService is null || string.IsNullOrWhiteSpace(expectedSha256))
            throw new IOException("Displaced content cannot be restored without its reviewed hash.");
        if (_fileSystem.FileExists(destination))
            throw new IOException($"Destination became occupied during restore: {destination}");
        if (!_fileSystem.FileExists(displacedPath))
            throw new IOException($"Displaced content is missing: {displacedPath}");

        var currentHash = await _checksumService
            .ComputeAsync(displacedPath, ChecksumAlgorithm.Sha256)
            .ConfigureAwait(false);
        if (!string.Equals(currentHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Displaced content changed: {displacedPath}");

        _fileSystem.MoveFile(displacedPath, destination);
    }

    private sealed record CompletedOperation(
        int Index,
        string From,
        string To,
        RenameAction Action,
        FileArtifactIdentity? Identity,
        Guid EntryId,
        IReadOnlyList<string> CreatedDirectories,
        string? DisplacedPath,
        string? DisplacedSha256,
        string? CreatedContentSha256);

    private sealed record RollbackOutcome(
        CompletedOperation Operation,
        bool Succeeded,
        string Reason);
}

/// <summary>
/// Abstraction over file system operations to enable testing.
/// </summary>
public interface IFileSystem
{
    /// <summary>
    /// Checks whether a file exists at the specified path.
    /// </summary>
    /// <param name="path">The path to check.</param>
    /// <returns><see langword="true"/> if the file exists; otherwise, <see langword="false"/>.</returns>
    bool FileExists(string path);

    /// <summary>Gets an identity snapshot for a newly created artifact, if supported.</summary>
    FileArtifactIdentity? GetFileArtifactIdentity(string path);

    /// <summary>
    /// Moves a file from one location to another.
    /// </summary>
    /// <param name="source">The source file path.</param>
    /// <param name="destination">The destination file path.</param>
    void MoveFile(string source, string destination);

    /// <summary>
    /// Copies a file from one location to another.
    /// </summary>
    /// <param name="source">The source file path.</param>
    /// <param name="destination">The destination file path.</param>
    void CopyFile(string source, string destination);

    /// <summary>
    /// Creates a hard link at the specified path pointing to the target file.
    /// </summary>
    /// <param name="linkPath">The path for the new hard link.</param>
    /// <param name="targetPath">The path to the existing target file.</param>
    void CreateHardLink(string linkPath, string targetPath);

    /// <summary>
    /// Creates a symbolic link at the specified path pointing to the target file.
    /// </summary>
    /// <param name="linkPath">The path for the new symbolic link.</param>
    /// <param name="targetPath">The path to the existing target file.</param>
    void CreateSymbolicLink(string linkPath, string targetPath);

    /// <summary>
    /// Deletes the file at the specified path. No-op if the file does not exist.
    /// </summary>
    /// <param name="path">The file path to delete.</param>
    void DeleteFile(string path);

    /// <summary>
    /// Creates a directory at the specified path, including any intermediate directories.
    /// </summary>
    /// <param name="path">The directory path to create.</param>
    void CreateDirectory(string path);

    /// <summary>Checks whether a directory exists without creating it.</summary>
    bool DirectoryExists(string path);

    /// <summary>Deletes a directory only when it contains no entries.</summary>
    void DeleteDirectoryIfEmpty(string path);

    /// <summary>
    /// Clones a file using CoW when available, with an independent copy fallback.
    /// </summary>
    Task CloneFileAsync(string source, string destination, CancellationToken ct = default);
}

/// <summary>Best-effort artifact identity used to protect rollback ownership.</summary>
public sealed record FileArtifactIdentity(
    long Length,
    DateTime CreationTimeUtc,
    DateTime LastWriteTimeUtc);

/// <summary>
/// Default implementation that delegates to System.IO and (optionally) Core file-system handlers.
/// </summary>
public sealed class PhysicalFileSystem : IFileSystem
{
    private readonly IHardLinkHandler? _hardLinkHandler;
    private readonly IFileCloneService? _cloneService;
    private readonly ILogger<PhysicalFileSystem> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PhysicalFileSystem"/> class.
    /// </summary>
    /// <param name="hardLinkHandler">Optional hard-link handler. Falls back to copy when absent.</param>
    /// <param name="cloneService">Optional clone service (CoW/reflink). Falls back to copy when absent.</param>
    /// <param name="logger">Optional logger instance.</param>
    public PhysicalFileSystem(
        IHardLinkHandler? hardLinkHandler = null,
        IFileCloneService? cloneService = null,
        ILogger<PhysicalFileSystem>? logger = null)
    {
        _hardLinkHandler = hardLinkHandler;
        _cloneService = cloneService;
        _logger = logger ?? NullLogger<PhysicalFileSystem>.Instance;
    }

    /// <inheritdoc/>
    public bool FileExists(string path) => File.Exists(path);

    /// <inheritdoc/>
    public FileArtifactIdentity? GetFileArtifactIdentity(string path)
    {
        if (!File.Exists(path))
            return null;

        var info = new FileInfo(path);
        info.Refresh();
        return new FileArtifactIdentity(
            info.Length,
            info.CreationTimeUtc,
            info.LastWriteTimeUtc);
    }

    /// <inheritdoc/>
    public void MoveFile(string source, string destination) => File.Move(source, destination);

    /// <inheritdoc/>
    public void CopyFile(string source, string destination)
    {
        var destinationDirectory =
            Path.GetDirectoryName(destination) ?? Directory.GetCurrentDirectory();
        var temporaryPath = Path.Combine(
            destinationDirectory,
            $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(source, temporaryPath, overwrite: false);
            File.Move(temporaryPath, destination, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    /// <inheritdoc/>
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    /// <inheritdoc/>
    public bool DirectoryExists(string path) => Directory.Exists(path);

    /// <inheritdoc/>
    public void DeleteDirectoryIfEmpty(string path)
    {
        if (Directory.Exists(path) &&
            !Directory.EnumerateFileSystemEntries(path).Any())
            Directory.Delete(path);
    }

    /// <inheritdoc/>
    public void CreateHardLink(string linkPath, string targetPath)
    {
        if (_hardLinkHandler is null)
        {
            _logger.LogWarning("No IHardLinkHandler registered; cannot create hard link {Link} -> {Target}", linkPath, targetPath);
            throw new NotSupportedException("Hard link creation is not supported in this configuration.");
        }

        if (!_hardLinkHandler.TryCreateHardLink(linkPath, targetPath))
        {
            throw new IOException($"Failed to create hard link '{linkPath}' -> '{targetPath}'.");
        }
    }

    /// <inheritdoc/>
    public void CreateSymbolicLink(string linkPath, string targetPath)
    {
        File.CreateSymbolicLink(linkPath, targetPath);
    }

    /// <inheritdoc/>
    public void DeleteFile(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    /// <inheritdoc/>
    public Task CloneFileAsync(string source, string destination, CancellationToken ct = default)
    {
        if (_cloneService is not null)
        {
            _cloneService.CloneFile(source, destination);
            return Task.CompletedTask;
        }

        CopyFile(source, destination);
        return Task.CompletedTask;
    }
}
