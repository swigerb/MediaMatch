using CommunityToolkit.Mvvm.ComponentModel;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.App.ViewModels;

/// <summary>
/// Represents a single file in the rename queue with original/new name and match metadata.
/// </summary>
public partial class FileItemViewModel : ViewModelBase
{
    private string? _completedOriginalPath;
    private string _stableSourcePath = string.Empty;
    private string? _destinationComparisonKey;
    private string? _inProgressComparisonKey;
    private string? _completedComparisonKey;

    /// <summary>
    /// Identifies this queued file instance independently of both its original and current paths.
    /// Source and reviewed rows share this identity; filesystem paths remain operational data.
    /// </summary>
    public Guid RowId { get; private set; } = Guid.NewGuid();

    /// <summary>Gets the immutable command and reconciliation key for this queued file instance.</summary>
    public string RowKey => RowId.ToString("D");

    /// <summary>Creates a review row exclusively from one immutable preview result.</summary>
    public static FileItemViewModel FromPreview(
        FileOrganizationResult preview,
        FileItemViewModel? original = null,
        bool canMatchByProviderId = false,
        RenameAction? action = null)
    {
        var item = new FileItemViewModel();
        item.UpdateFromPreview(
            preview,
            original,
            canMatchByProviderId,
            resetSelection: true,
            action: action);
        return item;
    }

    /// <summary>Updates a row from one immutable preview while preserving its UI identity.</summary>
    public void UpdateFromPreview(
        FileOrganizationResult preview,
        FileItemViewModel? original = null,
        bool canMatchByProviderId = false,
        bool resetSelection = false,
        RenameAction? action = null)
    {
        var identity = preview.Identity;
        var newPath = preview.NewPath ?? original?.FilePath ?? preview.OriginalPath;
        var comparisonKey = $"{preview.OriginalPath}\n{newPath}";
        var pathsUnchanged = string.Equals(
            _destinationComparisonKey,
            comparisonKey,
            StringComparison.OrdinalIgnoreCase);

        if (original is not null)
            RowId = original.RowId;
        OriginalFileName = original?.OriginalFileName
            ?? Path.GetFileName(preview.OriginalPath);
        NewFileName = Path.GetFileName(newPath);
        FilePath = preview.OriginalPath;
        FileExtension = original?.FileExtension
            ?? Path.GetExtension(preview.OriginalPath).TrimStart('.');
        OriginalFolder = original?.OriginalFolder
            ?? Path.GetDirectoryName(preview.OriginalPath)
            ?? string.Empty;
        NewFolder = Path.GetDirectoryName(newPath) ?? string.Empty;
        MatchConfidence = preview.MatchConfidence;
        MediaType = preview.MediaType.ToString();
        ProviderSource = identity?.ProviderSource ?? string.Empty;
        MatchIdentity = identity?.DisplayText ?? string.Empty;
        ProviderId = identity?.ProviderId ?? string.Empty;
        var matchedCandidate = identity is null
            ? null
            : preview.Candidates?.FirstOrDefault(candidate =>
                candidate.ProviderId == identity.ProviderId &&
                candidate.ProviderSource == identity.ProviderSource);
        ArtworkUrl = identity?.PosterUrl ?? matchedCandidate?.PosterUrl ?? string.Empty;
        PreviewInfo = MediaPreviewInfo.FromIdentity(identity, ArtworkUrl, preview.MatchConfidence, matchedCandidate);
        UnitId = preview.UnitId;
        ConflictResolution = preview.ConflictResolution;
        ExistingDestinationSha256 = preview.ExistingDestinationSha256;
        if (!pathsUnchanged)
        {
            _destinationComparisonKey = comparisonKey;
            _completedComparisonKey = null;
            _inProgressComparisonKey = null;
            var loading = UiText.Get("ReviewLoadingFileSummary");
            IncomingFileSummary = loading;
            ExistingFileSummary = loading;
        }
        PlannedAction = action;
        var alreadyOrganized =
            action.HasValue &&
            FileOrganizationNoOp.IsSameFileDestination(preview, action.Value) ||
            FileOrganizationNoOp.HasAlreadyOrganizedMessage(preview);
        IsMatched = !alreadyOrganized && preview.Success && identity is not null;
        CanMatchByProviderId = canMatchByProviderId;
        var warnings = preview.Warnings
            .Where(value =>
                !string.Equals(
                    value,
                    FileOrganizationNoOp.Message,
                    StringComparison.OrdinalIgnoreCase))
            .ToList();
        var warning = string.Join(Environment.NewLine, warnings);
        // A safe naming note quotes metadata; its words must not classify the row.
        var blocking = string.Join(
            Environment.NewLine,
            warnings.Where(value => !SafeNamingAdjustment.IsAdjustment(value)));
        var occupiedDestination = blocking.Contains(
            "destination already exists",
            StringComparison.OrdinalIgnoreCase);
        if (occupiedDestination)
            DestinationFileExists = true;
        else if (!pathsUnchanged)
            DestinationFileExists = false;
        RetainedCandidates = preview.Candidates ?? [];
        ReviewState = GetReviewState(preview, blocking, alreadyOrganized);
        PreviewWarning = IsSkipped ? string.Empty : warning;
        ClearCompletedState(restoreOriginalPath: true);
        if (resetSelection)
            IsSelected = false;
    }

    /// <summary>Gets or sets the original file name before renaming.</summary>
    [ObservableProperty]
    public partial string OriginalFileName { get; set; } = string.Empty;

    /// <summary>Gets or sets the new file name after matching/renaming.</summary>
    [ObservableProperty]
    public partial string NewFileName { get; set; } = string.Empty;

    /// <summary>Gets or sets the match confidence score (0.0–1.0).</summary>
    [ObservableProperty]
    public partial double MatchConfidence { get; set; }

    /// <summary>Gets or sets a value indicating whether this file is selected in the UI.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>Gets or sets the detected media type (e.g., Video, Subtitle).</summary>
    [ObservableProperty]
    public partial string MediaType { get; set; } = string.Empty;

    /// <summary>Gets or sets the full file path on disk.</summary>
    [ObservableProperty]
    public partial string FilePath { get; set; } = string.Empty;

    /// <summary>Gets or sets the file extension without the leading dot.</summary>
    [ObservableProperty]
    public partial string FileExtension { get; set; } = string.Empty;

    /// <summary>Gets or sets the original folder path.</summary>
    [ObservableProperty]
    public partial string OriginalFolder { get; set; } = string.Empty;

    /// <summary>Gets or sets the target folder path for the renamed file.</summary>
    [ObservableProperty]
    public partial string NewFolder { get; set; } = string.Empty;

    /// <summary>Gets the exact destination path shown in the rename preview.</summary>
    public string PreviewDestination
    {
        get
        {
            if (string.IsNullOrWhiteSpace(NewFileName))
                return string.Empty;

            var folder = string.IsNullOrWhiteSpace(NewFolder)
                ? Path.GetDirectoryName(FilePath) ?? string.Empty
                : NewFolder;

            return Path.Combine(folder, NewFileName);
        }
    }

    /// <summary>Gets the proposed destination file name without its folder path.</summary>
    public string PreviewDestinationFileName => Path.GetFileName(PreviewDestination);

    /// <summary>Gets the proposed destination folder without the file name.</summary>
    public string PreviewDestinationFolder =>
        Path.GetDirectoryName(PreviewDestination) ?? string.Empty;

    /// <summary>Gets the full destination announced to assistive technology.</summary>
    public string DestinationAutomationName =>
        string.IsNullOrEmpty(DisplayDestination)
            ? UiText.Get("ReviewNoDestination")
            : IsCompleted
                ? UiText.Format("ReviewCurrentPath", DisplayDestination)
                : UiText.Format("ReviewProposedDestination", DisplayDestination);

    /// <summary>Gets or sets the name of the metadata provider that produced the match.</summary>
    [ObservableProperty]
    public partial string ProviderSource { get; set; } = string.Empty;

    /// <summary>Gets or sets the human-readable identity of the matched media.</summary>
    [ObservableProperty]
    public partial string MatchIdentity { get; set; } = string.Empty;

    /// <summary>Gets or sets the provider-specific identifier for the match.</summary>
    [ObservableProperty]
    public partial string ProviderId { get; set; } = string.Empty;

    /// <summary>Gets the matched poster address, or an empty string when the provider has none.</summary>
    [ObservableProperty]
    public partial string ArtworkUrl { get; set; } = string.Empty;

    /// <summary>Gets the large poster and match details shown when the user points at the poster.</summary>
    [ObservableProperty]
    public partial MediaPreviewInfo? PreviewInfo { get; private set; }

    /// <summary>Gets the atomic companion unit that owns this reviewed row.</summary>
    [ObservableProperty]
    public partial Guid UnitId { get; set; }

    /// <summary>Gets the explicit collision policy applied to this reviewed item.</summary>
    [ObservableProperty]
    public partial ConflictResolution ConflictResolution { get; set; }

    /// <summary>Gets the reviewed hash of content that Replace may displace.</summary>
    [ObservableProperty]
    public partial string? ExistingDestinationSha256 { get; set; }

    /// <summary>Gets whether the proposed destination existed when the preview was built.</summary>
    [ObservableProperty]
    public partial bool DestinationFileExists { get; private set; }

    /// <summary>Gets the action represented by this review row.</summary>
    [ObservableProperty]
    public partial RenameAction? PlannedAction { get; private set; }

    internal bool TryBeginConflictComparison()
    {
        var key = _destinationComparisonKey;
        if (string.IsNullOrEmpty(key) ||
            string.Equals(_completedComparisonKey, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(_inProgressComparisonKey, key, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        _inProgressComparisonKey = key;
        return true;
    }

    internal string? ConflictComparisonKey => _destinationComparisonKey;

    internal bool TryCompleteConflictComparison(
        string comparisonKey,
        bool destinationExists,
        string incomingSummary,
        string existingSummary)
    {
        if (!string.Equals(
                _destinationComparisonKey,
                comparisonKey,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        _inProgressComparisonKey = null;
        _completedComparisonKey = comparisonKey;
        DestinationFileExists = destinationExists;
        IncomingFileSummary = incomingSummary;
        ExistingFileSummary = existingSummary;
        return true;
    }

    /// <summary>Gets the incoming file size and resolution summary for conflict comparison.</summary>
    [ObservableProperty]
    public partial string IncomingFileSummary { get; set; } = string.Empty;

    /// <summary>Gets the existing file size and resolution summary for conflict comparison.</summary>
    [ObservableProperty]
    public partial string ExistingFileSummary { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether this file has been successfully matched.</summary>
    [ObservableProperty]
    public partial bool IsMatched { get; set; }

    /// <summary>Gets or sets a preview, collision, or apply warning shown for this row.</summary>
    [ObservableProperty]
    public partial string PreviewWarning { get; set; } = string.Empty;

    // Eligibility checks compare the original service diagnostic, not its translation.
    /// <summary>Gets the localized preview, collision, or apply warnings that need attention.</summary>
    public string DisplayPreviewWarning => DisplayPreviewLines(notes: false);

    /// <summary>Gets localized informational notes, such as safe file naming adjustments, that do not block Apply.</summary>
    public string DisplayPreviewNote => DisplayPreviewLines(notes: true);

    /// <summary>Gets what each safe naming adjustment changed and why, for the note's tooltip.</summary>
    public string DisplayPreviewNoteDetails => SafeNamingNote.Details(PreviewWarning.Split(Environment.NewLine));

    /// <summary>Gets <see cref="DisplayPreviewWarning"/> with file names in place of full paths.</summary>
    public string CompactPreviewWarning => DisplayPreviewLines(notes: false, ShortenPath);

    private string DisplayPreviewLines(bool notes, Func<string, string>? shorten = null) =>
        string.IsNullOrEmpty(PreviewWarning)
            ? string.Empty
            : string.Join(Environment.NewLine, PreviewWarning.Split(Environment.NewLine)
                .Where(line => SafeNamingAdjustment.IsAdjustment(line) == notes)
                .Select(line => HomeViewModel.DisplayWarning(shorten?.Invoke(line) ?? line)));

    private static string ShortenPath(string warning)
    {
        var separator = warning.IndexOf(": ", StringComparison.Ordinal);
        return separator >= 0 &&
            Path.IsPathFullyQualified(warning[(separator + 2)..]) &&
            Path.GetFileName(warning[(separator + 2)..]) is { Length: > 0 } name
                ? $"{warning[..separator]}: {name}"
                : warning;
    }

    /// <summary>Gets or sets whether this row can recover its owning primary by exact ID.</summary>
    [ObservableProperty]
    public partial bool CanMatchByProviderId { get; set; }

    /// <summary>Gets retained candidates so a cancelled ambiguous selection can be reopened.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<MatchIdentity> RetainedCandidates { get; set; } = [];

    /// <summary>Gets the authoritative review state for this row.</summary>
    [ObservableProperty]
    public partial MatchReviewState ReviewState { get; set; }

    /// <summary>Gets whether this row can reopen retained candidate selection.</summary>
    public bool CanChooseMatch => ShowMatchActions && RetainedCandidates.Count > 0 && !IsMatched;

    /// <summary>Gets or sets whether an AI service is set up that can suggest matches.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSuggestMatch))]
    public partial bool IsSuggestionServiceReady { get; set; }

    /// <summary>Gets whether this row is an unmatched video that an AI service may identify.</summary>
    public bool CanSuggestMatch =>
        IsSuggestionServiceReady &&
        ShowMatchActions &&
        !IsMatched &&
        string.IsNullOrWhiteSpace(MatchIdentity) &&
        MediaType is nameof(Core.Enums.MediaType.Movie) or nameof(Core.Enums.MediaType.TvSeries)
            or nameof(Core.Enums.MediaType.Anime);

    internal bool IsAwaitingMatchChoice => CanChooseMatch && ReviewState == MatchReviewState.Ambiguous;

    // Only the exact selection instruction is redundant with the workflow guidance.
    // A second warning, even on the same ambiguous row, must remain visible.
    internal bool NeedsOnlyMatchChoice => IsAwaitingMatchChoice &&
        (string.IsNullOrWhiteSpace(PreviewWarning) || PreviewWarning == RenamePreviewService.AmbiguousSelectionWarning);

    public bool ShowMatchActions =>
        !IsCompleted &&
        !IsSkipped &&
        !IsAlreadyOrganized &&
        !CanResolveConflict;

    /// <summary>Gets whether this row is blocked by an occupied or unsafe destination.</summary>
    public bool IsConflict => ReviewState == MatchReviewState.Conflict;

    /// <summary>Gets whether this row has an explicitly reviewed replacement.</summary>
    public bool IsReplaceReviewed => ConflictResolution == ConflictResolution.Replace && IsMatched;

    /// <summary>Gets whether this row represents a completed filesystem mutation.</summary>
    public bool IsCompleted => ApplicationState == FileApplicationState.Renamed;

    /// <summary>Gets whether this row is still a selectable review preview.</summary>
    public bool IsPendingPreview => !IsCompleted;

    /// <summary>Gets whether this row is a valid, pending Apply candidate.</summary>
    public bool IsReadyPreview => IsMatched && IsPendingPreview;

    /// <summary>Gets whether this unit was explicitly skipped by the user.</summary>
    public bool IsSkipped => ReviewState == MatchReviewState.Skipped;

    /// <summary>Gets whether this row already matches its reviewed destination.</summary>
    public bool IsAlreadyOrganized =>
        ReviewState == MatchReviewState.AlreadyOrganized;

    /// <summary>Gets whether this row has an unresolved review issue.</summary>
    public bool NeedsReview =>
        !IsCompleted &&
        !IsMatched &&
        !IsSkipped &&
        !IsAlreadyOrganized;

    /// <summary>Gets whether destination recovery actions are available for this row.</summary>
    public bool CanResolveConflict => !IsCompleted && IsConflict;
    public bool CanAutoNumberConflict => CanResolveConflict && DestinationFileExists;
    public bool CanReplaceConflict => CanResolveConflict && DestinationFileExists;

    /// <summary>Gets a concise badge label for the row's review state.</summary>
    public string ReviewStatusLabel => ReviewState switch
    {
        _ when IsCompleted => AppliedOperation.From(AppliedAction, _completedOriginalPath ?? FilePath, AppliedPath).Label,
        MatchReviewState.AlreadyOrganized => UiText.Get("ReviewAlreadyOrganized"),
        MatchReviewState.Pending => UiText.Get("ReviewPending"),
        _ when IsReplaceReviewed => UiText.Get("ReviewReplaceReviewed"),
        MatchReviewState.Ready => UiText.Get("ReviewReady"),
        MatchReviewState.Ambiguous => UiText.Get("ReviewNeedsChoice"),
        MatchReviewState.Conflict => UiText.Get("ReviewConflict"),
        MatchReviewState.Skipped => UiText.Get("ReviewSkipped"),
        _ => UiText.Get("ReviewNeedsReview")
    };

    /// <summary>Gets the accessible name of the candidate recovery action.</summary>
    public string ChooseMatchAutomationName => UiText.Format("ReviewChooseMatch", OriginalFileName);

    /// <summary>Gets the accessible name of the AI suggestion action.</summary>
    public string SuggestMatchAutomationName => UiText.Format("ReviewSuggestMatch", OriginalFileName);

    /// <summary>Gets the accessible name of the provider-ID recovery action.</summary>
    public string MatchByProviderIdAutomationName =>
        UiText.Format("ReviewMatchFileById", OriginalFileName);

    /// <summary>Gets help text for the provider-ID recovery action.</summary>
    public string MatchByProviderIdHelpText => CanMatchByProviderId
        ? UiText.Get("ReviewChooseIdForUnit")
        : UiText.Get("ReviewNoProviderForUnit");

    /// <summary>
    /// Screen reader name for a Matched Names row: filename, status, and any preview warning.
    /// </summary>
    public string AutomationName
    {
        get
        {
            string name;
            if (IsCompleted)
            {
                name = UiText.Format("ReviewAppliedFile", CurrentFileName, MediaTypeDisplay, ReviewStatusLabel, DisplayDestination);
            }
            else if (IsAlreadyOrganized)
            {
                name = UiText.Format("ReviewOrganizedFile", OriginalFileName, MediaTypeDisplay);
            }
            else if (IsMatched)
            {
                name = string.IsNullOrEmpty(NewFileName) || NewFileName == OriginalFileName
                    ? UiText.Format("ReviewMatchedFile", OriginalFileName, MediaTypeDisplay, MatchConfidence)
                    : UiText.Format("ReviewMatchedDestination", OriginalFileName, NewFileName, MediaTypeDisplay, MatchConfidence);
                if (IsReplaceReviewed)
                    name = UiText.Format("ReviewReplaceAfterConfirmation", name);
            }
            else if (IsSkipped)
            {
                name = UiText.Format("ReviewSkippedFile", OriginalFileName, MediaTypeDisplay);
            }
            else
            {
                name = UiText.Format("ReviewUnmatchedFile", OriginalFileName, MediaTypeDisplay);
            }
            var warning = SingleLine(DisplayPreviewWarning);
            if (warning.Length > 0)
                name = UiText.Format("ReviewFileWarning", name, warning);
            var note = SingleLine(DisplayPreviewNote);
            return note.Length == 0 ? name : UiText.Format("ReviewFileNote", name, note);
        }
    }

    /// <summary>Gets the review state of a Source Files row, mirrored from its Matched Names row.</summary>
    [ObservableProperty]
    public partial SourceMatchStatus SourceStatus { get; set; }

    /// <summary>Gets the confidence of the Matched Names row mirrored onto this source row.</summary>
    [ObservableProperty]
    public partial double SourceMatchConfidence { get; set; }

    /// <summary>Screen reader name for a Source Files row, reflecting its actual review state.</summary>
    public string SourceAutomationName => SourceStatus switch
    {
        _ when IsCompleted =>
            UiText.Format("ReviewAppliedFile", CurrentFileName, MediaTypeDisplay, ReviewStatusLabel, CurrentPath),
        SourceMatchStatus.Matched =>
            UiText.Format("ReviewMatchedFile", OriginalFileName, MediaTypeDisplay, SourceMatchConfidence),
        SourceMatchStatus.AlreadyOrganized =>
            UiText.Format("ReviewOrganizedFile", OriginalFileName, MediaTypeDisplay),
        SourceMatchStatus.NoMatch => UiText.Format("ReviewUnmatchedFile", OriginalFileName, MediaTypeDisplay),
        _ => UiText.Format("ReviewPendingFile", OriginalFileName, MediaTypeDisplay)
    };

    /// <summary>Gets the friendly media type used by native UI automation.</summary>
    public string MediaTypeDisplay => MediaType switch
    {
        nameof(Core.Enums.MediaType.Movie) => UiText.Get("ReviewMovie"),
        nameof(Core.Enums.MediaType.TvSeries) => UiText.Get("ReviewTvSeriesLabel"),
        nameof(Core.Enums.MediaType.Anime) => UiText.Get("ReviewAnime"),
        nameof(Core.Enums.MediaType.Music) => UiText.Get("ReviewMusic"),
        nameof(Core.Enums.MediaType.Subtitle) => UiText.Get("ReviewSubtitle"),
        nameof(Core.Enums.MediaType.Unknown) => UiText.Get("ReviewUnknown"),
        "Video" => UiText.Get("ReviewVideo"),
        var value when !string.IsNullOrWhiteSpace(value) => value,
        _ => UiText.Get("ReviewMediaFile")
    };

    /// <summary>Screen reader name for the Source Files selection checkbox.</summary>
    public string SourceSelectionAutomationName =>
        UiText.Format("ReviewSelectSource", IsCompleted ? CurrentFileName : OriginalFileName);

    /// <summary>Screen reader name for the Matched Names selection checkbox.</summary>
    public string MatchSelectionAutomationName =>
        !IsReadyPreview
            ? UiText.Format("ReviewUnavailableForApply", OriginalFileName, ReviewStatusLabel)
            : string.IsNullOrWhiteSpace(PreviewDestinationFileName)
            ? UiText.Format("ReviewSelectMatch", OriginalFileName)
            : UiText.Format("ReviewSelectMatchTo", OriginalFileName, PreviewDestinationFileName);

    /// <summary>Gets the current authoritative path represented by this row.</summary>
    public string CurrentPath =>
        IsCompleted && !string.IsNullOrWhiteSpace(AppliedPath)
            ? AppliedPath
            : FilePath;

    public string ReviewSourcePath => IsCompleted && AppliedAction == RenameAction.Move
        ? CurrentPath
        : FilePath;

    /// <summary>
    /// Gets the first observed path for history only. It is not a row or removal key.
    /// </summary>
    public string StableSourcePath => string.IsNullOrWhiteSpace(_stableSourcePath)
        ? FilePath
        : _stableSourcePath;

    /// <summary>Associates a review row with an existing source row after a path-based import.</summary>
    internal void AdoptRowIdentity(FileItemViewModel source)
    {
        ArgumentNullException.ThrowIfNull(source);
        RowId = source.RowId;
    }

    /// <summary>Gets the current filename represented by a source row.</summary>
    public string CurrentFileName => Path.GetFileName(CurrentPath);

    /// <summary>Gets the current folder represented by a source row.</summary>
    public string CurrentFolder => Path.GetDirectoryName(CurrentPath) ?? string.Empty;

    /// <summary>Gets the authoritative destination shown after apply.</summary>
    public string DisplayDestination =>
        IsCompleted && !string.IsNullOrWhiteSpace(AppliedPath)
            ? AppliedPath
            : PreviewDestination;

    /// <summary>Gets the authoritative destination filename shown by the preview row.</summary>
    public string DisplayDestinationFileName => Path.GetFileName(DisplayDestination);

    /// <summary>Gets the authoritative destination folder shown by the preview row.</summary>
    public string DisplayDestinationFolder =>
        Path.GetDirectoryName(DisplayDestination) ?? string.Empty;

    /// <summary>Gets or sets the row's filesystem application state.</summary>
    [ObservableProperty]
    public partial FileApplicationState ApplicationState { get; set; }

    /// <summary>Gets the path created by the successful apply operation.</summary>
    [ObservableProperty]
    public partial string AppliedPath { get; set; } = string.Empty;

    /// <summary>Gets the operation that completed successfully for this row.</summary>
    [ObservableProperty]
    public partial RenameAction? AppliedAction { get; set; }

    /// <summary>Marks this row completed with the authoritative current path.</summary>
    public void MarkCompleted(string currentPath, RenameAction action, bool moveSource)
    {
        if (string.IsNullOrWhiteSpace(currentPath))
            return;

        if (_completedOriginalPath is null)
            _completedOriginalPath = FilePath;
        AppliedPath = currentPath;
        AppliedAction = action;
        ApplicationState = FileApplicationState.Renamed;
        IsSelected = false;
        PreviewWarning = string.Empty;
        if (moveSource)
            FilePath = currentPath;
    }

    public void MarkAlreadyOrganized(string message)
    {
        IsSelected = false;
        IsMatched = false;
        ReviewState = MatchReviewState.AlreadyOrganized;
        PreviewWarning = string.Equals(
            message,
            FileOrganizationNoOp.Message,
            StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : message;
    }

    /// <summary>Returns a completed row to its preview state, restoring a moved source path.</summary>
    public void ClearCompletedState(bool restoreOriginalPath)
    {
        if (!IsCompleted)
        {
            AppliedPath = string.Empty;
            AppliedAction = null;
            _completedOriginalPath = null;
            return;
        }

        if (restoreOriginalPath &&
            AppliedAction == RenameAction.Move &&
            !string.IsNullOrWhiteSpace(_completedOriginalPath))
        {
            FilePath = _completedOriginalPath;
        }

        ApplicationState = FileApplicationState.Preview;
        AppliedPath = string.Empty;
        AppliedAction = null;
        _completedOriginalPath = null;
    }

    /// <summary>Invalidates a reverted proposal so it must be reviewed by Match again.</summary>
    public void ResetReviewAfterUndo()
    {
        IsSelected = false;
        IsMatched = false;
        ReviewState = MatchReviewState.Pending;
    }

    /// <summary>Mirrors the state of this file's Matched Names row onto the source row.</summary>
    public void ApplySourceMatch(FileItemViewModel? matchedRow)
    {
        SourceStatus = matchedRow is null
            ? SourceMatchStatus.Pending
            : matchedRow.IsAlreadyOrganized
                ? SourceMatchStatus.AlreadyOrganized
                : matchedRow.IsMatched
                    ? SourceMatchStatus.Matched
                    : SourceMatchStatus.NoMatch;
        SourceMatchConfidence = matchedRow?.IsMatched == true ? matchedRow.MatchConfidence : 0;
    }

    private static string SingleLine(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : string.Join(' ', value.Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>Gets the identity, provider, and identifier shown for explicit review.</summary>
    public string MatchIdentityDisplay
    {
        get
        {
            if (string.IsNullOrWhiteSpace(MatchIdentity))
                return UiText.Get("ReviewNoIdentity");

            var provider = string.IsNullOrWhiteSpace(ProviderId)
                ? DisplayProviderSource
                : $"{DisplayProviderSource} #{ProviderId}";

            return string.IsNullOrWhiteSpace(provider)
                ? MatchIdentity
                : $"{MatchIdentity} · {provider}";
        }
    }

    /// <summary>Gets the provider name formatted for UI display without changing provider IDs.</summary>
    public string DisplayProviderSource => NormalizeProviderDisplayName(ProviderSource);

    public static string NormalizeProviderDisplayName(string? provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
            return string.Empty;
        return provider.Equals("tvmaze", StringComparison.OrdinalIgnoreCase)
            ? "TVmaze"
            : provider;
    }

    internal static string FormatFileSize(long length)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = length;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{length} {units[unit]}"
            : $"{value:0.##} {units[unit]}";
    }

    partial void OnNewFileNameChanged(string value)
    {
        OnPropertyChanged(nameof(PreviewDestination));
        OnPropertyChanged(nameof(PreviewDestinationFileName));
        OnPropertyChanged(nameof(PreviewDestinationFolder));
        OnPropertyChanged(nameof(DisplayDestination));
        OnPropertyChanged(nameof(DisplayDestinationFileName));
        OnPropertyChanged(nameof(DisplayDestinationFolder));
        OnPropertyChanged(nameof(DestinationAutomationName));
        OnPropertyChanged(nameof(AutomationName));
        OnPropertyChanged(nameof(MatchSelectionAutomationName));
    }

    partial void OnNewFolderChanged(string value)
    {
        OnPropertyChanged(nameof(PreviewDestination));
        OnPropertyChanged(nameof(PreviewDestinationFileName));
        OnPropertyChanged(nameof(PreviewDestinationFolder));
        OnPropertyChanged(nameof(DisplayDestination));
        OnPropertyChanged(nameof(DisplayDestinationFileName));
        OnPropertyChanged(nameof(DisplayDestinationFolder));
        OnPropertyChanged(nameof(DestinationAutomationName));
        OnPropertyChanged(nameof(AutomationName));
        OnPropertyChanged(nameof(MatchSelectionAutomationName));
    }

    partial void OnFilePathChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(_stableSourcePath) &&
            !string.IsNullOrWhiteSpace(value))
        {
            _stableSourcePath = value;
        }
        OnPropertyChanged(nameof(PreviewDestination));
        OnPropertyChanged(nameof(PreviewDestinationFileName));
        OnPropertyChanged(nameof(PreviewDestinationFolder));
        OnPropertyChanged(nameof(DisplayDestination));
        OnPropertyChanged(nameof(DisplayDestinationFileName));
        OnPropertyChanged(nameof(DisplayDestinationFolder));
        OnPropertyChanged(nameof(DestinationAutomationName));
        OnPropertyChanged(nameof(AutomationName));
        OnPropertyChanged(nameof(MatchSelectionAutomationName));
        OnPropertyChanged(nameof(CurrentPath));
        OnPropertyChanged(nameof(CurrentFileName));
        OnPropertyChanged(nameof(CurrentFolder));
        OnPropertyChanged(nameof(SourceAutomationName));
    }

    partial void OnMatchIdentityChanged(string value)
    {
        OnPropertyChanged(nameof(MatchIdentityDisplay));
        OnPropertyChanged(nameof(CanSuggestMatch));
    }

    partial void OnProviderSourceChanged(string value)
    {
        OnPropertyChanged(nameof(DisplayProviderSource));
        OnPropertyChanged(nameof(MatchIdentityDisplay));
    }

    partial void OnProviderIdChanged(string value) =>
        OnPropertyChanged(nameof(MatchIdentityDisplay));

    partial void OnOriginalFileNameChanged(string value)
    {
        OnPropertyChanged(nameof(ChooseMatchAutomationName));
        OnPropertyChanged(nameof(SuggestMatchAutomationName));
        OnPropertyChanged(nameof(MatchByProviderIdAutomationName));
        OnPropertyChanged(nameof(AutomationName));
        OnPropertyChanged(nameof(SourceAutomationName));
        OnPropertyChanged(nameof(SourceSelectionAutomationName));
        OnPropertyChanged(nameof(MatchSelectionAutomationName));
    }

    partial void OnMediaTypeChanged(string value)
    {
        OnPropertyChanged(nameof(MediaTypeDisplay));
        OnPropertyChanged(nameof(CanSuggestMatch));
        OnPropertyChanged(nameof(AutomationName));
        OnPropertyChanged(nameof(SourceAutomationName));
    }

    partial void OnMatchConfidenceChanged(double value) =>
        OnPropertyChanged(nameof(AutomationName));

    partial void OnPreviewWarningChanged(string value)
    {
        OnPropertyChanged(nameof(DisplayPreviewWarning));
        OnPropertyChanged(nameof(DisplayPreviewNote));
        OnPropertyChanged(nameof(DisplayPreviewNoteDetails));
        OnPropertyChanged(nameof(AutomationName));
    }

    partial void OnIsMatchedChanged(bool value)
    {
        OnPropertyChanged(nameof(MatchSelectionAutomationName));
        OnPropertyChanged(nameof(CanChooseMatch));
        OnPropertyChanged(nameof(CanSuggestMatch));
        OnPropertyChanged(nameof(NeedsReview));
        OnPropertyChanged(nameof(AutomationName));
        OnPropertyChanged(nameof(IsReadyPreview));
        OnPropertyChanged(nameof(IsReplaceReviewed));
    }

    partial void OnConflictResolutionChanged(ConflictResolution value) =>
        OnPropertyChanged(nameof(IsReplaceReviewed));

    partial void OnSourceStatusChanged(SourceMatchStatus value) =>
        OnPropertyChanged(nameof(SourceAutomationName));

    partial void OnSourceMatchConfidenceChanged(double value) =>
        OnPropertyChanged(nameof(SourceAutomationName));

    partial void OnCanMatchByProviderIdChanged(bool value) =>
        OnPropertyChanged(nameof(MatchByProviderIdHelpText));

    partial void OnRetainedCandidatesChanged(IReadOnlyList<MatchIdentity> value) =>
        OnPropertyChanged(nameof(CanChooseMatch));

    partial void OnApplicationStateChanged(FileApplicationState value)
    {
        OnPropertyChanged(nameof(IsCompleted));
        OnPropertyChanged(nameof(ShowMatchActions));
        OnPropertyChanged(nameof(MatchSelectionAutomationName));
        OnPropertyChanged(nameof(SourceSelectionAutomationName));
        OnPropertyChanged(nameof(IsPendingPreview));
        OnPropertyChanged(nameof(IsReadyPreview));
        OnPropertyChanged(nameof(NeedsReview));
        OnPropertyChanged(nameof(CanChooseMatch));
        OnPropertyChanged(nameof(CanSuggestMatch));
        OnPropertyChanged(nameof(CanResolveConflict));
        OnPropertyChanged(nameof(ReviewStatusLabel));
        OnPropertyChanged(nameof(CurrentPath));
        OnPropertyChanged(nameof(CurrentFileName));
        OnPropertyChanged(nameof(CurrentFolder));
        OnPropertyChanged(nameof(DisplayDestination));
        OnPropertyChanged(nameof(DisplayDestinationFileName));
        OnPropertyChanged(nameof(DisplayDestinationFolder));
        OnPropertyChanged(nameof(DestinationAutomationName));
        OnPropertyChanged(nameof(AutomationName));
        OnPropertyChanged(nameof(SourceAutomationName));
    }

    partial void OnAppliedPathChanged(string value)
    {
        OnPropertyChanged(nameof(CurrentPath));
        OnPropertyChanged(nameof(CurrentFileName));
        OnPropertyChanged(nameof(CurrentFolder));
        OnPropertyChanged(nameof(DisplayDestination));
        OnPropertyChanged(nameof(DisplayDestinationFileName));
        OnPropertyChanged(nameof(DisplayDestinationFolder));
        OnPropertyChanged(nameof(DestinationAutomationName));
        OnPropertyChanged(nameof(AutomationName));
        OnPropertyChanged(nameof(SourceAutomationName));
    }

    partial void OnReviewStateChanged(MatchReviewState value)
    {
        OnPropertyChanged(nameof(AutomationName));
        OnPropertyChanged(nameof(MatchSelectionAutomationName));
        OnPropertyChanged(nameof(IsConflict));
        OnPropertyChanged(nameof(IsSkipped));
        OnPropertyChanged(nameof(IsAlreadyOrganized));
        OnPropertyChanged(nameof(NeedsReview));
        OnPropertyChanged(nameof(CanResolveConflict));
        OnPropertyChanged(nameof(ShowMatchActions));
        OnPropertyChanged(nameof(CanChooseMatch));
        OnPropertyChanged(nameof(CanSuggestMatch));
        OnPropertyChanged(nameof(ReviewStatusLabel));
    }

    private static MatchReviewState GetReviewState(
        FileOrganizationResult preview,
        string warning,
        bool alreadyOrganized = false)
    {
        if (alreadyOrganized)
            return MatchReviewState.AlreadyOrganized;
        if (warning.Contains("skipped by user", StringComparison.OrdinalIgnoreCase))
            return MatchReviewState.Skipped;
        if (preview.Success && preview.Identity is not null)
            return MatchReviewState.Ready;
        if (preview.Identity is not null &&
            (warning.Contains("destination", StringComparison.OrdinalIgnoreCase) ||
            warning.Contains("conflict", StringComparison.OrdinalIgnoreCase) ||
            warning.Contains("already exists", StringComparison.OrdinalIgnoreCase) ||
            warning.Contains("duplicated", StringComparison.OrdinalIgnoreCase) ||
            warning.Contains("outside", StringComparison.OrdinalIgnoreCase) ||
            warning.Contains("unsafe", StringComparison.OrdinalIgnoreCase)))
            return MatchReviewState.Conflict;
        if (preview.Candidates is { Count: > 1 })
            return MatchReviewState.Ambiguous;
        return MatchReviewState.Error;
    }
}

/// <summary>Review state of a Source Files row relative to the Matched Names list.</summary>
public enum SourceMatchStatus
{
    Pending,
    Matched,
    NoMatch,
    AlreadyOrganized
}

/// <summary>Review state used consistently by counts, badges, actions, and workflow severity.</summary>
public enum MatchReviewState
{
    Ready,
    Ambiguous,
    Conflict,
    Error,
    Skipped,
    Pending,
    AlreadyOrganized
}

/// <summary>Filesystem state of a rename preview row.</summary>
public enum FileApplicationState
{
    Preview,
    Renamed
}
