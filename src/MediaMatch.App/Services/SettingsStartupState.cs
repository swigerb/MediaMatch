using MediaMatch.Core.Configuration;

namespace MediaMatch.App.Services;

internal sealed record SettingsStartupState(
    AppSettings Settings,
    SettingsPersistenceException? LoadError,
    string? CredentialRecoveryArchivePath = null)
{
    public bool LoadFailed => LoadError is not null;
    public bool CredentialRecoveryOccurred =>
        !string.IsNullOrWhiteSpace(CredentialRecoveryArchivePath);
}

internal static class SettingsStartupLoader
{
    public static SettingsStartupState Load(ISettingsRepository repository)
    {
        try
        {
            var settings = repository.LoadAsync().GetAwaiter().GetResult();
            return new SettingsStartupState(
                settings,
                null,
                GetCredentialRecoveryArchivePath(repository));
        }
        catch (SettingsPersistenceException ex)
        {
            return new SettingsStartupState(
                new AppSettings(),
                ex,
                GetCredentialRecoveryArchivePath(repository));
        }
    }

    private static string? GetCredentialRecoveryArchivePath(
        ISettingsRepository repository) =>
        (repository as ICredentialRecoveryState)?
            .CredentialRecoveryArchivePath;
}
