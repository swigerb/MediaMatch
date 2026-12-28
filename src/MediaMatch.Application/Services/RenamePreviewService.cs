using System.Text.RegularExpressions;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Application.Services;

/// <summary>
/// Generates a preview of rename operations without modifying the file system.
/// Uses the Scriban expression engine and matching pipeline.
/// </summary>
public sealed partial class RenamePreviewService :
    IRenamePreviewService,
    IMatchSelectionPreviewService,
    IDatasourceRenamePreviewService,
    IParsedMetadataRenamePreviewService,
    IOptionsRenamePreviewService
{
    public const string AmbiguousSelectionWarning = "Ambiguous match requires explicit manual selection";
    private readonly IMatchingPipeline _pipeline;
    private readonly IExpressionEngine _expressionEngine;
    private readonly IFileIdentityProvider? _fileIdentityProvider;
    private readonly ILogger<RenamePreviewService>? _logger;
    private readonly IMediaInfoService? _mediaInfoService;
    private readonly MusicDetector _musicDetector = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="RenamePreviewService"/> class.
    /// </summary>
    /// <param name="pipeline">The matching pipeline used to detect and match media files.</param>
    /// <param name="expressionEngine">The expression engine used to evaluate rename patterns.</param>
    public RenamePreviewService(
        IMatchingPipeline pipeline,
        IExpressionEngine expressionEngine,
        IFileIdentityProvider? fileIdentityProvider = null,
        ILogger<RenamePreviewService>? logger = null,
        IMediaInfoService? mediaInfoService = null)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(expressionEngine);

        _pipeline = pipeline;
        _expressionEngine = expressionEngine;
        _fileIdentityProvider = fileIdentityProvider;
        _logger = logger;
        _mediaInfoService = mediaInfoService;
    }

    /// <inheritdoc/>
    public async Task<FileOrganizationPlan> PreviewPlanAsync(
        IReadOnlyList<string> filePaths,
        string renamePattern,
        string outputRoot,
        RenameAction action,
        CancellationToken ct = default) =>
        await PreviewPlanAsync(
            filePaths,
            renamePattern,
            outputRoot,
            action,
            new MatchingOptions(),
            ct).ConfigureAwait(false);

    /// <inheritdoc/>
    public async Task<FileOrganizationPlan> PreviewPlanAsync(
        IReadOnlyList<string> filePaths,
        string renamePattern,
        string outputRoot,
        RenameAction action,
        ParsedMetadataTransformOptions options,
        CancellationToken ct = default)
        => await PreviewPlanAsync(
                filePaths,
                renamePattern,
                outputRoot,
                action,
                new MatchingOptions(parsedMetadata: options),
                ct)
            .ConfigureAwait(false);

    /// <inheritdoc/>
    public async Task<FileOrganizationPlan> PreviewPlanAsync(
        IReadOnlyList<string> filePaths,
        string renamePattern,
        string outputRoot,
        RenameAction action,
        MatchingOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(renamePattern);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputRoot);
        ArgumentNullException.ThrowIfNull(options);

        var results = await PreviewAsync(
                filePaths,
                renamePattern,
                outputRoot,
                options,
                ct)
            .ConfigureAwait(false);
        var plan = new FileOrganizationPlan(
            Guid.NewGuid(),
            Path.GetFullPath(outputRoot),
            action,
            results);
        if (options.DeferCompanionExpansion)
            return FileOrganizationNoOp.MarkAlreadyOrganized(
                plan,
                _fileIdentityProvider,
                _logger);
        return FileOrganizationNoOp.MarkAlreadyOrganized(
            CompanionPlanBuilder.Expand(
                plan,
                includeSubtitles: true,
                includeSidecars: true),
            _fileIdentityProvider,
            _logger);
    }

    /// <inheritdoc/>
    public async Task<FileOrganizationPlan> PreviewPlanAsync(
        IReadOnlyList<string> filePaths,
        string renamePattern,
        string outputRoot,
        RenameAction action,
        string datasource,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(renamePattern);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(datasource);

        if (!_expressionEngine.Validate(renamePattern, out var validationError))
        {
            return new FileOrganizationPlan(
                Guid.NewGuid(),
                Path.GetFullPath(outputRoot),
                action,
                filePaths.Select(path => FileOrganizationResult.Failed(
                    path,
                    $"Invalid pattern: {validationError}")).ToList());
        }

        return await PreviewPlanAsync(
                filePaths,
                renamePattern,
                outputRoot,
                action,
                new MatchingOptions(datasource: datasource),
                ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<FileOrganizationResult>> PreviewAsync(
        IReadOnlyList<string> filePaths,
        string renamePattern,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(renamePattern);

        var groups = new List<FileOrganizationResult>(filePaths.Count);
        foreach (var filePath in filePaths)
        {
            ct.ThrowIfCancellationRequested();
            var root = Path.GetDirectoryName(Path.GetFullPath(filePath));
            if (string.IsNullOrEmpty(root))
                root = Directory.GetCurrentDirectory();

            var result = await PreviewOneAsync(filePath, renamePattern, root, ct).ConfigureAwait(false);
            groups.Add(result);
        }

        return groups;
    }

    /// <inheritdoc/>
    public async Task<FileOrganizationResult> PreviewSelectedAsync(
        string filePath,
        MatchSelection selection,
        string renamePattern,
        string outputRoot,
        CancellationToken ct = default) =>
        await PreviewSelectedAsync(
            filePath,
            selection,
            renamePattern,
            outputRoot,
            ParsedMetadataTransformOptions.None,
            ct).ConfigureAwait(false);

    /// <inheritdoc/>
    public async Task<FileOrganizationResult> PreviewSelectedAsync(
        string filePath,
        MatchSelection selection,
        string renamePattern,
        string outputRoot,
        ParsedMetadataTransformOptions options,
        CancellationToken ct = default)
        => await PreviewSelectedAsync(
                filePath,
                selection,
                renamePattern,
                outputRoot,
                new MatchingOptions(
                    selection: selection,
                    parsedMetadata: options),
                ct)
            .ConfigureAwait(false);

    private async Task<FileOrganizationResult> PreviewSelectedAsync(
        string filePath,
        MatchSelection selection,
        string renamePattern,
        string outputRoot,
        MatchingOptions options,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentException.ThrowIfNullOrWhiteSpace(renamePattern);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputRoot);

        try
        {
            if (!_expressionEngine.Validate(renamePattern, out var validationError))
                return FileOrganizationResult.Failed(filePath, $"Invalid pattern: {validationError}");
        }
        catch (Exception ex)
        {
            return FileOrganizationResult.Failed(filePath, $"Invalid pattern: {ex.Message}");
        }

        if (_pipeline is not IExactMatchingPipeline &&
            _pipeline is not IOptionsMatchingPipeline)
        {
            return FileOrganizationResult.Failed(
                filePath,
                "Exact provider selection is unavailable for this matching pipeline.");
        }

        try
        {
            var matchResult = await MatchAsync(
                    filePath,
                    options,
                    ct)
                .ConfigureAwait(false);
            var mediaInfo = await ProbeMediaInfoAsync(
                    filePath,
                    renamePattern,
                    ct)
                .ConfigureAwait(false);
            return GeneratePreview(
                filePath,
                matchResult,
                renamePattern,
                outputRoot,
                options.ParsedMetadata,
                mediaInfo);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return FileOrganizationResult.Failed(filePath, ex.Message);
        }
    }

    private async Task<IReadOnlyList<FileOrganizationResult>> PreviewAsync(
        IReadOnlyList<string> filePaths,
        string renamePattern,
        string outputRoot,
        MatchingOptions options,
        CancellationToken ct)
    {
        var results = new List<FileOrganizationResult>(filePaths.Count);
        foreach (var filePath in filePaths)
        {
            ct.ThrowIfCancellationRequested();
            results.Add(await PreviewOneAsync(
                    filePath,
                    renamePattern,
                    outputRoot,
                    options,
                    ct)
                .ConfigureAwait(false));
        }

        return results;
    }

    private async Task<FileOrganizationResult> PreviewOneAsync(
        string filePath,
        string renamePattern,
        string outputRoot,
        CancellationToken ct) =>
        await PreviewOneAsync(
            filePath,
            renamePattern,
            outputRoot,
            new MatchingOptions(),
            ct).ConfigureAwait(false);

    private async Task<MatchResult> PreviewSelectedMatchAsync(
        string filePath,
        MatchingOptions options,
        CancellationToken ct)
    {
        if (options.Selection is null)
            throw new InvalidOperationException("An explicit provider selection is required.");

        if (_pipeline is not IOptionsMatchingPipeline &&
            options.MediaType is null &&
            options.Datasource is null &&
            _pipeline is IExactMatchingPipeline exact)
        {
            return options.ParsedMetadata.HasReplacements &&
                _pipeline is IParsedMetadataMatchingPipeline parsed
                    ? await parsed
                        .ProcessAsync(
                            filePath,
                            options.Selection,
                            options.ParsedMetadata,
                            ct)
                        .ConfigureAwait(false)
                    : await exact
                        .ProcessAsync(filePath, options.Selection, ct)
                        .ConfigureAwait(false);
        }

        if (_pipeline is IOptionsMatchingPipeline)
            return await MatchAsync(filePath, options, ct).ConfigureAwait(false);

        throw new InvalidOperationException(
            "Operation-scoped exact provider selection is unavailable for this matching pipeline.");
    }

    private async Task<MatchResult> MatchAsync(
        string filePath,
        MatchingOptions options,
        CancellationToken ct)
    {
        if (_pipeline is IOptionsMatchingPipeline operationPipeline)
            return await operationPipeline
                .ProcessAsync(filePath, options, ct)
                .ConfigureAwait(false);

        if (options.Datasource is not null)
        {
            if (options.ParsedMetadata.HasReplacements)
                throw new InvalidOperationException(
                    "Parsed metadata replacements with a datasource restriction are unavailable for this matching pipeline.");

            var batch = await _pipeline
                .ProcessBatchAsync([filePath], options.Datasource, ct)
                .ConfigureAwait(false);
            return batch[0];
        }

        if (options.Selection is not null)
            return await PreviewSelectedMatchAsync(filePath, options, ct).ConfigureAwait(false);

        return options.ParsedMetadata.HasReplacements &&
            _pipeline is IParsedMetadataMatchingPipeline parsed
                ? await parsed
                    .ProcessAsync(filePath, options.ParsedMetadata, ct)
                    .ConfigureAwait(false)
                : await _pipeline
                    .ProcessAsync(filePath, ct)
                    .ConfigureAwait(false);
    }

    private async Task<FileOrganizationResult> PreviewOneAsync(
        string filePath,
        string renamePattern,
        string outputRoot,
        MatchingOptions options,
        CancellationToken ct)
    {
        try
        {
            if (!_expressionEngine.Validate(renamePattern, out var validationError))
            {
                return FileOrganizationResult.Failed(filePath, $"Invalid pattern: {validationError}");
            }
        }
        catch (Exception ex)
        {
            return FileOrganizationResult.Failed(filePath, $"Invalid pattern: {ex.Message}");
        }

        try
        {
            var matchResult = options.Selection is not null
                ? await PreviewSelectedMatchAsync(
                        filePath,
                        options,
                        ct)
                    .ConfigureAwait(false)
                : await MatchAsync(filePath, options, ct).ConfigureAwait(false);
            var mediaInfo = await ProbeMediaInfoAsync(
                    filePath,
                    renamePattern,
                    ct)
                .ConfigureAwait(false);
            return GeneratePreview(
                filePath,
                matchResult,
                renamePattern,
                outputRoot,
                options.ParsedMetadata,
                mediaInfo);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return FileOrganizationResult.Failed(filePath, ex.Message);
        }
    }

    private FileOrganizationResult GeneratePreview(
        string filePath,
        MatchResult matchResult,
        string renamePattern,
        string outputRoot,
        ParsedMetadataTransformOptions options,
        MediaInfoResult? mediaInfo)
    {
        var warnings = new List<string>();
        if (matchResult.IsMatch && matchResult.Confidence < 0.5f)
            warnings.Add("Low confidence match");

        if (!matchResult.IsApplyReady)
        {
            var reason = matchResult.IsAmbiguous
                ? AmbiguousSelectionWarning
                : matchResult.ResolutionStatus ==
                    Core.Models.MetadataResolutionStatus.NotConfigured
                    ? $"Datasource '{matchResult.ResolutionProviderId}' is not configured. Configure it in Settings."
                : matchResult.ResolutionStatus ==
                    Core.Models.MetadataResolutionStatus.ProviderUnavailable
                    ? $"Datasource '{matchResult.ResolutionProviderId}' is unavailable for this media type."
                : matchResult.IsMatch
                    ? "Low confidence or incomplete match requires explicit manual approval"
                    : matchResult.Explanation ?? "No match found from any provider";
            warnings.Insert(0, reason);
            return new FileOrganizationResult(
                filePath, null, matchResult.Confidence, matchResult.MediaType,
                warnings,
                Success: false,
                Identity: matchResult.IsAmbiguous ? null : MatchIdentity.From(matchResult),
                Candidates: matchResult.Candidates);
        }

        var musicTrack = matchResult.Music ??
            (matchResult.MediaType is MediaType.Music ? _musicDetector.DetectFromFile(filePath) : null);
        var identity = MatchIdentity.From(matchResult);
        var bindings = new SanitizedMediaBindings(
            MediaInfoExpressionBindings.Wrap(
                CreateBindings(matchResult, musicTrack, filePath, options),
                mediaInfo),
            renamePattern,
            warnings);
        if (!_expressionEngine.Validate(renamePattern, bindings, out var bindingError))
        {
            return new FileOrganizationResult(
                filePath,
                null,
                matchResult.Confidence,
                matchResult.MediaType,
                [$"Invalid pattern: {bindingError}", .. warnings],
                Success: false,
                identity);
        }

        var newName = _expressionEngine.Evaluate(
            renamePattern,
            bindings);

        if (string.IsNullOrWhiteSpace(newName))
        {
            return new FileOrganizationResult(
                filePath, null, matchResult.Confidence, matchResult.MediaType,
                ["Pattern produced empty result", .. warnings], Success: false, identity);
        }

        // Preserve original extension
        var ext = Path.GetExtension(filePath);
        if (!string.IsNullOrEmpty(ext) && !newName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            newName += ext;

        if (!DestinationPathSafety.TryCreateDestination(
            outputRoot,
            newName,
            out var newPath,
            out var pathError))
        {
            // Tags without an album can't fill a pattern with an album folder.
            warnings.Insert(0, matchResult.Explanation ?? pathError);
            return new FileOrganizationResult(
                filePath,
                string.IsNullOrEmpty(newPath) ? Path.Combine(outputRoot, newName) : newPath,
                matchResult.Confidence,
                matchResult.MediaType,
                warnings,
                Success: false,
                identity);
        }

        return new FileOrganizationResult(
            filePath, newPath, matchResult.Confidence, matchResult.MediaType,
            warnings, Success: true, identity, matchResult.Candidates);
    }

    private async Task<MediaInfoResult?> ProbeMediaInfoAsync(
        string filePath,
        string renamePattern,
        CancellationToken ct)
    {
        if (_mediaInfoService is null || !RequiresTechnicalProbe(renamePattern))
            return null;

        try
        {
            return await _mediaInfoService
                .GetMediaInfoAsync(filePath, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(
                ex,
                "Unable to probe technical expression values for {File}",
                filePath);
            return null;
        }
    }

    private static bool RequiresTechnicalProbe(string expression) =>
        TechnicalTokenRegex().IsMatch(expression);

    // Whole tokens inside braces only: {track} must not probe because it contains "ac".
    [GeneratedRegex(
        @"\{[^{}]*\b(?:resolution|hdr|dovi|acf|bitdepth|vf|vc|ac|channels)\b[^{}]*\}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TechnicalTokenRegex();

    // A provider's own ID belongs to that provider's service and never to another one.
    private static ExternalIds? GetProviderIds(string? providerKey, string? nativeId) =>
        providerKey?.ToLowerInvariant() switch
        {
            "tmdb" => ExternalIds.Create(ExternalIdType.Tmdb, nativeId),
            "tvdb" => ExternalIds.Create(ExternalIdType.Tvdb, nativeId),
            "tvmaze" => ExternalIds.Create(ExternalIdType.TvMaze, nativeId),
            _ => null
        };

    private static IMediaBindings CreateBindings(
        MatchResult matchResult,
        MusicTrack? musicTrack,
        string filePath,
        ParsedMetadataTransformOptions options)
    {
        if (musicTrack is not null)
            return MediaBindings.ForMusic(musicTrack, filePath);

        var parsedFileNameStem = ParsedMetadataTransformer.ApplyFileNameStem(filePath, options);
        if (matchResult.Episode is not null)
            return MediaBindings.ForEpisode(
                matchResult.Episode,
                matchResult.SeriesInfo,
                filePath,
                parsedOriginalFileNameStem: parsedFileNameStem,
                endEpisode: matchResult.EndEpisode ?? matchResult.Episode.EndEpisode,
                providerIds: GetProviderIds(
                    matchResult.ProviderKey,
                    matchResult.SeriesInfo?.Id ?? matchResult.Episode.SeriesId));

        if (matchResult.Movie is not null)
            return MediaBindings.ForMovie(
                matchResult.Movie,
                matchResult.MovieInfo,
                filePath,
                parsedOriginalFileNameStem: parsedFileNameStem,
                providerIds: GetProviderIds(
                    matchResult.ProviderKey,
                    matchResult.Movie.ProviderId));

        // Fallback: minimal bindings
        return MediaBindings.ForMovie(
            new Movie("Unknown", 0),
            filePath: filePath,
            parsedOriginalFileNameStem: parsedFileNameStem);
    }

    private sealed class SanitizedMediaBindings(
        IMediaBindings inner,
        string renamePattern,
        List<string> warnings) : IMediaBindings
    {
        private ExpressionMediaKind MediaKind =>
            inner.HasBinding("artist") ? ExpressionMediaKind.Music
            : inner.HasBinding("s00e00") ? ExpressionMediaKind.Episode
            : ExpressionMediaKind.Movie;

        public object? GetValue(string name) => Sanitize(
            name,
            inner.GetValue(name));

        public IReadOnlyDictionary<string, object?> GetAllBindings() =>
            inner.GetAllBindings().ToDictionary(
                pair => pair.Key,
                pair => Sanitize(pair.Key, pair.Value));

        public bool HasBinding(string name) => inner.HasBinding(name);

        private object? Sanitize(string token, object? value) => value switch
        {
            string text => SanitizeText(token, text),
            IEnumerable<string> values => values
                .Select(text => SanitizeText(token, text))
                .ToList(),
            _ => value
        };

        private string SanitizeText(string token, string text)
        {
            var sanitized = DestinationPathSafety.SanitizeMetadataSegment(
                text,
                out var changedPathSemantics);
            if (changedPathSemantics && IsReferenced(token))
            {
                var field = ExpressionTokenDisplayNames.Resolve(token, MediaKind);
                var warning = SafeNamingAdjustment.Format(field, text, sanitized);
                if (!warnings.Contains(warning, StringComparer.Ordinal))
                    warnings.Add(warning);
            }

            return sanitized;
        }

        private bool IsReferenced(string token) =>
            renamePattern.Contains($"{{{token}}}", StringComparison.Ordinal) ||
            renamePattern.Contains($"{{{{{token}}}}}", StringComparison.Ordinal) ||
            renamePattern.Contains($" {token}}}", StringComparison.Ordinal);
    }
}
