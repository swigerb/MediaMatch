using MediaMatch.Core.Models;

namespace MediaMatch.Core.Services;

/// <summary>How a request to add a file ended.</summary>
public enum AddedFileOutcome
{
    /// <summary>The file was added and recorded in History.</summary>
    Added,

    /// <summary>The name was already in use. The existing file was left as it is.</summary>
    KeptExisting,

    /// <summary>The content couldn't be created. Nothing was added.</summary>
    NotCreated
}

/// <summary>
/// Adds generated files, such as thumbnails, beside a video. A name that is already in use is never
/// replaced, and every added file is recorded in History so it can be reverted.
/// </summary>
public interface IAddedFileWriter
{
    /// <summary>Adds one file.</summary>
    /// <param name="video">The applied result of the video that the file belongs to.</param>
    /// <param name="destination">The full path of the new file.</param>
    /// <param name="create">
    /// Writes the content to the temporary path it is given, which has the extension of
    /// <paramref name="destination"/>, and returns whether that worked. It isn't called when the
    /// name is already in use.
    /// </param>
    /// <param name="ct">A cancellation token.</param>
    Task<AddedFileOutcome> AddAsync(
        FileOrganizationResult video,
        string destination,
        Func<string, CancellationToken, Task<bool>> create,
        CancellationToken ct = default);
}
