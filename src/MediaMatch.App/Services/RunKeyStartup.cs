using System.Runtime.Versioning;
using Microsoft.Win32;

namespace MediaMatch.App.Services;

/// <summary>
/// Starts the app with Windows through the current user's Run key. The Store edition uses the startup
/// task in its package manifest instead.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class RunKeyStartup(string appPath, string registryRoot = "Software") : IStartupRegistration
{
    /// <summary>The argument that opens the app minimized.</summary>
    internal const string Argument = "--minimized";

    private const string ValueName = "MediaMatch";

    private readonly string _runKey = $@"{registryRoot}\Microsoft\Windows\CurrentVersion\Run";

    // Task Manager and Windows Settings keep the user's choice here: an odd first byte means off.
    private readonly string _approvedKey =
        $@"{registryRoot}\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private string Command => $"\"{appPath}\" {Argument}";

    public static RunKeyStartup ForCurrentApp() => new(
        Environment.ProcessPath ?? throw new InvalidOperationException("The app path is unknown."));

    public Task<StartupState> GetAsync() => Task.FromResult(Get());

    public Task<StartupState> SetAsync(bool on)
    {
        if (on)
        {
            using var key = Registry.CurrentUser.CreateSubKey(_runKey);
            key.SetValue(ValueName, Command);
        }
        else
        {
            Remove();
        }

        return Task.FromResult(Get());
    }

    /// <summary>Removes the entry, unless it starts another copy of the app.</summary>
    public void Remove()
    {
        if (!IsRegistered())
            return;
        using var key = Registry.CurrentUser.OpenSubKey(_runKey, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    private StartupState Get()
    {
        if (!IsRegistered())
            return StartupState.Off;
        using var approved = Registry.CurrentUser.OpenSubKey(_approvedKey);
        return approved?.GetValue(ValueName) is byte[] { Length: > 0 } choice && (choice[0] & 1) == 1
            ? StartupState.TurnedOffInWindows
            : StartupState.On;
    }

    private bool IsRegistered()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_runKey);
        return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
    }
}
