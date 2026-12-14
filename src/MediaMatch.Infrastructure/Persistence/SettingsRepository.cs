using System.Diagnostics;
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
/// Thread-safe via a <see cref="SemaphoreSlim"/> and process-safe via an
/// exclusive lock file. Read and decrypt failures are surfaced to callers so
/// corrupt or locked settings are never replaced silently.
/// API key values are encrypted/decrypted on save/load via <see cref="ISettingsEncryption"/>.
/// </summary>
public sealed class SettingsRepository : ISettingsRepository, IDisposable
{
    private static readonly TimeSpan CrossProcessLockTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CrossProcessLockRetryDelay = TimeSpan.FromMilliseconds(25);
    private const string LegacyMoviePattern =
        "{Name} ({Year})/{Name} ({Year}){extension}";
    private const string LegacyEpisodePattern =
        "{SeriesName}/Season {Season}/{SeriesName} - S{Season:D2}E{Episode:D2} - {Title}{extension}";
    private static readonly string DefaultSettingsDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MediaMatch");

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly ISettingsEncryption _encryption;
    private readonly ILogger<SettingsRepository> _logger;
    private readonly string _settingsDir;
    private readonly string _settingsPath;
    private readonly string _settingsLockPath;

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
        _settingsLockPath = Path.Combine(_settingsDir, "settings.lock");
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
            await using var processLock = await AcquireCrossProcessLockAsync(ct).ConfigureAwait(false);
            if (!File.Exists(_settingsPath))
                return new AppSettings();

            var (document, settings, migrated) =
                await LoadDocumentAsync(ct).ConfigureAwait(false);
            if (migrated)
                await WriteDocumentAtomicallyAsync(document, ct).ConfigureAwait(false);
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
            await using var processLock = await AcquireCrossProcessLockAsync(ct).ConfigureAwait(false);
            JsonObject? existingDocument = null;
            if (File.Exists(_settingsPath))
                (existingDocument, _, _) = await LoadDocumentAsync(ct).ConfigureAwait(false);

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
            await using var processLock = await AcquireCrossProcessLockAsync(ct).ConfigureAwait(false);

            JsonObject? existingDocument = null;
            AppSettings before;
            if (File.Exists(_settingsPath))
                (existingDocument, before, _) =
                    await LoadDocumentAsync(ct).ConfigureAwait(false);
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
        try
        {
            var keys = settings.ApiKeys;
            keys.TmdbApiKey = _encryption.Encrypt(keys.TmdbApiKey);
            keys.OmdbApiKey = _encryption.Encrypt(keys.OmdbApiKey);
            keys.TvdbApiKey = _encryption.Encrypt(keys.TvdbApiKey);
            keys.TvdbPin = _encryption.Encrypt(keys.TvdbPin);
            keys.OpenSubtitlesApiKey = _encryption.Encrypt(keys.OpenSubtitlesApiKey);
            keys.AcoustIdApiKey = _encryption.Encrypt(keys.AcoustIdApiKey);

            settings.Plex.Token = _encryption.Encrypt(settings.Plex.Token);
            settings.Jellyfin.ApiKey = _encryption.Encrypt(settings.Jellyfin.ApiKey);

            var llm = settings.LlmSettings;
            llm.OpenAiApiKey = _encryption.Encrypt(llm.OpenAiApiKey);
            llm.AzureOpenAiApiKey = _encryption.Encrypt(llm.AzureOpenAiApiKey);
        }
        catch (Exception ex) when (ex is
            System.Security.Cryptography.CryptographicException or
            FormatException)
        {
            _logger.LogError(ex, "Settings credentials could not be encrypted");
            throw new SettingsPersistenceException(
                "Settings credentials could not be encrypted safely.",
                ex);
        }
    }

    private void DecryptApiKeys(AppSettings settings)
    {
        var keys = settings.ApiKeys;
        keys.TmdbApiKey = SafeDecrypt(keys.TmdbApiKey, nameof(keys.TmdbApiKey));
        keys.OmdbApiKey = SafeDecrypt(keys.OmdbApiKey, nameof(keys.OmdbApiKey));
        keys.TvdbApiKey = SafeDecrypt(keys.TvdbApiKey, nameof(keys.TvdbApiKey));
        keys.TvdbPin = SafeDecrypt(keys.TvdbPin, nameof(keys.TvdbPin));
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

    private async Task<(JsonObject Document, AppSettings Settings, bool Migrated)> LoadDocumentAsync(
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
                var migrated = MigrateLegacyRenamePatterns(document, settings);
                return (document, settings, migrated);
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

    private static bool MigrateLegacyRenamePatterns(
        JsonObject document,
        AppSettings settings)
    {
        if (!TryGetPropertyValueIgnoreCase(
                document,
                "renamePatterns",
                out var renamePatternsValue) ||
            renamePatternsValue is not JsonObject renamePatterns)
            return false;

        var migrated = false;
        migrated |= MigrateLegacyPattern(
            renamePatterns,
            "moviePattern",
            settings.RenamePatterns.MoviePattern,
            LegacyMoviePattern,
            RenameSettings.DefaultMoviePattern,
            value => settings.RenamePatterns.MoviePattern = value);
        migrated |= MigrateLegacyPattern(
            renamePatterns,
            "seriesPattern",
            settings.RenamePatterns.SeriesPattern,
            LegacyEpisodePattern,
            RenameSettings.DefaultSeriesPattern,
            value => settings.RenamePatterns.SeriesPattern = value);
        migrated |= MigrateLegacyPattern(
            renamePatterns,
            "animePattern",
            settings.RenamePatterns.AnimePattern,
            LegacyEpisodePattern,
            RenameSettings.DefaultAnimePattern,
            value => settings.RenamePatterns.AnimePattern = value);
        if (migrated)
            SetCanonicalProperty(document, "renamePatterns", renamePatterns);

        return migrated;
    }

    private static bool MigrateLegacyPattern(
        JsonObject document,
        string propertyName,
        string currentValue,
        string legacyValue,
        string replacementValue,
        Action<string> updateSettings)
    {
        if (!string.Equals(currentValue, legacyValue, StringComparison.Ordinal))
            return false;

        SetCanonicalProperty(document, propertyName, JsonValue.Create(replacementValue));
        updateSettings(replacementValue);
        return true;
    }

    private async Task WriteDocumentAtomicallyAsync(JsonObject document, CancellationToken ct)
    {
        var tempPath = _settingsPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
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
                    stream.Flush(flushToDisk: true);
                }

                File.Move(tempPath, _settingsPath, overwrite: true);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                throw new SettingsPersistenceException(
                    $"Settings could not be safely persisted to '{_settingsPath}'.",
                    ex);
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Temporary settings file could not be removed: {Path}", tempPath);
                }
            }
        }
    }

    private async Task<FileStream> AcquireCrossProcessLockAsync(CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(_settingsDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SettingsPersistenceException(
                $"Settings storage is unavailable at '{_settingsDir}'.",
                ex);
        }

        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                return new FileStream(
                    _settingsLockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.Asynchronous);
            }
            catch (IOException ex)
            {
                if (Stopwatch.GetElapsedTime(started) >= CrossProcessLockTimeout)
                {
                    throw new SettingsPersistenceException(
                        $"Settings are currently locked by another MediaMatch process.",
                        ex);
                }

                await Task.Delay(CrossProcessLockRetryDelay, ct).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new SettingsPersistenceException(
                    $"Settings lock could not be opened at '{_settingsLockPath}'.",
                    ex);
            }
        }
    }

    private static void PreserveUnknownProperties(JsonNode? existing, JsonNode? replacement)
    {
        if (existing is JsonObject existingObject &&
            replacement is JsonObject replacementObject)
        {
            foreach (var (name, existingValue) in existingObject)
            {
                if (!TryGetPropertyValueIgnoreCase(
                        replacementObject,
                        name,
                        out var replacementValue))
                {
                    replacementObject[name] = existingValue?.DeepClone();
                    continue;
                }

                PreserveUnknownProperties(existingValue, replacementValue);
            }

            return;
        }

        if (existing is JsonArray existingArray &&
            replacement is JsonArray replacementArray)
        {
            PreserveUnknownArrayProperties(existingArray, replacementArray);
        }
    }

    private static void PreserveUnknownArrayProperties(
        JsonArray existing,
        JsonArray replacement)
    {
        var existingByKey = GetUniqueArrayItems(existing);
        foreach (var (key, replacementValue) in GetUniqueArrayItems(replacement))
        {
            if (existingByKey.TryGetValue(key, out var existingValue))
                PreserveUnknownProperties(existingValue, replacementValue);
        }
    }

    private static Dictionary<ArrayKey, JsonNode?> GetUniqueArrayItems(JsonArray items) =>
        items
            .Select(node => (Key: TryGetStableArrayKey(node), Node: node))
            .Where(candidate => candidate.Key is not null)
            .GroupBy(candidate => candidate.Key!.Value)
            .Where(group => group.Count() == 1)
            .ToDictionary(
                group => group.Key,
                group => group.Single().Node);

    private static ArrayKey? TryGetStableArrayKey(JsonNode? node)
    {
        if (node is not JsonObject item)
            return null;

        // Current settings lists use Name; an unknown future ID must not mask it.
        foreach (var name in new[] { "name", "id" })
        {
            if (TryGetPropertyValueIgnoreCase(item, name, out var valueNode) &&
                valueNode is JsonValue value &&
                value.TryGetValue<string>(out var text) &&
                !string.IsNullOrWhiteSpace(text))
                return new ArrayKey(name, text);
        }

        return null;
    }

    private readonly record struct ArrayKey(string PropertyName, string Value);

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
                if (!TryGetPropertyValueIgnoreCase(
                        target,
                        name,
                        out var targetValue) ||
                    targetValue is not JsonObject targetObject)
                {
                    targetObject = new JsonObject();
                }

                SetCanonicalProperty(target, name, targetObject);
                ApplyChangedProperties(targetObject, beforeObject, updatedObject, encryptedObject);
                continue;
            }

            if (encryptedUpdated.TryGetPropertyValue(name, out var encryptedValue))
            {
                var replacement = encryptedValue?.DeepClone();
                PreserveUnknownProperties(
                    TryGetPropertyValueIgnoreCase(
                        target,
                        name,
                        out var targetValue)
                        ? targetValue
                        : null,
                    replacement);
                SetCanonicalProperty(target, name, replacement);
            }
        }

        foreach (var name in before.Select(pair => pair.Key))
        {
            if (!updated.ContainsKey(name))
                RemovePropertiesIgnoreCase(target, name);
        }
    }

    private static bool TryGetPropertyValueIgnoreCase(
        JsonObject document,
        string propertyName,
        out JsonNode? value)
    {
        if (document.TryGetPropertyValue(propertyName, out value))
            return true;

        foreach (var (name, candidate) in document)
        {
            if (!name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
                continue;

            value = candidate;
            return true;
        }

        value = null;
        return false;
    }

    private static void SetCanonicalProperty(
        JsonObject document,
        string propertyName,
        JsonNode? value)
    {
        RemovePropertiesIgnoreCase(document, propertyName);
        document[propertyName] = value;
    }

    private static void RemovePropertiesIgnoreCase(
        JsonObject document,
        string propertyName)
    {
        foreach (var name in document
                     .Select(pair => pair.Key)
                     .Where(name => name.Equals(
                         propertyName,
                         StringComparison.OrdinalIgnoreCase))
                     .ToArray())
        {
            document.Remove(name);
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
    PropertyNameCaseInsensitive = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(AppSettings))]
internal partial class SettingsJsonSerializerContext : JsonSerializerContext;
