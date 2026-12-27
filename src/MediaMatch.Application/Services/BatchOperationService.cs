using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.Services;

/// <summary>
/// Processes multiple file renames with configurable concurrency, progress reporting,
/// and cancellation support.
/// </summary>
public sealed class BatchOperationService : IBatchOperationService
{
    private readonly IFileOrganizationService _organizationService;
    private readonly ILogger<BatchOperationService> _logger;
    private readonly int _maxConcurrency;
    private readonly IUndoService? _undoService;
    private readonly IFileIdentityProvider? _fileIdentityProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="BatchOperationService"/> class.
    /// </summary>
    /// <param name="organizationService">The file organization service used to process individual renames.</param>
    /// <param name="logger">Optional logger instance.</param>
    /// <param name="maxConcurrency">Maximum number of concurrent rename operations. Defaults to 4.</param>
    /// <param name="undoService">Optional journal used to recover completed plan entries after cancellation.</param>
    public BatchOperationService(
        IFileOrganizationService organizationService,
        ILogger<BatchOperationService>? logger = null,
        int maxConcurrency = 4,
        IUndoService? undoService = null,
        IFileIdentityProvider? fileIdentityProvider = null)
    {
        ArgumentNullException.ThrowIfNull(organizationService);
        _organizationService = organizationService;
        _logger = logger ?? NullLogger<BatchOperationService>.Instance;
        _maxConcurrency = Math.Max(1, maxConcurrency);
        _undoService = undoService;
        _fileIdentityProvider = fileIdentityProvider;
    }

    /// <inheritdoc/>
    public async Task<BatchJob> ExecuteAsync(
        FileOrganizationPlan plan,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var batchItems = plan.Items
            .Select(item => new BatchFileItem { FilePath = item.OriginalPath })
            .ToList();
        var job = new BatchJob
        {
            Id = plan.Id.ToString("N")[..8],
            Files = batchItems,
            Status = BatchStatus.Running,
            StartedAt = DateTimeOffset.UtcNow
        };

        foreach (var item in batchItems)
        {
            item.Status = BatchFileStatus.Processing;
            job.CurrentFile = Path.GetFileName(item.FilePath);
        }

        progress?.Report(new BatchProgress(
            plan.Items.Count,
            0,
            0,
            job.CurrentFile));

        try
        {
            var results = await _organizationService
                .ApplyAsync(plan, ct)
                .ConfigureAwait(false);

            for (var index = 0; index < results.Count; index++)
            {
                var result = results[index];
                var batchItem = batchItems[index];
                batchItem.NewPath = result.NewPath;
                if (FileOrganizationNoOp.HasAlreadyOrganizedMessage(result))
                {
                    batchItem.Status = BatchFileStatus.Skipped;
                    batchItem.Error = FileOrganizationNoOp.Message;
                }
                else if (result.Success)
                {
                    batchItem.Status = BatchFileStatus.Success;
                    job.CompletedCount++;
                }
                else
                {
                    batchItem.Status = BatchFileStatus.Failed;
                    batchItem.Error = SafeNamingAdjustment.FirstBlockingWarning(result.Warnings);
                    job.FailedCount++;
                }

                progress?.Report(new BatchProgress(
                    plan.Items.Count,
                    job.CompletedCount,
                    job.FailedCount,
                    Path.GetFileName(batchItem.FilePath)));
            }

            job.FoldersNotRemoved = results
                .SelectMany(result => result.Warnings)
                .Where(warning => warning.StartsWith(EmptySourceFolderCleaner.WarningPrefix, StringComparison.Ordinal))
                .Select(warning => warning[EmptySourceFolderCleaner.WarningPrefix.Length..])
                .ToList();
            job.Status = job.FailedCount == plan.Items.Count
                ? BatchStatus.Failed
                : BatchStatus.Completed;
        }
        catch (OperationCanceledException)
        {
            job.Status = BatchStatus.Cancelled;
            if (_undoService is not null)
            {
                try
                {
                    var completedEntries = (await _undoService
                        .GetJournalAsync()
                        .ConfigureAwait(false))
                        .Where(entry =>
                            entry.SessionId == plan.Id &&
                            entry.State == UndoEntryState.Committed)
                        .ToList();

                    foreach (var batchItem in batchItems)
                    {
                        var completedEntry = completedEntries.FirstOrDefault(entry =>
                            DestinationPathSafety.PathsReferToSameLocation(
                                entry.OriginalPath,
                                batchItem.FilePath));
                        if (completedEntry is null)
                            continue;

                        batchItem.NewPath = completedEntry.NewPath;
                        batchItem.Status = BatchFileStatus.Success;
                        job.CompletedCount++;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Could not recover completed journal entries for cancelled plan {PlanId}",
                        plan.Id);
                }
            }

            foreach (var item in batchItems.Where(item =>
                item.Status is BatchFileStatus.Pending or BatchFileStatus.Processing))
            {
                item.Status = BatchFileStatus.Skipped;
                item.Error = "Not applied: cancelled before this file was processed.";
            }
        }

        job.CompletedAt = DateTimeOffset.UtcNow;
        return job;
    }

    /// <inheritdoc/>
    public async Task<BatchJob> ExecuteAsync(
        IReadOnlyList<string> filePaths,
        string renamePattern,
        IProgress<BatchProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        var batchItems = filePaths
            .Select(fp => new BatchFileItem { FilePath = fp })
            .ToList();

        var job = new BatchJob
        {
            Files = batchItems,
            Status = BatchStatus.Running,
            StartedAt = DateTimeOffset.UtcNow
        };

        _logger.LogInformation("Starting batch operation for {FileCount} files (concurrency={Concurrency})",
            filePaths.Count, _maxConcurrency);

        int completed = 0;
        int failed = 0;

        try
        {
            // Process files in chunks to control concurrency
            var chunks = filePaths
                .Select((path, index) => (path, index))
                .Chunk(_maxConcurrency);

            foreach (var chunk in chunks)
            {
                ct.ThrowIfCancellationRequested();

                var tasks = chunk.Select(async item =>
                {
                    var (path, index) = item;
                    var batchItem = batchItems[index];
                    batchItem.Status = BatchFileStatus.Processing;

                    job.CurrentFile = Path.GetFileName(path);
                    progress?.Report(new BatchProgress(filePaths.Count, completed, failed, job.CurrentFile));

                    try
                    {
                        var results = await _organizationService.OrganizeAsync(
                            [path], renamePattern, ct).ConfigureAwait(false);

                        var result = results.FirstOrDefault();
                        if (result is not null && result.Success)
                        {
                            batchItem.NewPath = result.NewPath;
                            batchItem.Status = BatchFileStatus.Success;
                            Interlocked.Increment(ref completed);
                        }
                        else
                        {
                            batchItem.Status = BatchFileStatus.Failed;
                            batchItem.Error = SafeNamingAdjustment.FirstBlockingWarning(result?.Warnings)
                                ?? "Unknown error";
                            Interlocked.Increment(ref failed);
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        batchItem.Status = BatchFileStatus.Failed;
                        batchItem.Error = ex.Message;
                        Interlocked.Increment(ref failed);
                        _logger.LogWarning(ex, "Failed to process {File}", path);
                    }
                });

                await Task.WhenAll(tasks).ConfigureAwait(false);

                job.CompletedCount = completed;
                job.FailedCount = failed;
                progress?.Report(new BatchProgress(filePaths.Count, completed, failed, job.CurrentFile));
            }

            job.Status = failed == filePaths.Count ? BatchStatus.Failed : BatchStatus.Completed;
        }
        catch (OperationCanceledException)
        {
            job.Status = BatchStatus.Cancelled;
            // Mark remaining pending items as skipped
            foreach (var item in batchItems.Where(i => i.Status == BatchFileStatus.Pending))
            {
                item.Status = BatchFileStatus.Skipped;
                item.Error = "Not applied: cancelled before this file was processed.";
            }
            _logger.LogInformation("Batch operation cancelled after {Completed}/{Total} files",
                completed, filePaths.Count);
        }

        job.CompletedCount = completed;
        job.FailedCount = failed;
        job.CompletedAt = DateTimeOffset.UtcNow;

        _logger.LogInformation("Batch operation finished: {Status}, {Completed} succeeded, {Failed} failed",
            job.Status, completed, failed);

        return job;
    }
}
