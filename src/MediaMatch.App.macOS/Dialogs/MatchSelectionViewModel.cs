using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaMatch.Core.Models;

namespace MediaMatch.App.macOS.Dialogs;

/// <summary>
/// ViewModel for the match selection dialog.
/// Displays ranked match candidates and captures the user's selection.
/// </summary>
public partial class MatchSelectionViewModel : ObservableObject
{
    [ObservableProperty]
    private string _fileName = string.Empty;

    [ObservableProperty]
    private MatchSuggestion? _selectedMatch;
    /// <summary>
    /// Ranked match candidates from opportunistic matching.
    /// </summary>
    public ObservableCollection<MatchSuggestionItem> Suggestions { get; } = [];

    /// <summary>
    /// Loads match suggestions into the observable collection.
    /// </summary>
    public void LoadSuggestions(string fileName, IEnumerable<MatchSuggestion> suggestions)
    {
        FileName = fileName;
        Suggestions.Clear();

        foreach (var suggestion in suggestions)
        {
            Suggestions.Add(new MatchSuggestionItem(suggestion));
        }
    }
}

/// <summary>
/// Wraps a <see cref="MatchSuggestion"/> for UI binding with formatted properties.
/// </summary>
public partial class MatchSuggestionItem : ObservableObject
{
    public MatchSuggestion Suggestion { get; }

    public string Title => Suggestion.Title;

    public string ProviderName => Suggestion.ProviderName;
    public double ConfidencePercent => Suggestion.Confidence * 100;
    public string ConfidenceText => $"{ConfidencePercent:F0}%";
    public string Description => Suggestion.MetadataSummary ?? string.Empty;
    public string DetailsText => string.Join(
        " · ",
        new[]
        {
            Suggestion.Country,
            Suggestion.Network,
            Suggestion.Year.HasValue ? $"Premiered {Suggestion.Year}" : null,
            Suggestion.Status
        }.Where(value => !string.IsNullOrWhiteSpace(value)));
    public bool HasDetails => !string.IsNullOrWhiteSpace(DetailsText);
    public string EpisodeTitle => Suggestion.EpisodeTitle ?? string.Empty;
    public bool HasEpisodeTitle => !string.IsNullOrWhiteSpace(EpisodeTitle);
    public bool HasArtwork => Uri.TryCreate(Suggestion.PosterUrl, UriKind.Absolute, out _);
    public string AccessibleName => string.Join(
        ", ",
        new[] { Title, DetailsText, EpisodeTitle, ProviderName }
            .Where(value => !string.IsNullOrWhiteSpace(value)));

    /// <summary>
    /// Artwork URL from the provider, if available.
    /// </summary>
    public string? ArtworkUrl => Suggestion.PosterUrl;

    public MatchSuggestionItem(MatchSuggestion suggestion)
    {
        Suggestion = suggestion;
    }
}
