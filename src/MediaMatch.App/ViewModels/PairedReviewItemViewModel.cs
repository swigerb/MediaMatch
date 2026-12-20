using System.ComponentModel;
using MediaMatch.Application.Services;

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
    private bool AwaitingChoice => _review is { CanChooseMatch: true, ReviewState: MatchReviewState.Ambiguous };
    public string DestinationAutomationName => AwaitingChoice
        ? $"{SourceFileName}: no proposed name yet"
        : _review?.DestinationAutomationName ?? "No proposed destination";
    public string PreviewDestination => AwaitingChoice ? string.Empty : _review?.DisplayDestination ?? string.Empty;
    public string DisplayDestinationFileName => AwaitingChoice
        ? "No proposed name yet"
        : _review?.DisplayDestinationFileName ?? "Not generated";
    public string PreviewWarning => _review?.PreviewWarning ?? string.Empty;
    public bool HasPreviewWarning => !string.IsNullOrWhiteSpace(PreviewWarning) &&
        !(AwaitingChoice && PreviewWarning == RenamePreviewService.AmbiguousSelectionWarning);
    public bool IsReviewMatched => _review?.IsReadyPreview == true;
    public bool IsCompleted => _review?.IsCompleted == true;
    public bool IsPendingPreview => !IsCompleted;
    public bool ShowReviewStatusLabel => IsPendingPreview && !AwaitingChoice;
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
            if (AwaitingChoice)
                return _review.RetainedCandidates.Count == 1 ? "1 possible match" : $"{_review.RetainedCandidates.Count} possible matches";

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

    private void OnChildPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        OnPropertyChanged(string.Empty);
}
