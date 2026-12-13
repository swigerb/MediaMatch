using System.Diagnostics;
using MediaMatch.Application.Expressions;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;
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
    private static readonly ActivitySource _activity = new("MediaMatch", "0.1.0");

    private readonly IRenamePreviewService _previewService;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<FileOrganizationService> _logger;
    private readonly IUndoJournalService? _undoJournal;
    private readonly ReviewedPlanExecutionGuard? _reviewedPlanGuard;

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
        ReviewedPlanExecutionGuard? reviewedPlanGuard = null)
    {
        ArgumentNullException.ThrowIfNull(previewService);
        ArgumentNullException.ThrowIfNull(fileSystem);

        _previewService = previewService;
        _fileSystem = fileSystem;
        _logger = logger ?? NullLogger<FileOrganizationService>.Instance;
        _undoJournal = undoJournal;
        _reviewedPlanGuard = reviewedPlanGuard;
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

                if (DestinationPathSafety.PathsReferToSameLocation(
                    item.OriginalPath,
                    item.NewPath))
                {
                    finalResults.Add(item with
                    {
                        Warnings = [.. item.Warnings, "Source and destination are identical - skipped"]
                    });
                    continue;
                }

                try
                {
                    if (_reviewedPlanGuard is not null)
                    {
                        await _reviewedPlanGuard
                            .ValidateItemAsync(plan, item, ct)
                            .ConfigureAwait(false);
                    }

                    if (!DestinationPathSafety.TryValidateDestination(
                        plan.OutputRoot, item.NewPath, out var pathError))
                        throw new IOException(pathError);

                    if (_fileSystem.FileExists(item.NewPath))
                        throw new IOException($"Destination already exists: {item.NewPath}");

                    entryId = _undoJournal is null
                        ? Guid.Empty
                        : await _undoJournal.RecordPendingAsync(
                            new UndoEntry(
                                item.OriginalPath,
                                item.NewPath,
                                DateTimeOffset.UtcNow,
                                item.MediaType,
                                SessionId: plan.Id,
                                Action: plan.Action,
                                State: UndoEntryState.Pending),
                            plan.Id,
                            ct).ConfigureAwait(false);

                    ct.ThrowIfCancellationRequested();
                    await ApplyRenameAsync(
                        item.OriginalPath,
                        item.NewPath,
                        plan.Action,
                        plan.OutputRoot).ConfigureAwait(false);

                    var identity = _fileSystem.GetFileArtifactIdentity(item.NewPath);
                    completed.Add(new CompletedOperation(
                        item.OriginalPath,
                        item.NewPath,
                        plan.Action,
                        identity,
                        entryId));

                    if (_undoJournal is not null)
                    {
                        await _undoJournal.CommitAsync(
                            entryId,
                            identity?.Length,
                            identity?.LastWriteTimeUtc,
                            CancellationToken.None).ConfigureAwait(false);
                    }

                    finalResults.Add(item);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(
                        ex,
                        "Plan {PlanId} apply failed; rolling back {CompletedCount} operations",
                        plan.Id,
                        completed.Count);
                    await RollbackAsync(completed).ConfigureAwait(false);
                    if (_undoJournal is not null &&
                        entryId != Guid.Empty &&
                        !completed.Any(operation => operation.EntryId == entryId))
                    {
                        try
                        {
                            await _undoJournal.MarkFailedAsync(
                                entryId,
                                $"Mutation failed before completion: {ex.Message}",
                                CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception journalException)
                        {
                            _logger.LogError(
                                journalException,
                                "Failed to mark undo entry {EntryId} after an interrupted mutation",
                                entryId);
                        }
                    }

                    var failureMessage =
                        $"Rename failed: {ex.Message}. All previous renames rolled back.";
                    return plan.Items
                        .Select((plannedItem, plannedIndex) =>
                            Failed(
                                plannedItem,
                                plannedIndex < index
                                    ? $"Rolled back because item {index + 1} failed."
                                    : plannedIndex == index
                                        ? failureMessage
                                        : "Skipped due to earlier failure"))
                        .ToList();
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }

        return finalResults;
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

        using var activity = _activity.StartActivity("mediamatch.rename");
        activity?.SetTag("mediamatch.file_count", filePaths.Count);
        activity?.SetTag("mediamatch.action", action.ToString());

        _logger.LogInformation("Organizing {FileCount} files with action={Action}", filePaths.Count, action);

        // 1. Generate preview (detect + match + template)
        var previews = await _previewService.PreviewAsync(filePaths, renamePattern, ct).ConfigureAwait(false);

        // 2. Apply the reviewed previews with the selected action.
        if (action == RenameAction.Test)
        {
            _logger.LogDebug("Test mode — returning {PreviewCount} previews without applying", previews.Count);
            return previews;
        }

        return await ApplyAsync(
            new FileOrganizationPlan(
                Guid.NewGuid(),
                GetLegacyOutputRoot(previews),
                action,
                previews),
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
                    plan.OutputRoot, item.NewPath, out var error))
                    return (item, error);

                var conflictingSource = plan.Items.FirstOrDefault(candidate =>
                    !ReferenceEquals(candidate, item) &&
                    DestinationPathSafety.PathsReferToSameLocation(
                        candidate.OriginalPath,
                        item.NewPath!));
                if (conflictingSource is not null)
                {
                    return (item,
                        error: $"Destination conflicts with another source: {item.NewPath}");
                }

                if (_fileSystem.FileExists(item.NewPath) &&
                    !DestinationPathSafety.PathsReferToSameLocation(
                        item.NewPath,
                        item.OriginalPath))
                    return (item, error: $"Destination already exists: {item.NewPath}");

                return (item, error: string.Empty);
            })
            .ToList();

        var candidates = failures
            .Where(entry => string.IsNullOrEmpty(entry.error) &&
                entry.item.Success &&
                !string.IsNullOrEmpty(entry.item.NewPath))
            .Select(entry => entry.item)
            .ToList();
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

            return item.Success && item.NewPath is not null
                ? Failed(item, "Skipped because plan preflight failed.")
                : item;
        }).ToList();
    }

    private static string GetLegacyOutputRoot(IReadOnlyList<FileOrganizationResult> previews)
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

        return Path.GetPathRoot(Path.GetFullPath(previews
            .Select(preview => preview.NewPath)
            .FirstOrDefault(path => !string.IsNullOrEmpty(path)) ?? "."))!;
    }

    private async Task ApplyRenameAsync(
        string source,
        string destination,
        RenameAction action,
        string outputRoot)
    {
        // Ensure destination directory exists
        var destDir = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(destDir))
            _fileSystem.CreateDirectory(destDir);

        if (!DestinationPathSafety.TryValidateDestination(outputRoot, destination, out var error))
            throw new IOException(error);

        switch (action)
        {
            case RenameAction.Move:
                _fileSystem.MoveFile(source, destination);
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

    private async Task RollbackAsync(List<CompletedOperation> completed)
    {
        // Rollback in reverse order
        for (int i = completed.Count - 1; i >= 0; i--)
        {
            try
            {
                var (from, to, act, identity, entryId) = completed[i];
                if (!_fileSystem.FileExists(to))
                    continue;

                var currentIdentity = _fileSystem.GetFileArtifactIdentity(to);
                if (identity is not null &&
                    (currentIdentity is null || currentIdentity != identity))
                {
                    _logger.LogWarning(
                        "Rollback skipped because destination ownership changed: {Destination}",
                        to);
                    continue;
                }

                switch (act)
                {
                    case RenameAction.Move:
                        // Source was removed; move destination back to source
                        _fileSystem.MoveFile(to, from);
                        break;
                    case RenameAction.Copy:
                    case RenameAction.Hardlink:
                    case RenameAction.Symlink:
                    case RenameAction.Reflink:
                    case RenameAction.Clone:
                        // Source still exists; just delete the new destination/link/clone
                        _fileSystem.DeleteFile(to);
                        break;
                    default:
                        // Unknown action — fall back to move-back to be safe
                        _fileSystem.MoveFile(to, from);
                        break;
                }

                if (_undoJournal is not null && entryId != Guid.Empty)
                {
                    await _undoJournal.MarkRolledBackAsync(
                        entryId,
                        CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                // Best-effort rollback — log but don't throw
                _logger.LogWarning(ex, "Rollback step failed for {Entry}", completed[i].To);
            }
        }

    }

    private sealed record CompletedOperation(
        string From,
        string To,
        RenameAction Action,
        FileArtifactIdentity? Identity,
        Guid EntryId);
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
    public void CopyFile(string source, string destination) => File.Copy(source, destination, overwrite: false);

    /// <inheritdoc/>
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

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

        // Fallback when no clone service is wired in.
        File.Copy(source, destination, overwrite: false);
        return Task.CompletedTask;
    }
}
