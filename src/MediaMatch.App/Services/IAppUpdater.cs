namespace MediaMatch.App.Services;

/// <summary>Where the app's own update stands.</summary>
public enum AppUpdateState
{
    /// <summary>No update was asked for.</summary>
    None,

    /// <summary>The update is being downloaded and checked. The running version is unchanged.</summary>
    Downloading,

    /// <summary>The update is complete on disk and waits for a restart.</summary>
    Ready
}

/// <summary>What happened when the user asked to restart into the update.</summary>
public enum AppRestartResult
{
    /// <summary>The updater waits for this process to end.</summary>
    Restarting,

    /// <summary>A file operation is still running.</summary>
    Busy,

    /// <summary>Another window of this copy is open, and the updater would end it.</summary>
    OtherWindowsOpen
}

/// <summary>Updates this copy of the app when the user asks. The Store edition has none.</summary>
public interface IAppUpdater
{
    /// <summary>Gets a value indicating whether this copy can replace itself.</summary>
    bool IsSupported { get; }

    AppUpdateState State { get; }

    /// <summary>Gets the version that is being downloaded or is ready.</summary>
    string? Version { get; }

    /// <summary>Gets the download progress, from 0 to 100.</summary>
    int Progress { get; }

    /// <summary>Occurs on any thread when the state or the progress changes.</summary>
    event Action? Changed;

    /// <summary>Downloads the newest version. The running version stays as it is until a restart.</summary>
    /// <exception cref="OperationCanceledException">The user cancelled the download.</exception>
    Task DownloadAsync();

    void CancelDownload();

    /// <summary>Starts the updater and closes the app, unless that could interrupt something.</summary>
    Task<AppRestartResult> RestartAsync();
}
