using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;

namespace MediaMatch.App.Dialogs;

/// <summary>
/// ViewModel for the match selection dialog.
/// Displays ranked match candidates and captures the user's selection.
/// </summary>
public partial class MatchSelectionViewModel : ObservableObject
{
    [ObservableProperty]
    public partial string FileName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial MatchSuggestion? SelectedMatch { get; set; }

    [ObservableProperty]
    public partial string? SelectedProviderName { get; set; }

    [ObservableProperty]
    public partial string ProviderId { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ValidationMessage { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedMediaTypeIndex))]
    public partial string? SelectedMediaTypeName { get; set; }

    [ObservableProperty]
    public partial string ManualSearchQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSearching { get; set; }

    [ObservableProperty]
    public partial string SearchStatus { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ApplySeriesChoice { get; set; }

    public bool IsProviderIdOnly { get; private set; }

    /// <summary>Gets the AI service that named the shown candidates, if one did.</summary>
    public string? SuggestedBy { get; private set; }

    /// <summary>Gets where the shown candidates come from and that they need a check.</summary>
    [ObservableProperty]
    public partial string SuggestionNote { get; private set; } = string.Empty;

    public bool RequiresMediaTypeSelection =>
        IsProviderIdOnly && DetectedMediaType == MediaType.Unknown;

    public bool HasProviderNames => ProviderNames.Count > 0;

    public bool CanSearch =>
        !IsProviderIdOnly &&
        !string.IsNullOrWhiteSpace(ManualSearchQuery) &&
        !IsSearching &&
        _searchByTitle is not null;

    public bool CanApplySeriesChoice =>
        !IsProviderIdOnly &&
        SuggestedBy is null &&
        DetectedMediaType is MediaType.TvSeries or MediaType.Anime;

    public bool CanUsePrimaryButton => HasValidProviderId ||
        (!IsProviderIdOnly &&
         SelectedMatch is not null &&
         !string.IsNullOrWhiteSpace(SelectedMatch.ProviderId));

    public string DialogTitle => IsProviderIdOnly
        ? UiText.Get("ReviewMatchById")
        : SuggestedBy is null
            ? UiText.Get("ReviewMatch")
            : UiText.Get("ReviewSuggestedMatch");

    public string PrimaryButtonText => IsProviderIdOnly
        ? UiText.Get("ReviewPreviewMatch")
        : UiText.Get("ReviewUseSelection");

    public string FileLabel => IsProviderIdOnly
        ? UiText.Get("ReviewFileLabel")
        : UiText.Get("ReviewMatchesFor");

    public string ProviderIdHeading => IsProviderIdOnly
        ? UiText.Get("ReviewExactId")
        : UiText.Get("ReviewOverrideId");

    public string ProviderIdOverrideHeader => string.IsNullOrWhiteSpace(ProviderId)
        ? UiText.Get("ReviewOverrideId")
        : UiText.Format("ReviewOverrideUsingId", ProviderId.Trim());

    public string ProviderIdDescription => IsProviderIdOnly
        ? UiText.Get("ReviewChooseDatasource")
        : UiText.Get("ReviewOverrideDescription");

    public string ProviderIdPlaceholder => UiText.Format(
        "ReviewIdExample", UsesWikidataQid ? "Q83495" : UsesOmdbImdbId ? "tt0903747" : "11538");

    public string ProviderIdLocationHelp => UsesWikidataQid
        ? UiText.Get("ReviewQidHelp")
        : UsesOmdbImdbId
            ? UiText.Get("ReviewImdbIdHelp")
            : UiText.Get("ReviewNumericIdHelp");

    public string ProviderIdAccessibleName => UsesWikidataQid
        ? UiText.Get("ReviewQidName")
        : UsesOmdbImdbId
            ? UiText.Get("ReviewImdbIdName")
            : UiText.Get("ReviewNumericIdName");

    public string ProviderIdAccessibleHelp =>
        string.IsNullOrWhiteSpace(ValidationMessage)
            ? ProviderIdLocationHelp
            : $"{ValidationMessage} {ProviderIdLocationHelp}";

    public ObservableCollection<string> MediaTypeNames { get; } = ["Movie", "TV"];

    // Keep provider selection keyed by Movie/TV, never by translated display text.
    public string[] MediaTypeLabels { get; } = [UiText.Get("ReviewMovie"), UiText.Get("ReviewTv")];

    public int SelectedMediaTypeIndex
    {
        get => SelectedMediaTypeName is { } name ? MediaTypeNames.IndexOf(name) : -1;
        set => SelectedMediaTypeName = value >= 0 && value < MediaTypeNames.Count ? MediaTypeNames[value] : null;
    }

    /// <summary>
    /// Ranked match candidates from opportunistic matching.
    /// </summary>
    public ObservableCollection<MatchSuggestionItem> Suggestions { get; } = [];

    /// <summary>Configured exact-ID providers available to this dialog.</summary>
    public ObservableCollection<string> ProviderNames { get; } = [];

    public MatchSelection? SelectedSelection { get; private set; }

    public Uri? ProviderSearchUri => CreateProviderSearchUri();

    public string ProviderSearchLinkText => string.IsNullOrWhiteSpace(SelectedProviderName)
        ? UiText.Get("ReviewSearchDatasource")
        : UiText.Format("ReviewSearchProvider", SelectedProviderName);

    public string ProviderSearchAccessibleName => string.IsNullOrWhiteSpace(SelectedProviderName)
        ? UiText.Get("ReviewSearchDatasourceForId")
        : UiText.Format("ReviewSearchProviderForId", SelectedProviderName);

    public bool UsesWikidataQid =>
        string.Equals(
            SelectedProviderName,
            "Wikidata",
            StringComparison.OrdinalIgnoreCase);

    public bool UsesOmdbImdbId =>
        string.Equals(
            SelectedProviderName,
            "OMDb",
            StringComparison.OrdinalIgnoreCase) ||
        string.Equals(
            SelectedProviderName,
            "omdb",
            StringComparison.OrdinalIgnoreCase);

    public bool UsesStringProviderId => UsesWikidataQid || UsesOmdbImdbId;

    private MediaType DetectedMediaType { get; set; }

    private readonly Dictionary<MediaType, string[]> _exactProviderNames = [];
    private Func<string, string, CancellationToken, Task<IReadOnlyList<MatchIdentity>>>?
        _searchByTitle;
    private Action<Exception>? _searchFailureLogger;
    private CancellationTokenSource? _searchCancellation;
    private int _searchVersion;
    private bool _isLoadingSuggestions;

    /// <summary>Configures the in-dialog manual metadata search.</summary>
    public void ConfigureManualSearch(
        Func<string, string, CancellationToken, Task<IReadOnlyList<MatchIdentity>>> searchByTitle,
        Action<Exception>? searchFailureLogger = null)
    {
        ArgumentNullException.ThrowIfNull(searchByTitle);
        _searchByTitle = searchByTitle;
        _searchFailureLogger = searchFailureLogger;
        OnPropertyChanged(nameof(CanSearch));
    }

    /// <summary>
    /// Loads match suggestions into the observable collection.
    /// </summary>
    public void LoadSuggestions(
        string fileName,
        IEnumerable<MatchSuggestion> suggestions,
        MediaType mediaType = MediaType.Unknown,
        IReadOnlyDictionary<MediaType, IReadOnlyList<string>>? exactProviderNames = null,
        bool providerIdOnly = false,
        string? suggestedBy = null)
    {
        var previousProviderName = SelectedProviderName;
        _isLoadingSuggestions = true;
        try
        {
            FileName = fileName;
            DetectedMediaType = mediaType;
            IsProviderIdOnly = providerIdOnly;
            SuggestedBy = suggestedBy;
            SuggestionNote = suggestedBy is null
                ? string.Empty
                : UiText.Format("ReviewSuggestedNote", suggestedBy);
            Suggestions.Clear();
            _exactProviderNames.Clear();
            SelectedMatch = null;
            SelectedMediaTypeName = null;
            ProviderId = string.Empty;
            ValidationMessage = string.Empty;
            SelectedSelection = null;
            ManualSearchQuery = string.Empty;
            SearchStatus = string.Empty;
            ApplySeriesChoice = false;
            CancelManualSearch();

            var loadedSuggestions = suggestions.ToList();
            var confidenceCounts = loadedSuggestions
                .GroupBy(suggestion => Math.Round(suggestion.Confidence, 6))
                .ToDictionary(
                    group => group.Key,
                    group => group.Count());
            foreach (var suggestion in loadedSuggestions)
            {
                Suggestions.Add(new MatchSuggestionItem(
                    suggestion,
                    suggestedBy is null && confidenceCounts[Math.Round(suggestion.Confidence, 6)] == 1));
            }

            if (exactProviderNames is not null)
            {
                foreach (var entry in exactProviderNames)
                {
                    _exactProviderNames[entry.Key] = entry.Value
                        .Where(name => !string.IsNullOrWhiteSpace(name))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                }
            }
        }
        finally
        {
            _isLoadingSuggestions = false;
        }

        RebuildProviderNames(GetEffectiveMediaType());
        var candidateProviders = Suggestions
            .Select(item => FindOverrideProvider(item.Suggestion))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        SelectedProviderName = candidateProviders.Length == 1
            ? candidateProviders[0]
            : ProviderNames.Count == 1
                ? ProviderNames[0]
                : ProviderNames.Contains(
                    previousProviderName ?? string.Empty,
                    StringComparer.OrdinalIgnoreCase)
                    ? previousProviderName
                    : null;

        if (IsProviderIdOnly && ProviderNames.Count == 0)
        {
            ValidationMessage = UiText.Get("ReviewNoProviderForFile");
        }

        OnPropertyChanged(nameof(CanSearch));
        OnPropertyChanged(nameof(CanApplySeriesChoice));
        OnPropertyChanged(nameof(CanUsePrimaryButton));
    }

    /// <summary>Runs a stale-safe manual title search.</summary>
    public async Task<bool> SearchAsync()
    {
        if (_searchByTitle is null ||
            IsProviderIdOnly ||
            string.IsNullOrWhiteSpace(ManualSearchQuery))
        {
            return false;
        }

        CancelManualSearch();
        var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        var version = Interlocked.Increment(ref _searchVersion);
        var query = ManualSearchQuery.Trim();
        IsSearching = true;
        SearchStatus = UiText.Format("ReviewSearching", query);
        OnPropertyChanged(nameof(CanSearch));
        try
        {
            var identities = await _searchByTitle(
                    FileName,
                    query,
                    cancellation.Token)
                .ConfigureAwait(true);
            if (cancellation.IsCancellationRequested || version != _searchVersion)
                return false;

            var suggestions = identities
                .Select(ToSuggestion)
                .ToList();
            ReplaceSuggestions(suggestions);
            SearchStatus = suggestions.Count == 0
                ? UiText.Format("ReviewNoMatches", query)
                : UiText.Format("ReviewMatchesFound", suggestions.Count, query);
            return true;
        }
        catch (OperationCanceledException)
            when (cancellation.IsCancellationRequested)
        {
            // A newer query or dialog close owns the visible state.
            return false;
        }
        catch (Exception ex)
        {
            _searchFailureLogger?.Invoke(ex);
            if (!cancellation.IsCancellationRequested && version == _searchVersion)
                SearchStatus = UiText.Format("ReviewSearchFailed", query);
            return false;
        }
        finally
        {
            if (version == _searchVersion)
            {
                IsSearching = false;
                OnPropertyChanged(nameof(CanSearch));
            }
            if (ReferenceEquals(_searchCancellation, cancellation))
                _searchCancellation = null;
            cancellation.Dispose();
        }
    }

    /// <summary>Cancels obsolete manual queries and prevents them from updating the dialog.</summary>
    public void CancelManualSearch()
    {
        Interlocked.Increment(ref _searchVersion);
        var cancellation = _searchCancellation;
        _searchCancellation = null;
        cancellation?.Cancel();
        IsSearching = false;
        OnPropertyChanged(nameof(CanSearch));
    }

    /// <summary>Selects a ranked candidate instead of the direct-ID override.</summary>
    public void SelectCandidate(MatchSuggestion suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        SelectedMatch = suggestion;
        // The two-way override ComboBox can clear a selection if given a display
        // name or a provider (such as Local IMDb) outside its ItemsSource.
        if (FindOverrideProvider(suggestion) is { } provider)
            SelectedProviderName = provider;
        ProviderId = string.Empty;
        ValidationMessage = string.IsNullOrWhiteSpace(suggestion.ProviderId)
            ? UiText.Format("ReviewCandidateMissingId", suggestion.ProviderName)
            : string.Empty;
        SelectedSelection = null;
    }

    private string? FindOverrideProvider(MatchSuggestion suggestion) =>
        ProviderNames.FirstOrDefault(name => name.Equals(
            suggestion.ProviderKey ?? suggestion.ProviderName,
            StringComparison.OrdinalIgnoreCase));

    /// <summary>Validates and creates the exact selection represented by this dialog.</summary>
    public bool TryCreateSelection(out MatchSelection? selection)
    {
        selection = null;
        SelectedSelection = null;
        ValidationMessage = string.Empty;

        if (!string.IsNullOrWhiteSpace(ProviderId))
        {
            var mediaType = GetEffectiveMediaType();
            if (mediaType == MediaType.Unknown)
            {
                ValidationMessage = UiText.Get("ReviewSelectMediaType");
                return false;
            }

            RebuildProviderNames(mediaType);
            if (ProviderNames.Count == 0)
            {
                ValidationMessage = UiText.Get("ReviewNoProviderForType");
                return false;
            }

            if (string.IsNullOrWhiteSpace(SelectedProviderName) ||
                !ProviderNames.Contains(
                    SelectedProviderName,
                    StringComparer.OrdinalIgnoreCase))
            {
                ValidationMessage = UiText.Get("ReviewSelectDatasource");
                return false;
            }

            var enteredProviderId = ProviderId.Trim();
            if (UsesWikidataQid)
            {
                if (!WikidataProviderId.IsCanonical(enteredProviderId))
                {
                    ValidationMessage = UiText.Get("ReviewInvalidQid");
                    return false;
                }

                selection = new MatchSelection(
                    SelectedProviderName,
                    enteredProviderId,
                    mediaType: mediaType);
                SelectedSelection = selection;
                return true;
            }

            if (UsesOmdbImdbId)
            {
                if (!ImdbProviderId.IsCanonical(enteredProviderId))
                {
                    ValidationMessage = UiText.Get("ReviewInvalidImdbId");
                    return false;
                }

                selection = new MatchSelection(
                    SelectedProviderName,
                    enteredProviderId,
                    mediaType: mediaType);
                SelectedSelection = selection;
                return true;
            }

            if (!int.TryParse(
                    enteredProviderId,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var providerId) ||
                providerId <= 0)
            {
                ValidationMessage = UiText.Get("ReviewEnterNumericId");
                return false;
            }

            selection = new MatchSelection(
                SelectedProviderName,
                providerId.ToString(CultureInfo.InvariantCulture),
                mediaType: mediaType);
            SelectedSelection = selection;
            return true;
        }

        if (IsProviderIdOnly)
        {
            ValidationMessage = UsesWikidataQid
                ? UiText.Get("ReviewEnterQid")
                : UsesOmdbImdbId
                    ? UiText.Get("ReviewEnterImdbId")
                    : UiText.Get("ReviewEnterNumericId");
            return false;
        }

        if (SelectedMatch is null)
        {
            ValidationMessage = UiText.Get("ReviewSelectCandidateOrId");
            return false;
        }

        if (string.IsNullOrWhiteSpace(SelectedMatch.ProviderId))
        {
            ValidationMessage = UiText.Format("ReviewCandidateMissingId", SelectedMatch.ProviderName);
            return false;
        }

        if (SelectedMatch.Identity is { } suggested)
        {
            selection = MatchSelection.FromSuggestion(suggested);
            SelectedSelection = selection;
            return true;
        }

        var identity = new MatchIdentity(
            DetectedMediaType,
            SelectedMatch.Title,
            SelectedMatch.Year,
            null,
            null,
            null,
            SelectedMatch.ProviderName,
            SelectedMatch.ProviderId,
            ProviderKey: SelectedMatch.ProviderKey ?? SelectedMatch.ProviderName);
        selection = MatchSelection.FromIdentity(identity);
        SelectedSelection = selection;
        return true;
    }

    partial void OnProviderIdChanged(string value)
    {
        ValidationMessage = string.Empty;
        SelectedSelection = null;
        if (!string.IsNullOrWhiteSpace(value))
            SelectedMatch = null;
        OnPropertyChanged(nameof(CanUsePrimaryButton));
        OnPropertyChanged(nameof(ProviderIdOverrideHeader));
        OnPropertyChanged(nameof(CanApplySeriesChoice));
    }

    partial void OnManualSearchQueryChanged(string value)
    {
        if (_isLoadingSuggestions)
        {
            OnPropertyChanged(nameof(CanSearch));
            return;
        }

        // Typing only supersedes an in-flight query; the visible candidates and
        // selection stay usable until a new search result replaces them.
        CancelManualSearch();
        SearchStatus = string.Empty;
        OnPropertyChanged(nameof(CanSearch));
    }

    partial void OnValidationMessageChanged(string value) =>
        OnPropertyChanged(nameof(ProviderIdAccessibleHelp));

    partial void OnSelectedProviderNameChanged(string? value)
    {
        ValidationMessage = string.Empty;
        SelectedSelection = null;
        OnPropertyChanged(nameof(UsesWikidataQid));
        OnPropertyChanged(nameof(UsesOmdbImdbId));
        OnPropertyChanged(nameof(UsesStringProviderId));
        OnPropertyChanged(nameof(ProviderIdPlaceholder));
        OnPropertyChanged(nameof(ProviderIdLocationHelp));
        OnPropertyChanged(nameof(ProviderIdAccessibleName));
        OnPropertyChanged(nameof(ProviderIdAccessibleHelp));
        OnPropertyChanged(nameof(ProviderSearchUri));
        OnPropertyChanged(nameof(ProviderSearchLinkText));
        OnPropertyChanged(nameof(ProviderSearchAccessibleName));
        OnPropertyChanged(nameof(CanUsePrimaryButton));
        if (SelectedMatch is not null &&
            !string.Equals(
                SelectedMatch.ProviderKey ?? SelectedMatch.ProviderName,
                value,
                StringComparison.OrdinalIgnoreCase))
        {
            SelectedMatch = null;
        }
    }

    partial void OnSelectedMediaTypeNameChanged(string? value)
    {
        ValidationMessage = string.Empty;
        SelectedSelection = null;
        if (_isLoadingSuggestions || !RequiresMediaTypeSelection)
            return;

        var previousProviderName = SelectedProviderName;
        SelectedMatch = null;
        RebuildProviderNames(GetEffectiveMediaType());
        if (ProviderNames.Count == 1)
        {
            SelectedProviderName = ProviderNames[0];
        }
        else if (!ProviderNames.Contains(
                     previousProviderName ?? string.Empty,
                     StringComparer.OrdinalIgnoreCase))
        {
            SelectedProviderName = null;
        }
        else if (!string.Equals(
                     SelectedProviderName,
                     previousProviderName,
                     StringComparison.OrdinalIgnoreCase))
        {
            SelectedProviderName = previousProviderName;
        }

        if (ProviderNames.Count == 0 && !string.IsNullOrWhiteSpace(value))
        {
            var index = SelectedMediaTypeIndex;
            ValidationMessage = UiText.Format("ReviewNoProviderForSelection", index >= 0 ? MediaTypeLabels[index] : value);
        }

        OnPropertyChanged(nameof(CanUsePrimaryButton));
    }

    partial void OnSelectedMatchChanged(MatchSuggestion? value) =>
        OnPropertyChanged(nameof(CanUsePrimaryButton));

    private MediaType GetEffectiveMediaType() =>
        DetectedMediaType != MediaType.Unknown
            ? DetectedMediaType
            : SelectedMediaTypeName switch
            {
                "Movie" => MediaType.Movie,
                "TV" => MediaType.TvSeries,
                _ => MediaType.Unknown
            };

    private bool HasValidProviderId
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ProviderId) ||
                GetEffectiveMediaType() == MediaType.Unknown ||
                string.IsNullOrWhiteSpace(SelectedProviderName) ||
                !ProviderNames.Contains(
                    SelectedProviderName,
                    StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            var providerId = ProviderId.Trim();
            return UsesWikidataQid
                ? WikidataProviderId.IsCanonical(providerId)
                : UsesOmdbImdbId
                    ? ImdbProviderId.IsCanonical(providerId)
                    : int.TryParse(
                          providerId,
                          NumberStyles.None,
                          CultureInfo.InvariantCulture,
                          out var numericId) &&
                      numericId > 0;
        }
    }

    private Uri? CreateProviderSearchUri()
    {
        if (string.IsNullOrWhiteSpace(SelectedProviderName))
            return null;

        var searchUrl = SelectedProviderName.ToUpperInvariant() switch
        {
            "ANIDB" => "https://anidb.net/search/anime/?adb.search=",
            "TMDB" => "https://www.themoviedb.org/search?query=",
            "TVDB" => "https://thetvdb.com/search?query=",
            "TVMAZE" => "https://www.tvmaze.com/search?q=",
            "WIKIDATA" => "https://www.wikidata.org/w/index.php?search=",
            _ => null
        };
        if (searchUrl is null)
            return null;

        var query = Path.GetFileNameWithoutExtension(FileName);
        return new Uri(
            searchUrl + Uri.EscapeDataString(query),
            UriKind.Absolute);
    }

    private void RebuildProviderNames(MediaType mediaType)
    {
        var providerNames = mediaType == MediaType.Unknown
            ? _exactProviderNames.Values.SelectMany(names => names)
            : _exactProviderNames.GetValueOrDefault(mediaType, []);
        var uniqueNames = providerNames
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (ProviderNames.SequenceEqual(uniqueNames, StringComparer.OrdinalIgnoreCase))
        {
            OnPropertyChanged(nameof(HasProviderNames));
            OnPropertyChanged(nameof(CanUsePrimaryButton));
            return;
        }

        ProviderNames.Clear();
        foreach (var providerName in uniqueNames)
            ProviderNames.Add(providerName);

        OnPropertyChanged(nameof(HasProviderNames));
        OnPropertyChanged(nameof(CanUsePrimaryButton));
    }

    private void ReplaceSuggestions(IReadOnlyList<MatchSuggestion> suggestions)
    {
        SuggestionNote = string.Empty;
        Suggestions.Clear();
        SelectedMatch = null;
        SelectedSelection = null;
        ProviderId = string.Empty;
        ValidationMessage = string.Empty;
        var confidenceCounts = suggestions
            .GroupBy(suggestion => Math.Round(suggestion.Confidence, 6))
            .ToDictionary(
                group => group.Key,
                group => group.Count());
        foreach (var suggestion in suggestions)
        {
            Suggestions.Add(new MatchSuggestionItem(
                suggestion,
                confidenceCounts[Math.Round(suggestion.Confidence, 6)] == 1));
        }
        OnPropertyChanged(nameof(CanUsePrimaryButton));
    }

    private static MatchSuggestion ToSuggestion(MatchIdentity identity) =>
        new(
            identity.ProviderSource,
            identity.Confidence ?? 1,
            identity.Title,
            identity.Year ?? identity.PremiereYear,
            identity.DisplayText,
            identity.ProviderId,
            identity.Network,
            identity.Country,
            identity.Synopsis,
            identity.PosterUrl,
            identity.ProviderKey,
            identity.Status,
            identity.EpisodeTitle);
}

/// <summary>
/// Wraps a <see cref="MatchSuggestion"/> for UI binding with formatted properties.
/// </summary>
public partial class MatchSuggestionItem : ObservableObject
{
    public MatchSuggestion Suggestion { get; }

    public bool ShowConfidence { get; }

    public string Title => Suggestion.Title;

    public string ProviderName => Suggestion.ProviderName;
    public double ConfidencePercent => Suggestion.Confidence * 100;
    public string ConfidenceText => $"{ConfidencePercent:F0}%";

    public string DetailsText
    {
        get
        {
            var details = new[]
            {
                Suggestion.Country,
                Suggestion.Network,
                Suggestion.Year.HasValue
                    ? UiText.Format("ReviewPremiered", Suggestion.Year.Value.ToString(CultureInfo.InvariantCulture))
                    : null,
                Suggestion.Status
            };
            return string.Join(
                " · ",
                details.Where(detail => !string.IsNullOrWhiteSpace(detail)));
        }
    }

    public bool HasDetails => !string.IsNullOrWhiteSpace(DetailsText);

    public string EpisodeTitle => Suggestion.EpisodeTitle ?? string.Empty;
    public bool HasEpisodeTitle => !string.IsNullOrWhiteSpace(EpisodeTitle);

    public string Description
    {
        get
        {
            var description = new[]
            {
                Suggestion.MetadataSummary,
                PlainTextSynopsis(Suggestion.Synopsis)
            }
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var combined = string.Join(" — ", description);
            return combined.Length <= 180
                ? combined
                : $"{combined[..177]}…";
        }
    }

    private static string? PlainTextSynopsis(string? synopsis)
    {
        if (string.IsNullOrWhiteSpace(synopsis))
            return null;

        var plain = SynopsisTag().Replace(synopsis, match =>
            match.Groups[1].Success ? " " : string.Empty);
        return string.Join(" ", WebUtility.HtmlDecode(plain).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    [GeneratedRegex(@"</?(?:(p|br|div|li)\b|[a-z])[^<>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SynopsisTag();

    public string? ArtworkUrl => Suggestion.PosterUrl;

    public Uri? ArtworkUri =>
        Uri.TryCreate(ArtworkUrl, UriKind.Absolute, out var artworkUri)
            ? artworkUri
            : null;

    public bool HasArtwork => ArtworkUri is not null && !_artworkFailed;

    private bool _artworkFailed;

    /// <summary>Replaces artwork that could not be decoded with the accessible placeholder.</summary>
    public void MarkArtworkFailed()
    {
        if (_artworkFailed)
            return;

        _artworkFailed = true;
        OnPropertyChanged(nameof(HasArtwork));
    }

    public string AccessibleName
    {
        get
        {
            var provider = string.IsNullOrWhiteSpace(Suggestion.ProviderId)
                ? ProviderName
                : UiText.Format("ReviewProviderId", ProviderName, Suggestion.ProviderId);
            return string.Join(
                ", ",
                new[]
                {
                    Title,
                    HasEpisodeTitle ? UiText.Format("ReviewEpisode", EpisodeTitle) : null,
                    DetailsText,
                    Description,
                    provider
                }.Where(value => !string.IsNullOrWhiteSpace(value)));
        }
    }

    public string AutomationId =>
        $"MatchSuggestion_{SanitizeId(ProviderName)}_{SanitizeId(Suggestion.ProviderId ?? Title)}";

    public override string ToString()
    {
        var provider = string.IsNullOrWhiteSpace(Suggestion.ProviderId)
            ? ProviderName
            : $"{ProviderName} #{Suggestion.ProviderId}";
        var title = Suggestion.Year.HasValue
            ? $"{Title} ({Suggestion.Year.Value})"
            : Title;
        return string.IsNullOrWhiteSpace(Description) || Description == Title
            ? $"{title}, {provider}"
            : $"{title}, {provider}, {Description}";
    }

    public MatchSuggestionItem(MatchSuggestion suggestion, bool showConfidence = true)
    {
        Suggestion = suggestion;
        ShowConfidence = showConfidence;
    }

    private static string SanitizeId(string value) =>
        new(value.Select(character =>
                char.IsLetterOrDigit(character) ? character : '_')
            .ToArray());
}
