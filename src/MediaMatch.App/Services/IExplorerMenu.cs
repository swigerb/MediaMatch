namespace MediaMatch.App.Services;

/// <summary>Turns the classic File Explorer menu on or off for this copy of the app.</summary>
public interface IExplorerMenu
{
    /// <summary>Gets a value indicating whether this build ships the menu.</summary>
    bool IsAvailable { get; }

    /// <summary>Gets a value indicating whether the menu opens this copy of the app.</summary>
    bool IsEnabled { get; }

    void Enable();

    void Disable();
}
