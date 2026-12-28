using MediaMatch.Core.Models;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Application.Services;

/// <summary>
/// Removes source folders that a finished Move left empty. It only looks below the folders the
/// person chose, never at those folders themselves, and never follows a link.
/// </summary>
public sealed class EmptySourceFolderCleaner
{
    /// <summary>Starts every warning about a folder that should have been removed but could not be.</summary>
    public const string WarningPrefix = "Empty source folder was not removed: ";

    private readonly IFileSystem _fileSystem;
    private readonly ILogger _logger;

    /// <summary>Initializes a cleaner over the file system that performed the move.</summary>
    public EmptySourceFolderCleaner(IFileSystem fileSystem, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(logger);
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <summary>Removes the emptied folders of moved files, deepest first.</summary>
    /// <param name="movedSources">The original paths of files that were moved.</param>
    /// <param name="cleanupRoots">The chosen folders that bound the cleanup and always stay.</param>
    /// <returns>What happened for each source that had a folder removed or refused.</returns>
    public IReadOnlyList<SourceFolderCleanup> Clean(
        IReadOnlyList<string> movedSources,
        IReadOnlyList<string> cleanupRoots)
    {
        ArgumentNullException.ThrowIfNull(movedSources);
        ArgumentNullException.ThrowIfNull(cleanupRoots);
        var results = new List<SourceFolderCleanup>();
        foreach (var group in movedSources
            .GroupBy(source => Path.GetDirectoryName(Path.GetFullPath(source)) ?? string.Empty, PathComparer)
            .Where(group => group.Key.Length > 0)
            .OrderByDescending(group => group.Key.Length))
        {
            var root = cleanupRoots
                .Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
                .Where(path => IsBelow(path, group.Key))
                .MinBy(path => path.Length);
            if (root is null)
                continue;

            var removed = new List<string>();
            string? warning = null;
            for (var folder = group.Key;
                 !cleanupRoots.Any(path => DestinationPathSafety.PathsReferToSameLocation(path, folder));
                 folder = Path.GetDirectoryName(folder)!)
            {
                try
                {
                    if (!Directory.Exists(folder) || IsLinked(root, folder))
                        break;

                    _fileSystem.DeleteDirectoryIfEmpty(folder);
                    if (Directory.Exists(folder))
                        break;

                    removed.Add(folder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Another program may add a file between the check and the removal.
                    if (!IsStillEmpty(folder))
                        break;

                    _logger.LogWarning(ex, "Could not remove the empty source folder {Folder}", folder);
                    warning = WarningPrefix + folder;
                    break;
                }
            }

            if (removed.Count > 0 || warning is not null)
                results.Add(new SourceFolderCleanup(group.Last(), removed, warning));
        }

        return results;
    }

    private static bool IsLinked(string root, string folder) =>
        (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 ||
        !DestinationPathSafety.TryValidateDestination(root, folder, out _);

    private static bool IsStillEmpty(string folder)
    {
        try
        {
            return Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool IsBelow(string root, string folder)
    {
        var relative = Path.GetRelativePath(root, folder);
        return relative != "." &&
            relative != ".." &&
            !Path.IsPathRooted(relative) &&
            !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}

/// <summary>The cleanup outcome recorded against one moved source file.</summary>
/// <param name="Source">The original path of the last file moved out of the folder.</param>
/// <param name="RemovedFolders">Folders that were removed, deepest first.</param>
/// <param name="Warning">Why an empty folder stayed, or <c>null</c>.</param>
public sealed record SourceFolderCleanup(
    string Source,
    IReadOnlyList<string> RemovedFolders,
    string? Warning);
