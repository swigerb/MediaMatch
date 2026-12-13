using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MediaMatch.Core.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Persistence;

/// <summary>
/// Reads and writes <see cref="AppSettings"/> to a JSON file at
/// %LOCALAPPDATA%/MediaMatch/settings.json.
/// Thread-safe via a <see cref="SemaphoreSlim"/>. Read and decrypt failures are
/// surfaced to callers so corrupt or locked settings are never replaced silently.
/// API key values are encrypted/decrypted on save/load via <see cref="ISettingsEncryption"/>.
/// </summary>
public sealed class SettingsRepository : ISettingsRepository, IDisposable
{
    private static readonly string DefaultSettingsDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MediaMatch");

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly ISettingsEncryption _encryption;
    private readonly ILogger<SettingsRepository> _logger;
    private readonly string _settingsDir;
    private readonly string _settingsPath;

    /// <summary>
    /// Initializes a new instance of the <see cref="SettingsRepository"/> class.
    /// </summary>
    /// <param name="encryption">The encryption service used to protect API key values.</param>
    /// <param name="settingsDirectory">
    /// Optional override for the directory containing settings.json. Defaults to
    /// %LOCALAPPDATA%/MediaMatch. Used by tests to isolate file I/O.
    /// </param>
    /// <param name="logger">Optional logger for diagnostics; defaults to <see cref="NullLogger{T}"/>.</param>
    public SettingsRepository(
        ISettingsEncryption encryption,
        string? settingsDirectory = null,
        ILogger<SettingsRepository>? logger = null)
    {
        _encryption = encryption;
        _settingsDir = settingsDirectory ?? DefaultSettingsDir;
        _settingsPath = Path.Combine(_settingsDir, "settings.json");
        _logger = logger ?? NullLogger<SettingsRepository>.Instance;
    }

    /// <inheritdoc />
    public bool SettingsFileExists() => File.Exists(_settingsPath);

    /// <inheritdoc />
    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_settingsPath))
                return new AppSettings();

            var (_, settings) = await LoadDocumentAsync(ct).ConfigureAwait(false);
            return settings;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_settingsDir);
            JsonObject? existingDocument = null;
            if (File.Exists(_settingsPath))
                (existingDocument, _) = await LoadDocumentAsync(ct).ConfigureAwait(false);

            var clone = CloneSettings(settings);
            EncryptApiKeys(clone);
            var document = JsonSerializer.SerializeToNode(
                    clone,
                    SettingsJsonSerializerContext.Default.AppSettings) as JsonObject
                ?? throw new SettingsPersistenceException("Settings serialization produced no document.");

            if (existingDocument is not null)
                PreserveUnknownProperties(existingDocument, document);

            await WriteDocumentAtomicallyAsync(document, ct).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task UpdateAsync(Action<AppSettings> update, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_settingsDir);

            JsonObject? existingDocument = null;
            AppSettings before;
            if (File.Exists(_settingsPath))
                (existingDocument, before) = await LoadDocumentAsync(ct).ConfigureAwait(false);
            else
                before = new AppSettings();

            var updated = CloneSettings(before);
            update(updated);

            var beforeNode = JsonSerializer.SerializeToNode(
                    before,
                    SettingsJsonSerializerContext.Default.AppSettings) as JsonObject
                ?? throw new SettingsPersistenceException("Could not serialize current settings.");
            var updatedNode = JsonSerializer.SerializeToNode(
                    updated,
                    SettingsJsonSerializerContext.Default.AppSettings) as JsonObject
                ?? throw new SettingsPersistenceException("Could not serialize updated settings.");

            var encrypted = CloneSettings(updated);
            EncryptApiKeys(encrypted);
            var encryptedNode = JsonSerializer.SerializeToNode(
                    encrypted,
                    SettingsJsonSerializerContext.Default.AppSettings) as JsonObject
                ?? throw new SettingsPersistenceException("Could not serialize encrypted settings.");

            var document = existingDocument ?? new JsonObject();
            ApplyChangedProperties(document, beforeNode, updatedNode, encryptedNode);
            await WriteDocumentAtomicallyAsync(document, ct).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    private void EncryptApiKeys(AppSettings settings)
    {
        var keys = settings.ApiKeys;
        keys.TmdbApiKey = _encryption.Encrypt(keys.TmdbApiKey);
        keys.TvdbApiKey = _encryption.Encrypt(keys.TvdbApiKey);
        keys.OpenSubtitlesApiKey = _encryption.Encrypt(keys.OpenSubtitlesApiKey);
        keys.AcoustIdApiKey = _encryption.Encrypt(keys.AcoustIdApiKey);

        settings.Plex.Token = _encryption.Encrypt(settings.Plex.Token);
        settings.Jellyfin.ApiKey = _encryption.Encrypt(settings.Jellyfin.ApiKey);

        var llm = settings.LlmSettings;
        llm.OpenAiApiKey = _encryption.Encrypt(llm.OpenAiApiKey);
        llm.AzureOpenAiApiKey = _encryption.Encrypt(llm.AzureOpenAiApiKey);
    }

    private void DecryptApiKeys(AppSettings settings)
    {
        var keys = settings.ApiKeys;
        keys.TmdbApiKey = SafeDecrypt(keys.TmdbApiKey, nameof(keys.TmdbApiKey));
        keys.TvdbApiKey = SafeDecrypt(keys.TvdbApiKey, nameof(keys.TvdbApiKey));
        keys.OpenSubtitlesApiKey = SafeDecrypt(keys.OpenSubtitlesApiKey, nameof(keys.OpenSubtitlesApiKey));
        keys.AcoustIdApiKey = SafeDecrypt(keys.AcoustIdApiKey, nameof(keys.AcoustIdApiKey));

        settings.Plex.Token = SafeDecrypt(settings.Plex.Token, "Plex.Token");
        settings.Jellyfin.ApiKey = SafeDecrypt(settings.Jellyfin.ApiKey, "Jellyfin.ApiKey");

        var llm = settings.LlmSettings;
        llm.OpenAiApiKey = SafeDecrypt(llm.OpenAiApiKey, nameof(llm.OpenAiApiKey));
        llm.AzureOpenAiApiKey = SafeDecrypt(llm.AzureOpenAiApiKey, nameof(llm.AzureOpenAiApiKey));
    }

    private string SafeDecrypt(string cipherText, string fieldName)
    {
        try
        {
            return _encryption.Decrypt(cipherText);
        }
        catch (Exception ex) when (ex is
            FormatException or
            System.Security.Cryptography.CryptographicException)
        {
            _logger.LogError(ex, "Encrypted setting {Field} could not be decrypted", fieldName);
            throw new SettingsPersistenceException(
                $"Encrypted setting '{fieldName}' could not be decrypted.",
                ex);
        }
    }

    private async Task<(JsonObject Document, AppSettings Settings)> LoadDocumentAsync(
        CancellationToken ct)
    {
        try
        {
            var stream = new FileStream(
                _settingsPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            await using (stream.ConfigureAwait(false))
            {
                var document = await JsonNode.ParseAsync(
                    stream,
                    cancellationToken: ct).ConfigureAwait(false) as JsonObject
                    ?? throw new JsonException("Settings document must be a JSON object.");
                var settings = document.Deserialize(
                        SettingsJsonSerializerContext.Default.AppSettings)
                    ?? throw new JsonException("Settings document could not be deserialized.");

                DecryptApiKeys(settings);
                return (document, settings);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SettingsPersistenceException)
        {
            throw;
        }
        catch (Exception ex) when (ex is
            JsonException or
            IOException or
            UnauthorizedAccessException)
        {
            throw new SettingsPersistenceException(
                $"Settings could not be read safely from '{_settingsPath}'.",
                ex);
        }
    }

    private async Task WriteDocumentAtomicallyAsync(JsonObject document, CancellationToken ct)
    {
        var tempPath = _settingsPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);
            await using (stream.ConfigureAwait(false))
            {
                await using var writer = new Utf8JsonWriter(
                    stream,
                    new JsonWriterOptions { Indented = true });
                document.WriteTo(writer);
                await writer.FlushAsync(ct).ConfigureAwait(false);
            }

            File.Move(tempPath, _settingsPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private static void PreserveUnknownProperties(JsonObject existing, JsonObject replacement)
    {
        foreach (var (name, existingValue) in existing)
        {
            if (existingValue is null)
                continue;

            if (!replacement.TryGetPropertyValue(name, out var replacementValue))
            {
                replacement[name] = existingValue.DeepClone();
                continue;
            }

            if (existingValue is JsonObject existingObject &&
                replacementValue is JsonObject replacementObject)
                PreserveUnknownProperties(existingObject, replacementObject);
        }
    }

    private static void ApplyChangedProperties(
        JsonObject target,
        JsonObject before,
        JsonObject updated,
        JsonObject encryptedUpdated)
    {
        foreach (var (name, updatedValue) in updated)
        {
            var hadBefore = before.TryGetPropertyValue(name, out var beforeValue);
            if (hadBefore && JsonNode.DeepEquals(beforeValue, updatedValue))
                continue;

            if (beforeValue is JsonObject beforeObject &&
                updatedValue is JsonObject updatedObject &&
                encryptedUpdated[name] is JsonObject encryptedObject)
            {
                if (target[name] is not JsonObject targetObject)
                {
                    target[name] = new JsonObject();
                    targetObject = (JsonObject)target[name]!;
                }

                ApplyChangedProperties(targetObject, beforeObject, updatedObject, encryptedObject);
                continue;
            }

            if (encryptedUpdated.TryGetPropertyValue(name, out var encryptedValue))
                target[name] = encryptedValue?.DeepClone();
        }

        foreach (var name in before.Select(pair => pair.Key))
        {
            if (!updated.ContainsKey(name))
                target.Remove(name);
        }
    }

    private static AppSettings CloneSettings(AppSettings source)
    {
        var json = JsonSerializer.Serialize(
            source,
            SettingsJsonSerializerContext.Default.AppSettings);
        return JsonSerializer.Deserialize(
            json,
            SettingsJsonSerializerContext.Default.AppSettings) ?? new AppSettings();
    }

    /// <inheritdoc />
    public void Dispose() => _lock.Dispose();
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppSettings))]
internal partial class SettingsJsonSerializerContext : JsonSerializerContext;
