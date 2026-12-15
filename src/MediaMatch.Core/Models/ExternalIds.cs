using System.Globalization;
using MediaMatch.Core.Providers;

namespace MediaMatch.Core.Models;

/// <summary>A canonical set of external identities for one media item.</summary>
public sealed record ExternalIds
{
    private string? _imdbId;
    private string? _tmdbId;
    private string? _tvdbId;
    private string? _tvMazeId;
    private string? _aniListId;
    private string? _malId;
    private string? _wikidataId;

    public ExternalIds(
        string? ImdbId = null,
        string? TmdbId = null,
        string? TvdbId = null,
        string? TvMazeId = null,
        string? AniListId = null,
        string? MalId = null,
        string? WikidataId = null)
    {
        this.ImdbId = ImdbId;
        this.TmdbId = TmdbId;
        this.TvdbId = TvdbId;
        this.TvMazeId = TvMazeId;
        this.AniListId = AniListId;
        this.MalId = MalId;
        this.WikidataId = WikidataId;
    }

    public string? ImdbId
    {
        get => _imdbId;
        init => _imdbId = NormalizeImdbId(value);
    }

    public string? TmdbId
    {
        get => _tmdbId;
        init => _tmdbId = NormalizePositiveInteger(value);
    }

    public string? TvdbId
    {
        get => _tvdbId;
        init => _tvdbId = NormalizePositiveInteger(value);
    }

    public string? TvMazeId
    {
        get => _tvMazeId;
        init => _tvMazeId = NormalizePositiveInteger(value);
    }

    public string? AniListId
    {
        get => _aniListId;
        init => _aniListId = NormalizePositiveInteger(value);
    }

    public string? MalId
    {
        get => _malId;
        init => _malId = NormalizePositiveInteger(value);
    }

    public string? WikidataId
    {
        get => _wikidataId;
        init => _wikidataId = NormalizeWikidataId(value);
    }

    public static ExternalIds Empty { get; } = new();

    public static ExternalIds Create(
        ExternalIdType type,
        string? value)
    {
        if (!TryNormalize(type, value, out var normalized))
            return Empty;

        return With(Empty, type, normalized);
    }

    public ExternalIdMergeResult Merge(ExternalIds? other)
    {
        if (other is null)
            return new ExternalIdMergeResult(this.Normalize(), []);

        var current = Normalize();
        var incoming = other.Normalize();
        var merged = new ExternalIds(
            MergeValue(ExternalIdType.Imdb, current.ImdbId, incoming.ImdbId),
            MergeValue(ExternalIdType.Tmdb, current.TmdbId, incoming.TmdbId),
            MergeValue(ExternalIdType.Tvdb, current.TvdbId, incoming.TvdbId),
            MergeValue(ExternalIdType.TvMaze, current.TvMazeId, incoming.TvMazeId),
            MergeValue(ExternalIdType.AniList, current.AniListId, incoming.AniListId),
            MergeValue(ExternalIdType.Mal, current.MalId, incoming.MalId),
            MergeValue(ExternalIdType.Wikidata, current.WikidataId, incoming.WikidataId));
        var conflicts = Enum.GetValues<ExternalIdType>()
            .Select(type => new ExternalIdConflict(
                type,
                current.Get(type),
                incoming.Get(type)))
            .Where(conflict =>
                conflict.ExistingValue is not null &&
                conflict.IncomingValue is not null &&
                !conflict.ExistingValue.Equals(
                    conflict.IncomingValue,
                    StringComparison.OrdinalIgnoreCase))
            .ToList();
        return new ExternalIdMergeResult(merged, conflicts);
    }

    public string? Get(ExternalIdType type) =>
        type switch
        {
            ExternalIdType.Imdb => NormalizeImdbId(ImdbId),
            ExternalIdType.Tmdb => NormalizePositiveInteger(TmdbId),
            ExternalIdType.Tvdb => NormalizePositiveInteger(TvdbId),
            ExternalIdType.TvMaze => NormalizePositiveInteger(TvMazeId),
            ExternalIdType.AniList => NormalizePositiveInteger(AniListId),
            ExternalIdType.Mal => NormalizePositiveInteger(MalId),
            ExternalIdType.Wikidata => NormalizeWikidataId(WikidataId),
            _ => null
        };

    public ExternalIds Normalize() =>
        new(
            NormalizeImdbId(ImdbId),
            NormalizePositiveInteger(TmdbId),
            NormalizePositiveInteger(TvdbId),
            NormalizePositiveInteger(TvMazeId),
            NormalizePositiveInteger(AniListId),
            NormalizePositiveInteger(MalId),
            NormalizeWikidataId(WikidataId));

    public static bool TryNormalize(
        ExternalIdType type,
        string? value,
        out string normalized)
    {
        normalized = type switch
        {
            ExternalIdType.Imdb => NormalizeImdbId(value),
            ExternalIdType.Tmdb => NormalizePositiveInteger(value),
            ExternalIdType.Tvdb => NormalizePositiveInteger(value),
            ExternalIdType.TvMaze => NormalizePositiveInteger(value),
            ExternalIdType.AniList => NormalizePositiveInteger(value),
            ExternalIdType.Mal => NormalizePositiveInteger(value),
            ExternalIdType.Wikidata => NormalizeWikidataId(value),
            _ => null
        } ?? string.Empty;
        return normalized.Length > 0;
    }

    private static string? MergeValue(
        ExternalIdType type,
        string? existing,
        string? incoming)
    {
        if (existing is not null)
            return existing;

        return incoming is not null &&
            TryNormalize(type, incoming, out var normalized)
                ? normalized
                : null;
    }

    private static ExternalIds With(
        ExternalIds ids,
        ExternalIdType type,
        string value) =>
        type switch
        {
            ExternalIdType.Imdb => ids with { ImdbId = value },
            ExternalIdType.Tmdb => ids with { TmdbId = value },
            ExternalIdType.Tvdb => ids with { TvdbId = value },
            ExternalIdType.TvMaze => ids with { TvMazeId = value },
            ExternalIdType.AniList => ids with { AniListId = value },
            ExternalIdType.Mal => ids with { MalId = value },
            ExternalIdType.Wikidata => ids with { WikidataId = value },
            _ => ids
        };

    private static string? NormalizeImdbId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var text = value.Trim();
        if (text.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
            text = text[2..];
        if (text.Length == 0 || text.Any(character => character is < '0' or > '9'))
            return null;

        return $"tt{text}";
    }

    private static string? NormalizePositiveInteger(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !long.TryParse(
                value.Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var id) ||
            id <= 0)
        {
            return null;
        }

        return id.ToString(CultureInfo.InvariantCulture);
    }

    private static string? NormalizeWikidataId(string? value) =>
        WikidataProviderId.IsWellFormed(value)
            ? WikidataProviderId.Normalize(value!.Trim())
            : null;
}

/// <summary>One external-ID disagreement found while merging provider identities.</summary>
public sealed record ExternalIdConflict(
    ExternalIdType IdType,
    string? ExistingValue,
    string? IncomingValue);

/// <summary>Result of a non-destructive external-ID merge.</summary>
public sealed record ExternalIdMergeResult(
    ExternalIds Ids,
    IReadOnlyList<ExternalIdConflict> Conflicts);
