using System.ComponentModel;

namespace MediaMatch.App.ViewModels;

/// <summary>One source row and its reviewed proposal, rendered by the shared review scroller.</summary>
public sealed class PairedReviewItemViewModel : ViewModelBase
{
    private FileItemViewModel? _source;
    private FileItemViewModel? _review;

    /// <summary>Creates a paired row whose source and review may be attached independently.</summary>
    public PairedReviewItemViewModel(FileItemViewModel? source, FileItemViewModel? review) =>
        Update(source, review);

    /// <summary>Gets the source row that owns the left side of this pair.</summary>
    public FileItemViewModel? Source => _source;

    /// <summary>Gets the review row that owns the right side of this pair.</summary>
    public FileItemViewModel? Review => _review;

    public string Key => _source?.FilePath ?? _review?.ReviewSourcePath ?? string.Empty;
    public bool HasReview => _review is not null;
    public bool HasNoReview => !HasReview;
    public string SourceFileName => _source?.OriginalFileName ?? _review?.OriginalFileName ?? string.Empty;
    public string CurrentFileName => _source?.IsCompleted == true ? _source.CurrentFileName : SourceFileName;
    public string SourceAutomationName => _source?.SourceAutomationName ??
        _review?.SourceAutomationName ?? SourceFileName;
    public string SourceSelectionAutomationName => _source?.SourceSelectionAutomationName ??
        $"Select source file {SourceFileName}";
    public string SourceStatusDisplay => _source?.SourceStatus switch
    {
        _ when _source?.IsCompleted == true => "Renamed",
        SourceMatchStatus.Matched => $"Matched · {_source.SourceMatchConfidence:P0}",
        SourceMatchStatus.AlreadyOrganized => "Already organized",
        SourceMatchStatus.NoMatch => "Needs review",
        _ => "Awaiting match"
    };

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

    public string ReviewAutomationName => _review?.AutomationName ?? $"{SourceFileName}, not matched";
    public string MatchSelectionAutomationName => _review?.MatchSelectionAutomationName ??
        $"Select match {SourceFileName}";
    public string DestinationAutomationName => _review?.DestinationAutomationName ??
        "No proposed destination";
    public string PreviewDestination => _review?.DisplayDestination ?? string.Empty;
    public string DisplayDestinationFileName => _review?.DisplayDestinationFileName ?? "Not generated";
    public string PreviewWarning => _review?.PreviewWarning ?? string.Empty;
    public bool HasPreviewWarning => !string.IsNullOrWhiteSpace(PreviewWarning);
    public bool IsReviewMatched => _review?.IsReadyPreview == true;
    public bool IsCompleted => _review?.IsCompleted == true;
    public bool IsPendingPreview => !IsCompleted;
    public bool NeedsReview => _review?.NeedsReview == true;
    public bool IsReviewSkipped => _review?.IsSkipped == true;
    public string ReviewStatusLabel => _review?.ReviewStatusLabel ?? "Pending";
    public bool CanChooseMatch => _review?.CanChooseMatch == true;
    public bool CanMatchByProviderId => _review?.CanMatchByProviderId == true;
    public string ChooseMatchAutomationName => _review?.ChooseMatchAutomationName ??
        $"Choose match for {SourceFileName}";
    public string MatchByProviderIdAutomationName => _review?.MatchByProviderIdAutomationName ??
        $"Match {SourceFileName} by provider ID";
    public string MatchByProviderIdHelpText => _review?.MatchByProviderIdHelpText ??
        "No configured exact-ID provider is available for this reviewed unit";
    public bool CanResolveConflict => _review?.CanResolveConflict == true;
    public bool CanEditDestination => _review is
    {
        IsCompleted: false,
        IsSkipped: false
    } && !string.IsNullOrWhiteSpace(_review.MatchIdentity);
    public bool CanEditMatch => _review is
    {
        IsCompleted: false,
        IsSkipped: false
    };
    public bool CanEditFormat => _review?.IsCompleted != true ||
        _source?.IsCompleted != true;
    public bool CanRematch => _review is
    {
        IsCompleted: false,
        IsSkipped: false
    };
    public bool CanRemove =>
        _source?.IsCompleted != true &&
        _source is not null &&
        _review?.IsCompleted != true;
    public bool CanReveal =>
        !string.IsNullOrWhiteSpace(_source?.CurrentPath ?? _review?.CurrentPath);
    public bool CanMoveUp { get; private set; }
    public bool CanMoveDown { get; private set; }
    public int RowIndex { get; private set; }
    public bool ShowMatchActions =>
        _review?.ShowMatchActions == true &&
        (CanChooseMatch || CanMatchByProviderId);

    public string DestinationSecondaryDisplay
    {
        get
        {
            if (_review is null)
                return "Choose Match to create a proposal";
            if (_review.IsCompleted)
                return _review.DisplayDestination;

            var location = string.Equals(
                    _review.NewFolder,
                    _source?.OriginalFolder,
                    StringComparison.OrdinalIgnoreCase)
                ? "In place"
                : _review.PreviewDestinationFolder;
            var provider = string.IsNullOrWhiteSpace(_review.ProviderId)
                ? _review.ProviderSource
                : $"{_review.ProviderSource} #{_review.ProviderId}";
            return string.Join(
                " · ",
                new[] { location, provider }.Where(value => !string.IsNullOrWhiteSpace(value)));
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

        _source = source;
        _review = review;

        if (_source is not null)
            _source.PropertyChanged += OnChildPropertyChanged;
        if (_review is not null)
            _review.PropertyChanged += OnChildPropertyChanged;

        OnPropertyChanged(string.Empty);
    }

    /// <summary>Updates keyboard and menu availability from this row's rendered position.</summary>
    public void UpdatePosition(int index, int count)
    {
        RowIndex = index;
        CanMoveUp = index > 0 && _source is not null;
        CanMoveDown = index >= 0 && index < count - 1 && _source is not null;
        OnPropertyChanged(nameof(RowIndex));
        OnPropertyChanged(nameof(CanMoveUp));
        OnPropertyChanged(nameof(CanMoveDown));
    }

    private void OnChildPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        OnPropertyChanged(string.Empty);
}
