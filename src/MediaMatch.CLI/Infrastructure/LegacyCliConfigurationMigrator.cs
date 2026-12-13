using System.Text.Json;
using MediaMatch.Core.Configuration;

namespace MediaMatch.CLI.Infrastructure;

/// <summary>Migrates the legacy plaintext CLI dictionary into typed settings.</summary>
internal static class LegacyCliConfigurationMigrator
{
    /// <summary>Migrates supported values and removes the legacy file after a successful save.</summary>
    public static async Task<bool> MigrateAsync(
        ISettingsRepository repository,
        string legacyPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);

        if (!File.Exists(legacyPath))
            return false;

        Dictionary<string, string> legacy;
        try
        {
            await using var stream = new FileStream(
                legacyPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            legacy = await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(
                stream,
                cancellationToken: cancellationToken).ConfigureAwait(false)
                ?? throw new JsonException("Legacy configuration must contain a JSON object.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new SettingsPersistenceException(
                $"Legacy CLI configuration could not be migrated safely from '{legacyPath}'.",
                ex);
        }

        var normalized = legacy
            .ToDictionary(
                pair => CliConfigurationKeys.Normalize(pair.Key),
                pair => pair.Value,
                StringComparer.OrdinalIgnoreCase);
        var unsupported = normalized.Keys
            .Where(key => !CliConfigurationKeys.All.Contains(key, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        if (unsupported.Length > 0)
        {
            throw new SettingsPersistenceException(
                $"Legacy CLI configuration contains unsupported keys ({string.Join(", ", unsupported)}). " +
                "It was not modified.");
        }

        var typedStoreExisted = repository.SettingsFileExists();
        var settings = await repository.LoadAsync(cancellationToken).ConfigureAwait(false);
        foreach (var (key, value) in normalized)
        {
            var current = CliConfigurationKeys.Get(settings, key);
            if (!typedStoreExisted || string.IsNullOrWhiteSpace(current))
                CliConfigurationKeys.Set(settings, key, value);
        }

        await repository.SaveAsync(settings, cancellationToken).ConfigureAwait(false);
        File.Delete(legacyPath);
        Console.Error.WriteLine(
            $"Migrated legacy CLI configuration to settings.json ({normalized.Count} key(s)); " +
            "the plaintext config.json was removed.");
        return true;
    }
}
