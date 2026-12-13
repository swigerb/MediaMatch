using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MediaMatch.Infrastructure.Caching;

/// <summary>
/// Identifies a persisted metadata cache entry without including provider credentials.
/// </summary>
public sealed record MetadataCacheKey
{
    /// <summary>
    /// Initializes a new metadata cache key.
    /// </summary>
    /// <param name="provider">Stable provider name.</param>
    /// <param name="operation">Provider operation represented by the value.</param>
    /// <param name="identity">Logical request identity, excluding URLs and credentials.</param>
    /// <param name="language">Requested metadata language.</param>
    /// <param name="schemaVersion">Version of the persisted value schema.</param>
    public MetadataCacheKey(
        string provider,
        string operation,
        string identity,
        string language,
        string schemaVersion)
    {
        Provider = RequireValue(provider, nameof(provider));
        Operation = RequireValue(operation, nameof(operation));
        Identity = RequireValue(identity, nameof(identity));
        Language = RequireValue(language, nameof(language));
        SchemaVersion = RequireValue(schemaVersion, nameof(schemaVersion));
    }

    /// <summary>Gets the stable provider name.</summary>
    public string Provider { get; }

    /// <summary>Gets the provider operation.</summary>
    public string Operation { get; }

    /// <summary>Gets the logical request identity.</summary>
    public string Identity { get; }

    /// <summary>Gets the metadata language.</summary>
    public string Language { get; }

    /// <summary>Gets the persisted value schema version.</summary>
    public string SchemaVersion { get; }

    internal string GetFileName()
    {
        var keyMaterial = JsonSerializer.Serialize(
            new[] { Provider, Operation, Identity, Language, SchemaVersion });
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(keyMaterial));
        return $"{Convert.ToHexString(hash)}.json";
    }

    internal static bool IsOwnedEntryFileName(string fileName)
    {
        if (fileName.Length != 69 ||
            !fileName.EndsWith(".json", StringComparison.Ordinal))
        {
            return false;
        }

        for (var index = 0; index < 64; index++)
        {
            var character = fileName[index];
            if (character is not (>= '0' and <= '9') and not (>= 'A' and <= 'F'))
                return false;
        }

        return true;
    }

    private static string RequireValue(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        return value.Trim();
    }
}
