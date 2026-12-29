using MediaMatch.Core.Enums;

namespace MediaMatch.Core.Configuration;

/// <summary>Settings of the watched folder, where new files are matched and queued for review.</summary>
public sealed class FolderWatchSettings
{
    /// <summary>Gets or sets a value indicating whether the folder is watched while the app is open.</summary>
    public bool Enabled { get; set; }

    /// <summary>Gets or sets the full path of the watched folder.</summary>
    public string Folder { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether confident matches are renamed without a review.</summary>
    public bool RenameAutomatically { get; set; }

    /// <summary>Gets or sets what an automatic rename does with the file: move, copy or hard link.</summary>
    public RenameAction Action { get; set; } = RenameAction.Move;
}
