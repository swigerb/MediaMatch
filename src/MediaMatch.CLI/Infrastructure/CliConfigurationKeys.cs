using MediaMatch.Commands;
using MediaMatch.Core.Configuration;

namespace MediaMatch.CLI.Infrastructure;

/// <summary>Compatibility facade for the shared command configuration schema.</summary>
internal static class CliConfigurationKeys
{
    public static IReadOnlyList<string> All => CommandConfigurationKeys.All;

    public static bool IsSecret(string key) => CommandConfigurationKeys.IsSecret(key);

    public static string Get(AppSettings settings, string key) =>
        CommandConfigurationKeys.Get(settings, key);

    public static void Set(AppSettings settings, string key, string value) =>
        CommandConfigurationKeys.Set(settings, key, value);

    public static string Normalize(string key) => CommandConfigurationKeys.Normalize(key);
}
