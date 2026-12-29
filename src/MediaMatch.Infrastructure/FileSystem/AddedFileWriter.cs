using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.FileSystem;

/// <summary>
/// Creates the content under a temporary name in the same folder and then moves it into place
/// without overwriting, so an existing file stays as it is even if it appears in the meantime.
/// </summary>
public sealed class AddedFileWriter : IAddedFileWriter
{
    private readonly IUndoService _history;
    private readonly IUndoJournalService _journal;
    private readonly ILogger<AddedFileWriter> _logger;

    /// <summary>Initializes a new instance of the <see cref="AddedFileWriter"/> class.</summary>
    /// <param name="history">Finds the rename that the added file belongs to.</param>
    /// <param name="journal">Records added files so they can be reverted.</param>
    /// <param name="logger">Optional logger for diagnostics.</param>
    public AddedFileWriter(
        IUndoService history,
        IUndoJournalService journal,
        ILogger<AddedFileWriter>? logger = null)
    {
        _history = history;
        _journal = journal;
        _logger = logger ?? NullLogger<AddedFileWriter>.Instance;
    }

    /// <inheritdoc />
    public async Task<AddedFileOutcome> AddAsync(
        FileOrganizationResult video,
        string destination,
        Func<string, CancellationToken, Task<bool>> create,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(create);

        var videoPath = Path.GetFullPath(video.NewPath ?? video.OriginalPath);
        destination = Path.GetFullPath(destination);
        if (IsTaken(destination))
            return AddedFileOutcome.KeptExisting;

        // The extension stays last because tools such as ffmpeg choose the format by it.
        var temporaryPath = Path.Combine(
            Path.GetDirectoryName(destination)!,
            $".mediamatch-{Guid.NewGuid():N}{Path.GetExtension(destination)}");
        try
        {
            if (!await create(temporaryPath, ct).ConfigureAwait(false) ||
                !File.Exists(temporaryPath))
            {
                return AddedFileOutcome.NotCreated;
            }

            ct.ThrowIfCancellationRequested();
            return IsTaken(destination)
                ? AddedFileOutcome.KeptExisting
                : await PlaceAsync(video, videoPath, temporaryPath, destination, ct).ConfigureAwait(false);
        }
        finally
        {
            DeleteTemporary(temporaryPath);
        }
    }

    private async Task<AddedFileOutcome> PlaceAsync(
        FileOrganizationResult video,
        string videoPath,
        string temporaryPath,
        string destination,
        CancellationToken ct)
    {
        // The newest entry comes first. A video that kept its name has no entry of its own.
        var rename = (await _history.GetJournalAsync().ConfigureAwait(false))
            .FirstOrDefault(entry =>
                entry.State is UndoEntryState.Committed &&
                entry.SessionId != Guid.Empty &&
                string.Equals(Path.GetFullPath(entry.NewPath), videoPath, PathComparison));
        var sessionId = rename?.SessionId ?? Guid.NewGuid();
        var entryId = await _journal.RecordPendingAsync(
            new UndoEntry(
                videoPath,
                destination,
                DateTimeOffset.UtcNow,
                video.MediaType,
                Action: RenameAction.Copy,
                IsAddedFile: true),
            sessionId,
            ct).ConfigureAwait(false);

        try
        {
            File.Move(temporaryPath, destination, overwrite: false);
        }
        catch (Exception ex)
        {
            await _journal.MarkFailedAsync(
                entryId,
                $"Mutation failed before completion: {ex.Message}",
                CancellationToken.None).ConfigureAwait(false);
            if (ex is IOException && IsTaken(destination))
                return AddedFileOutcome.KeptExisting;
            throw;
        }

        var added = new FileInfo(destination);
        // With the rename's own folders, reverting the file after its video still tidies them up.
        await _journal.CommitAsync(
            entryId,
            added.Length,
            added.LastWriteTimeUtc,
            CancellationToken.None,
            added.CreationTimeUtc,
            rename?.CreatedDirectories).ConfigureAwait(false);
        return AddedFileOutcome.Added;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // Path.Exists follows links, so a link with a missing target needs its own check.
    private static bool IsTaken(string path) =>
        Path.Exists(path) || new FileInfo(path).LinkTarget is not null;

    private void DeleteTemporary(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not remove temporary file {Path}", path);
        }
    }
}
