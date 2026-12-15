using System.Collections.ObjectModel;
using System.Globalization;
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
    public partial string? SelectedMediaTypeName { get; set; }

    public bool IsProviderIdOnly { get; private set; }

    public bool RequiresMediaTypeSelection =>
        IsProviderIdOnly && DetectedMediaType == MediaType.Unknown;

    public bool HasProviderNames => ProviderNames.Count > 0;

    public bool CanUsePrimaryButton =>
        !IsProviderIdOnly || HasProviderNames;

    public string DialogTitle => IsProviderIdOnly
        ? "Match by provider ID"
        : "Review match";

    public string PrimaryButtonText => IsProviderIdOnly
        ? "Preview match"
        : "Use selection";

    public string FileLabel => IsProviderIdOnly
        ? "File:"
        : "Matches for:";

    public string ProviderIdHeading => IsProviderIdOnly
        ? "Exact provider ID"
        : "Provider ID override";

    public string ProviderIdDescription => IsProviderIdOnly
        ? "Choose a configured datasource and enter its exact title ID."
        : "Use an exact ID instead of selecting a search result. The chosen datasource is used without fallback.";

    public string ProviderIdPlaceholder => UsesWikidataQid
        ? "Q83495"
        : "Positive whole-number ID";

    public string ProviderIdLocationHelp => UsesWikidataQid
        ? "Enter the film's canonical Wikidata QID: uppercase Q followed by a positive whole number, for example Q83495."
        : "Find the positive whole-number ID in the datasource title URL or item details.";

    public string ProviderIdAccessibleName => UsesWikidataQid
        ? "Provider ID (Wikidata QID)"
        : "Provider ID (positive whole number)";

    public string ProviderIdAccessibleHelp =>
        string.IsNullOrWhiteSpace(ValidationMessage)
            ? ProviderIdLocationHelp
            : $"{ValidationMessage} {ProviderIdLocationHelp}";

    public ObservableCollection<string> MediaTypeNames { get; } = ["Movie", "TV"];

    /// <summary>
    /// Ranked match candidates from opportunistic matching.
    /// </summary>
    public ObservableCollection<MatchSuggestionItem> Suggestions { get; } = [];

    /// <summary>Configured exact-ID providers available to this dialog.</summary>
    public ObservableCollection<string> ProviderNames { get; } = [];

    public MatchSelection? SelectedSelection { get; private set; }

    public bool UsesWikidataQid =>
        string.Equals(
            SelectedProviderName,
            "Wikidata",
            StringComparison.OrdinalIgnoreCase);

    private MediaType DetectedMediaType { get; set; }

    private readonly Dictionary<MediaType, string[]> _exactProviderNames = [];
    private bool _isLoadingSuggestions;

    /// <summary>
    /// Loads match suggestions into the observable collection.
    /// </summary>
    public void LoadSuggestions(
        string fileName,
        IEnumerable<MatchSuggestion> suggestions,
        MediaType mediaType = MediaType.Unknown,
        IReadOnlyDictionary<MediaType, IReadOnlyList<string>>? exactProviderNames = null,
        bool providerIdOnly = false)
    {
        var previousProviderName = SelectedProviderName;
        _isLoadingSuggestions = true;
        try
        {
            FileName = fileName;
            DetectedMediaType = mediaType;
            IsProviderIdOnly = providerIdOnly;
            Suggestions.Clear();
            _exactProviderNames.Clear();
            SelectedMatch = null;
            SelectedMediaTypeName = null;
            ProviderId = string.Empty;
            ValidationMessage = string.Empty;
            SelectedSelection = null;

            foreach (var suggestion in suggestions)
            {
                Suggestions.Add(new MatchSuggestionItem(suggestion));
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
            .Select(item => item.ProviderName)
            .Where(name => ProviderNames.Contains(name, StringComparer.OrdinalIgnoreCase))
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
            ValidationMessage = "No configured exact-ID providers are available for this file.";
        }
    }

    /// <summary>Selects a ranked candidate instead of the direct-ID override.</summary>
    public void SelectCandidate(MatchSuggestion suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        SelectedMatch = suggestion;
        SelectedProviderName = suggestion.ProviderName;
        ProviderId = string.Empty;
        ValidationMessage = string.Empty;
        SelectedSelection = null;
    }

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
                ValidationMessage = "Choose Movie or TV for the provider ID.";
                return false;
            }

            RebuildProviderNames(mediaType);
            if (ProviderNames.Count == 0)
            {
                ValidationMessage = "No configured exact-ID providers are available for this media type.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(SelectedProviderName) ||
                !ProviderNames.Contains(
                    SelectedProviderName,
                    StringComparer.OrdinalIgnoreCase))
            {
                ValidationMessage = "Choose a datasource listed for this media type.";
                return false;
            }

            var enteredProviderId = ProviderId.Trim();
            if (UsesWikidataQid)
            {
                if (!WikidataProviderId.IsCanonical(enteredProviderId))
                {
                    ValidationMessage =
                        "Enter a Wikidata QID with an uppercase Q followed by a positive whole number, for example Q83495.";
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
                ValidationMessage = "Enter a positive whole-number provider ID.";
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
                ? "Enter a Wikidata QID, for example Q83495."
                : "Enter a positive whole-number provider ID.";
            return false;
        }

        if (SelectedMatch is null)
        {
            ValidationMessage = "Select a candidate or enter a datasource and provider ID.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(SelectedMatch.ProviderId))
        {
            ValidationMessage =
                $"The selected {SelectedMatch.ProviderName} candidate has no provider ID. Enter an ID instead.";
            return false;
        }

        var identity = new MatchIdentity(
            DetectedMediaType,
            SelectedMatch.Title,
            SelectedMatch.Year,
            null,
            null,
            null,
            SelectedMatch.ProviderName,
            SelectedMatch.ProviderId);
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
    }

    partial void OnValidationMessageChanged(string value) =>
        OnPropertyChanged(nameof(ProviderIdAccessibleHelp));

    partial void OnSelectedProviderNameChanged(string? value)
    {
        ValidationMessage = string.Empty;
        SelectedSelection = null;
        OnPropertyChanged(nameof(UsesWikidataQid));
        OnPropertyChanged(nameof(ProviderIdPlaceholder));
        OnPropertyChanged(nameof(ProviderIdLocationHelp));
        OnPropertyChanged(nameof(ProviderIdAccessibleName));
        OnPropertyChanged(nameof(ProviderIdAccessibleHelp));
        if (SelectedMatch is not null &&
            !string.Equals(
                SelectedMatch.ProviderName,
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
            ValidationMessage =
                $"No configured exact-ID providers are available for {value}.";
        }
    }

    private MediaType GetEffectiveMediaType() =>
        DetectedMediaType != MediaType.Unknown
            ? DetectedMediaType
            : SelectedMediaTypeName switch
            {
                "Movie" => MediaType.Movie,
                "TV" => MediaType.TvSeries,
                _ => MediaType.Unknown
            };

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
}

/// <summary>
/// Wraps a <see cref="MatchSuggestion"/> for UI binding with formatted properties.
/// </summary>
public partial class MatchSuggestionItem : ObservableObject
{
    public MatchSuggestion Suggestion { get; }

    public string Title => Suggestion.Year.HasValue
        ? $"{Suggestion.Title} ({Suggestion.Year})"
        : Suggestion.Title;

    public string ProviderName => Suggestion.ProviderName;
    public double ConfidencePercent => Suggestion.Confidence * 100;
    public string ConfidenceText => $"{ConfidencePercent:F0}%";
    public string Description => Suggestion.MetadataSummary ?? string.Empty;

    public override string ToString()
    {
        var provider = string.IsNullOrWhiteSpace(Suggestion.ProviderId)
            ? ProviderName
            : $"{ProviderName} #{Suggestion.ProviderId}";
        return string.IsNullOrWhiteSpace(Description) || Description == Title
            ? $"{Title}, {provider}"
            : $"{Title}, {provider}, {Description}";
    }

    /// <summary>
    /// Artwork URL from the provider, if available. Bound to an Image control.
    /// </summary>
    public string? ArtworkUrl { get; set; }

    public MatchSuggestionItem(MatchSuggestion suggestion)
    {
        Suggestion = suggestion;
    }
}
