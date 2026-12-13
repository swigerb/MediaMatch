using System.Text.Json;
using MediaMatch.Core.Configuration;

namespace MediaMatch.CLI.Infrastructure;

/// <summary>Migrates the legacy plaintext CLI dictionary into typed settings.</summary>
internal static class LegacyCliConfigurationMigrator
{
    private static readonly JsonSerializerOptions RecoveryOptions = new()
    {
        WriteIndented = true
    };

    /// <summary>Migrates supported values and encrypts unresolved entries before removing plaintext.</summary>
    public static async Task<bool> MigrateAsync(
        ISettingsRepository repository,
        ISettingsEncryption encryption,
        string legacyPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(encryption);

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

        var typedStoreExisted = repository.SettingsFileExists();
        var settings = await repository.LoadAsync(cancellationToken).ConfigureAwait(false);
        var migrated = new List<string>();
        var unchanged = new List<string>();
        var retained = new Dictionary<string, string>(StringComparer.Ordinal);
        var retainedOutcomes = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (rawKey, value) in legacy)
        {
            var key = CliConfigurationKeys.Normalize(rawKey);
            if (!CliConfigurationKeys.All.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                retained.Add(rawKey, value);
                retainedOutcomes.Add($"{rawKey} (unsupported)");
                continue;
            }

            if (!seen.Add(key))
            {
                retained.Add(rawKey, value);
                retainedOutcomes.Add($"{rawKey} (duplicate alias)");
                continue;
            }

            var current = CliConfigurationKeys.Get(settings, key);
            if (typedStoreExisted &&
                !string.IsNullOrWhiteSpace(current) &&
                !string.Equals(current, value, StringComparison.Ordinal))
            {
                retained.Add(rawKey, value);
                retainedOutcomes.Add($"{rawKey} (conflicts with typed {key})");
                continue;
            }

            if (string.Equals(current, value, StringComparison.Ordinal))
            {
                unchanged.Add(rawKey);
                continue;
            }

            try
            {
                CliConfigurationKeys.Set(settings, key, value);
                migrated.Add(rawKey);
            }
            catch (ArgumentException)
            {
                retained.Add(rawKey, value);
                retainedOutcomes.Add($"{rawKey} (invalid value)");
            }
        }

        if (migrated.Count > 0)
            await repository.SaveAsync(settings, cancellationToken).ConfigureAwait(false);

        string? recoveryPath = null;
        if (retained.Count > 0)
            recoveryPath = await WriteRecoveryAsync(
                encryption,
                legacyPath,
                retained,
                cancellationToken).ConfigureAwait(false);

        File.Delete(legacyPath);

        var migratedKeys = migrated.Count == 0
            ? "none"
            : string.Join(", ", migrated.Order(StringComparer.OrdinalIgnoreCase));
        var unchangedKeys = unchanged.Count == 0
            ? "none"
            : string.Join(", ", unchanged.Order(StringComparer.OrdinalIgnoreCase));
        Console.Error.WriteLine(
            $"Legacy CLI migration: migrated {migrated.Count} key(s) [{migratedKeys}]; " +
            $"already current {unchanged.Count} key(s) [{unchangedKeys}].");
        if (recoveryPath is not null)
        {
            Console.Error.WriteLine(
                $"Preserved {retained.Count} unresolved key(s) in encrypted recovery '{recoveryPath}': " +
                $"{string.Join(", ", retainedOutcomes.Order(StringComparer.OrdinalIgnoreCase))}. " +
                "No legacy values were written to logs.");
        }
        Console.Error.WriteLine("Removed the plaintext legacy config.json after safe migration processing.");

        return true;
    }

    private static async Task<string> WriteRecoveryAsync(
        ISettingsEncryption encryption,
        string legacyPath,
        IReadOnlyDictionary<string, string> retained,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(legacyPath)
            ?? throw new SettingsPersistenceException("Legacy configuration path has no parent directory.");
        var recoveryPath = Path.Combine(
            directory,
            $"{Path.GetFileName(legacyPath)}.{Guid.NewGuid():N}.recovery.json");
        var plaintext = JsonSerializer.Serialize(retained, RecoveryOptions);
        var document = JsonSerializer.Serialize(new
        {
            format = "mediamatch-legacy-config-recovery-v1",
            payload = encryption.Encrypt(plaintext)
        }, RecoveryOptions);

        var tempPath = recoveryPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, document, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, recoveryPath, overwrite: false);
            return recoveryPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.Security.Cryptography.CryptographicException)
        {
            throw new SettingsPersistenceException(
                $"Unresolved legacy configuration could not be preserved safely at '{recoveryPath}'. " +
                "The plaintext legacy file remains available.",
                ex);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }
}
