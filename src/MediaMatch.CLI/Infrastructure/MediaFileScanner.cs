using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;

namespace MediaMatch.CLI.Infrastructure;

/// <summary>
/// Scans directories for media files using known extensions.
/// </summary>
internal static class MediaFileScanner
{
    private static readonly MediaFileDiscovery Discovery =
        new(new MediaPathFilter());

    /// <summary>
    /// Scans the specified path for media files using known extensions.
    /// </summary>
    /// <param name="path">A file path or directory to scan.</param>
    /// <param name="recursive">When <c>true</c>, scan subdirectories recursively.</param>
    /// <returns>A sorted list of media file paths.</returns>
    public static IReadOnlyList<string> Scan(
        string path,
        bool recursive,
        MediaPathFilterOptions? options = null) =>
        Discovery.Scan(path, recursive, options);

    /// <summary>Scans multiple paths and returns distinct files.</summary>
    public static IReadOnlyList<string> ScanMany(
        IEnumerable<string> paths,
        bool recursive,
        PresetDefinitionSettings? preset = null,
        string? mask = null,
        IReadOnlyList<string>? ignoreRegex = null) =>
        Discovery.ScanMany(
            paths,
            recursive,
            path => ProductionWorkflowSettings.CreateFilterOptions(
                File.Exists(path) ? Path.GetDirectoryName(path)! : path,
                preset,
                includePatterns: ParsePatterns(mask),
                excludeRegexPatterns: ignoreRegex));

    private static IReadOnlyList<string>? ParsePatterns(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : value.Split(
                [',', ';', '\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
