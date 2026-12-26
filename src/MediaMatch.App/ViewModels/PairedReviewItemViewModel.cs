using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaMatch.Core.Enums;

namespace MediaMatch.App.ViewModels;

/// <summary>One layout shared by the header and every pair, including rows realized after a resize.</summary>
public sealed partial class PairedReviewLayout : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardSpan), nameof(ProposalColumn), nameof(ProposalRow))]
    public partial bool IsWide { get; private set; }

    public int CardSpan => IsWide ? 1 : 3;
    public int ProposalColumn => IsWide ? 2 : 0;
    public int ProposalRow => IsWide ? 0 : 1;

    public void UpdateWidth(double windowWidth) =>
        IsWide = double.IsFinite(windowWidth) && windowWidth >= 760;
}

/// <summary>One source row and its reviewed proposal, rendered by the shared review scroller.</summary>
public sealed class PairedReviewItemViewModel : ViewModelBase
{
    private FileItemViewModel? _source;
    private FileItemViewModel? _review;
    private bool _canEditSource = true;
    private bool _canEditReview = true;
    private bool _hasDuplicateSourceName;

    /// <summary>Creates a paired row whose source and review may be attached independently.</summary>
    public PairedReviewItemViewModel(
        FileItemViewModel? source,
        FileItemViewModel? review,
        PairedReviewLayout? layout = null)
    {
        ReviewLayout = layout ?? new();
        Update(source, review);
    }

    public PairedReviewLayout ReviewLayout { get; }

    /// <summary>Gets the source row that owns the left side of this pair.</summary>
    public FileItemViewModel? Source => _source;

    /// <summary>Gets the review row that owns the right side of this pair.</summary>
    public FileItemViewModel? Review => _review;

    /// <summary>
    /// Stable row-instance key used by reconciliation and removal commands. It is never a path.
    /// </summary>
    public string Key => _source?.RowKey ??
        _review?.RowKey ??
        string.Empty;
    public bool HasReview => _review is not null;
    public bool HasNoReview => !HasReview;
    public string SourceFileName => _source?.OriginalFileName ?? _review?.OriginalFileName ?? string.Empty;
    public string CurrentFileName => _source?.IsCompleted == true ? _source.CurrentFileName : SourceFileName;

    /// <summary>
    /// Real current filesystem path for Inspect, Reveal and reviewed actions. Never use Key as a path.
    /// </summary>
    public string CurrentPath => _source?.CurrentPath ?? _review?.CurrentPath ?? string.Empty;

    internal bool HasDuplicateSourceName
    {
        get => _hasDuplicateSourceName;
        set => SetProperty(ref _hasDuplicateSourceName, value, string.Empty);
    }

    private string WithSourceFolder(string label) =>
        HasDuplicateSourceName && Path.GetDirectoryName(CurrentPath) is { Length: > 0 } folder
            ? UiText.Format("ReviewWithSourceFolder", label, folder)
            : label;

    public string SourceAutomationName => WithSourceFolder(
        _source?.SourceAutomationName ?? _review?.SourceAutomationName ?? SourceFileName);
    public string SourceSelectionAutomationName => WithSourceFolder(
        _source?.SourceSelectionAutomationName ?? UiText.Format("ReviewSelectSource", SourceFileName));
    public string SourceStatusDisplay => WithSourceFolder(_source?.SourceStatus switch
    {
        _ when _source?.IsCompleted == true => UiText.Get("ReviewRenamed"),
        SourceMatchStatus.Matched => UiText.Format("ReviewMatched", _source.SourceMatchConfidence),
        SourceMatchStatus.AlreadyOrganized => UiText.Get("ReviewAlreadyOrganized"),
        SourceMatchStatus.NoMatch => UiText.Get("ReviewNeedsReview"),
        _ => UiText.Get("ReviewAwaitingMatch")
    });

    public bool CanSelectSource => _canEditSource && _source is not null;
    public bool CanSelectReview => _canEditReview && IsReviewMatched;

    internal void SetSelectionAvailability(bool source, bool review)
    {
        var sourceChanged = SetProperty(ref _canEditSource, source, nameof(CanSelectSource));
        var reviewChanged = SetProperty(ref _canEditReview, review, nameof(CanSelectReview));
        if (sourceChanged || reviewChanged)
            OnPropertyChanged(nameof(CanChangeInclusion));
    }

    public bool IsSourceSelected
    {
        get => _source?.IsSelected == true;
        set
        {
            if (_source is not null)
                _source.IsSelected = value;
        }
    }

    public bool IsReviewSelected
    {
        get => _review?.IsSelected == true;
        set
        {
            if (_review is not null)
                _review.IsSelected = value;
        }
    }

    /// <summary>Gets the one inclusion state shown for this row.</summary>
    public bool IsIncluded
    {
        get => HasReview ? IsReviewSelected : IsSourceSelected;
        set
        {
            if (HasReview)
                IsReviewSelected = value;
            else
                IsSourceSelected = value;
        }
    }

    /// <summary>Gets whether the row can be included in the current workflow stage.</summary>
    public bool CanChangeInclusion => HasReview ? CanSelectReview : CanSelectSource;

    /// <summary>Gets the accessible name of the unified row inclusion control.</summary>
    public string InclusionAutomationName => HasReview
        ? MatchSelectionAutomationName
        : SourceSelectionAutomationName;
    public string RemoveAutomationName => WithSourceFolder(UiText.Format("ReviewRemoveFile", CurrentFileName));

    public string ReviewAutomationName => WithSourceFolder(_review?.NeedsOnlyMatchChoice == true
        ? UiText.Format("ReviewAccessibleTriple", SourceFileName, DisplayDestinationFileName, DestinationSecondaryDisplay)
        : _review?.AutomationName ?? UiText.Format("ReviewNotMatched", SourceFileName));
    public string MatchSelectionAutomationName => WithSourceFolder(
        _review?.MatchSelectionAutomationName ?? UiText.Format("ReviewSelectMatch", SourceFileName));
    private bool IsAwaitingChoice => _review?.IsAwaitingMatchChoice == true;
    public string DestinationAutomationName => IsAwaitingChoice
        ? UiText.Format("ReviewFileNoProposal", SourceFileName)
        : _review?.DestinationAutomationName ?? UiText.Get("ReviewNoDestination");
    public string PreviewDestination => IsAwaitingChoice ? string.Empty : _review?.DisplayDestination ?? string.Empty;
    public string DisplayDestinationFileName => IsAwaitingChoice
        ? UiText.Get("ReviewNoProposal")
        : _review?.DisplayDestinationFileName ?? UiText.Get("ReviewNotGenerated");
    public string PreviewWarning => _review?.DisplayPreviewWarning ?? string.Empty;
    public bool HasPreviewWarning => !string.IsNullOrWhiteSpace(PreviewWarning) && _review?.NeedsOnlyMatchChoice != true;

    /// <summary>Gets informational notes, such as safe file naming adjustments, shown without error styling.</summary>
    public string PreviewNote => _review?.DisplayPreviewNote ?? string.Empty;
    public bool HasPreviewNote => !string.IsNullOrWhiteSpace(PreviewNote);
    public bool IsReviewMatched => _review?.IsReadyPreview == true;
    public bool IsCompleted => _review?.IsCompleted == true;
    public bool IsPendingPreview => !IsCompleted;
    public bool ShowReviewStatusLabel => IsPendingPreview && !IsAwaitingChoice;
    public bool NeedsReview => _review?.NeedsReview == true;
    public bool IsReviewSkipped => _review?.IsSkipped == true;
    public string ReviewStatusLabel => _review?.ReviewStatusLabel ?? UiText.Get("ReviewPending");
    public bool CanChooseMatch => _review?.CanChooseMatch == true;
    public bool CanMatchByProviderId => _review?.CanMatchByProviderId == true;
    public string ChooseMatchAutomationName => WithSourceFolder(
        _review?.ChooseMatchAutomationName ?? UiText.Format("ReviewChooseMatch", SourceFileName));
    public string MatchByProviderIdAutomationName => WithSourceFolder(
        _review?.MatchByProviderIdAutomationName ?? UiText.Format("ReviewMatchFileById", SourceFileName));
    public string MatchByProviderIdHelpText => _review?.MatchByProviderIdHelpText ??
        UiText.Get("ReviewNoProviderForUnit");
    public bool CanResolveConflict => _review?.CanResolveConflict == true;
    public bool CanAutoNumberConflict => _review?.CanAutoNumberConflict == true;
    public bool CanReplaceConflict => _review?.CanReplaceConflict == true;
    public string IncomingFileSummary =>
        _review?.IncomingFileSummary ?? UiText.Get("ReviewFileSummaryUnavailable");
    public string ExistingFileSummary =>
        _review?.ExistingFileSummary ?? UiText.Get("ReviewFileSummaryUnavailable");
    public bool IsReplaceReviewed => _review?.IsReplaceReviewed == true;
    public bool ShowMatchActions =>
        _review?.ShowMatchActions == true &&
        (CanChooseMatch || CanMatchByProviderId);

    public string DestinationSecondaryDisplay
    {
        get
        {
            if (_review is null)
                return UiText.Get("ReviewMatchToPropose");
            if (_review.IsCompleted)
                return _review.DisplayDestination;
            if (IsAwaitingChoice)
                return _review.RetainedCandidates.Count == 1
                    ? UiText.Get("ReviewOnePossibleMatch")
                    : UiText.Format("ReviewPossibleMatches", _review.RetainedCandidates.Count);

            var isInPlace = string.Equals(
                    _review.NewFolder,
                    _source?.OriginalFolder,
                    StringComparison.OrdinalIgnoreCase);
            var location = (_review.PlannedAction ?? RenameAction.Move) switch
            {
                RenameAction.Copy => isInPlace ? UiText.Get("ReviewCopyInPlace") : UiText.Get("ReviewCopyToOutput"),
                RenameAction.Hardlink => isInPlace
                    ? UiText.Get("ReviewHardlinkInPlace")
                    : UiText.Get("ReviewHardlinkToOutput"),
                RenameAction.Symlink => isInPlace
                    ? UiText.Get("ReviewSymlinkInPlace")
                    : UiText.Get("ReviewSymlinkToOutput"),
                _ => isInPlace ? UiText.Get("ReviewMoveInPlace") : UiText.Get("ReviewMoveToOutput")
            };
            var destination = _review.PreviewDestinationFolder;
            var provider = string.IsNullOrWhiteSpace(_review.ProviderId)
                ? _review.DisplayProviderSource
                : $"{_review.DisplayProviderSource} #{_review.ProviderId}";
            // Keep the action and provider ahead of the folder when the caption is ellipsized.
            return string.Join(
                " · ",
                new[] { location, provider, destination }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
        }
    }

    /// <summary>Reconciles this stable pair with the latest source and review row instances.</summary>
    public void Update(FileItemViewModel? source, FileItemViewModel? review)
    {
        if (ReferenceEquals(_source, source) && ReferenceEquals(_review, review))
            return;

        if (_source is not null)
            _source.PropertyChanged -= OnChildPropertyChanged;
        if (_review is not null)
            _review.PropertyChanged -= OnChildPropertyChanged;

        if (source is not null &&
            review is not null &&
            source.RowId != review.RowId)
        {
            review.AdoptRowIdentity(source);
        }

        _source = source;
        _review = review;

        if (_source is not null)
            _source.PropertyChanged += OnChildPropertyChanged;
        if (_review is not null)
            _review.PropertyChanged += OnChildPropertyChanged;

        OnPropertyChanged(string.Empty);
    }

    private void OnChildPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        OnPropertyChanged(string.Empty);
}
