using MediaMatch.Core.Models;

namespace MediaMatch.App.ViewModels;

/// <summary>
/// Represents a grouped session of rename operations that occurred within a short time window.
/// </summary>
public sealed class HistorySessionViewModel
{
    /// <summary>Gets the timestamp of the earliest entry in this session.</summary>
    public DateTimeOffset Timestamp { get; }

    /// <summary>Gets the stable identity of the batch represented by this session.</summary>
    public Guid SessionId { get; }

    /// <summary>Gets the undo entries belonging to this session.</summary>
    public IReadOnlyList<UndoEntry> Entries { get; }

    /// <summary>Gets entries arranged for display without changing journal order.</summary>
    public IReadOnlyList<HistoryEntryViewModel> DisplayEntries { get; }

    /// <summary>Gets the number of files in this session.</summary>
    public int FileCount => Entries.Count;

    /// <summary>Gets the entries checked for a scoped revert.</summary>
    public IReadOnlyList<HistoryEntryViewModel> CheckedEntries =>
        DisplayEntries
            .Where(entry => entry.IsRevertible && entry.IsChecked)
            .ToList();

    /// <summary>Gets the entries that can currently be reverted.</summary>
    public IReadOnlyList<HistoryEntryViewModel> RevertibleEntries =>
        DisplayEntries.Where(entry => entry.IsRevertible).ToList();

    /// <summary>Gets the number of entries that can currently be reverted.</summary>
    public int RevertibleEntryCount => RevertibleEntries.Count;

    /// <summary>Gets whether the session and all displayed entries have stable identities.</summary>
    public bool HasStableIdentities =>
        SessionId != Guid.Empty &&
        DisplayEntries.All(entry => entry.EntryId != Guid.Empty) &&
        DisplayEntries.Select(entry => entry.EntryId).Distinct().Count() == DisplayEntries.Count;

    /// <summary>Gets a human-readable summary of the session.</summary>
    public string Summary { get; }
    public string SummaryWithMediaType => $"{Summary} · {MediaType}";
    public string RevertStatus { get; }
    public bool HasRevertedFiles => RevertStatus.Length > 0;

    /// <summary>Gets the most common media type in this session.</summary>
    public string MediaType { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="HistorySessionViewModel"/> class.
    /// </summary>
    /// <param name="entries">The undo entries that belong to this session.</param>
    public HistorySessionViewModel(IReadOnlyList<UndoEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0) throw new ArgumentException("Session must contain at least one entry.", nameof(entries));

        Entries = entries.ToList();
        Timestamp = entries.Min(e => e.Timestamp);
        SessionId = entries[0].SessionId;
        DisplayEntries = Entries
            .Select(entry => new HistoryEntryViewModel(entry))
            .OrderBy(entry => entry.NewFileName, NaturalStringComparer.Instance)
            .ThenBy(entry => entry.OriginalFileName, NaturalStringComparer.Instance)
            .ToList();
        foreach (var entry in DisplayEntries)
            entry.PropertyChanged += OnEntryChanged;
        Summary = AppliedOperation.Summarize(DisplayEntries.Select(entry => entry.OperationLabel));
        // Entries that never ran cannot be reverted, so they don't make a revert partial.
        var reverted = DisplayEntries.Count(entry => entry.IsReverted);
        var applied = DisplayEntries.Count(entry => !entry.IsNotApplied);
        RevertStatus = reverted == 0 ? string.Empty
            : reverted == applied ? UiText.Get("ReviewReverted") : UiText.Get("ReviewPartiallyReverted");

        // Most common media type in the session
        MediaType = HistoryEntryViewModel.FormatMediaType(entries
            .GroupBy(e => e.MediaType)
            .OrderByDescending(g => g.Count())
            .First()
            .Key);
    }

    // A video and its companions were applied as one unit, so they are also reverted together. Files
    // that were added beside a video follow it too, but can also be reverted on their own.
    private void OnEntryChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(HistoryEntryViewModel.IsChecked) ||
            sender is not HistoryEntryViewModel changed)
        {
            return;
        }

        foreach (var entry in DisplayEntries.Where(entry => entry.IsRevertible &&
            (changed.UnitId != Guid.Empty && entry.UnitId == changed.UnitId ||
             entry.IsAddedFile && !changed.IsAddedFile &&
             entry.OriginalPath.Equals(changed.NewPath, StringComparison.OrdinalIgnoreCase))))
            entry.IsChecked = changed.IsChecked;
    }

    /// <summary>Gets the session timestamp formatted for display.</summary>
    public string FormattedTimestamp => Timestamp.LocalDateTime.ToString("g");

    public string AccessibleName => UiText.Format("ReviewAccessibleTriple", FormattedTimestamp,
        HasRevertedFiles ? $"{Summary} · {RevertStatus}" : Summary, MediaType);

    private sealed class NaturalStringComparer : IComparer<string>
    {
        public static NaturalStringComparer Instance { get; } = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var left = 0;
            var right = 0;
            while (left < x.Length && right < y.Length)
            {
                if (char.IsDigit(x[left]) && char.IsDigit(y[right]))
                {
                    var leftEnd = left;
                    var rightEnd = right;
                    while (leftEnd < x.Length && char.IsDigit(x[leftEnd])) leftEnd++;
                    while (rightEnd < y.Length && char.IsDigit(y[rightEnd])) rightEnd++;

                    var leftNumber = x[left..leftEnd].TrimStart('0');
                    var rightNumber = y[right..rightEnd].TrimStart('0');
                    if (leftNumber.Length == 0) leftNumber = "0";
                    if (rightNumber.Length == 0) rightNumber = "0";

                    var numberComparison = leftNumber.Length.CompareTo(rightNumber.Length);
                    if (numberComparison == 0)
                        numberComparison = string.Compare(
                            leftNumber,
                            rightNumber,
                            StringComparison.Ordinal);
                    if (numberComparison != 0) return numberComparison;
                    left = leftEnd;
                    right = rightEnd;
                    continue;
                }

                var comparison = char.ToUpperInvariant(x[left])
                    .CompareTo(char.ToUpperInvariant(y[right]));
                if (comparison != 0) return comparison;
                left++;
                right++;
            }

            return (x.Length - left).CompareTo(y.Length - right);
        }
    }
}
