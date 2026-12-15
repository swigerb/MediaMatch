using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaMatch.Core.Models;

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

    /// <summary>Gets the stable hashed persistence key for this entry.</summary>
    public string GetStorageKey()
    {
        var keyMaterial = SerializeIdentity(
            Provider,
            Operation,
            Identity,
            Language,
            SchemaVersion);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(keyMaterial));
        return Convert.ToHexString(hash);
    }

    internal string GetFileName() => $"{GetStorageKey()}.json";

    internal static string SerializeEpisodeIdentity(
        int seriesId,
        SortOrder? sortOrder = null) =>
        sortOrder.HasValue
            ? SerializeIdentity(seriesId, sortOrder.Value)
            : seriesId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    internal static string SerializeIdentity(params object?[] values)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var value in values)
            {
                switch (value)
                {
                    case null:
                        writer.WriteNullValue();
                        break;
                    case string text:
                        writer.WriteStringValue(text);
                        break;
                    case int number:
                        writer.WriteNumberValue(number);
                        break;
                    case long number:
                        writer.WriteNumberValue(number);
                        break;
                    case bool boolean:
                        writer.WriteBooleanValue(boolean);
                        break;
                    case Enum:
                        writer.WriteNumberValue(
                            Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    default:
                        throw new NotSupportedException(
                            $"Unsupported metadata cache identity part type: {value.GetType()}");
                }
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Determines whether a file name belongs to this cache format.</summary>
    public static bool IsOwnedEntryFileName(string fileName)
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
