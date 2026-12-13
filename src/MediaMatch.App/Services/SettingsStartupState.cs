using MediaMatch.Core.Configuration;

namespace MediaMatch.App.Services;

internal sealed record SettingsStartupState(
    AppSettings Settings,
    SettingsPersistenceException? LoadError)
{
    public bool LoadFailed => LoadError is not null;
}

internal static class SettingsStartupLoader
{
    public static SettingsStartupState Load(ISettingsRepository repository)
    {
        if (!repository.SettingsFileExists())
            return new SettingsStartupState(new AppSettings(), null);

        try
        {
            var settings = repository.LoadAsync().GetAwaiter().GetResult();
            return new SettingsStartupState(settings, null);
        }
        catch (SettingsPersistenceException ex)
        {
            return new SettingsStartupState(new AppSettings(), ex);
        }
    }
}
