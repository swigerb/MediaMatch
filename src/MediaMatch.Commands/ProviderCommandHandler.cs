using MediaMatch.Application.Metadata;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;

namespace MediaMatch.Commands;

/// <summary>Executes shared provider diagnostics commands for every command host.</summary>
public sealed class ProviderCommandHandler
{
    private readonly IMediaProviderRegistry _registry;
    private readonly IProviderCacheStatistics? _cacheStatistics;
    private readonly IProviderKeyValidator? _keyValidator;
    private readonly ISecureCredentialStore? _credentialStore;

    public ProviderCommandHandler(
        IMediaProviderRegistry registry,
        IProviderCacheStatistics? cacheStatistics = null,
        IProviderKeyValidator? keyValidator = null,
        ISecureCredentialStore? credentialStore = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
        _cacheStatistics = cacheStatistics;
        _keyValidator = keyValidator;
        _credentialStore = credentialStore;
    }

    public async Task<CommandExecutionResult> ListAsync(
        CommandOutputOptions output,
        CommandEventWriter writer,
        CancellationToken ct = default)
    {
        var cache = _cacheStatistics is null
            ? new ProviderCacheStatistics(
                new Dictionary<string, ProviderCacheEntryStatistics>(
                    StringComparer.OrdinalIgnoreCase))
            : await _cacheStatistics.GetProviderStatisticsAsync(ct).ConfigureAwait(false);
        var items = _registry.Providers
            .OrderBy(provider => provider.Id, StringComparer.Ordinal)
            .Select(provider => CreateListItem(provider, cache.ByProvider))
            .ToList();

        if (output.Format == CommandOutputFormat.Table && !output.Quiet)
        {
            foreach (var item in items)
            {
                var kinds = string.Join(',', item.SupportedKinds);
                var tier = item.Tier3Position?.ToString() ?? "-";
                var hint = string.IsNullOrWhiteSpace(item.ConfigurationHint)
                    ? string.Empty
                    : $" {item.ConfigurationHint}";
                await writer.WriteMessageAsync(
                    $"{item.Id}\t{item.DisplayName}\t{kinds}\t{item.AuthMode}\t" +
                    $"{(item.Configured ? "configured" : "not configured")}\t" +
                    $"tier3={tier}\tcache={item.CacheEntries} entries/{item.CacheBytes} bytes" +
                    hint,
                    cancellationToken: ct).ConfigureAwait(false);
            }
        }

        return CommandExecutionResult.SuccessWithItems(
            "providers list",
            items,
            items.Count == 0 ? "No metadata providers are registered." : null);
    }

    public async Task<CommandExecutionResult> TestAsync(
        string providerId,
        CommandOutputOptions output,
        CommandEventWriter writer,
        CancellationToken ct = default)
    {
        var provider = _registry.Find(providerId);
        if (provider is null)
        {
            var validIds = string.Join(
                ", ",
                _registry.Providers
                    .Select(candidate => candidate.Id)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.Ordinal));
            return Failure(
                $"Provider is not registered. Valid IDs: {validIds}.",
                MediaMatchExitCodes.UsageOrConfiguration);
        }

        if (provider.AuthMode == ProviderAuthMode.Keyless)
            return await WriteTestResultAsync(
                provider,
                provider.IsConfigured,
                provider.IsConfigured
                    ? "ready"
                    : "not-ready",
                provider.IsConfigured
                    ? $"{provider.DisplayName} is ready; no network request is required."
                    : $"{provider.DisplayName} is not ready.",
                output,
                writer,
                ct).ConfigureAwait(false);

        if (provider.AuthMode == ProviderAuthMode.LocalIndex)
        {
            var ready = provider.IsConfigured;
            return await WriteTestResultAsync(
                provider,
                ready,
                ready ? "ready" : "not-ready",
                ready
                    ? $"{provider.DisplayName} is ready; no network request is required."
                    : GetConfigurationHint(provider),
                output,
                writer,
                ct,
                ready ? MediaMatchExitCodes.Success : MediaMatchExitCodes.UsageOrConfiguration)
                .ConfigureAwait(false);
        }

        if (!provider.IsConfigured)
            return await WriteTestResultAsync(
                provider,
                false,
                "not-configured",
                GetConfigurationHint(provider),
                output,
                writer,
                ct,
                MediaMatchExitCodes.UsageOrConfiguration).ConfigureAwait(false);

        if (_credentialStore is null || _keyValidator is null)
        {
            return await WriteTestResultAsync(
                provider,
                false,
                "unavailable",
                "Provider credential testing is unavailable on this host.",
                output,
                writer,
                ct,
                MediaMatchExitCodes.OperationalFailure).ConfigureAwait(false);
        }

        var credentials = await _credentialStore.LoadAsync(ct).ConfigureAwait(false);
        if (!TryGetCredential(provider.Id, credentials, out var credential, out var secondary))
        {
            return await WriteTestResultAsync(
                provider,
                false,
                "not-configured",
                GetConfigurationHint(provider),
                output,
                writer,
                ct,
                MediaMatchExitCodes.UsageOrConfiguration).ConfigureAwait(false);
        }

        var validation = await _keyValidator
            .ValidateAsync(provider.Id, credential, secondary, ct)
            .ConfigureAwait(false);
        var (status, message, exitCode) = validation.Status switch
        {
            ProviderKeyValidationStatus.Valid =>
                ("valid", "Credential is valid.", MediaMatchExitCodes.Success),
            ProviderKeyValidationStatus.InvalidKey =>
                ("invalid", "Credential is invalid.", MediaMatchExitCodes.OperationalFailure),
            _ =>
                ("unavailable", "Provider validation is currently unavailable.", MediaMatchExitCodes.OperationalFailure)
        };
        return await WriteTestResultAsync(
            provider,
            validation.Status == ProviderKeyValidationStatus.Valid,
            status,
            message,
            output,
            writer,
            ct,
            exitCode).ConfigureAwait(false);
    }

    private static ProviderListItem CreateListItem(
        IMediaMetadataProvider provider,
        IReadOnlyDictionary<string, ProviderCacheEntryStatistics> cache)
    {
        var positions = ProviderResolutionOrder.GetTier3Positions(
            provider.Id,
            provider.SupportedKinds);
        cache.TryGetValue(provider.Id, out var providerCache);
        var supportedKinds = GetSupportedKinds(provider.SupportedKinds);
        return new ProviderListItem(
            provider.Id,
            provider.DisplayName,
            supportedKinds,
            GetAuthMode(provider.AuthMode),
            provider.IsConfigured,
            provider.IsConfigured ? "configured" : "not-configured",
            positions.Count == 0 ? null : positions.Values.Min(),
            positions,
            providerCache?.EntryCount ?? 0,
            providerCache?.TotalBytes ?? 0,
            provider.IsConfigured ? null : GetConfigurationHint(provider));
    }

    private static async Task<CommandExecutionResult> WriteTestResultAsync(
        IMediaMetadataProvider provider,
        bool ready,
        string status,
        string message,
        CommandOutputOptions output,
        CommandEventWriter writer,
        CancellationToken ct,
        int exitCode = MediaMatchExitCodes.Success)
    {
        var item = new ProviderTestItem(provider.Id, provider.DisplayName, ready, status, message);
        if (output.Format == CommandOutputFormat.Table && !output.Quiet)
        {
            await writer.WriteMessageAsync(
                $"{provider.DisplayName} ({provider.Id}): {message}",
                ready
                    ? CommandMessageSeverity.Success
                    : CommandMessageSeverity.Error,
                ct).ConfigureAwait(false);
        }

        var result = exitCode == MediaMatchExitCodes.Success
            ? CommandExecutionResult.SuccessWithItems(
                "providers test",
                new[] { item },
                message)
            : CommandExecutionResult.WithItems(
                "providers test",
                "error",
                exitCode,
                new[] { item },
                message);
        return output.Format == CommandOutputFormat.Table
            ? result with { HostRendered = true }
            : result;
    }

    private static CommandExecutionResult Failure(string message, int exitCode) =>
        CommandExecutionResult.Failure("providers test", message, exitCode);

    private static bool TryGetCredential(
        string providerId,
        IReadOnlyDictionary<string, string> credentials,
        out string credential,
        out string? secondary)
    {
        credential = string.Empty;
        secondary = providerId.Equals("tvdb", StringComparison.OrdinalIgnoreCase) &&
            credentials.TryGetValue(SecureCredentialKeys.TvdbPin, out var pin)
                ? pin
                : null;
        var key = providerId.ToLowerInvariant() switch
        {
            "tmdb" => SecureCredentialKeys.TmdbApiKey,
            "omdb" => SecureCredentialKeys.OmdbApiKey,
            "tvdb" => SecureCredentialKeys.TvdbApiKey,
            _ => null
        };
        return key is not null &&
            credentials.TryGetValue(key, out credential!) &&
            !string.IsNullOrWhiteSpace(credential);
    }

    private static string GetConfigurationHint(IMediaMetadataProvider provider) =>
        provider.AuthMode == ProviderAuthMode.LocalIndex
            ? provider.Id.Equals("imdb-local", StringComparison.OrdinalIgnoreCase)
                ? "(Download index in Settings)"
                : "Local provider is not ready."
            : "(Configure key in Settings)";

    private static string GetAuthMode(ProviderAuthMode mode) =>
        mode switch
        {
            ProviderAuthMode.ApiKey => "api-key",
            ProviderAuthMode.SubscriberPin => "subscriber-pin",
            ProviderAuthMode.LocalIndex => "local-index",
            _ => "keyless"
        };

    private static IReadOnlyList<string> GetSupportedKinds(MediaKinds kinds)
    {
        var values = new List<string>(3);
        if ((kinds & MediaKinds.Movie) != 0)
            values.Add("movie");
        if ((kinds & MediaKinds.TvEpisode) != 0)
            values.Add("tv");
        if ((kinds & MediaKinds.Anime) != 0)
            values.Add("anime");
        return values;
    }
}

public sealed record ProviderListItem(
    string Id,
    string DisplayName,
    IReadOnlyList<string> SupportedKinds,
    string AuthMode,
    bool Configured,
    string ConfigurationStatus,
    int? Tier3Position,
    IReadOnlyDictionary<string, int> Tier3Positions,
    long CacheEntries,
    long CacheBytes,
    string? ConfigurationHint);

public sealed record ProviderTestItem(
    string Id,
    string DisplayName,
    bool Ready,
    string Status,
    string Message);
