using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
#if !MEDIAMATH_TESTS
using Windows.Storage.Pickers;
#endif

namespace MediaMatch.App.ViewModels;

/// <summary>
/// ViewModel for the SFV checksum verification panel.
/// </summary>
public partial class SfvPanelViewModel : ViewModelBase, IHomePanelStatusProvider
{
    private readonly IChecksumService? _checksumService;
    private readonly ILogger<SfvPanelViewModel> _logger;
    private CancellationTokenSource? _cts;

    /// <summary>Gets the collection of files for checksum verification.</summary>
    public ObservableCollection<SfvFileItemViewModel> Files { get; } = [];

    /// <summary>Gets or sets the selected hash algorithm index.</summary>
    [ObservableProperty]
    public partial int SelectedAlgorithmIndex { get; set; }

    /// <summary>Gets or sets a value indicating whether verification is in progress.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeAlgorithm))]
    [NotifyPropertyChangedFor(nameof(CanModifyFiles))]
    public partial bool IsVerifying { get; set; }

    /// <summary>Gets or sets the overall verification progress percentage (0–100).</summary>
    [ObservableProperty]
    public partial double TotalProgress { get; set; }

    /// <summary>Gets or sets the total progress text (e.g., "3 / 10").</summary>
    [ObservableProperty]
    public partial string TotalProgressText { get; set; } = string.Empty;

    /// <summary>Gets or sets user-visible checksum manifest feedback.</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    /// <summary>Gets the available hash algorithm labels.</summary>
    public string[] AlgorithmOptions { get; } =
        System.Security.Cryptography.SHA3_256.IsSupported
            ? ["CRC32 (SFV)", "MD5", "SHA-1", "SHA-256", "SHA-512", "SHA3-256"]
            : ["CRC32 (SFV)", "MD5", "SHA-1", "SHA-256", "SHA-512"];

    /// <summary>Gets a value indicating whether any files are loaded.</summary>
    public bool HasFiles => Files.Count > 0;

    public string ShellStatusMessage =>
        string.IsNullOrWhiteSpace(StatusMessage)
            ? UiText.Get("PanelLoadChecksums")
            : StatusMessage;

    public string ShellStatusMetrics
    {
        get
        {
            var algorithm = SelectedAlgorithmIndex >= 0 &&
                            SelectedAlgorithmIndex < AlgorithmOptions.Length
                ? AlgorithmOptions[SelectedAlgorithmIndex]
                : AlgorithmOptions[0];
            return UiText.Format("PanelChecksumMetrics", Files.Count, algorithm);
        }
    }

    public bool ShellHasLoadedItems => Files.Count > 0;

    public bool ShellIsBusy => IsVerifying;

    /// <summary>Gets a value indicating whether calculated CRC32 values can be exported.</summary>
    public bool CanExportSfv =>
        SelectedAlgorithmIndex == 0 &&
        !IsVerifying &&
        Files.Any(IsExportableSfvItem);

    /// <summary>Gets a value indicating whether checksum work can start.</summary>
    public bool CanProcess =>
        HasFiles &&
        !IsVerifying &&
        (SelectedAlgorithmIndex != 5 || IsSha3Supported);

    /// <summary>Gets the action label shown by the checksum toolbar.</summary>
    public string VerifyActionLabel =>
        Files.Any(file => !string.IsNullOrWhiteSpace(file.ExpectedHash))
            ? UiText.Get("PanelVerifyChecksums")
            : UiText.Get("PanelCalculateChecksums");

    /// <summary>Gets a value indicating whether SHA3-256 is supported by this platform.</summary>
    public bool IsSha3Supported { get; } =
        System.Security.Cryptography.SHA3_256.IsSupported;

    /// <summary>Gets a value indicating whether Clear can change the current collection.</summary>
    public bool CanClear => !IsVerifying;

    /// <summary>Gets a value indicating whether files can be added or replaced.</summary>
    public bool CanModifyFiles => !IsVerifying;

    public bool CanChangeAlgorithm => !IsVerifying && !Files.Any(file => file.FromManifest);

    internal void CopyHash(SfvFileItemViewModel file, Action<string> copy)
    {
        if (!file.CanCopyHash || !Files.Contains(file))
            return;

        try
        {
            copy(file.HashValue);
            StatusMessage = UiText.Format("PanelHashCopied", file.FileName);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            StatusMessage = UiText.Get("PanelHashCopyError");
        }
    }

    internal async Task RevealFileAsync(SfvFileItemViewModel file, Func<string, Task<bool>> reveal)
    {
        if (!Files.Contains(file))
            return;

        try
        {
            if (!await reveal(file.FilePath))
                StatusMessage = UiText.Get("PanelFileLocationError");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            StatusMessage = UiText.Format("PanelRevealError", file.FileName);
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SfvPanelViewModel"/> class for design-time use.
    /// </summary>
    public SfvPanelViewModel() : this(null, null) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="SfvPanelViewModel"/> class.
    /// </summary>
    /// <param name="checksumService">The checksum computation service.</param>
    /// <param name="logger">The logger instance.</param>
    public SfvPanelViewModel(IChecksumService? checksumService, ILogger<SfvPanelViewModel>? logger)
    {
        _checksumService = checksumService;
        _logger = logger ?? NullLogger<SfvPanelViewModel>.Instance;

        Files.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasFiles));
            OnPropertyChanged(nameof(ShowEmptyState));
            OnPropertyChanged(nameof(CanProcess));
            OnPropertyChanged(nameof(CanExportSfv));
            OnPropertyChanged(nameof(CanChangeAlgorithm));
            OnPropertyChanged(nameof(VerifyActionLabel));
            VerifyAllCommand.NotifyCanExecuteChanged();
            ExportSfvCommand.NotifyCanExecuteChanged();
        };
    }

    /// <summary>Gets a value indicating whether the empty state should be shown.</summary>
    public bool ShowEmptyState => Files.Count == 0;

    partial void OnIsVerifyingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanProcess));
        OnPropertyChanged(nameof(CanClear));
        OnPropertyChanged(nameof(CanExportSfv));
        VerifyAllCommand.NotifyCanExecuteChanged();
        ExportSfvCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
        LoadFilesCommand.NotifyCanExecuteChanged();
        LoadChecksumFileCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedAlgorithmIndexChanged(int value)
    {
        foreach (var file in Files.Where(file => !file.FromManifest))
            file.ResetAlgorithm(value == 0);
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(VerifyActionLabel));
        OnPropertyChanged(nameof(CanProcess));
        OnPropertyChanged(nameof(CanExportSfv));
        VerifyAllCommand.NotifyCanExecuteChanged();
        ExportSfvCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Adds files from the specified paths to the verification list.
    /// </summary>
    /// <param name="filePaths">The file paths to add.</param>
    public void AddFiles(IEnumerable<string> filePaths)
    {
        foreach (var path in filePaths)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) continue;

            var item = new SfvFileItemViewModel
            {
                FileName = fi.Name,
                FilePath = fi.FullName
            };
            item.ResetAlgorithm(SelectedAlgorithmIndex == 0);
            Files.Add(item);
        }
    }

    public void RemoveFile(SfvFileItemViewModel file)
    {
        if (!CanModifyFiles)
            StatusMessage = UiText.Get("PanelCancelBeforeRemoving");
        else if (Files.Remove(file))
            StatusMessage = UiText.Format("PanelRemovedFile", file.FileName);
    }

#if MEDIAMATH_TESTS
    [RelayCommand(CanExecute = nameof(CanModifyFiles))]
    private Task LoadFilesAsync() => Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanModifyFiles))]
    private Task LoadChecksumFileAsync() => Task.CompletedTask;
#else
    [RelayCommand(CanExecute = nameof(CanModifyFiles))]
    private async Task LoadFilesAsync()
    {
        var picker = new FileOpenPicker();
        picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;

        AddFiles(files.Select(f => f.Path));
    }

    [RelayCommand(CanExecute = nameof(CanModifyFiles))]
    private async Task LoadChecksumFileAsync()
    {
        var picker = new FileOpenPicker();
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        picker.FileTypeFilter.Add(".sfv");
        picker.FileTypeFilter.Add(".md5");
        picker.FileTypeFilter.Add(".sha1");
        picker.FileTypeFilter.Add(".sha256");
        picker.FileTypeFilter.Add(".sha512");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var manifest = await picker.PickSingleFileAsync();
        if (manifest is null) return;

        try
        {
            AddChecksumManifest(manifest.Path);
        }
        catch (Exception ex) when (IsManifestLoadFailure(ex))
        {
            // AddChecksumManifest records and logs the user-visible failure.
        }
    }
#endif

    /// <summary>Loads expected checksums from a supported checksum manifest.</summary>
    public void AddChecksumManifest(string manifestPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        try
        {
            if (!File.Exists(manifestPath))
                throw new FileNotFoundException(UiText.Get("PanelManifestMissing"), manifestPath).Localized();

            var (algorithmIndex, expectedHashLength) = Path.GetExtension(manifestPath).ToLowerInvariant() switch
            {
                ".sfv" => (0, 8),
                ".md5" => (1, 32),
                ".sha1" => (2, 40),
                ".sha256" => (3, 64),
                ".sha512" => (4, 128),
                _ => throw new InvalidDataException(UiText.Get("PanelManifestExtension")).Localized()
            };

            var root = Path.GetDirectoryName(Path.GetFullPath(manifestPath))
                ?? throw new InvalidDataException(UiText.Get("PanelManifestDirectory")).Localized();
            var parsedFiles = new List<SfvFileItemViewModel>();

            foreach (var line in File.ReadLines(manifestPath))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith(';'))
                    continue;

                var (expected, relativeName) = algorithmIndex == 0
                    ? ParseSfvLine(trimmed)
                    : ParseHashLine(trimmed);
                if (expected.Length != expectedHashLength ||
                    expected.Any(character => !char.IsAsciiHexDigit(character)) ||
                    string.IsNullOrWhiteSpace(relativeName))
                {
                    throw new InvalidDataException(UiText.Format("PanelInvalidChecksumEntry", trimmed)).Localized();
                }

                var fullPath = Path.GetFullPath(Path.Combine(root, relativeName));
                if (!fullPath.StartsWith(
                        root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                        OperatingSystem.IsWindows()
                            ? StringComparison.OrdinalIgnoreCase
                            : StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        UiText.Format("PanelManifestPathOutsideDirectory", relativeName)).Localized();
                }

                var file = new FileInfo(fullPath);
                parsedFiles.Add(new SfvFileItemViewModel
                {
                    FileName = relativeName,
                    FilePath = file.FullName,
                    FromManifest = true,
                    ExpectedHash = expected,
                    State = file.Exists ? SfvState.Pending : SfvState.Missing
                });
            }

            Files.Clear();
            SelectedAlgorithmIndex = algorithmIndex;
            foreach (var file in parsedFiles)
                Files.Add(file);
            StatusMessage = UiText.Format("PanelManifestLoaded", parsedFiles.Count);
            TotalProgressText = StatusMessage;
        }
        catch (Exception ex) when (IsManifestLoadFailure(ex))
        {
            StatusMessage = UiText.Format("PanelManifestLoadError", FailureText.Describe(ex));
            TotalProgressText = StatusMessage;
            _logger.LogWarning(
                ex,
                "Checksum manifest load failed for {ManifestPath}",
                manifestPath);
            throw;
        }
    }

    private static bool IsManifestLoadFailure(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException;

    [RelayCommand(CanExecute = nameof(CanProcess))]
    private async Task VerifyAllAsync()
    {
        if (_checksumService is null || Files.Count == 0) return;
        if (SelectedAlgorithmIndex == 5 && !IsSha3Supported) return;

        IsVerifying = true;
        StatusMessage = string.Empty;
        using var cts = new CancellationTokenSource();
        _cts = cts;
        var algorithm = MapAlgorithm(SelectedAlgorithmIndex);
        var files = Files.ToList();
        var completed = 0;

        try
        {
            foreach (var file in files)
            {
                cts.Token.ThrowIfCancellationRequested();
                if (file.State == SfvState.Missing)
                {
                    completed++;
                    TotalProgress = (double)completed / files.Count * 100;
                    TotalProgressText = $"{completed} / {files.Count}";
                    continue;
                }

                file.State = SfvState.InProgress;
                file.HashValue = string.Empty;
                file.Progress = 0;

                var progress = new Progress<double>(p =>
                {
#if MEDIAMATH_TESTS
                    file.Progress = p * 100;
#else
                    App.MainWindow.DispatcherQueue.TryEnqueue(() =>
                    {
                        file.Progress = p * 100;
                    });
#endif
                });

                try
                {
                    var hash = await _checksumService.ComputeAsync(
                        file.FilePath, algorithm, progress, cts.Token);
                    file.HashValue = hash.ToUpperInvariant();
                    file.State = string.IsNullOrWhiteSpace(file.ExpectedHash)
                        ? SfvState.Calculated
                        : string.Equals(hash, file.ExpectedHash.Trim(), StringComparison.OrdinalIgnoreCase)
                            ? SfvState.Match
                            : SfvState.Mismatch;
                    file.Progress = 100;
                }
                catch (OperationCanceledException)
                {
                    file.State = SfvState.Pending;
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Checksum failed for {File}", file.FileName);
                    file.State = SfvState.Failed;
                    file.HashValue = UiText.Get("PanelHashError");
                }

                completed++;
                TotalProgress = (double)completed / files.Count * 100;
                TotalProgressText = $"{completed} / {files.Count}";
            }

            ReportCompletion(files);
            OnPropertyChanged(nameof(CanExportSfv));
            ExportSfvCommand.NotifyCanExecuteChanged();
        }
        catch (OperationCanceledException)
        {
            TotalProgressText = UiText.Format("PanelCancelled", completed, files.Count);
            StatusMessage = TotalProgressText;
        }
        finally
        {
            IsVerifying = false;
            _cts = null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanClear))]
    private void Clear()
    {
        _cts?.Cancel();
        Files.Clear();
        StatusMessage = string.Empty;
        TotalProgress = 0;
        TotalProgressText = string.Empty;
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    /// <summary>Formats calculated or verified CRC32 values as an SFV manifest.</summary>
    public string BuildSfvManifest()
    {
        var entries = Files
            .Where(IsExportableSfvItem)
            .Select(file => $"{file.FileName} {file.HashValue.ToUpperInvariant()}");
        return string.Join(Environment.NewLine, entries);
    }

#if MEDIAMATH_TESTS
    [RelayCommand(CanExecute = nameof(CanExportSfv))]
    private Task ExportSfvAsync() => Task.CompletedTask;
#else
    [RelayCommand(CanExecute = nameof(CanExportSfv))]
    private async Task ExportSfvAsync()
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = "checksums"
        };
        picker.FileTypeChoices.Add(UiText.Get("PanelSfvFileType"), [".sfv"]);

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var file = await picker.PickSaveFileAsync();
        if (file is null)
            return;

        try
        {
            await File.WriteAllTextAsync(file.Path, BuildSfvManifest());
            StatusMessage = UiText.Format("PanelSfvExported", file.Name);
            TotalProgressText = StatusMessage;
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "SFV manifest export failed for {ExportPath}", file.Path);
            StatusMessage = UiText.Get("PanelSfvExportError");
            TotalProgressText = StatusMessage;
        }
    }
#endif

    private void ReportCompletion(IReadOnlyList<SfvFileItemViewModel> files)
    {
        var calculated = files.Count(file => file.State == SfvState.Calculated);
        var matched = files.Count(file => file.State == SfvState.Match);
        var mismatched = files.Count(file => file.State == SfvState.Mismatch);
        var missing = files.Count(file => file.State == SfvState.Missing);
        var failed = files.Count(file => file.State == SfvState.Failed);

        var outcomes = new List<string>();
        if (calculated > 0) outcomes.Add(UiText.Format("PanelCalculatedCount", calculated));
        if (matched > 0) outcomes.Add(UiText.Format("PanelMatchedCount", matched));
        if (mismatched > 0) outcomes.Add(UiText.Format("PanelMismatchedCount", mismatched));
        if (missing > 0) outcomes.Add(UiText.Format("PanelMissingCount", missing));
        if (failed > 0) outcomes.Add(UiText.Format("PanelFailedCount", failed));

        StatusMessage = UiText.Format("PanelChecksumsComplete", string.Join(", ", outcomes));
        TotalProgressText = StatusMessage;
    }

    private static ChecksumAlgorithm MapAlgorithm(int index) => index switch
    {
        0 => ChecksumAlgorithm.Crc32,  // SFV
        1 => ChecksumAlgorithm.Md5,
        2 => ChecksumAlgorithm.Sha1,
        3 => ChecksumAlgorithm.Sha256,
        4 => ChecksumAlgorithm.Sha512,
        5 => ChecksumAlgorithm.Sha3,
        _ => ChecksumAlgorithm.Crc32
    };

    private static bool IsExportableSfvItem(SfvFileItemViewModel file) =>
        !string.IsNullOrWhiteSpace(file.FileName) &&
        file.HashValue.Length == 8 &&
        file.HashValue.All(char.IsAsciiHexDigit);

    private static (string Expected, string FileName) ParseSfvLine(string line)
    {
        var separator = line.LastIndexOf(' ');
        if (separator <= 0)
            throw new InvalidDataException(UiText.Format("PanelInvalidSfvEntry", line)).Localized();

        return (line[(separator + 1)..], line[..separator].Trim());
    }

    private static (string Expected, string FileName) ParseHashLine(string line)
    {
        var separator = line.IndexOfAny([' ', '\t']);
        if (separator <= 0)
            throw new InvalidDataException(UiText.Format("PanelInvalidChecksumEntry", line)).Localized();

        return (line[..separator], line[(separator + 1)..].Trim().TrimStart('*'));
    }
}

/// <summary>
/// Represents a single file in the SFV verification list.
/// </summary>
public partial class SfvFileItemViewModel : ViewModelBase
{
    private bool _invalidCrc;

    internal bool FromManifest { get; init; }

    [GeneratedRegex(@"\[([a-zA-Z0-9]{8})\]", RegexOptions.RightToLeft)]
    private static partial Regex FilenameCode();

    internal void ResetAlgorithm(bool crc32)
    {
        HashValue = string.Empty;
        ExpectedHash = string.Empty;
        _invalidCrc = false;
        if (crc32)
        {
            // Use the last valid code, not an unrelated release group or resolution tag.
            foreach (Match match in FilenameCode().Matches(Path.GetFileNameWithoutExtension(FileName)))
            {
                var code = match.Groups[1].Value;
                if (code.All(char.IsAsciiHexDigit))
                {
                    ExpectedHash = code.ToUpperInvariant();
                    _invalidCrc = false;
                    break;
                }
                _invalidCrc |= code.Count(char.IsAsciiHexDigit) == 7;
            }
        }
        State = SfvState.Pending;
        OnPropertyChanged(nameof(StateLabel));
        OnPropertyChanged(nameof(AutomationName));
    }

    /// <summary>Gets or sets the file name.</summary>
    [ObservableProperty]
    public partial string FileName { get; set; } = string.Empty;

    /// <summary>Gets or sets the full file path.</summary>
    [ObservableProperty]
    public partial string FilePath { get; set; } = string.Empty;

    /// <summary>Gets or sets the verification state of this file.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateIcon))]
    [NotifyPropertyChangedFor(nameof(StateLabel))]
    [NotifyPropertyChangedFor(nameof(AutomationName))]
    [NotifyPropertyChangedFor(nameof(CanCopyHash))]
    public partial SfvState State { get; set; } = SfvState.Pending;

    /// <summary>Gets or sets the computed hash value.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCopyHash))]
    [NotifyPropertyChangedFor(nameof(AutomationName))]
    public partial string HashValue { get; set; } = string.Empty;

    public bool CanCopyHash => HashValue.Length > 0 &&
        State is SfvState.Match or SfvState.Mismatch or SfvState.Calculated;

    /// <summary>Gets or sets the expected checksum loaded from a manifest.</summary>
    [ObservableProperty]
    public partial string ExpectedHash { get; set; } = string.Empty;

    /// <summary>Gets or sets the per-file verification progress percentage (0–100).</summary>
    [ObservableProperty]
    public partial double Progress { get; set; }

    /// <summary>Gets a display icon representing the current verification state.</summary>
    public string StateIcon => State switch
    {
        SfvState.Calculated => "\uE8EF",
        SfvState.Match => "\uE73E",
        SfvState.Mismatch or SfvState.Missing => "\uE7BA",
        SfvState.Failed => "\uE783",
        SfvState.InProgress => "\uE895",
        _ => "\uE897"
    };

    /// <summary>Gets a visible label for the checksum state.</summary>
    public string StateLabel => State switch
    {
        SfvState.Calculated when _invalidCrc => UiText.Get("PanelCalculatedInvalidCrc"),
        SfvState.Calculated => UiText.Get("PanelCalculated"),
        SfvState.Match => UiText.Get("PanelChecksumMatch"),
        SfvState.Mismatch => UiText.Get("PanelChecksumMismatch"),
        SfvState.Missing => UiText.Get("PanelMissing"),
        SfvState.Failed => UiText.Get("PanelError"),
        SfvState.InProgress => UiText.Get("PanelWorking"),
        _ when _invalidCrc => UiText.Get("PanelInvalidCrc"),
        _ when !FromManifest && ExpectedHash.Length > 0 => UiText.Get("PanelFilenameCrc"),
        _ => UiText.Get("PanelPending")
    };

    /// <summary>Gets the accessible row summary.</summary>
    public string AutomationName
    {
        get
        {
            var actual = CanCopyHash ? UiText.Format("PanelActualHash", HashValue) : string.Empty;
            var expected = State == SfvState.Mismatch && !string.IsNullOrEmpty(ExpectedHash)
                ? UiText.Format("PanelExpectedHash", ExpectedHash)
                : string.Empty;
            return $"{FileName}, {StateLabel}{actual}{expected}";
        }
    }
}

/// <summary>
/// Represents the verification state of a file in the SFV panel.
/// </summary>
public enum SfvState
{
    /// <summary>Verification has not started.</summary>
    Pending,

    /// <summary>Verification is currently running.</summary>
    InProgress,

    /// <summary>The checksum was calculated without an expected value.</summary>
    Calculated,

    /// <summary>The checksum matched its expected value.</summary>
    Match,

    /// <summary>The checksum did not match its expected value.</summary>
    Mismatch,

    /// <summary>The manifest entry points to a missing file.</summary>
    Missing,

    /// <summary>Verification failed.</summary>
    Failed
}
