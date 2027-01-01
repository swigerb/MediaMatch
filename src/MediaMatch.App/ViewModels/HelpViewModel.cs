using CommunityToolkit.Mvvm.ComponentModel;

namespace MediaMatch.App.ViewModels;

public sealed record HelpTopic(string Title, string Body, string? Page = null, string? TargetId = null)
{
    internal static IReadOnlyList<HelpTopic> Topics { get; } = (HelpTopic[])
    [
        new(UiText.Get("HelpAddTitle"), UiText.Get("HelpAddBody"), "rename", "AddFilesButton"),
        new(UiText.Get("HelpMatchTitle"), UiText.Get("HelpMatchBody"), "rename", "MatchPreviewButton"),
        new(UiText.Get("HelpReviewTitle"), UiText.Get("HelpReviewBody"), "rename", "PairedReviewDropArea"),
        new(UiText.Get("HelpPresetsTitle"), UiText.Get("HelpPresetsBody"), "rename", "HomeRenamePresets"),
        new(UiText.Get("HelpPatternsTitle"), UiText.Get("HelpPatternsBody")),
        new(UiText.Get("HelpActionTitle"), UiText.Get("HelpActionBody"), "rename", "RenameActionSelector"),
        new(UiText.Get("HelpTestTitle"), UiText.Get("HelpTestBody"), "rename", "TestPlanButton"),
        new(UiText.Get("HelpApplyTitle"), UiText.Get("HelpApplyBody"), "rename", "RenameApplyButton"),
        new(UiText.Get("HelpHistoryTitle"), UiText.Get("HelpHistoryBody"), "history", "HistoryCommandBar"),
        new(UiText.Get("HelpEpisodesTitle"), UiText.Get("HelpEpisodesBody"), "episodes", "EpisodeSearchBox"),
        new(UiText.Get("HelpSubtitlesTitle"), UiText.Get("HelpSubtitlesBody"), "subtitles", "SubtitleSearchQuery"),
        new(UiText.Get("HelpToolsTitle"), UiText.Get("HelpToolsBody")),
        new(UiText.Get("HelpSettingsTitle"), UiText.Get("HelpSettingsBody")),
        new(UiText.Get("HelpProvidersTitle"), UiText.Get("HelpProvidersBody"), "settings", "SettingsTmdbProviderCard"),
        new(UiText.Get("HelpShortcutsTitle"), UiText.Get("HelpShortcutsBody"))
    ];

    internal static IReadOnlyList<HelpTopic> Steps { get; } =
        Topics.Where(topic => topic.TargetId is not null).ToArray();
}

public sealed partial class HelpViewModel : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Results))]
    public partial string Query { get; set; } = string.Empty;

    public IReadOnlyList<HelpTopic> Results
    {
        get
        {
            var term = Query.Trim();
            return term.Length == 0 ? HelpTopic.Topics : HelpTopic.Topics.Where(topic =>
                Matches(topic.Title, term).Any() || Matches(topic.Body, term).Any()).ToArray();
        }
    }

    internal static IEnumerable<(int Start, int Length)> Matches(string text, string query)
    {
        var term = query.Trim();
        if (term.Length == 0)
            yield break;

        var start = 0;
        while ((start = text.IndexOf(term, start, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            yield return (start, term.Length);
            start += term.Length;
        }
    }
}
