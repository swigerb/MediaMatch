using CommunityToolkit.Mvvm.ComponentModel;
using MediaMatch.Core.Models;

namespace MediaMatch.App.ViewModels;

/// <summary>
/// Represents a single file in the rename queue with original/new name and match metadata.
/// </summary>
public partial class FileItemViewModel : ViewModelBase
{
    /// <summary>Creates a review row exclusively from one immutable preview result.</summary>
    public static FileItemViewModel FromPreview(
        FileOrganizationResult preview,
        FileItemViewModel? original = null)
    {
        var identity = preview.Identity;
        var newPath = preview.NewPath ?? original?.FilePath ?? preview.OriginalPath;

        return new FileItemViewModel
        {
            OriginalFileName = original?.OriginalFileName
                ?? Path.GetFileName(preview.OriginalPath),
            NewFileName = Path.GetFileName(newPath),
            FilePath = preview.OriginalPath,
            FileExtension = original?.FileExtension
                ?? Path.GetExtension(preview.OriginalPath).TrimStart('.'),
            OriginalFolder = original?.OriginalFolder
                ?? Path.GetDirectoryName(preview.OriginalPath)
                ?? string.Empty,
            NewFolder = Path.GetDirectoryName(newPath) ?? string.Empty,
            MatchConfidence = preview.MatchConfidence,
            MediaType = preview.MediaType.ToString(),
            ProviderSource = identity?.ProviderSource ?? string.Empty,
            MatchIdentity = identity?.DisplayText ?? string.Empty,
            ProviderId = identity?.ProviderId ?? string.Empty,
            IsMatched = preview.Success && identity is not null,
            IsSelected = false,
            PreviewWarning = string.Join(Environment.NewLine, preview.Warnings)
        };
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
            var folder = string.IsNullOrWhiteSpace(NewFolder)
                ? Path.GetDirectoryName(FilePath) ?? string.Empty
                : NewFolder;

            return Path.Combine(folder, NewFileName);
        }
    }

    /// <summary>Gets or sets the name of the metadata provider that produced the match.</summary>
    [ObservableProperty]
    public partial string ProviderSource { get; set; } = string.Empty;

    /// <summary>Gets or sets the human-readable identity of the matched media.</summary>
    [ObservableProperty]
    public partial string MatchIdentity { get; set; } = string.Empty;

    /// <summary>Gets or sets the provider-specific identifier for the match.</summary>
    [ObservableProperty]
    public partial string ProviderId { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether this file has been successfully matched.</summary>
    [ObservableProperty]
    public partial bool IsMatched { get; set; }

    /// <summary>Gets or sets a preview, collision, or apply warning shown for this row.</summary>
    [ObservableProperty]
    public partial string PreviewWarning { get; set; } = string.Empty;

    /// <summary>
    /// Screen reader name: filename + status for accessibility.
    /// </summary>
    public string AutomationName => string.IsNullOrEmpty(NewFileName) || NewFileName == OriginalFileName
        ? $"{OriginalFileName}, {MediaType}, no match"
        : $"{OriginalFileName} → {NewFileName}, {MediaType}, {MatchConfidence:P0} confidence";

    /// <summary>
    /// Screen reader name for the selection checkbox.
    /// </summary>
    public string SelectionAutomationName => $"Select {OriginalFileName}";

    /// <summary>Gets the identity, provider, and identifier shown for explicit review.</summary>
    public string MatchIdentityDisplay
    {
        get
        {
            if (string.IsNullOrWhiteSpace(MatchIdentity))
                return "No matched identity";

            var provider = string.IsNullOrWhiteSpace(ProviderId)
                ? ProviderSource
                : $"{ProviderSource} #{ProviderId}";

            return string.IsNullOrWhiteSpace(provider)
                ? MatchIdentity
                : $"{MatchIdentity} · {provider}";
        }
    }

    partial void OnNewFileNameChanged(string value) =>
        OnPropertyChanged(nameof(PreviewDestination));

    partial void OnNewFolderChanged(string value) =>
        OnPropertyChanged(nameof(PreviewDestination));

    partial void OnFilePathChanged(string value) =>
        OnPropertyChanged(nameof(PreviewDestination));

    partial void OnMatchIdentityChanged(string value) =>
        OnPropertyChanged(nameof(MatchIdentityDisplay));

    partial void OnProviderSourceChanged(string value) =>
        OnPropertyChanged(nameof(MatchIdentityDisplay));

    partial void OnProviderIdChanged(string value) =>
        OnPropertyChanged(nameof(MatchIdentityDisplay));
}
