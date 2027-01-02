using System.Globalization;
using MediaMatch.App.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.App.ViewModels;

/// <summary>One labelled line of a poster preview card, such as "Network: HBO".</summary>
public sealed record MediaPreviewDetail(string Label, string Value)
{
    /// <summary>Gets the label with the locale's separator, for example "Network:".</summary>
    public string LabelText => UiText.Format("MediaPreviewDetailLabel", Label);

    /// <summary>Gets the label and value as one line.</summary>
    public string Text => $"{LabelText} {Value}";
}

/// <summary>
/// Everything a poster preview card can show about one match. It holds no UI types, so the
/// Rename rows and the Episodes panel can both build it. The card hides every empty field.
/// </summary>
public sealed record MediaPreviewInfo(
    MediaType MediaType,
    string Title,
    string? Subtitle = null,
    string? PosterUrl = null,
    string? ProviderName = null,
    string? ProviderId = null,
    double? Confidence = null,
    DateOnly? Date = null,
    string? Network = null,
    IReadOnlyList<string>? Genres = null,
    double? Rating = null,
    string? Status = null,
    string? Overview = null)
{
    /// <summary>
    /// Builds a card from a provider match, or returns null when nothing was matched. Fields the
    /// match lacks are taken from <paramref name="details"/>, such as the same title among the candidates.
    /// </summary>
    public static MediaPreviewInfo? FromIdentity(
        MatchIdentity? identity,
        string? posterUrl = null,
        double? confidence = null,
        MatchIdentity? details = null)
    {
        if (identity is null || string.IsNullOrWhiteSpace(identity.Title))
            return null;

        return new MediaPreviewInfo(
            identity.MediaType,
            identity.Title.Trim(),
            Subtitle: FormatSubtitle(identity),
            PosterUrl: FirstText(posterUrl, identity.PosterUrl, details?.PosterUrl),
            ProviderName: FileItemViewModel.NormalizeProviderDisplayName(identity.ProviderSource),
            ProviderId: identity.ProviderId,
            Confidence: confidence ?? identity.Confidence,
            Date: (identity.AirDate ?? details?.AirDate)?.ToDateOnly(),
            Network: FirstText(identity.Network, details?.Network),
            Genres: identity.Genres is { Count: > 0 } ? identity.Genres : details?.Genres,
            Rating: identity.Rating ?? details?.Rating,
            Status: FirstText(identity.Status, details?.Status),
            Overview: FirstText(identity.Synopsis, details?.Synopsis));
    }

    /// <summary>Gets whether the card has a web address for a poster.</summary>
    public bool HasPoster => ThumbnailUriPolicy.TryCreateHttpUri(PosterUrl, out _);

    public bool HasSubtitle => !string.IsNullOrWhiteSpace(Subtitle);

    public bool HasOverview => !string.IsNullOrWhiteSpace(Overview);

    /// <summary>Gets the glyph shown when there is no poster.</summary>
    public string Glyph => MediaType switch
    {
        MediaType.Movie => "\uE8B2",
        MediaType.TvSeries or MediaType.Anime => "\uE786",
        MediaType.Music => "\uE8D6",
        MediaType.Subtitle => "\uE7F0",
        _ => "\uE714"
    };

    /// <summary>Gets the provider and its ID, for example "TVmaze #54723".</summary>
    public string ProviderDisplay =>
        string.IsNullOrWhiteSpace(ProviderName)
            ? string.Empty
            : string.IsNullOrWhiteSpace(ProviderId)
                ? ProviderName.Trim()
                : $"{ProviderName.Trim()} #{ProviderId.Trim()}";

    /// <summary>Gets the labelled details that have a value, in display order.</summary>
    public IReadOnlyList<MediaPreviewDetail> Details
    {
        get
        {
            var culture = CultureInfo.CurrentCulture;
            var isMovie = MediaType == MediaType.Movie;
            var details = new List<MediaPreviewDetail>();
            Add("MediaPreviewSource", ProviderDisplay);
            if (Confidence is { } confidence && confidence is > 0 and <= 1)
                Add("MediaPreviewConfidence", confidence.ToString("P0", culture));
            if (Date is { } date)
                Add(isMovie ? "MediaPreviewReleased" : "MediaPreviewAired", date.ToString("d", culture));
            Add(isMovie ? "MediaPreviewStudio" : "MediaPreviewNetwork", Network);
            if (Genres is not null)
            {
                Add("MediaPreviewGenres", string.Join(
                    ", ",
                    Genres.Where(genre => !string.IsNullOrWhiteSpace(genre)).Select(genre => genre.Trim())));
            }
            if (Rating is { } rating && rating is > 0 and <= 10)
                Add("MediaPreviewRating", UiText.Format("MediaPreviewRatingValue", rating.ToString("0.#", culture)));
            Add("MediaPreviewStatus", Status);
            return details;

            void Add(string labelKey, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    details.Add(new MediaPreviewDetail(UiText.Get(labelKey), value.Trim()));
            }
        }
    }

    /// <summary>Gets everything on the card as one description for screen readers.</summary>
    public string AutomationName
    {
        get
        {
            var parts = new List<string> { Title };
            if (HasSubtitle)
                parts.Add(Subtitle!.Trim());
            parts.AddRange(Details.Select(detail => detail.Text));
            if (!HasPoster)
                parts.Add(UiText.Get("MediaPreviewNoPoster"));
            if (HasOverview)
                parts.Add(Overview!.Trim());
            return UiText.Format("MediaPreviewAutomationName", string.Join(". ", parts));
        }
    }

    private static string? FirstText(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();

    private static string? FormatSubtitle(MatchIdentity identity)
    {
        if (identity.MediaType is not (MediaType.TvSeries or MediaType.Anime))
            return identity.Year?.ToString(CultureInfo.InvariantCulture);

        var code = identity switch
        {
            { Season: { } season, EpisodeNumber: { } episode, EndEpisode: { } end } when end > episode =>
                $"S{season:00}E{episode:00}-E{end:00}",
            { Season: { } season, EpisodeNumber: { } episode } => $"S{season:00}E{episode:00}",
            { EpisodeNumber: { } episode } => $"E{episode:00}",
            _ => null
        };
        var parts = new[] { code, identity.EpisodeTitle?.Trim() }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .ToArray();
        return parts.Length > 0
            ? string.Join(" · ", parts)
            : (identity.Year ?? identity.PremiereYear)?.ToString(CultureInfo.InvariantCulture);
    }
}
