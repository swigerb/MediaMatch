using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.Core.Expressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
#if WINDOWS
using Windows.Storage.Pickers;
#endif

namespace MediaMatch.App.ViewModels;

/// <summary>
/// ViewModel for the List export panel, including real-file and generated sequences.
/// </summary>
public partial class ListPanelViewModel : ViewModelBase, IHomePanelStatusProvider
{
    private const int MaxGeneratedItems = 10_000;
    private readonly IExpressionEngine? _expressionEngine;
    private readonly ILogger<ListPanelViewModel> _logger;
    private string? _previewError;

    /// <summary>Gets the collection of generated or real file list entries.</summary>
    public ObservableCollection<ListFileItemViewModel> Files { get; } = [];

    /// <summary>Gets or sets the list pattern template.</summary>
    [ObservableProperty]
    public partial string Pattern { get; set; } = "Sequence - {mm.pad i 2}";

    /// <summary>Gets or sets the starting sequence number.</summary>
    [ObservableProperty]
    public partial int StartNumber { get; set; } = 1;

    /// <summary>Gets or sets the sequence step.</summary>
    [ObservableProperty]
    public partial int StepNumber { get; set; } = 1;

    /// <summary>Gets or sets the inclusive end for generated sequences.</summary>
    [ObservableProperty]
    public partial int ToNumber { get; set; } = 20;

    /// <summary>Gets or sets the status message displayed in the panel.</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    /// <summary>Raised when real files should be handed to Rename.</summary>
    public event EventHandler<ListRenameHandoffEventArgs>? RenameHandoffRequested;

    /// <summary>Gets a value indicating whether any list entries exist.</summary>
    public bool HasFiles => Files.Count > 0;

    /// <summary>Real rows stay in file mode even if the source disappears during editing.</summary>
    public bool HasRealFiles => Files.Count > 0 && !Files[0].IsGenerated;

    /// <summary>Gets a value indicating whether the collection contains generated entries.</summary>
    public bool IsGeneratedList => Files.Count > 0 && !HasRealFiles;

    /// <summary>Gets a value indicating whether the inclusive end applies.</summary>
    public bool ShowToNumber => !HasRealFiles;

    /// <summary>Gets a value indicating whether the current pattern passes validation.</summary>
    public bool IsPatternValid
    {
        get
        {
            if (_expressionEngine is null)
                return false;

            return TryValidate(
                Pattern,
                CreateBindings(
                    "episode.mkv",
                    "episode",
                    ".mkv",
                    "Folder",
                    StartNumber),
                out _);
        }
    }

    /// <summary>Gets the current pattern validation or generation message.</summary>
    public string PatternValidationMessage
    {
        get
        {
            if (_expressionEngine is null)
                return UiText.Get("PanelValidationUnavailable");

            if (string.IsNullOrWhiteSpace(Pattern))
                return UiText.Get("PanelEnterPattern");

            if (!TryValidate(
                    Pattern,
                    CreateBindings(
                        "episode.mkv",
                        "episode",
                        ".mkv",
                        "Folder",
                        StartNumber),
                    out var error))
                return error is null ? UiText.Get("PanelInvalidPattern") : ExpressionEditorViewModel.LocalizeDiagnostic(error);

            return _previewError ?? GetSequenceValidationMessage();
        }
    }

    /// <summary>Gets a value indicating whether the sequence can be generated.</summary>
    public bool CanGenerate =>
        string.IsNullOrEmpty(PatternValidationMessage);

    /// <summary>Gets a value indicating whether real files can be sent to Rename.</summary>
    public bool CanSendToRename => Files.Any(file => !file.IsGenerated && File.Exists(file.FilePath));

    /// <summary>Gets a value indicating whether list output can be exported.</summary>
    public bool CanExport =>
        !ShellIsBusy && Files.Count > 0 && CanGenerate &&
        Files.All(file => !string.IsNullOrWhiteSpace(file.Output));

    public string ShellStatusMessage =>
        ShellIsBusy ? UiText.Get("PanelUpdatingPreview") :
        !string.IsNullOrWhiteSpace(StatusMessage) ? StatusMessage :
        HasRealFiles ? UiText.Get("PanelPreviewOnly") :
        UiText.Get("PanelLoadOrGenerate");

    public string ShellStatusMetrics =>
        HasRealFiles
            ? UiText.Format("PanelListFiles", Files.Count, StartNumber, StepNumber)
            : IsGeneratedList
                ? UiText.Format("PanelGeneratedItems", Files.Count, StartNumber, ToNumber)
                : UiText.Format("PanelSequenceMetrics", StartNumber, StepNumber);

    public bool ShellHasLoadedItems => Files.Count > 0;

    public bool ShellIsBusy { get; private set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ListPanelViewModel"/> class for design-time use.
    /// </summary>
    public ListPanelViewModel() : this(null, null) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="ListPanelViewModel"/> class.
    /// </summary>
    public ListPanelViewModel(
        IExpressionEngine? expressionEngine,
        ILogger<ListPanelViewModel>? logger)
    {
        _expressionEngine = expressionEngine;
        _logger = logger ?? NullLogger<ListPanelViewModel>.Instance;
    }

    partial void OnPatternChanged(string value) => RefreshPreview();

    partial void OnStartNumberChanged(int value) => RefreshPreview();

    partial void OnStepNumberChanged(int value) => RefreshPreview();

    partial void OnToNumberChanged(int value) => RefreshPreview();

    /// <summary>Adds existing files and removes generated placeholders.</summary>
    public void AddFiles(IEnumerable<string> filePaths)
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var addedPaths = new HashSet<string>(comparer);
        var addedFiles = new List<ListFileItemViewModel>();

        foreach (var path in filePaths)
        {
            var file = new FileInfo(path);
            if (!file.Exists || !addedPaths.Add(file.FullName))
                continue;

            addedFiles.Add(new ListFileItemViewModel
            {
                FileName = file.Name,
                FilePath = file.FullName,
                FolderName = file.Directory?.Name ?? string.Empty
            });
        }

        if (addedFiles.Count == 0)
            return;

        if (IsGeneratedList)
            Files.Clear();

        var existing = Files
            .Where(file => !file.IsGenerated)
            .Select(file => file.FilePath)
            .ToHashSet(comparer);
        foreach (var file in addedFiles)
        {
            if (existing.Add(file.FilePath))
                Files.Add(file);
        }
        NotifyFilesChanged();
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        _previewError = null;
        StatusMessage = string.Empty;
        if (HasRealFiles)
        {
            ApplyPatternCommand.Execute(null);
            return;
        }
        if (IsGeneratedList)
        {
            // Generated sequences require an explicit action; don't export stale output.
            Files.Clear();
            NotifyFilesChanged();
        }

        NotifyListStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanGenerate), AllowConcurrentExecutions = true)]
    private async Task ApplyPatternAsync(CancellationToken cancellationToken)
    {
        _previewError = null;
        if (!ShellIsBusy)
        {
            foreach (var file in Files)
                file.Output = string.Empty;
        }
        if (!CanGenerate)
        {
            ShellIsBusy = false;
            NotifyListStateChanged();
            return;
        }

        try
        {
            if (HasRealFiles)
            {
                ShellIsBusy = true;
                NotifyListStateChanged();
                // A new command cancels the previous edit. Only the UI thread touches bound rows.
                await Task.Delay(150, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                var pattern = Pattern;
                var start = StartNumber;
                var step = StepNumber;
                var sources = Files.Select(file => (file.FileName, file.FilePath, file.FolderName)).ToArray();
                var output = await Task.Run(() =>
                {
                    var results = new string[sources.Length];
                    for (var index = 0; index < sources.Length; index++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var source = sources[index];
                        results[index] = Evaluate(pattern, CreateBindings(
                            source.FileName,
                            Path.GetFileNameWithoutExtension(source.FilePath),
                            Path.GetExtension(source.FilePath),
                            source.FolderName,
                            checked(start + index * step)));
                    }
                    return results;
                }, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                for (var index = 0; index < output.Length; index++)
                    Files[index].Output = output[index];
            }
            else
            {
                var output = GetSequenceValues()
                    .Select(value => new ListFileItemViewModel
                    {
                        FileName = UiText.Format("PanelGeneratedItem", value),
                        Output = RenderGenerated(value),
                        IsGenerated = true
                    })
                    .ToArray();
                Files.Clear();
                foreach (var item in output)
                    Files.Add(item);
                NotifyFilesChanged();
                StatusMessage = UiText.Get("PanelSequenceReady");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException or OverflowException
                or Scriban.Syntax.ScriptRuntimeException)
        {
            if (cancellationToken.IsCancellationRequested)
                return;

            _logger.LogWarning(ex, "List pattern could not be applied");
            _previewError = ex is OverflowException
                ? UiText.Get("PanelSequenceTooLarge")
                : ExpressionEditorViewModel.LocalizeDiagnostic(ex.Message);
        }
        ShellIsBusy = false;
        NotifyListStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanSendToRename))]
    private void SendToRename()
    {
        var paths = GetRealFilePaths();
        if (paths.Count == 0)
        {
            StatusMessage = HasRealFiles
                ? UiText.Get("PanelSourcesUnavailable")
                : UiText.Get("PanelGeneratedCannotRename");
            return;
        }
        if (paths.Count != Files.Count(file => !file.IsGenerated))
        {
            StatusMessage = UiText.Get("PanelListUnavailable");
            return;
        }

        var request = new ListRenameHandoffEventArgs(paths);
        RenameHandoffRequested?.Invoke(this, request);
        StatusMessage = request.Refusal ?? UiText.Format("PanelSentToRename", paths.Count);
    }

    /// <summary>Formats list output without modifying the collection.</summary>
    public string FormatList() =>
        string.Join(Environment.NewLine, Files.Select(file => file.Output));

    [RelayCommand]
    private void Clear()
    {
        ApplyPatternCommand.Cancel();
        ShellIsBusy = false;
        Files.Clear();
        _previewError = null;
        StatusMessage = string.Empty;
        NotifyFilesChanged();
        NotifyListStateChanged();
    }

#if WINDOWS
    [RelayCommand]
    private async Task LoadFilesAsync()
    {
        var picker = new FileOpenPicker();
        picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var files = await picker.PickMultipleFilesAsync();
        if (files is not null && files.Count > 0)
            AddFiles(files.Select(file => file.Path));
    }

    [RelayCommand]
    private async Task LoadFolderAsync()
    {
        var picker = new FolderPicker();
        picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is null)
            return;

        var directory = new DirectoryInfo(folder.Path);
        if (directory.Exists)
            AddFiles(directory.EnumerateFiles("*", SearchOption.AllDirectories)
                .Select(file => file.FullName));
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        var preview = FormatList();
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = "MediaMatch_List"
        };
        picker.FileTypeChoices.Add(UiText.Get("PanelTextFile"), [".txt"]);

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var file = await picker.PickSaveFileAsync();
        if (file is null)
            return;
        if (!CanExport || preview != FormatList())
        {
            StatusMessage = UiText.Get("PanelPreviewChanged");
            return;
        }

        try
        {
            await File.WriteAllTextAsync(file.Path, preview);
            StatusMessage = UiText.Format("PanelListExported", file.Name);
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "List export failed for {ExportPath}", file.Path);
            StatusMessage = UiText.Get("PanelListExportError");
        }
    }
#endif

    // Keep token values independent of the localized row label and UI language.
    private string RenderGenerated(int sequence) =>
        Evaluate(Pattern, CreateBindings(
            $"Item {sequence}",
            $"Item {sequence}",
            string.Empty,
            string.Empty,
            sequence));

    private string Evaluate(string pattern, IMediaBindings bindings)
    {
        string? error = null;
        if (_expressionEngine is not { } expressionEngine ||
            !TryValidate(pattern, bindings, out error))
        {
            throw new InvalidOperationException(error ?? UiText.Get("PanelInvalidPattern"));
        }

        var rendered = expressionEngine.Evaluate(pattern, bindings);
        if (string.IsNullOrWhiteSpace(rendered))
            throw new InvalidOperationException(UiText.Get("PanelEmptyListItem"));

        return rendered;
    }

    private IReadOnlyList<int> GetSequenceValues()
    {
        if (HasRealFiles)
            return Array.Empty<int>();

        var count = ((long)ToNumber - StartNumber) / StepNumber + 1;
        if (count < 1 || count > MaxGeneratedItems)
            return Array.Empty<int>();

        var values = new List<int>((int)count);
        for (long value = StartNumber; value <= ToNumber; value += StepNumber)
            values.Add(checked((int)value));
        return values;
    }

    private string GetSequenceValidationMessage()
    {
        if (StepNumber <= 0)
            return UiText.Get("PanelStepPositive");
        if (HasRealFiles)
            return string.Empty;
        if (ToNumber < StartNumber)
            return UiText.Get("PanelToBeforeStart");

        var count = ((long)ToNumber - StartNumber) / StepNumber + 1;
        return count > MaxGeneratedItems
            ? UiText.Format("PanelListLimit", MaxGeneratedItems)
            : string.Empty;
    }

    private IReadOnlyList<string> GetRealFilePaths() =>
        Files
            .Where(file => !file.IsGenerated && File.Exists(file.FilePath))
            .Select(file => file.FilePath)
            .ToArray();

    private void NotifyFilesChanged()
    {
        OnPropertyChanged(nameof(HasFiles));
        OnPropertyChanged(nameof(HasRealFiles));
        OnPropertyChanged(nameof(IsGeneratedList));
        OnPropertyChanged(nameof(ShowToNumber));
        OnPropertyChanged(nameof(CanSendToRename));
        SendToRenameCommand.NotifyCanExecuteChanged();
    }

    private void NotifyListStateChanged()
    {
        OnPropertyChanged(nameof(ShellIsBusy));
        OnPropertyChanged(nameof(ShellStatusMessage));
        OnPropertyChanged(nameof(IsPatternValid));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(ShellStatusMetrics));
        OnPropertyChanged(nameof(PatternValidationMessage));
        OnPropertyChanged(nameof(CanGenerate));
        ApplyPatternCommand.NotifyCanExecuteChanged();
#if WINDOWS
        ExportCommand.NotifyCanExecuteChanged();
#endif
    }

    private bool TryValidate(
        string pattern,
        IMediaBindings bindings,
        out string? error)
    {
        if (_expressionEngine is null)
        {
            error = UiText.Get("PanelValidationUnavailable");
            return false;
        }

        var validationBindings = new Dictionary<string, object?>(
            bindings.GetAllBindings(),
            StringComparer.OrdinalIgnoreCase)
        {
            ["e"] = bindings.GetValue("i")
        };
        return _expressionEngine.Validate(
            NormalizeListTokens(pattern),
            new ListBindings(validationBindings),
            out error);
    }

    private static string NormalizeListTokens(string pattern) =>
        Regex.Replace(
            pattern,
            @"\{[^{}]*\}",
            match => Regex.Replace(
                Regex.Replace(
                    match.Value,
                    @"(?<![\w.])folder(?![\w.])",
                    "fn"),
                @"(?<![\w.])i(?![\w.])",
                "e"));

    private static IMediaBindings CreateBindings(
        string fileName,
        string name,
        string extension,
        string folder,
        int sequence) =>
        new ListBindings(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["i"] = sequence,
            ["fn"] = name,
            ["ext"] = extension,
            ["file"] = fileName,
            ["folder"] = folder
        });

    private sealed class ListBindings(IReadOnlyDictionary<string, object?> values)
        : IMediaBindings
    {
        public object? GetValue(string name) =>
            values.TryGetValue(name, out var value) ? value : null;

        public IReadOnlyDictionary<string, object?> GetAllBindings() => values;

        public bool HasBinding(string name) => values.ContainsKey(name);
    }
}

/// <summary>A file or generated item in the List panel.</summary>
public partial class ListFileItemViewModel : ViewModelBase
{
    /// <summary>Gets or sets the source display name.</summary>
    [ObservableProperty]
    public partial string FileName { get; set; } = string.Empty;

    /// <summary>Gets or sets the source full path; generated items leave this empty.</summary>
    [ObservableProperty]
    public partial string FilePath { get; set; } = string.Empty;

    /// <summary>Gets or sets the source parent folder name.</summary>
    [ObservableProperty]
    public partial string FolderName { get; set; } = string.Empty;

    /// <summary>Gets or sets the formatted list output.</summary>
    [ObservableProperty]
    public partial string Output { get; set; } = string.Empty;

    /// <summary>Gets or sets whether this entry has no source file.</summary>
    public bool IsGenerated { get; init; }

    public override string ToString() => string.IsNullOrWhiteSpace(Output) || Output == FileName
        ? FileName
        : $"{FileName} → {Output}";
}

/// <summary>Describes a non-mutating List-to-Rename handoff.</summary>
public sealed class ListRenameHandoffEventArgs(IReadOnlyList<string> filePaths) : EventArgs
{
    /// <summary>Gets the real files to add to Rename.</summary>
    public IReadOnlyList<string> FilePaths { get; } = filePaths;

    internal string? Refusal { get; set; }
}
