using MediaMatch.Core.Configuration;

namespace MediaMatch.App.Services;

/// <summary>Gates settings reads on pending instant-apply preference writes.</summary>
internal sealed class CoordinatedSettingsRepository :
    ISettingsRepository,
    ICredentialRecoveryState
{
    private readonly ISettingsRepository _inner;
    private readonly SettingsPersistenceCoordinator _coordinator;
    private readonly ICredentialRecoveryState? _credentialRecovery;

    public CoordinatedSettingsRepository(
        ISettingsRepository inner,
        SettingsPersistenceCoordinator coordinator)
    {
        _inner = inner;
        _coordinator = coordinator;
        _credentialRecovery = inner as ICredentialRecoveryState;
    }

    public string? CredentialRecoveryArchivePath =>
        _credentialRecovery?.CredentialRecoveryArchivePath;

    public void ClearCredentialRecovery() =>
        _credentialRecovery?.ClearCredentialRecovery();

    public async Task<AppSettings> LoadAsync(
        CancellationToken ct = default)
    {
        await _coordinator.FlushAsync().ConfigureAwait(false);
        return await _inner.LoadAsync(ct).ConfigureAwait(false);
    }

    public Task SaveAsync(
        AppSettings settings,
        CancellationToken ct = default) =>
        _inner.SaveAsync(settings, ct);

    public Task UpdateAsync(
        Action<AppSettings> update,
        CancellationToken ct = default) =>
        _inner.UpdateAsync(update, ct);

    public bool SettingsFileExists() => _inner.SettingsFileExists();
}
