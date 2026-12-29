using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Services;

namespace MediaMatch.App.ViewModels;

/// <summary>
/// ViewModel for the Expression Editor dialog — provides live validation,
/// preview, token reference, category-specific example templates, and
/// category-specific sample bindings.
/// </summary>
public partial class ExpressionEditorViewModel : ViewModelBase
{
    /// <summary>Category name for TV episode formatting.</summary>
    public const string CategoryTv = "TV Episodes";

    /// <summary>Category name for movie formatting.</summary>
    public const string CategoryMovies = "Movies";

    /// <summary>Category name for anime formatting.</summary>
    public const string CategoryAnime = "Anime";

    /// <summary>Token filter value showing all tokens.</summary>
    public const string TokenFilterAll = "All";

    /// <summary>Preview target value for bundled synthetic samples.</summary>
    public const string PreviewTargetSynthetic = "Synthetic samples";

    /// <summary>Preview target value for the loaded media file.</summary>
    public const string PreviewTargetLoadedFile = "Loaded file";

    private const int PreviewDebounceMilliseconds = 275;
    private readonly IExpressionEngine _expressionEngine;
    private readonly IRenamePreviewService? _renamePreviewService;
    private readonly Dictionary<string, IMediaBindings> _categoryBindings;
    private readonly Dictionary<string, IReadOnlyList<string>> _categoryExamples;
    private readonly Dictionary<string, string> _categoryTokenGroup;
    private readonly object _previewCancellationLock = new();
    private IMediaBindings _activeBindings;
    private CancellationTokenSource? _previewCancellation;
    private int _previewVersion;
    private Task _activePreviewTask = Task.CompletedTask;
    private LoadedPreviewIdentity? _validLoadedPreview;

    /// <summary>Gets or sets the expression text being edited.</summary>
    [ObservableProperty]
    public partial string Expression { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the current expression is valid.</summary>
    [ObservableProperty]
    public partial bool IsValid { get; set; }

    /// <summary>Gets or sets the validation message for the current expression.</summary>
    [ObservableProperty]
    public partial string ValidationMessage { get; set; } = string.Empty;

    /// <summary>Gets or sets the live preview output of the current expression.</summary>
    [ObservableProperty]
    public partial string Preview { get; set; } = string.Empty;

    /// <summary>Gets or sets the currently selected example expression template.</summary>
    [ObservableProperty]
    public partial ExpressionExample? SelectedExample { get; set; }

    /// <summary>Gets or sets the cursor position in the expression text box.</summary>
    [ObservableProperty]
    public partial int CursorPosition { get; set; }

    /// <summary>Gets or sets the selected text length in the expression text box.</summary>
    [ObservableProperty]
    public partial int SelectionLength { get; set; }

    /// <summary>Gets or sets the active formatting category (TV, Movies, or Anime).</summary>
    [ObservableProperty]
    public partial string SelectedCategory { get; set; } = CategoryTv;

    /// <summary>Gets or sets the current token filter (e.g., All, Common, Series, ...).</summary>
    [ObservableProperty]
    public partial string SelectedTokenFilter { get; set; } = TokenFilterAll;

    /// <summary>Gets or sets the text used to search token names and descriptions.</summary>
    [ObservableProperty]
    public partial string TokenSearchText { get; set; } = string.Empty;

    /// <summary>Gets or sets the source used for the live preview.</summary>
    [ObservableProperty]
    public partial string SelectedPreviewTarget { get; set; } = PreviewTargetSynthetic;

    /// <summary>Gets a status message for loaded-file preview operations.</summary>
    [ObservableProperty]
    public partial string PreviewTargetStatus { get; set; } =
        UiText.Get("ConfigShowingSample");

    /// <summary>Gets or sets a value indicating whether a loaded-file preview is running.</summary>
    [ObservableProperty]
    public partial bool IsPreviewLoading { get; set; }

    /// <summary>Gets the available formatting categories.</summary>
    public ObservableCollection<string> Categories { get; } =
        new([CategoryTv, CategoryMovies, CategoryAnime]);

    /// <summary>Gets the available token category filters.</summary>
    public ObservableCollection<string> TokenFilters { get; } =
        new([TokenFilterAll, "Common", "Series", "Movie", "Technical"]);

    /// <summary>Gets the complete list of tokens available across all categories.</summary>
    public ObservableCollection<TokenInfo> AvailableTokens { get; } = new(BuildTokenList());

    /// <summary>Gets the list of tokens shown for the current filter / category.</summary>
    public ObservableCollection<TokenInfo> FilteredTokens { get; } = new();

    /// <summary>Gets whether the current category/search combination has no tokens.</summary>
    public bool HasNoFilteredTokens => FilteredTokens.Count == 0;

    /// <summary>Gets the example templates for the current category, with pre-computed previews.</summary>
    public ObservableCollection<ExpressionExample> ExampleExpressions { get; } = new();

    /// <summary>Gets whether this editor is being used as an embedded Apply/Cancel flow.</summary>
    public bool IsEmbedded { get; }

    /// <summary>Gets the exact file path supplied by the invoking Rename row.</summary>
    public string? InvokingFilePath { get; }

    /// <summary>Gets whether a loaded file can be selected as the preview target.</summary>
    public bool HasInvokingFile =>
        !string.IsNullOrWhiteSpace(InvokingFilePath) &&
        _renamePreviewService is not null;

    /// <summary>Gets the display name for the loaded preview target.</summary>
    public string InvokingFileDisplayName =>
        string.IsNullOrWhiteSpace(InvokingFilePath)
            ? UiText.Get("ConfigNoFile")
            : Path.GetFileName(InvokingFilePath);

    /// <summary>Gets the settings field that a standalone save will update.</summary>
    public string SaveTarget => SelectedCategory switch
    {
        CategoryMovies => UiText.Get("ConfigMoviePattern"),
        CategoryAnime => UiText.Get("ConfigAnimePattern"),
        _ => UiText.Get("ConfigSeriesPattern"),
    };

    /// <summary>Gets an explicit description of the standalone save destination.</summary>
    public string SaveDestinationHint =>
        UiText.Format("ConfigSaveDestination", SaveTarget);

    /// <summary>
    /// Initializes a new instance of the <see cref="ExpressionEditorViewModel"/> class.
    /// </summary>
    /// <param name="expressionEngine">The expression evaluation engine.</param>
    public ExpressionEditorViewModel(
        IExpressionEngine expressionEngine,
        bool isEmbedded = false,
        IRenamePreviewService? renamePreviewService = null,
        string? invokingFilePath = null)
    {
        ArgumentNullException.ThrowIfNull(expressionEngine);
        _expressionEngine = expressionEngine;
        _renamePreviewService = renamePreviewService;
        IsEmbedded = isEmbedded;
        InvokingFilePath = invokingFilePath;

        var bindings = RenamePreviewBindings.Create();
        _categoryBindings = new(StringComparer.Ordinal)
        {
            [CategoryTv] = bindings.Series,
            [CategoryMovies] = bindings.Movie,
            [CategoryAnime] = bindings.Anime,
        };

        _categoryExamples = new(StringComparer.Ordinal)
        {
            [CategoryTv] =
            (string[])[
                "{n} - {s00e00} - {t}",
                "{n} - {sxe} - {t}",
                "{n} [{airdate}] {t}",
                "{n}/Season {s00}/{n} - {s00e00} - {t}{extension}",
                "{n}/Season {s00}/{jellyfin}{extension}",
                "{n}/Season {s00}/{plex}{extension}",
                "{n}/{n} - {s00e00} - {t}{extension}",
            ],
            [CategoryMovies] =
            (string[])[
                "{n} ({y})",
                "{n} ({y})/{n} ({y}){extension}",
                "{n} ({y}) [{resolution} {acf}]",
                "{genre}/{n} ({y}){extension}",
                "{n} [{y}] {resolution} {hdr}",
            ],
            [CategoryAnime] =
            (string[])[
                "{n} - {absolute} - {t}",
                "{n}/{n} - {absolute}{extension}",
                "{n} - {absolute} [{resolution}]",
                "{n} - {s00e00} - {t}",
            ],
        };

        _categoryTokenGroup = new(StringComparer.Ordinal)
        {
            [CategoryTv] = "Series",
            [CategoryMovies] = "Movie",
            [CategoryAnime] = "Series",
        };

        _activeBindings = _categoryBindings[CategoryTv];
        RebuildExamples();
        RebuildFilteredTokens();
        if (HasInvokingFile)
            SelectedPreviewTarget = PreviewTargetLoadedFile;
    }

    partial void OnExpressionChanged(string value)
    {
        ValidateAndPreview(value);
    }

    partial void OnSelectedExampleChanged(ExpressionExample? value)
    {
        if (value is not null)
            Expression = value.Expression;
    }

    partial void OnSelectedCategoryChanged(string value)
    {
        if (!_categoryBindings.TryGetValue(value, out var bindings))
            return;

        _activeBindings = bindings;
        RebuildExamples();
        RebuildFilteredTokens();
        ValidateAndPreview(Expression);
        OnPropertyChanged(nameof(SaveTarget));
        OnPropertyChanged(nameof(SaveDestinationHint));
    }

    partial void OnSelectedTokenFilterChanged(string value)
    {
        RebuildFilteredTokens();
    }

    partial void OnTokenSearchTextChanged(string value)
    {
        RebuildFilteredTokens();
    }

    partial void OnSelectedPreviewTargetChanged(string value)
    {
        if (value == PreviewTargetLoadedFile && HasInvokingFile)
            PreviewTargetStatus = UiText.Format("ConfigLoadedSelected", InvokingFileDisplayName);
        ValidateAndPreview(Expression);
    }

    [RelayCommand]
    private void InsertToken(string token)
    {
        var pos = Math.Clamp(CursorPosition, 0, Expression.Length);
        var selectionLength = Math.Clamp(
            SelectionLength,
            0,
            Expression.Length - pos);
        var before = Expression[..pos];
        var after = Expression[(pos + selectionLength)..];

        if (IsExtensionToken(token))
        {
            before = RemoveExtensionTokens(before);
            after = RemoveExtensionTokens(after);
        }

        Expression = string.Concat(before, token, after);
        CursorPosition = before.Length + token.Length;
        SelectionLength = 0;
    }

    /// <summary>Gets the expression for clipboard use when the current value is valid.</summary>
    public bool TryGetCopyText(out string expression)
    {
        expression = IsValid ? Expression : string.Empty;
        return IsValid;
    }

    /// <summary>
    /// Resolves an embedded editor result, returning text only for a valid Apply action.
    /// </summary>
    public bool TryGetAppliedExpression(bool applyRequested, out string expression)
    {
        expression = applyRequested && IsEmbedded && TryValidateForCommit()
            ? Expression
            : string.Empty;
        return !string.IsNullOrEmpty(expression);
    }

    /// <summary>
    /// Revalidates the selected preview target immediately before an action commits it.
    /// </summary>
    public bool TryValidateForCommit()
    {
        if (!IsValid)
            return false;

        if (SelectedPreviewTarget != PreviewTargetLoadedFile)
            return true;

        if (!TryCreateLoadedPreviewIdentity(out var current) ||
            _validLoadedPreview != current)
        {
            MarkLoadedPreviewUnavailable(
                UiText.Get("ConfigFileGone"));
            return false;
        }

        return true;
    }

    /// <summary>Refreshes the active preview and waits for any loaded-file probe to finish.</summary>
    public Task RefreshPreviewAsync() => SelectedPreviewTarget == PreviewTargetLoadedFile
        ? _activePreviewTask
        : Task.CompletedTask;

    /// <summary>Cancels an in-flight loaded-file preview when the dialog is dismissed.</summary>
    public void CancelPendingPreview()
    {
        lock (_previewCancellationLock)
        {
            Interlocked.Increment(ref _previewVersion);
            var cancellation = _previewCancellation;
            _previewCancellation = null;
            cancellation?.Cancel();
        }
        IsPreviewLoading = false;
    }

    /// <summary>Updates exactly the settings pattern selected by the active category.</summary>
    public void SaveToSettings(RenameSettings renameSettings)
    {
        ArgumentNullException.ThrowIfNull(renameSettings);
        if (!TryValidateForCommit())
            throw new InvalidOperationException(
                UiText.Get("ConfigSaveInvalid"));

        switch (SelectedCategory)
        {
            case CategoryMovies:
                renameSettings.MoviePattern = Expression;
                break;
            case CategoryAnime:
                renameSettings.AnimePattern = Expression;
                break;
            default:
                renameSettings.SeriesPattern = Expression;
                break;
        }
    }

    private void RebuildExamples()
    {
        ExampleExpressions.Clear();
        if (!_categoryExamples.TryGetValue(SelectedCategory, out var exprs))
            return;

        var index = 1;
        foreach (var expr in exprs)
        {
            var preview = SafeEvaluate(expr, _activeBindings);
            ExampleExpressions.Add(new ExpressionExample(
                $"Example-{index++:D2}",
                expr,
                preview));
        }
    }

    private void RebuildFilteredTokens()
    {
        FilteredTokens.Clear();

        // When a specific filter is chosen, honor it. "All" shows Common + Technical
        // plus the token group most relevant to the active category.
        IEnumerable<TokenInfo> source = SelectedTokenFilter switch
        {
            TokenFilterAll => AvailableTokens.Where(t =>
                t.Category == "Common" ||
                t.Category == "Technical" ||
                t.Category == _categoryTokenGroup.GetValueOrDefault(SelectedCategory, "Series")),
            _ => AvailableTokens.Where(t => t.Category == SelectedTokenFilter),
        };

        var search = TokenSearchText.Trim();
        if (!string.IsNullOrEmpty(search))
        {
            source = source.Where(token =>
                token.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                token.Description.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                token.Category.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                token.CategoryDisplayName.Contains(search, StringComparison.CurrentCultureIgnoreCase));
        }

        foreach (var t in source)
            FilteredTokens.Add(t);
        OnPropertyChanged(nameof(HasNoFilteredTokens));
    }

    private string SafeEvaluate(string expression, IMediaBindings bindings)
    {
        try
        {
            if (!_expressionEngine.Validate(expression, bindings, out _))
                return string.Empty;
            return _expressionEngine.Evaluate(expression, bindings);
        }
        catch
        {
            return string.Empty;
        }
    }

    private void ValidateAndPreview(string expression)
    {
        _validLoadedPreview = null;
        Preview = string.Empty;
        IsValid = false;
        CancelPendingPreview();

        if (string.IsNullOrWhiteSpace(expression))
        {
            ValidationMessage = UiText.Get("ConfigEnterExpression");
            PreviewTargetStatus = SelectedPreviewTarget == PreviewTargetLoadedFile
                ? UiText.Get("ConfigEnterForPreview")
                : UiText.Get("ConfigShowingSample");
            IsPreviewLoading = false;
            return;
        }

        var valid = _expressionEngine.Validate(expression, _activeBindings, out var error);
        if (!valid)
        {
            ValidationMessage = LocalizeDiagnostic(ExpressionValidationFormatter.Format(error));
            PreviewTargetStatus = SelectedPreviewTarget == PreviewTargetLoadedFile
                ? UiText.Get("ConfigCorrectFile")
                : UiText.Get("ConfigCorrectSample");
            IsPreviewLoading = false;
            return;
        }

        if (SelectedPreviewTarget == PreviewTargetLoadedFile)
        {
            if (!HasInvokingFile)
            {
                MarkLoadedPreviewUnavailable(UiText.Get("ConfigNoFilePreview"));
                return;
            }

            IsPreviewLoading = true;
            ValidationMessage = UiText.Get("ConfigPreviewingLoadedFile");
            PreviewTargetStatus = UiText.Format("ConfigPreviewing", InvokingFileDisplayName);
            QueueLoadedFilePreview();
            return;
        }

        try
        {
            Preview = _expressionEngine.Evaluate(expression, _activeBindings);
            IsValid = true;
            ValidationMessage = UiText.Get("ConfigValidExpression");
            PreviewTargetStatus = UiText.Get("ConfigShowingSample");
        }
        catch
        {
            ValidationMessage = UiText.Get("ConfigSampleFailed");
            PreviewTargetStatus = UiText.Get("ConfigTryAnother");
        }
        IsPreviewLoading = false;
    }

    private void QueueLoadedFilePreview() =>
        _activePreviewTask = RefreshLoadedFilePreviewAsync();

    private async Task RefreshLoadedFilePreviewAsync()
    {
        if (!TryCreateLoadedPreviewIdentity(out var expectedIdentity) ||
            _renamePreviewService is null)
        {
            MarkLoadedPreviewUnavailable(
                UiText.Get("ConfigFileUnavailable"));
            return;
        }

        CancellationTokenSource cts;
        int version;
        lock (_previewCancellationLock)
        {
            var previous = _previewCancellation;
            cts = new CancellationTokenSource();
            _previewCancellation = cts;
            version = Interlocked.Increment(ref _previewVersion);
            IsPreviewLoading = true;
            previous?.Cancel();
        }

        try
        {
            await Task.Delay(PreviewDebounceMilliseconds, cts.Token);
            if (!TryCreateLoadedPreviewIdentity(out var beforeProbe) ||
                beforeProbe != expectedIdentity)
            {
                TryPublishLoadedPreview(version, cts, () =>
                    MarkLoadedPreviewUnavailable(
                        UiText.Get("ConfigFileChangedBefore")));
                return;
            }

            if (!IsLoadedPreviewCurrent(version, cts))
            {
                return;
            }

            var results = await _renamePreviewService
                .PreviewAsync(
                    (string[])[expectedIdentity.FilePath],
                    expectedIdentity.Expression,
                    cts.Token);

            if (!TryCreateLoadedPreviewIdentity(out var afterProbe) ||
                afterProbe != expectedIdentity)
            {
                TryPublishLoadedPreview(version, cts, () =>
                    MarkLoadedPreviewUnavailable(
                        UiText.Get("ConfigFileChangedDuring")));
                return;
            }

            var result = results.FirstOrDefault();
            if (result is not { Success: true, NewPath: { Length: > 0 } newPath })
            {
                TryPublishLoadedPreview(version, cts, () =>
                    MarkLoadedPreviewUnavailable(
                        result?.Warnings.FirstOrDefault() is string warning
                            ? LocalizeDiagnostic(warning)
                            : UiText.Get("ConfigFileNotPreviewed")));
                return;
            }

            var root = Path.GetDirectoryName(
                Path.GetFullPath(expectedIdentity.FilePath));
            TryPublishLoadedPreview(version, cts, () =>
            {
                Preview = root is null
                    ? Path.GetFileName(newPath)
                    : Path.GetRelativePath(root, newPath);
                PreviewTargetStatus = result.Warnings.Count > 0
                    ? string.Join(Environment.NewLine, result.Warnings.Select(LocalizeDiagnostic))
                    : UiText.Format("ConfigProductionPreview", Path.GetFileName(expectedIdentity.FilePath));
                _validLoadedPreview = afterProbe;
                IsValid = true;
                ValidationMessage = UiText.Get("ConfigValidFileExpression");
            });
        }
        catch (OperationCanceledException)
        {
            TryPublishLoadedPreview(version, cts, () =>
                MarkLoadedPreviewUnavailable(
                    UiText.Get("ConfigFileTimeout")));
        }
        catch (Exception)
        {
            TryPublishLoadedPreview(version, cts, () =>
                MarkLoadedPreviewUnavailable(
                    UiText.Get("ConfigFileFailed")));
        }
        finally
        {
            lock (_previewCancellationLock)
            {
                if (version == _previewVersion)
                    IsPreviewLoading = false;
                if (ReferenceEquals(_previewCancellation, cts))
                    _previewCancellation = null;
                cts.Dispose();
            }
        }
    }

    private bool IsLoadedPreviewCurrent(
        int version,
        CancellationTokenSource cancellation)
    {
        lock (_previewCancellationLock)
        {
            return version == _previewVersion && !cancellation.IsCancellationRequested;
        }
    }

    private bool TryPublishLoadedPreview(
        int version,
        CancellationTokenSource cancellation,
        Action publish)
    {
        lock (_previewCancellationLock)
        {
            if (version != _previewVersion || cancellation.IsCancellationRequested)
                return false;

            publish();
            return true;
        }
    }

    private bool TryCreateLoadedPreviewIdentity(
        out LoadedPreviewIdentity identity)
    {
        identity = default;
        var path = InvokingFilePath;
        if (SelectedPreviewTarget != PreviewTargetLoadedFile ||
            !HasInvokingFile ||
            string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            var fullPath = Path.GetFullPath(path);
            if (!TryGetFileFingerprint(fullPath, out var fingerprint))
                return false;

            identity = new LoadedPreviewIdentity(
                Expression,
                SelectedCategory,
                fullPath,
                fingerprint);
            return true;
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool TryGetFileFingerprint(
        string path,
        out FileFingerprint fingerprint)
    {
        fingerprint = default;
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
                return false;

            fingerprint = new FileFingerprint(
                file.CreationTimeUtc,
                file.LastWriteTimeUtc,
                file.Length);
            return true;
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private void MarkLoadedPreviewUnavailable(string message)
    {
        _validLoadedPreview = null;
        Preview = string.Empty;
        IsValid = false;
        ValidationMessage = UiText.Get("ConfigInvalidFileExpression");
        PreviewTargetStatus = message;
        IsPreviewLoading = false;
    }

    // Resource key for an English field name: "Episode title" -> "ConfigAdjustedFieldEpisodeTitle".
    internal static string AdjustedFieldKey(string field) =>
        "ConfigAdjustedField" + string.Concat(
            field.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries)
                .Select(word => char.ToUpperInvariant(word[0]) + word[1..]));

    // Shared engine and preview services return text, not error codes. Keep unknown
    // diagnostics intact and substitute only the variable parts of known messages.
    internal static string LocalizeDiagnostic(string? message)
    {
        if (string.IsNullOrEmpty(message))
            return string.Empty;

        string? Extract(string prefix, string suffix = "") =>
            message.Length >= prefix.Length + suffix.Length &&
            message.StartsWith(prefix, StringComparison.Ordinal) &&
            message.EndsWith(suffix, StringComparison.Ordinal)
                ? message[prefix.Length..^suffix.Length]
                : null;

        if (Extract("Invalid pattern: ") is string detail)
            return UiText.Format("ConfigPatternDetail", LocalizeDiagnostic(detail));
        if (Extract("Unknown token '", "'. Choose a token from the current category.") is string token)
            return UiText.Format("ConfigUnknownToken", token);
        if (Extract("Unknown or unavailable token(s): ", " Choose a token from the current category.") is string unavailable)
            return UiText.Format("ConfigUnavailableHelp", unavailable);
        if (Extract("Unknown or unavailable token(s): ", ".") is string missing)
            return UiText.Format("ConfigUnavailableTokens", missing);
        if (Extract("Unexpected token '", "'") is string unexpected)
            return UiText.Format("ConfigUnexpectedToken", unexpected);
        if (Extract("Unbalanced '{' at position ", "; close the token with '}'.") is string open)
            return UiText.Format("ConfigCloseToken", "{", open, "}");
        if (Extract("Unbalanced '{{' at position ", "; close the template with '}'.") is string template)
            return UiText.Format("ConfigCloseTemplate", "{{", template, "}");
        if (Extract("Unbalanced '{' at position ", "; nested template tokens are not supported.") is string nested)
            return UiText.Format("ConfigNestedToken", "{", nested);
        if (Extract("Unbalanced '}' at position ", "; remove it or add a matching '{'.") is string close)
            return UiText.Format("ConfigOpenToken", "}", close, "{");
        if (Extract("Datasource '", "' is not configured. Configure it in Settings.") is string notConfigured)
            return UiText.Format("ConfigDatasourceUnconfigured", notConfigured);
        if (Extract("Datasource '", "' is unavailable for this media type.") is string wrongKind)
            return UiText.Format("ConfigDatasourceWrongKind", wrongKind);
        if (Extract("Destination contains a traversal segment '", "'.") is string traversal)
            return UiText.Format("ConfigTraversal", traversal);
        if (Extract("Destination segment '", "' ends with a dot or space.") is string ending)
            return UiText.Format("ConfigInvalidEnding", ending);
        if (Extract("Destination segment '", "' is a reserved device name.") is string reserved)
            return UiText.Format("ConfigReservedDevice", reserved);
        if (Extract("Destination segment '", "' contains invalid characters.") is string invalid)
            return UiText.Format("ConfigInvalidSegment", invalid);
        if (Extract("Destination path is invalid: ") is string pathError)
            return UiText.Format("ConfigInvalidPath", pathError);

        if (SafeNamingAdjustment.TryParse(message, out var field, out var original, out var adjusted))
            return UiText.Format("ConfigAdjustedName", UiText.Get(AdjustedFieldKey(field)), original, adjusted);

        return message switch
        {
            "The expression is invalid. Review the expression and try again." => UiText.Get("ConfigInvalidExpression"),
            "Low confidence match" => UiText.Get("ConfigLowConfidence"),
            "Ambiguous match requires explicit manual selection" => UiText.Get("ConfigAmbiguous"),
            "Low confidence or incomplete match requires explicit manual approval" => UiText.Get("ConfigApproveMatch"),
            "No match found from any provider" => UiText.Get("ConfigNoMatch"),
            MusicMatchExplanation.ToolMissing => UiText.Get("ConfigMusicToolMissing"),
            MusicMatchExplanation.UserKeyMissing => UiText.Get("ConfigMusicUserKeyMissing"),
            MusicMatchExplanation.ApplicationKeyMissing => UiText.Get("ConfigMusicApplicationKeyMissing"),
            MusicMatchExplanation.KeyRejected => UiText.Get("ConfigMusicKeyRejected"),
            MusicMatchExplanation.Unreadable => UiText.Get("ConfigMusicUnreadable"),
            MusicMatchExplanation.NotRecognized => UiText.Get("ConfigMusicNotRecognized"),
            MusicMatchExplanation.Unavailable => UiText.Get("ConfigMusicUnavailable"),
            "Pattern produced empty result" => UiText.Get("ConfigEmptyResult"),
            "Output root is required." => UiText.Get("ConfigOutputRequired"),
            "Pattern produced an empty destination." => UiText.Get("ConfigEmptyDestination"),
            "Destination must be relative to the output root." => UiText.Get("ConfigRelativeDestination"),
            "Destination contains an empty path segment." => UiText.Get("ConfigEmptySegment"),
            "Destination escapes the output root." => UiText.Get("ConfigDestinationOutside"),
            "Destination traverses a symbolic link or reparse point." => UiText.Get("ConfigDestinationLink"),
            _ => message
        };
    }

    private static List<TokenInfo> BuildTokenList() =>
    [
        // Common
        new("{n}", UiText.Get("ConfigTokenName"), "Common"),
        new("{y}", UiText.Get("ConfigTokenYear"), "Common"),
        new("{t}", UiText.Get("ConfigTokenTitle"), "Common"),
        new("{ext}", UiText.Get("ConfigTokenExt"), "Common"),
        new("{extension}", UiText.Get("ConfigTokenExtension"), "Common"),
        new("{fn}", UiText.Get("ConfigTokenFile"), "Common"),
        new("{edition}", UiText.Get("ConfigTokenEdition"), "Common"),
        new("{tmdbid}", UiText.Format("ConfigTokenId", "TMDb"), "Common"),
        new("{imdbid}", UiText.Format("ConfigTokenId", "IMDb"), "Common"),
        new("{tvdbid}", UiText.Format("ConfigTokenId", "TVDB"), "Common"),
        new("{tvmazeid}", UiText.Format("ConfigTokenId", "TVmaze"), "Common"),

        // Series
        new("{s}", UiText.Get("ConfigTokenSeason"), "Series"),
        new("{e}", UiText.Get("ConfigTokenEpisode"), "Series"),
        new("{s00}", UiText.Get("ConfigTokenSeasonPadded"), "Series"),
        new("{e00}", UiText.Get("ConfigTokenEpisodePadded"), "Series"),
        new("{s00e00}", UiText.Get("ConfigTokenCombined"), "Series"),
        new("{sxe}", UiText.Get("ConfigTokenSxe"), "Series"),
        new("{airdate}", UiText.Get("ConfigTokenAirdate"), "Series"),
        new("{absolute}", UiText.Get("ConfigTokenAbsolute"), "Series"),
        new("{jellyfin}", UiText.Format("ConfigTokenCompatible", "Jellyfin"), "Series"),
        new("{plex}", UiText.Format("ConfigTokenCompatible", "Plex"), "Series"),

        // Movie
        new("{genre}", UiText.Get("ConfigTokenGenre"), "Movie"),
        new("{rating}", UiText.Get("ConfigTokenRating"), "Movie"),
        new("{director}", UiText.Get("ConfigTokenDirector"), "Movie"),
        new("{imdb}", UiText.Format("ConfigTokenId", "IMDb"), "Movie"),
        new("{tmdb}", UiText.Format("ConfigTokenId", "TMDb"), "Movie"),
        new("{certification}", UiText.Get("ConfigTokenCertification"), "Movie"),

        // Technical
        new("{resolution}", UiText.Get("ConfigTokenResolution"), "Technical"),
        new("{hdr}", UiText.Get("ConfigTokenHdr"), "Technical"),
        new("{dovi}", UiText.Get("ConfigTokenDovi"), "Technical"),
        new("{acf}", UiText.Get("ConfigTokenAudio"), "Technical"),
        new("{bitdepth}", UiText.Get("ConfigTokenBitDepth"), "Technical"),
        new("{vf}", UiText.Get("ConfigTokenVideoFormat"), "Technical"),
        new("{vc}", UiText.Get("ConfigTokenVideoCodec"), "Technical"),
        new("{ac}", UiText.Get("ConfigTokenAudioCodec"), "Technical"),
        new("{channels}", UiText.Get("ConfigTokenChannels"), "Technical"),
    ];

    private static bool IsExtensionToken(string token) =>
        token is "{ext}" or "{extension}";

    private static string RemoveExtensionTokens(string expression) =>
        expression
            .Replace("{extension}", string.Empty, StringComparison.Ordinal)
            .Replace("{ext}", string.Empty, StringComparison.Ordinal);

    private readonly record struct LoadedPreviewIdentity(
        string Expression,
        string Category,
        string FilePath,
        FileFingerprint File);

    private readonly record struct FileFingerprint(
        DateTime CreatedUtc,
        DateTime LastWriteUtc,
        long Length);
}

/// <summary>
/// A named example expression template with a pre-computed preview.
/// </summary>
/// <param name="Name">The example display name.</param>
/// <param name="Expression">The expression template string.</param>
/// <param name="Preview">The pre-evaluated preview against category bindings.</param>
public sealed record ExpressionExample(string Name, string Expression, string Preview)
{
    public string UseAutomationName => UiText.Format("ConfigUsePattern", Expression);

    public string UseAutomationId => $"ExpressionExampleUse-{Name}";

    public override string ToString() => $"{Expression} → {Preview}";
}
