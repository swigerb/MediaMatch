using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
using MediaMatch.Application.MissingEpisodes;
using MediaMatch.Application.Services;
using MediaMatch.Core.Models;
using Microsoft.Extensions.Logging;

namespace MediaMatch.App.ViewModels;

/// <summary>Lists the episodes that the shows in a folder lack.</summary>
public partial class EpisodesPanelViewModel
{
    private IMissingEpisodesService? _missingEpisodes;
    private MediaFileDiscovery? _discovery;
    private IFolderPickerService? _folderPicker;

    /// <summary>Gets one entry for each season with gaps and each show that needs attention.</summary>
    public ObservableCollection<MissingEpisodesItem> MissingItems { get; } = [];

    /// <summary>Gets or sets whether missing specials are listed too.</summary>
    [ObservableProperty]
    public partial bool IncludeSpecials { get; set; }

    /// <summary>Gets whether the result of a missing-episode check is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowEpisodeActions))]
    [NotifyPropertyChangedFor(nameof(ShellHasLoadedItems))]
    [NotifyPropertyChangedFor(nameof(EpisodeSelectionSummary))]
    [NotifyCanExecuteChangedFor(nameof(CopyEpisodeListCommand))]
    public partial bool HasMissingResults { get; private set; }

    /// <summary>Gets the outcome of the check in one sentence or two.</summary>
    [ObservableProperty]
    public partial string MissingSummary { get; private set; } = string.Empty;

    internal void ConfigureMissingEpisodes(
        IMissingEpisodesService? service,
        MediaFileDiscovery? discovery,
        IFolderPickerService? folderPicker)
    {
        _missingEpisodes = service;
        _discovery = discovery;
        _folderPicker = folderPicker;
        FindMissingCommand.NotifyCanExecuteChanged();
    }

    private bool CanFindMissing =>
        _missingEpisodes is not null && _discovery is not null && _folderPicker is not null;

    [RelayCommand(CanExecute = nameof(CanFindMissing))]
    private async Task FindMissingAsync()
    {
        if (SelectedDatasourceIndex < 0 || SelectedDatasourceIndex >= _datasources.Count)
        {
            StatusMessage = UiText.Get("PanelChooseDatasource");
            return;
        }

        var datasource = _datasources[SelectedDatasourceIndex];
        var order = (SortOrder)Math.Max(SelectedOrderIndex, 0);
        if (!_missingEpisodes!.AvailableProviderIds.Contains(datasource.ProviderId, StringComparer.OrdinalIgnoreCase))
        {
            StatusMessage = UiText.Format("PanelMissingDatasource", datasource.Label);
            return;
        }
        if (!MissingEpisodesSupport.Supports(datasource.ProviderId, order))
        {
            StatusMessage = UiText.Get("PanelMissingDvdOrder");
            return;
        }

        string? folder;
        try
        {
            folder = await _folderPicker!.PickFolderAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The folder picker failed");
            StatusMessage = UiText.Format("PanelMissingError", FailureText.Describe(ex));
            return;
        }
        if (folder is null)
            return;

        var operationId = BeginOperation();
        var cancellationToken = _searchCancellation!.Token;
        IsSearching = true;
        Episodes.Clear();
        EpisodeGroups.Clear();
        Candidates.Clear();
        _candidateDatasource = null;
        ClearSelectedSeriesContext();
        StatusMessage = UiText.Get("PanelMissingReading");
        try
        {
            var files = await Task.Run(() => _discovery!.Scan(folder, recursive: true), cancellationToken);
            if (!IsCurrentOperation(operationId, cancellationToken))
                return;

            var progress = new Progress<MissingEpisodesProgress>(value =>
            {
                if (IsSearching && value.Completed < value.Total && IsCurrentOperation(operationId, cancellationToken))
                {
                    StatusMessage = UiText.Format(
                        "PanelMissingChecking", value.ShowName, value.Completed + 1, value.Total);
                }
            });
            var request = new MissingEpisodesRequest(files, datasource.ProviderId, order, IncludeSpecials);
            var report = await Task.Run(
                () => _missingEpisodes.FindAsync(request, progress, cancellationToken), cancellationToken);
            if (IsCurrentOperation(operationId, cancellationToken))
                ShowMissing(report);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The check for missing episodes failed");
            if (IsCurrentOperation(operationId, cancellationToken))
                StatusMessage = UiText.Format("PanelMissingError", FailureText.Describe(ex));
        }
        finally
        {
            if (operationId == _operationId)
                IsSearching = false;
        }
    }

    private void ShowMissing(MissingEpisodesReport report)
    {
        // Shows that weren't compared come first, because the list below says nothing about them.
        foreach (var show in report.Shows.OrderBy(show =>
                     show.Status is MissingEpisodesStatus.HasGaps or MissingEpisodesStatus.Complete))
        {
            var note = DescribeNote(show, report.ProviderName);
            if (note is not null)
                MissingItems.Add(new MissingEpisodesItem(show.Name, note));
            foreach (var season in show.Seasons)
                MissingItems.Add(CreateItem(show, season));
        }

        var compared = report.Shows.Count(show =>
            show.Status is MissingEpisodesStatus.HasGaps or MissingEpisodesStatus.Complete);
        MissingSummary = report.Shows.Count == 0
            ? UiText.Get("PanelMissingNoShows")
            : report.MissingCount == 0 && compared == report.Shows.Count
                ? UiText.Format("PanelMissingNone", compared)
                : UiText.Format("PanelMissingFound", report.MissingCount, compared, report.Shows.Count);
        StatusMessage = MissingSummary;
        HasMissingResults = true;
    }

    private static MissingEpisodesItem CreateItem(MissingEpisodesShow show, MissingEpisodesSeason season)
    {
        var title = string.Join(
            " · ",
            show.Name,
            season.Season == 0 ? UiText.Get("PanelSpecials") : UiText.Format("PanelSeason", season.Season));
        return new MissingEpisodesItem(
            title,
            season is { IsWholeSeason: true, Season: > 0 }
                ? UiText.Format("PanelMissingWholeSeason", season.Episodes.Count)
                : string.Join(Environment.NewLine, season.Episodes.Select(episode =>
                {
                    var item = new EpisodeListItem(episode);
                    return string.Join(
                        " - ",
                        new[] { item.Code, episode.Title, item.AirDateText }
                            .Where(part => !string.IsNullOrWhiteSpace(part)));
                })));
    }

    private static string? DescribeNote(MissingEpisodesShow show, string providerName) => show.Status switch
    {
        MissingEpisodesStatus.ServiceUnavailable => UiText.Format("PanelMissingUnavailable", providerName),
        MissingEpisodesStatus.NotIdentified => UiText.Format("PanelMissingUnknownShow", providerName),
        MissingEpisodesStatus.NoEpisodeList => UiText.Format("PanelMissingNoList", providerName),
        MissingEpisodesStatus.NumberingMismatch => UiText.Get("PanelMissingMismatch"),
        _ when show.UnmatchedFiles.Count > 0 =>
            UiText.Format("PanelMissingUnmatched", show.UnmatchedFiles.Count),
        _ when show.IsNameAmbiguous => UiText.Get("PanelMissingSameName"),
        _ => null
    };

    private void ClearMissing()
    {
        MissingItems.Clear();
        MissingSummary = string.Empty;
        HasMissingResults = false;
    }

    internal string FormatMissingList() =>
        string.Join(
            Environment.NewLine + Environment.NewLine,
            MissingItems
                .Select(item => item.Title + Environment.NewLine + item.Detail)
                .Prepend(MissingSummary));
}

/// <summary>A season with gaps, or a note about a show.</summary>
public sealed record MissingEpisodesItem(string Title, string Detail)
{
    /// <summary>Gets the text that screen readers announce for the row.</summary>
    public override string ToString() => $"{Title}. {Detail}";
}
