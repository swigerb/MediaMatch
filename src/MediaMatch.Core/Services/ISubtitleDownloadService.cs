using MediaMatch.Core.Models;

namespace MediaMatch.Core.Services;

/// <summary>
/// Downloads subtitle files into an explicitly selected directory.
/// </summary>
public interface ISubtitleDownloadService
{
    /// <summary>
    /// Downloads a subtitle into the specified directory without overwriting files.
    /// Returns the full path to the saved subtitle file.
    /// </summary>
    /// <param name="subtitle">The subtitle descriptor to download.</param>
    /// <param name="destinationDirectory">The user-selected destination directory.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>The full path to the saved subtitle file.</returns>
    Task<string> DownloadAndSaveAsync(
        SubtitleDescriptor subtitle,
        string destinationDirectory,
        CancellationToken ct = default);
}
