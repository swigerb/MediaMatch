using System.Text.Json;
using MediaMatch.Core.Configuration;

namespace MediaMatch.CLI.Infrastructure;

internal sealed record LegacyCliConfigurationRecoveryEntry(
    string RecoveryFile,
    string Key,
    string NormalizedKey,
    bool Supported,
    bool Secret,
    string Value);

internal static class LegacyCliConfigurationRecovery
{
    public static async Task<IReadOnlyList<LegacyCliConfigurationRecoveryEntry>> ReadAsync(
        ISettingsEncryption encryption,
        CliPaths paths,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encryption);
        ArgumentNullException.ThrowIfNull(paths);

        if (!Directory.Exists(paths.SettingsDirectory))
            return [];

        var entries = new List<LegacyCliConfigurationRecoveryEntry>();
        foreach (var recoveryFile in Directory
            .EnumerateFiles(paths.SettingsDirectory, "config.json.*.recovery.json")
            .OrderBy(File.GetLastWriteTimeUtc))
        {
            string documentText;
            try
            {
                documentText = await File.ReadAllTextAsync(recoveryFile, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new SettingsPersistenceException(
                    $"Legacy configuration recovery could not be read safely from '{recoveryFile}'.",
                    ex);
            }

            var values = DecryptValues(encryption, recoveryFile, documentText);
            foreach (var (key, value) in values.OrderBy(
                pair => pair.Key,
                StringComparer.OrdinalIgnoreCase))
            {
                var normalized = CliConfigurationKeys.Normalize(key);
                var supported = CliConfigurationKeys.All.Contains(
                    normalized,
                    StringComparer.OrdinalIgnoreCase);
                entries.Add(new(
                    recoveryFile,
                    key,
                    normalized,
                    supported,
                    !supported || CliConfigurationKeys.IsSecret(normalized),
                    value));
            }
        }

        return entries;
    }

    private static Dictionary<string, string> DecryptValues(
        ISettingsEncryption encryption,
        string recoveryFile,
        string documentText)
    {
        try
        {
            using var document = JsonDocument.Parse(documentText);
            var format = document.RootElement.GetProperty("format").GetString();
            if (!string.Equals(
                    format,
                    "mediamatch-legacy-config-recovery-v1",
                    StringComparison.Ordinal))
                throw new JsonException("Unknown recovery format.");

            var payload = document.RootElement.GetProperty("payload").GetString()
                ?? throw new JsonException("Recovery payload is missing.");
            return JsonSerializer.Deserialize<Dictionary<string, string>>(
                    encryption.Decrypt(payload))
                ?? throw new JsonException("Recovery values are missing.");
        }
        catch (Exception ex) when (ex is
            JsonException or
            FormatException or
            System.Security.Cryptography.CryptographicException)
        {
            throw new SettingsPersistenceException(
                $"Legacy configuration recovery could not be read safely from '{recoveryFile}'.",
                ex);
        }
    }
}
