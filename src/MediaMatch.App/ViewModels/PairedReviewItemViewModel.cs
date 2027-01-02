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

    public int CardSpan => IsWide ? 1 : 2;
    public int ProposalColumn => IsWide ? 1 : 0;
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
    private EpisodeTarget? _episode;
    private bool _canMoveSource;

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
        _episode?.Key ??
        string.Empty;
    public bool HasReview => _review is not null;
    public bool HasNoReview => !HasReview;

    /// <summary>Gets whether this row is an episode from the Episodes panel that no file uses yet.</summary>
    public bool IsEpisodeWithoutFile => _source is null && _review is null && _episode is not null;

    /// <summary>Gets whether the file can move independently of the episodes.</summary>
    public bool CanMoveSource => _canMoveSource;

    /// <summary>Gets whether the episode can move independently of the files.</summary>
    public bool CanMoveEpisode => _episode is not null;

    /// <summary>Gets the accessible name of the control that moves only the file.</summary>
    public string MoveSourceAutomationName => WithSourceFolder(UiText.Format(
        "ReviewMoveSourceName", SourceFileName, _episode?.Label ?? UiText.Get("ReviewNoEpisode")));

    /// <summary>Gets the accessible name of the control that moves only the episode.</summary>
    public string MoveEpisodeAutomationName => WithSourceFolder(UiText.Format(
        "ReviewMoveEpisodeName", _episode?.Label ?? string.Empty, SourceFileName));

    internal EpisodeTarget? Episode => _episode;

    internal void SetAlignment(EpisodeTarget? episode, bool canMoveSource)
    {
        if (ReferenceEquals(_episode, episode) && _canMoveSource == canMoveSource) return;
        _episode = episode;
        _canMoveSource = canMoveSource;
        OnPropertyChanged(string.Empty);
    }

    public string SourceFileName => _source?.OriginalFileName ?? _review?.OriginalFileName ??
        (IsEpisodeWithoutFile ? UiText.Get("ReviewNoFile") : string.Empty);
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
        _ when _source?.IsCompleted == true => _source.ReviewStatusLabel,
        SourceMatchStatus.Matched => UiText.Format("ReviewMatched", _source.SourceMatchConfidence),
        SourceMatchStatus.AlreadyOrganized => UiText.Get("ReviewAlreadyOrganized"),
        SourceMatchStatus.NoMatch => UiText.Get("ReviewNeedsReview"),
        // A companion that its video brought along has no source row of its own.
        null when _review is { } companion => companion.ReviewStatusLabel,
        _ => UiText.Get("ReviewAwaitingMatch")
    });

    /// <summary>Gets the media type and match state shown below the source file name.</summary>
    public string SourceMetadataDisplay => IsEpisodeWithoutFile ? UiText.Get("ReviewMoveFileHere") : $"{(TypedRow ?? _source ?? _review)?.MediaTypeDisplay} · {SourceStatusDisplay}";

    // A match knows the media type better than the file extension does.
    private FileItemViewModel? TypedRow =>
        _review is { } review && review.MediaType is not ("" or nameof(Core.Enums.MediaType.Unknown)) ? review : null;

    /// <summary>Gets the glyph shown until, or instead of, the match artwork.</summary>
    public string MediaTypeGlyph => (TypedRow ?? _source ?? _review)?.MediaType switch
    {
        nameof(Core.Enums.MediaType.Movie) => "\uE8B2",
        nameof(Core.Enums.MediaType.TvSeries) or nameof(Core.Enums.MediaType.Anime) => "\uE786",
        nameof(Core.Enums.MediaType.Music) => "\uE8D6",
        nameof(Core.Enums.MediaType.Subtitle) => "\uE7F0",
        _ => "\uE714"
    };

    /// <summary>Gets the matched poster address, or an empty string.</summary>
    public string ArtworkUrl => _review?.ArtworkUrl ?? string.Empty;

    /// <summary>Gets the large poster and match details, or null before a match.</summary>
    public MediaPreviewInfo? PreviewInfo => _review?.PreviewInfo;

    /// <summary>Gets the semantic color of the row's rail and badge.</summary>
    public ProviderStatusTone ReviewTone => _review switch
    {
        null => ProviderStatusTone.Neutral,
        { IsCompleted: true } => ProviderStatusTone.Success,
        { IsConflict: true } => ProviderStatusTone.Critical,
        { IsMatched: true } => ProviderStatusTone.Attention,
        { NeedsReview: true, ReviewState: not MatchReviewState.Pending } => ProviderStatusTone.Caution,
        _ => ProviderStatusTone.Neutral
    };

    /// <summary>Gets the badge icon, which tells the states apart without color.</summary>
    public string ReviewStateGlyph => ReviewTone switch
    {
        ProviderStatusTone.Success => "\uE930",
        ProviderStatusTone.Critical => "\uE783",
        ProviderStatusTone.Attention => "\uE73E",
        ProviderStatusTone.Caution => "\uE7BA",
        _ when IsReviewSkipped => "\uE711",
        _ when _review?.IsAlreadyOrganized == true => "\uE8FB",
        _ => "\uE823"
    };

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
    public string RemoveAutomationName => WithSourceFolder(
        UiText.Format("ReviewRemoveFile", IsEpisodeWithoutFile ? _episode!.Label : CurrentFileName));

    public string ReviewAutomationName => WithSourceFolder(_review?.NeedsOnlyMatchChoice == true
        ? UiText.Format("ReviewAccessibleTriple", SourceFileName, DisplayDestinationFileName, DestinationSecondaryDisplay)
        : IsEpisodeWithoutFile
            ? UiText.Format("ReviewAccessibleTriple", _episode!.Label, SourceFileName, SourceMetadataDisplay)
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
        : _review?.DisplayDestinationFileName ??
            (IsEpisodeWithoutFile ? _episode!.Label : UiText.Get("ReviewNotGenerated"));
    public string PreviewWarning => _review?.DisplayPreviewWarning ?? string.Empty;

    /// <summary>Gets the warning with file names in place of full paths; the full text stays accessible.</summary>
    public string CompactPreviewWarning => _review?.CompactPreviewWarning ?? string.Empty;
    public bool HasPreviewWarning => !string.IsNullOrWhiteSpace(PreviewWarning) && _review?.NeedsOnlyMatchChoice != true;

    /// <summary>Gets informational notes, such as safe file naming adjustments, shown without error styling.</summary>
    public string PreviewNote => _review?.DisplayPreviewNote ?? string.Empty;

    /// <summary>Gets the original value, the new value and the reason for each note, shown on hover and focus.</summary>
    public string PreviewNoteDetails => _review?.DisplayPreviewNoteDetails ?? string.Empty;
    public bool HasPreviewNote => !string.IsNullOrWhiteSpace(PreviewNote);
    public bool IsReviewMatched => _review?.IsReadyPreview == true;
    public bool IsCompleted => _review?.IsCompleted == true;
    public bool IsPendingPreview => !IsCompleted;
    public bool NeedsReview => _review?.NeedsReview == true;
    public bool IsReviewSkipped => _review?.IsSkipped == true;
    public string ReviewStatusLabel => _review?.ReviewStatusLabel ?? UiText.Get("ReviewPending");
    public bool CanChooseMatch => _review?.CanChooseMatch == true;
    public bool CanSuggestMatch => _review?.CanSuggestMatch == true;
    public bool CanMatchByProviderId => _review?.CanMatchByProviderId == true;
    public string ChooseMatchAutomationName => WithSourceFolder(
        _review?.ChooseMatchAutomationName ?? UiText.Format("ReviewChooseMatch", SourceFileName));
    public string SuggestMatchAutomationName => WithSourceFolder(
        _review?.SuggestMatchAutomationName ?? UiText.Format("ReviewSuggestMatch", SourceFileName));
    public string MatchByProviderIdAutomationName => WithSourceFolder(
        _review?.MatchByProviderIdAutomationName ?? UiText.Format("ReviewMatchFileById", SourceFileName));
    public string MatchByProviderIdHelpText => _review?.MatchByProviderIdHelpText ??
        UiText.Get("ReviewNoProviderForUnit");
    public bool CanResolveConflict => _review?.CanResolveConflict == true;
    public bool CanAutoNumberConflict => _review?.CanAutoNumberConflict == true;
    public bool CanReplaceConflict => _review?.CanReplaceConflict == true;
    public string IncomingFileSummary => _review?.IncomingFileSummary ?? string.Empty;
    public string ExistingFileSummary => _review?.ExistingFileSummary ?? string.Empty;
    public bool HasIncomingFileSummary => IncomingFileSummary.Length > 0;
    public bool HasExistingFileSummary => ExistingFileSummary.Length > 0;
    public bool IsReplaceReviewed => _review?.IsReplaceReviewed == true;
    public bool ShowMatchActions =>
        _review?.ShowMatchActions == true &&
        (CanChooseMatch || CanMatchByProviderId || CanSuggestMatch);

    /// <summary>Gets whether this row proposes an operation that the pill should name.</summary>
    public bool HasOperation => _review is
        { IsCompleted: false, IsSkipped: false, IsAlreadyOrganized: false, MatchIdentity.Length: > 0 } &&
        !IsAwaitingChoice;

    /// <summary>Gets the active operation's short name.</summary>
    public string OperationLabel => UiText.Get(Operation switch
    {
        RenameAction.Copy => "ReviewOperationCopy",
        RenameAction.Hardlink => "ReviewOperationHardlink",
        RenameAction.Symlink => "ReviewOperationSymlink",
        _ => "ReviewOperationMove"
    });

    /// <summary>Gets the active operation and whether it stays in the source folder.</summary>
    public string OperationDescription
    {
        get
        {
            var isInPlace = string.Equals(
                _review?.NewFolder,
                _source?.OriginalFolder,
                StringComparison.OrdinalIgnoreCase);
            return UiText.Get(Operation switch
            {
                RenameAction.Copy => isInPlace ? "ReviewCopyInPlace" : "ReviewCopyToOutput",
                RenameAction.Hardlink => isInPlace ? "ReviewHardlinkInPlace" : "ReviewHardlinkToOutput",
                RenameAction.Symlink => isInPlace ? "ReviewSymlinkInPlace" : "ReviewSymlinkToOutput",
                _ => isInPlace ? "ReviewMoveInPlace" : "ReviewMoveToOutput"
            });
        }
    }

    private RenameAction Operation => _review?.PlannedAction ?? RenameAction.Move;

    public string DestinationSecondaryDisplay
    {
        get
        {
            if (_review is null)
                return IsEpisodeWithoutFile ? _episode!.SeriesName : UiText.Get("ReviewMatchToPropose");
            if (_review.IsCompleted)
                return _review.DisplayDestination;
            if (IsAwaitingChoice)
                return _review.RetainedCandidates.Count == 1
                    ? UiText.Get("ReviewOnePossibleMatch")
                    : UiText.Format("ReviewPossibleMatches", _review.RetainedCandidates.Count);

            var destination = _review.PreviewDestinationFolder;
            var provider = string.IsNullOrWhiteSpace(_review.ProviderId)
                ? _review.DisplayProviderSource
                : $"{_review.DisplayProviderSource} #{_review.ProviderId}";
            // Keep the provider ahead of the folder when the caption is ellipsized.
            return string.Join(
                " · ",
                new[] { provider, destination }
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
