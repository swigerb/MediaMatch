#if MEDIAMATCH_STORE
using Windows.ApplicationModel;

namespace MediaMatch.App.Services;

/// <summary>Starts the Store edition with Windows through the startup task in its package manifest.</summary>
internal sealed class StoreStartupTask : IStartupRegistration
{
    // Keep in sync with Package.appxmanifest.
    private const string TaskId = "MediaMatchStartup";

    public async Task<StartupState> GetAsync() => Describe((await StartupTask.GetAsync(TaskId)).State);

    public async Task<StartupState> SetAsync(bool on)
    {
        var task = await StartupTask.GetAsync(TaskId);
        if (on)
            return Describe(await task.RequestEnableAsync());
        task.Disable();
        return Describe(task.State);
    }

    private static StartupState Describe(StartupTaskState state) => state switch
    {
        StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy => StartupState.On,
        StartupTaskState.DisabledByUser or StartupTaskState.DisabledByPolicy => StartupState.TurnedOffInWindows,
        _ => StartupState.Off
    };
}
#endif
