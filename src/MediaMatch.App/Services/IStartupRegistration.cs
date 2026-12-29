namespace MediaMatch.App.Services;

/// <summary>Whether Windows starts the app when the user signs in.</summary>
public enum StartupState
{
    Off,
    On,

    /// <summary>The user or an organization turned it off in Windows, and only Windows can turn it on again.</summary>
    TurnedOffInWindows
}

/// <summary>Turns starting the app with Windows on or off for the current user.</summary>
public interface IStartupRegistration
{
    Task<StartupState> GetAsync();

    /// <summary>Changes the registration and returns what Windows made of it.</summary>
    Task<StartupState> SetAsync(bool on);
}
