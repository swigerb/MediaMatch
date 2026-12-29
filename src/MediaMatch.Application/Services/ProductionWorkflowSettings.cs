using MediaMatch.Application.Detection;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;

namespace MediaMatch.Application.Services;

/// <summary>
/// Resolves persisted workflow settings for production GUI and CLI hosts.
/// </summary>
public sealed class ProductionWorkflowSettings : IRenameRequestPlanner
{
    private readonly MediaDetector _detector;

    /// <summary>Initializes production workflow settings with a file type detector.</summary>
    public ProductionWorkflowSettings(MediaDetector detector)
    {
        ArgumentNullException.ThrowIfNull(detector);
        _detector = detector;
    }

    public RenameRequestPlan Plan(
        AppSettings settings,
        IReadOnlyList<string> files,
        RenameRequestOptions options)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var targets = new Dictionary<string, RenameTarget>(comparer);
        var directory = options.WorkingDirectory ?? Directory.GetCurrentDirectory();
        foreach (var file in files)
        {
            var primary = CompanionFileMatcher.FindOwningPrimary(file, files) ?? file;
            var type = options.MediaType ?? _detector.DetectMediaType(primary);
            var movie = type == MediaType.Movie;
            var music = type == MediaType.Music;
            var format = movie ? options.MovieFormat : music ? null : options.EpisodeFormat;
            var pattern = SelectRenamePattern(
                settings, primary,
                !string.IsNullOrWhiteSpace(options.Pattern) ? options.Pattern :
                !string.IsNullOrWhiteSpace(format) ? format : null,
                options.Preset, type);
            var root = options.OutputRoot ?? (movie ? options.MovieOutputRoot : music ? null : options.EpisodeOutputRoot);
            if (string.IsNullOrWhiteSpace(root))
                root = options.Preset?.OutputFolder;
            if (string.IsNullOrWhiteSpace(root) && options.Preset?.InPlace != true)
            {
                root = movie ? settings.OutputFolders.MoviesRoot
                    : music ? settings.OutputFolders.MusicRoot
                    : settings.OutputFolders.SeriesRoot;
            }

            var inPlace = string.IsNullOrWhiteSpace(root);
            try
            {
                var output = inPlace
                    ? Path.GetDirectoryName(Path.GetFullPath(file, directory))
                        ?? throw new RenameTargetException(
                            RenameTargetProblem.NoSourceFolder,
                            $"Cannot determine the source folder for {file}.",
                            file)
                    : Path.GetFullPath(root!, directory);
                if (!inPlace && File.Exists(output))
                {
                    throw new RenameTargetException(
                        RenameTargetProblem.OutputIsFile, $"Output path is a file: {output}", output);
                }
                targets[file] = new RenameTarget(type, pattern, Path.TrimEndingDirectorySeparator(output), inPlace);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new RenameTargetException(
                    RenameTargetProblem.InvalidOutput,
                    $"Output root is invalid: {ex.Message}",
                    inPlace ? file : root,
                    ex);
            }
        }

        return new RenameRequestPlan(targets, directory);
    }

    /// <summary>
    /// Creates scan options from a preset. An explicitly empty include filter means all files.
    /// </summary>
    public static MediaPathFilterOptions CreateFilterOptions(
        string rootPath,
        PresetDefinitionSettings? preset = null,
        IReadOnlyList<string>? excludePatterns = null,
        IReadOnlyList<string>? excludeDirectories = null,
        bool includeSubtitles = true,
        bool includeSidecars = false,
        IReadOnlyList<string>? includePatterns = null,
        IReadOnlyList<string>? excludeRegexPatterns = null) =>
        new(
            Path.GetFullPath(rootPath),
            includePatterns ?? ParsePatterns(preset?.IncludeFilter),
            excludePatterns ?? [],
            excludeDirectories ?? preset?.ExcludeDirectories ?? [],
            includeSubtitles,
            includeSidecars,
            excludeRegexPatterns ?? []);

    /// <summary>
    /// Selects the pattern for one file. A nonblank override takes precedence over
    /// per-media persisted settings; blank preset patterns use those defaults.
    /// </summary>
    public string SelectRenamePattern(
        AppSettings settings,
        string filePath,
        string? explicitOverride = null,
        PresetDefinitionSettings? preset = null,
        MediaType? resolvedMediaType = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var overrideValue = explicitOverride is not null
            ? string.IsNullOrWhiteSpace(explicitOverride) ? null : explicitOverride
            : string.IsNullOrWhiteSpace(preset?.RenamePattern) ? null : preset!.RenamePattern;
        var overrides = overrideValue is null
            ? null
            : new RenamePatternOverrides(
                overrideValue,
                overrideValue,
                overrideValue,
                overrideValue);
        var mediaType = resolvedMediaType ?? _detector.DetectMediaType(filePath);
        if (mediaType is not MediaType.Movie
            and not MediaType.TvSeries
            and not MediaType.Anime
            and not MediaType.Music)
        {
            mediaType = MediaType.TvSeries;
        }

        return RenamePatternSelector.Select(settings, mediaType, overrides);
    }

    /// <summary>Finds a preset by its persisted, case-insensitive name.</summary>
    public static PresetDefinitionSettings? FindPreset(
        AppSettings settings,
        string? presetName)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return string.IsNullOrWhiteSpace(presetName)
            ? null
            : settings.Presets.FirstOrDefault(preset =>
                string.Equals(
                    preset.Name,
                    presetName,
                    StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<string> ParsePatterns(string? value) =>
        string.IsNullOrEmpty(value)
            ? []
            : value.Split(
                [',', ';', '\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
