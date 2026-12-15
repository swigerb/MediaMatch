using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;

namespace MediaMatch.Commands;

/// <summary>Host-neutral command orchestration for the shared local IMDb index engine.</summary>
public sealed class LocalImdbIndexCommandService
{
    private readonly ILocalImdbIndexService _index;
    private readonly ISettingsRepository _settingsRepository;
    private readonly ILiveSettingsService _liveSettings;

    public LocalImdbIndexCommandService(
        ILocalImdbIndexService index,
        ISettingsRepository settingsRepository,
        ILiveSettingsService liveSettings)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(settingsRepository);
        ArgumentNullException.ThrowIfNull(liveSettings);
        _index = index;
        _settingsRepository = settingsRepository;
        _liveSettings = liveSettings;
    }

    public async Task<CommandExecutionResult> StatusAsync(
        CancellationToken ct = default)
    {
        var status = await _index.GetStatusAsync(ct).ConfigureAwait(false);
        return CommandExecutionResult.SuccessWithItems(
            "index status",
            status,
            status.IsInstalled
                ? $"Installed: {status.TitleCount:N0} titles, updated {status.LastUpdatedUtc:yyyy-MM-dd}, {FormatBytes(status.SizeBytes)}."
                : "Not installed.");
    }

    public async Task<CommandExecutionResult> UpdateAsync(
        bool includeTv,
        bool acceptTerms,
        IProgress<LocalImdbIndexProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!acceptTerms)
        {
            return CommandExecutionResult.Failure(
                "index update",
                $"{LocalImdbIndexTerms.Notice} Pass --accept-terms to continue.",
                MediaMatchExitCodes.UsageOrConfiguration);
        }

        try
        {
            var existing = await _settingsRepository
                .LoadAsync(ct)
                .ConfigureAwait(false);
            var status = await _index
                .UpdateAsync(
                    new LocalImdbIndexOptions(
                        includeTv,
                        existing.Metadata.LocalImdbIndex.IncludeAdult),
                    acceptTerms: true,
                    progress,
                    ct)
                .ConfigureAwait(false);
            await _settingsRepository.UpdateAsync(
                    settings =>
                    {
                        settings.Metadata.LocalImdbIndex.Enabled = true;
                        settings.Metadata.LocalImdbIndex.IncludeTv = includeTv;
                    },
                    ct)
                .ConfigureAwait(false);
            await _liveSettings.ApplySavedAsync(ct).ConfigureAwait(false);
            return CommandExecutionResult.SuccessWithItems(
                "index update",
                status,
                $"{LocalImdbIndexTerms.Notice}\nInstalled {status.TitleCount:N0} titles. " +
                "Automatic local IMDb matching is enabled.");
        }
        catch (LocalImdbTermsNotAcceptedException ex)
        {
            return CommandExecutionResult.Failure(
                "index update",
                ex.Message,
                MediaMatchExitCodes.UsageOrConfiguration);
        }
    }

    public async Task<CommandExecutionResult> RemoveAsync(
        CancellationToken ct = default)
    {
        await _index.RemoveAsync(ct).ConfigureAwait(false);
        await _settingsRepository.UpdateAsync(
                settings => settings.Metadata.LocalImdbIndex.Enabled = false,
                ct)
            .ConfigureAwait(false);
        await _liveSettings.ApplySavedAsync(ct).ConfigureAwait(false);
        return CommandExecutionResult.SuccessWithItems(
            "index remove",
            new { Removed = true },
            "Local IMDb index removed. Automatic local IMDb matching is disabled.");
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1_000 && unit < units.Length - 1)
        {
            value /= 1_000;
            unit++;
        }
        return $"{value:0.##} {units[unit]}";
    }
}
