using System.Text.RegularExpressions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Matching;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Application.MissingEpisodes;

/// <inheritdoc />
public sealed partial class MissingEpisodesService : IMissingEpisodesService
{
    private const float SimilarTitle = 0.85f;
    private const int MaxSameNameShows = 5;

    private readonly IMediaProviderRegistry _registry;
    private readonly IProviderFailureDiagnostics? _failures;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MissingEpisodesService> _logger;

    /// <summary>Initializes the service.</summary>
    public MissingEpisodesService(
        IMediaProviderRegistry registry,
        IProviderFailureDiagnostics? failures = null,
        TimeProvider? timeProvider = null,
        ILogger<MissingEpisodesService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
        _failures = failures;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<MissingEpisodesService>.Instance;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> AvailableProviderIds =>
        MissingEpisodesSupport.ProviderIds
            .Where(id => _registry.Find(id)?.IsConfigured == true)
            .ToArray();

    /// <inheritdoc />
    public async Task<MissingEpisodesReport> FindAsync(
        MissingEpisodesRequest request,
        IProgress<MissingEpisodesProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var provider = _registry.Find(request.ProviderId);
        if (provider is null ||
            !MissingEpisodesSupport.ProviderIds.Contains(provider.Id, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"'{request.ProviderId}' has no complete episode lists.", nameof(request));
        }
        if (!MissingEpisodesSupport.Supports(provider.Id, request.Order))
        {
            throw new ArgumentException(
                $"{provider.DisplayName} has no {request.Order} episode order.", nameof(request));
        }

        var (groups, ignored) = GroupByShow(request);
        var found = new List<ShowResult>(groups.Count);
        for (var index = 0; index < groups.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new(index, groups.Count, groups[index].Title));
            found.Add(await IdentifyAsync(provider, groups[index], request, ct).ConfigureAwait(false));
        }
        progress?.Report(new(groups.Count, groups.Count, string.Empty));

        // "Show" and "Show (2008)" can be the same show, so compare the files of both together.
        var shows = found
            .Where(item => item.Series is null)
            .Select(item => new MissingEpisodesShow(
                item.Group.Title,
                null,
                item.Status,
                item.Group.Files.Count,
                [],
                [],
                Failure: item.Failure))
            .Concat(found
                .Where(item => item.Series is not null)
                .GroupBy(item => item.Series!.Id, StringComparer.Ordinal)
                .Select(same => Compare(same.ToArray(), request)))
            .OrderBy(show => show.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        return new MissingEpisodesReport(
            provider.Id, provider.DisplayName, request.Order, shows, ignored);
    }

    private static (List<ShowGroup> Groups, int Ignored) GroupByShow(MissingEpisodesRequest request)
    {
        var files = request.Files
            .Where(path => MediaFileDiscovery.IsSupportedVideo(path) && !LibraryEpisodeFile.IsExtra(path))
            .Select(LibraryEpisodeFile.Parse)
            .ToArray();
        var groups = files
            .Where(file => file.HasEpisode && (request.SeriesId is not null || file.Title.Length > 0))
            .GroupBy(file => request.SeriesId is not null
                ? string.Empty
                : $"{TitleSimilarity.Normalize(file.Title)}|{file.Year}|{string.Join(',', file.ProviderIds.Values)}")
            .Select(group => new ShowGroup(group.First().Title, group.ToList()))
            .ToList();

        // A video in a show's folder that names no episode may be the one that seems missing.
        var ignored = 0;
        foreach (var file in files.Where(file => !file.HasEpisode || file.Title.Length == 0 && request.SeriesId is null))
        {
            var folder = Path.GetDirectoryName(file.Path);
            var owner = groups.FirstOrDefault(group => file.FolderSeason is not null &&
                group.Files.Any(other => string.Equals(
                    Path.GetDirectoryName(other.Path), folder, StringComparison.OrdinalIgnoreCase)));
            if (owner is null)
                ignored++;
            else
                owner.Files.Add(file);
        }

        return (groups, ignored);
    }

    private async Task<ShowResult> IdentifyAsync(
        IMediaMetadataProvider provider,
        ShowGroup group,
        MissingEpisodesRequest request,
        CancellationToken ct)
    {
        using var scope = _failures?.BeginScope(captureUnavailable: true);
        try
        {
            var result = await FindSeriesAsync(provider, group, request, ct).ConfigureAwait(false);

            // Providers can answer a refused or failed request with an empty or partial list.
            return scope is { Failures: [var failure, ..] }
                ? new ShowResult(group, MissingEpisodesStatus.ServiceUnavailable, Failure: failure)
                : result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "{Provider} could not list the episodes of a show", provider.Id);
            return new ShowResult(
                group,
                MissingEpisodesStatus.ServiceUnavailable,
                Failure: scope?.Failures.FirstOrDefault());
        }
    }

    private async Task<ShowResult> FindSeriesAsync(
        IMediaMetadataProvider provider,
        ShowGroup group,
        MissingEpisodesRequest request,
        CancellationToken ct)
    {
        var first = group.Files[0];
        if ((request.SeriesId ?? first.ProviderIds.GetValueOrDefault(provider.Id)) is { } knownId)
        {
            var known = await LookupAsync(provider, knownId, ct).ConfigureAwait(false);
            var series = new Series(knownId, known?.Title ?? group.Title);
            var episodes = await GetEpisodesAsync(provider, known, knownId, request.Order, ct).ConfigureAwait(false);
            return new ShowResult(group, MissingEpisodesStatus.Complete, series, episodes);
        }

        var candidates = await SearchAsync(provider, group.Title, first.Year, ct).ConfigureAwait(false);
        if (candidates.Count == 0 &&
            first.LibraryTitle is { Length: > 0 } libraryTitle &&
            !libraryTitle.Equals(group.Title, StringComparison.OrdinalIgnoreCase))
        {
            candidates = await SearchAsync(provider, libraryTitle, first.Year, ct).ConfigureAwait(false);
        }
        if (candidates.Count == 0)
            return new ShowResult(group, MissingEpisodesStatus.NotIdentified);

        // Several shows can share a name. The files belong to the show whose list they fit best.
        ShowResult? best = null;
        var bestFit = -1;
        var isAmbiguous = false;
        foreach (var candidate in candidates)
        {
            var id = candidate.ProviderSeriesId ?? candidate.ProviderId;
            var episodes = await GetEpisodesAsync(provider, candidate, id, request.Order, ct).ConfigureAwait(false);
            var fit = candidates.Count == 1
                ? 0
                : EpisodeGapFinder.Compare(episodes, group.Files, request.Order, false, Today()).MatchedFileCount;
            if (fit == bestFit)
                isAmbiguous = true;
            if (fit <= bestFit)
                continue;

            bestFit = fit;
            isAmbiguous = false;
            best = new ShowResult(
                group,
                MissingEpisodesStatus.Complete,
                new Series(id, candidate.Title),
                episodes);
        }

        return best! with { IsAmbiguous = isAmbiguous };
    }

    private async Task<IReadOnlyList<MediaCandidate>> SearchAsync(
        IMediaMetadataProvider provider,
        string title,
        int? year,
        CancellationToken ct)
    {
        var results = await provider
            .SearchAsync(new MediaSearchQuery(title, MediaKinds.TvEpisode, year), ct)
            .ConfigureAwait(false);
        var wanted = PlainTitle(title);
        var sameName = results
            .Where(candidate => new[] { candidate.Title }
                .Concat(candidate.Aliases ?? [])
                .Any(name => TitleSimilarity.Compare(title, name) >= 1f ||
                    TitleSimilarity.Compare(wanted, PlainTitle(name)) >= 1f))
            .Take(MaxSameNameShows)
            .ToArray();
        if (sameName.Length == 0)
        {
            return results
                .Select(candidate => (Candidate: candidate, Score: TitleSimilarity.Compare(
                    title, [candidate.Title, .. candidate.Aliases ?? []])))
                .Where(item => item.Score >= SimilarTitle)
                .OrderByDescending(item => item.Score)
                .Take(1)
                .Select(item => item.Candidate)
                .ToArray();
        }

        // "The Office (US)" names one of them outright.
        var exact = sameName
            .Where(candidate => TitleSimilarity.Compare(title, candidate.Title) >= 1f)
            .ToArray();
        if (PlainTitle(title) != title && exact.Length == 1)
            return exact;
        if (year is null || sameName.Length == 1)
            return sameName;

        var fromYear = new List<MediaCandidate>();
        foreach (var candidate in sameName)
        {
            var premiere = candidate.PremiereYear ??
                TitleYear(candidate.Title) ??
                (await LookupAsync(provider, candidate.ProviderSeriesId ?? candidate.ProviderId, ct)
                    .ConfigureAwait(false))?.PremiereYear;
            if (premiere == year)
                fromYear.Add(candidate);
        }

        return fromYear.Count > 0 ? fromYear : sameName;
    }

    private static async Task<MediaCandidate?> LookupAsync(
        IMediaMetadataProvider provider,
        string id,
        CancellationToken ct) =>
        await provider.LookupByExternalIdAsync(
            provider.Id.ToLowerInvariant() switch
            {
                "tmdb" => ExternalIdType.Tmdb,
                "tvdb" => ExternalIdType.Tvdb,
                _ => ExternalIdType.TvMaze
            },
            id,
            ct).ConfigureAwait(false);

    private static Task<IReadOnlyList<Episode>> GetEpisodesAsync(
        IMediaMetadataProvider provider,
        MediaCandidate? candidate,
        string id,
        SortOrder order,
        CancellationToken ct)
    {
        // TheTVDB keeps a list for each order. The others have one list, and its absolute
        // numbers follow from it.
        var listed = provider.Id.Equals("tvdb", StringComparison.OrdinalIgnoreCase)
            ? order
            : SortOrder.Airdate;
        return candidate is null
            ? provider.GetEpisodesAsync(id, listed, ct)
            : provider.GetEpisodesAsync(candidate, listed, ct);
    }

    private MissingEpisodesShow Compare(
        IReadOnlyList<ShowResult> same,
        MissingEpisodesRequest request)
    {
        var files = same.SelectMany(item => item.Group.Files).ToArray();
        var series = same[0].Series!;
        var show = new MissingEpisodesShow(
            series.Title,
            series.Id,
            MissingEpisodesStatus.Complete,
            files.Length,
            [],
            [],
            same.Any(item => item.IsAmbiguous));
        if (same[0].Episodes.Count == 0)
            return show with { Status = MissingEpisodesStatus.NoEpisodeList };

        var result = EpisodeGapFinder.Compare(
            same[0].Episodes, files, request.Order, request.IncludeSpecials, Today());
        if (result.MatchedFileCount == 0 && result.UnmatchedFiles.Count > 0)
        {
            return show with
            {
                Status = MissingEpisodesStatus.NumberingMismatch,
                UnmatchedFiles = result.UnmatchedFiles
            };
        }

        return show with
        {
            Status = result.Seasons.Count > 0
                ? MissingEpisodesStatus.HasGaps
                : MissingEpisodesStatus.Complete,
            Seasons = result.Seasons,
            UnmatchedFiles = result.UnmatchedFiles
        };
    }

    private SimpleDate Today() =>
        SimpleDate.FromDateOnly(DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime));

    // "Ghosts (US)" and "Ghosts (2021)" are both called "Ghosts".
    private static string PlainTitle(string title) =>
        TitleSuffixRegex().Replace(title, string.Empty);

    private static int? TitleYear(string title) =>
        TitleSuffixRegex().Match(title) is { Success: true } match &&
        int.TryParse(match.Groups[1].Value, out var year)
            ? year
            : null;

    [GeneratedRegex(@"\s*\((\d{4}|[A-Z]{2})\)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TitleSuffixRegex();

    private sealed record ShowGroup(string Title, List<LibraryEpisodeFile> Files);

    private sealed record Series(string Id, string Title);

    private sealed record ShowResult(
        ShowGroup Group,
        MissingEpisodesStatus Status,
        Series? Series = null,
        IReadOnlyList<Episode>? EpisodeList = null,
        bool IsAmbiguous = false,
        ProviderFailure? Failure = null)
    {
        public IReadOnlyList<Episode> Episodes => EpisodeList ?? [];
    }
}
