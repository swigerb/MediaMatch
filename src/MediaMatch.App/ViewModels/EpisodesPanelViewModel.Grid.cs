using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using Microsoft.Extensions.Logging;

namespace MediaMatch.App.ViewModels;

public partial class EpisodesPanelViewModel
{
    private readonly ISettingsRepository? _settings;
    private readonly SemaphoreSlim _columnSettingsGate = new(1, 1);
    private bool _populatingGroups;
    private bool _selectingVisible;
    private bool _clearingFilters;
    private int[] _seasons = [];
    private EpisodeListItem[] _allRows = [];

    // Keys are persisted independently of the UI language. Keep clipboard export
    // and the Rename handoff in provider order, separate from this projection.
    public IReadOnlyList<EpisodeColumn> EpisodeColumns { get; } = (EpisodeColumn[])
    [
        new("Season", UiText.Get("EpisodeColumnSeason"), row => row.Episode.Season),
        new("EpisodeNumber", UiText.Get("EpisodeColumnNumber"), row => row.Episode.EpisodeNumber),
        new("Code", UiText.Get("EpisodeColumnCode"), row => row.Code),
        new("Title", UiText.Get("EpisodeColumnTitle"), row => row.Episode.Title),
        new("AirDate", UiText.Get("EpisodeColumnDate"), row => row.Episode.AirDate?.ToDateOnly()),
        new("Runtime", UiText.Get("EpisodeColumnRuntime"), row => row.Episode.Runtime),
        new("Rating", UiText.Get("EpisodeColumnRating"), row => row.Episode.Rating),
        new("Overview", UiText.Get("EpisodeColumnOverview"), row => row.Episode.Overview),
        new("ProviderId", UiText.Get("EpisodeColumnProvider"), row => row.Episode.ProviderId, false),
        new("AbsoluteNumber", UiText.Get("PanelAbsolute"), row => row.Episode.AbsoluteNumber, false),
        new("Special", UiText.Get("EpisodeColumnSpecial"), row => row.Episode.Special, false),
        new("EndEpisode", UiText.Get("EpisodeColumnEnd"), row => row.Episode.EndEpisode, false),
        new("SeriesName", UiText.Get("EpisodeColumnSeries"), row => row.Episode.SeriesName, false),
        new("SeriesId", UiText.Get("EpisodeColumnSeriesId"), row => row.Episode.SeriesId, false)
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MatchingCountText))]
    [NotifyPropertyChangedFor(nameof(HasVisibleEpisodes))]
    public partial IReadOnlyList<EpisodeListItem> VisibleEpisodes { get; private set; } = [];

    public bool HasVisibleEpisodes => VisibleEpisodes.Count > 0;
    public string MatchingCountText => UiText.Format("EpisodeMatches", VisibleEpisodes.Count, _allRows.Length);

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterSeasonIndex))]
    public partial int? FilterSeason { get; set; }

    [ObservableProperty]
    public partial string[] FilterSeasonOptions { get; private set; } = [UiText.Get("PanelAllSeasons")];

    public int FilterSeasonIndex
    {
        get => FilterSeason is int season ? Array.IndexOf(_seasons, season) + 1 : 0;
        set
        {
            // ComboBox temporarily clears the selection when its source changes.
            if (value >= 0 && value <= _seasons.Length)
                FilterSeason = value == 0 ? null : _seasons[value - 1];
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DateFilterLabel))]
    public partial DateTimeOffset? FilterFrom { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DateFilterLabel))]
    public partial DateTimeOffset? FilterTo { get; set; }

    public string DateFilterLabel => FilterFrom is null && FilterTo is null
        ? UiText.Get("EpisodeColumnDate")
        : $"{FilterFrom?.ToString("d") ?? "…"} – {FilterTo?.ToString("d") ?? "…"}";

    [ObservableProperty]
    public partial string? SortColumn { get; private set; }

    [ObservableProperty]
    public partial bool SortDescending { get; private set; }

    partial void OnFilterTextChanged(string value) => RefreshVisibleEpisodes();
    partial void OnFilterSeasonChanged(int? value) => RefreshVisibleEpisodes();
    partial void OnFilterFromChanged(DateTimeOffset? value) => RefreshVisibleEpisodes();
    partial void OnFilterToChanged(DateTimeOffset? value) => RefreshVisibleEpisodes();

    internal static string SeasonLabel(int season) =>
        season == 0 ? UiText.Get("PanelSpecials") : UiText.Format("PanelSeason", season);

    private void RebuildEpisodeGrid()
    {
        _allRows = EpisodeGroups.SelectMany(group => group.Episodes).ToArray();
        foreach (var row in _allRows)
        {
            if (row.Cells.Count == 0)
                row.Cells = EpisodeColumns.Select(column => column.CreateCell(row)).ToArray();
        }

        _seasons = _allRows.Select(row => row.Episode.Season).Distinct().Order().ToArray();
        FilterSeasonOptions = [UiText.Get("PanelAllSeasons"), .. _seasons.Select(SeasonLabel)];
        OnPropertyChanged(nameof(FilterSeasonIndex));
        if (_allRows.Length == 0)
            ClearFilters();
        else
            RefreshVisibleEpisodes();
        NotifyEpisodeSelectionChanged();
    }

    [RelayCommand]
    private void ClearFilters()
    {
        _clearingFilters = true;
        try
        {
            FilterText = string.Empty;
            FilterSeason = null;
            FilterFrom = null;
            FilterTo = null;
        }
        finally
        {
            _clearingFilters = false;
            RefreshVisibleEpisodes();
        }
    }

    [RelayCommand]
    private void SortBy(string key)
    {
        if (!EpisodeColumns.Any(column => column.Key == key))
            return;

        SortDescending = SortColumn == key && !SortDescending;
        SortColumn = key;
        UpdateSort();
    }

    private void UpdateSort()
    {
        foreach (var column in EpisodeColumns)
            column.Descending = column.Key == SortColumn ? SortDescending : null;
        RefreshVisibleEpisodes();
    }

    private void RefreshVisibleEpisodes()
    {
        if (_clearingFilters)
            return;

        var term = FilterText.Trim();
        var rows = _allRows.AsEnumerable();
        if (FilterSeason is int season)
            rows = rows.Where(row => row.Episode.Season == season);
        if (FilterFrom is not null || FilterTo is not null)
        {
            // CalendarDatePicker values are calendar days, not UTC instants.
            var from = FilterFrom is { } start ? DateOnly.FromDateTime(start.Date) : DateOnly.MinValue;
            var to = FilterTo is { } end ? DateOnly.FromDateTime(end.Date) : DateOnly.MaxValue;
            rows = rows.Where(row => row.Episode.AirDate?.ToDateOnly() is { } day && day >= from && day <= to);
        }
        if (term.Length != 0)
            rows = rows.Where(row => row.Cells.Any(cell => cell.Text.Contains(term, StringComparison.CurrentCultureIgnoreCase)));
        if (EpisodeColumns.FirstOrDefault(column => column.Key == SortColumn) is { } sort)
            rows = rows.OrderBy(sort.SortValue, Comparer<IComparable?>.Create(sort.Compare));

        VisibleEpisodes = rows.ToArray();
    }

    public void SetVisibleSelection(bool selected, int? season = null)
    {
        // Avoid recounting all selected episodes (and checking Rename files)
        // for every checkbox in a bulk operation.
        _selectingVisible = true;
        try
        {
            foreach (var row in VisibleEpisodes)
            {
                if (season is null || row.Episode.Season == season)
                    row.IsSelected = selected;
            }
        }
        finally
        {
            _selectingVisible = false;
            NotifyEpisodeSelectionChanged();
        }
    }

    public async Task LoadEpisodeColumnsAsync()
    {
        if (_settings is null)
            return;

        await _columnSettingsGate.WaitAsync();
        try
        {
            var keys = (await _settings.LoadAsync()).EpisodeColumns;
            var useDefaults = keys is null || !EpisodeColumns.Any(column => keys.Contains(column.Key));
            foreach (var column in EpisodeColumns)
                column.IsVisible = useDefaults ? column.DefaultVisible : keys!.Contains(column.Key);
            ResetHiddenSort();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CredentialStorageException or System.Text.Json.JsonException)
        {
            _logger.LogWarning(ex, "Failed to load episode columns");
            StatusMessage = UiText.Get("EpisodeColumnsLoadFailed");
        }
        finally
        {
            _columnSettingsGate.Release();
        }
    }

    public async Task SetColumnVisibleAsync(string key, bool visible)
    {
        await _columnSettingsGate.WaitAsync();
        try
        {
            var column = EpisodeColumns.FirstOrDefault(candidate => candidate.Key == key);
            if (column is null || column.IsVisible == visible ||
                (!visible && EpisodeColumns.Count(candidate => candidate.IsVisible) == 1))
                return;

            column.IsVisible = visible;
            ResetHiddenSort();
            if (_settings is not null)
            {
                var keys = EpisodeColumns.Where(item => item.IsVisible).Select(item => item.Key).ToList();
                await _settings.UpdateAsync(settings => settings.EpisodeColumns = keys);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CredentialStorageException or System.Text.Json.JsonException)
        {
            _logger.LogWarning(ex, "Failed to save episode columns");
            StatusMessage = UiText.Get("EpisodeColumnsSaveFailed");
        }
        finally
        {
            _columnSettingsGate.Release();
        }
    }

    private void ResetHiddenSort()
    {
        if (SortColumn is not null && !EpisodeColumns.Any(column => column.Key == SortColumn && column.IsVisible))
        {
            SortColumn = null;
            SortDescending = false;
            UpdateSort();
        }
    }
}

/// <summary>Shared header and cell presentation for one episode field.</summary>
public sealed partial class EpisodeColumn : ObservableObject
{
    private readonly Func<EpisodeListItem, IComparable?> _value;

    internal EpisodeColumn(string key, string label, Func<EpisodeListItem, IComparable?> value, bool visible = true)
    {
        Key = key;
        Label = label;
        _value = value;
        DefaultVisible = IsVisible = visible;
    }

    public string Key { get; }
    public string Label { get; }
    internal bool DefaultVisible { get; }

    [ObservableProperty]
    public partial bool IsVisible { get; internal set; }

    [ObservableProperty]
    public partial double Width { get; internal set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header))]
    [NotifyPropertyChangedFor(nameof(SortStatus))]
    public partial bool? Descending { get; internal set; }

    public string Header => Descending switch { true => $"{Label} ↓", false => $"{Label} ↑", null => Label };
    public string SortStatus => Descending switch
    {
        true => UiText.Get("EpisodeDescending"),
        false => UiText.Get("EpisodeAscending"),
        null => string.Empty
    };

    internal EpisodeCell CreateCell(EpisodeListItem row)
    {
        var value = _value(row);
        var text = Key switch
        {
            "Runtime" when value is int minutes => UiText.Format("EpisodeMinutes", minutes),
            "AirDate" when value is not null => row.AirDateText,
            _ => value?.ToString() ?? string.Empty
        };
        return new EpisodeCell(this, text);
    }

    internal IComparable? SortValue(EpisodeListItem row) =>
        Key == "Code"
            ? (row.Episode.Season, row.Episode.EpisodeNumber, row.Episode.EndEpisode ?? row.Episode.EpisodeNumber)
            : _value(row);

    internal int Compare(IComparable? left, IComparable? right)
    {
        // Missing metadata stays below known values in either direction.
        if (left is null or "")
            return right is null or "" ? 0 : 1;
        if (right is null or "")
            return -1;
        if (Descending == true)
            (left, right) = (right, left);
        return left is string text
            ? string.Compare(text, (string)right, CultureInfo.CurrentCulture, CompareOptions.IgnoreCase)
            : left.CompareTo(right);
    }
}

public sealed record EpisodeCell(EpisodeColumn Column, string Text)
{
    public string AutomationName => $"{Column.Label}: {Text}";
}
