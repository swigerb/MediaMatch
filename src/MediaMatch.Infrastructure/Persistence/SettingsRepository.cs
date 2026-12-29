using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Paths;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Persistence;

/// <summary>
/// Reads and writes <see cref="AppSettings"/> to a JSON file at
/// the shared MediaMatch settings directory's settings.json.
/// Thread-safe via a <see cref="SemaphoreSlim"/> and process-safe via an
/// exclusive lock file. Read and decrypt failures are surfaced to callers so
/// corrupt or locked settings are never replaced silently.
/// Credentials are migrated out of readable JSON into <see cref="ISecureCredentialStore"/>.
/// </summary>
public sealed class SettingsRepository :
    ISettingsRepository,
    ICredentialRecoveryState,
    IDisposable
{
    private static readonly TimeSpan CrossProcessLockTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CrossProcessLockRetryDelay = TimeSpan.FromMilliseconds(25);
    private const string LegacyMoviePattern =
        "{Name} ({Year})/{Name} ({Year}){extension}";
    private const string LegacyEpisodePattern =
        "{SeriesName}/Season {Season}/{SeriesName} - S{Season:D2}E{Episode:D2} - {Title}{extension}";
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly ISettingsEncryption _encryption;
    private readonly ISecureCredentialStore _credentialStore;
    private readonly ILogger<SettingsRepository> _logger;
    private readonly TimeSpan _crossProcessLockTimeout;
    private readonly string _settingsDir;
    private readonly string _settingsPath;
    private readonly string _settingsLockPath;

    /// <summary>
    /// Initializes a new instance of the <see cref="SettingsRepository"/> class.
    /// </summary>
    /// <param name="encryption">The encryption service used to protect API key values.</param>
    /// <param name="settingsDirectory">
    /// Optional override for the directory containing settings.json. Defaults to
    /// the shared settings path resolver. Used by tests to isolate file I/O.
    /// </param>
    /// <param name="logger">Optional logger for diagnostics; defaults to <see cref="NullLogger{T}"/>.</param>
    public SettingsRepository(
        ISettingsEncryption encryption,
        string? settingsDirectory = null,
        ILogger<SettingsRepository>? logger = null,
        ISecureCredentialStore? credentialStore = null)
        : this(
            encryption,
            settingsDirectory,
            logger,
            credentialStore,
            CrossProcessLockTimeout)
    {
    }

    internal SettingsRepository(
        ISettingsEncryption encryption,
        string? settingsDirectory,
        ILogger<SettingsRepository>? logger,
        ISecureCredentialStore? credentialStore,
        TimeSpan crossProcessLockTimeout)
    {
        _encryption = encryption;
        _crossProcessLockTimeout = crossProcessLockTimeout;
        _settingsDir = settingsDirectory ?? new MediaMatchPaths().SettingsDirectory;
        _settingsPath = Path.Combine(_settingsDir, "settings.json");
        _settingsLockPath = Path.Combine(_settingsDir, "settings.lock");
        _logger = logger ?? NullLogger<SettingsRepository>.Instance;
        _credentialStore = credentialStore ??
            new FileSecureCredentialStore(
                encryption,
                _settingsDir);
    }

    /// <inheritdoc />
    public bool SettingsFileExists() => File.Exists(_settingsPath);

    public string? CredentialRecoveryArchivePath =>
        (_credentialStore as ICredentialRecoveryState)?
            .CredentialRecoveryArchivePath;

    internal string SettingsDirectory => _settingsDir;

    public void ClearCredentialRecovery() =>
        (_credentialStore as ICredentialRecoveryState)?
            .ClearCredentialRecovery();

    /// <inheritdoc />
    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_settingsPath))
                return await LoadDefaultSettingsAsync(ct).ConfigureAwait(false);

            await using var processLock = await AcquireCrossProcessLockAsync(
                    ct,
                    deleteOnCloseWhenCreated: true)
                .ConfigureAwait(false);
            if (!File.Exists(_settingsPath))
                return await LoadDefaultSettingsAsync(ct).ConfigureAwait(false);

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
            var previousCredentials = await PersistCredentialsAsync(clone, ct)
                .ConfigureAwait(false);
            ClearCredentialValues(clone);
            var document = JsonSerializer.SerializeToNode(
                    clone,
                    SettingsJsonSerializerContext.Default.AppSettings) as JsonObject
                ?? throw new SettingsPersistenceException("Settings serialization produced no document.");

            if (existingDocument is not null)
                PreserveUnknownProperties(existingDocument, document);

            try
            {
                await WriteDocumentAtomicallyAsync(document, ct).ConfigureAwait(false);
                ClearCredentialRecovery();
            }
            catch
            {
                await TryRestoreCredentialsAsync(previousCredentials, ct)
                    .ConfigureAwait(false);
                throw;
            }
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
            var presetsChanged = !JsonNode.DeepEquals(
                beforeNode["presets"],
                updatedNode["presets"]);

            var persisted = CloneSettings(updated);
            var credentialsChanged = !CredentialDictionariesEqual(
                ExtractCredentialValues(before),
                ExtractCredentialValues(updated));
            IReadOnlyDictionary<string, string>? previousCredentials = null;
            if (credentialsChanged)
            {
                previousCredentials =
                    await PersistCredentialsAsync(persisted, ct)
                        .ConfigureAwait(false);
            }
            ClearCredentialValues(persisted);
            var persistedNode = JsonSerializer.SerializeToNode(
                    persisted,
                    SettingsJsonSerializerContext.Default.AppSettings) as JsonObject
                ?? throw new SettingsPersistenceException("Could not serialize encrypted settings.");

            var document = existingDocument ?? new JsonObject();
            ApplyChangedProperties(document, beforeNode, updatedNode, persistedNode);
            if (presetsChanged &&
                persistedNode.TryGetPropertyValue(
                    "presetStarterSeedVersion",
                    out var seedVersion))
            {
                SetCanonicalProperty(
                    document,
                    "presetStarterSeedVersion",
                    seedVersion?.DeepClone());
            }
            try
            {
                await WriteDocumentAtomicallyAsync(document, ct).ConfigureAwait(false);
                if (credentialsChanged)
                    ClearCredentialRecovery();
            }
            catch
            {
                if (previousCredentials is not null)
                {
                    await TryRestoreCredentialsAsync(previousCredentials, ct)
                        .ConfigureAwait(false);
                }
                throw;
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<AppSettings> LoadDefaultSettingsAsync(CancellationToken ct)
    {
        var settings = new AppSettings();
        PresetSettingsMigration.Apply(settings);
        try
        {
            ApplyCredentialValues(
                settings,
                await _credentialStore.LoadAsync(ct).ConfigureAwait(false));
            return settings;
        }
        catch (CredentialStorageException ex)
        {
            throw new SettingsPersistenceException(
                "Protected credentials could not be loaded safely.",
                ex);
        }
    }

    private async Task<IReadOnlyDictionary<string, string>> PersistCredentialsAsync(
        AppSettings settings,
        CancellationToken ct)
    {
        IReadOnlyDictionary<string, string> previous;
        try
        {
            previous = await _credentialStore.LoadAsync(ct).ConfigureAwait(false);
            var current = ExtractCredentialValues(settings);
            await _credentialStore.SaveAsync(current, ct).ConfigureAwait(false);
            var verified = await _credentialStore.LoadAsync(ct).ConfigureAwait(false);
            if (!CredentialDictionariesEqual(current, verified))
                throw new CredentialStorageException(
                    "Protected credentials could not be verified after writing.");
            return previous;
        }
        catch (CredentialStorageException ex)
        {
            _logger.LogError(ex, "Settings credentials could not be persisted safely");
            throw new SettingsPersistenceException(
                "Settings credentials could not be persisted safely.",
                ex);
        }
    }

    private async Task TryRestoreCredentialsAsync(
        IReadOnlyDictionary<string, string> previous,
        CancellationToken ct)
    {
        try
        {
            await _credentialStore.SaveAsync(previous, ct).ConfigureAwait(false);
        }
        catch (CredentialStorageException ex)
        {
            _logger.LogError(ex, "Credential rollback failed after a settings save error");
        }
    }

    private void DecryptLegacyCredentials(AppSettings settings)
    {
        settings.ApiKeys.TmdbApiKey = SafeDecrypt(settings.ApiKeys.TmdbApiKey, nameof(settings.ApiKeys.TmdbApiKey));
        settings.ApiKeys.OmdbApiKey = SafeDecrypt(settings.ApiKeys.OmdbApiKey, nameof(settings.ApiKeys.OmdbApiKey));
        settings.ApiKeys.TvdbApiKey = SafeDecrypt(settings.ApiKeys.TvdbApiKey, nameof(settings.ApiKeys.TvdbApiKey));
        settings.ApiKeys.TvdbPin = SafeDecrypt(settings.ApiKeys.TvdbPin, nameof(settings.ApiKeys.TvdbPin));
        settings.ApiKeys.OpenSubtitlesApiKey = SafeDecrypt(settings.ApiKeys.OpenSubtitlesApiKey, nameof(settings.ApiKeys.OpenSubtitlesApiKey));
        settings.ApiKeys.AcoustIdApiKey = SafeDecrypt(settings.ApiKeys.AcoustIdApiKey, nameof(settings.ApiKeys.AcoustIdApiKey));
        settings.ApiKeys.AcoustIdUserKey = SafeDecrypt(settings.ApiKeys.AcoustIdUserKey, nameof(settings.ApiKeys.AcoustIdUserKey));
        settings.Plex.Token = SafeDecrypt(settings.Plex.Token, "Plex.Token");
        settings.Jellyfin.ApiKey = SafeDecrypt(settings.Jellyfin.ApiKey, "Jellyfin.ApiKey");
        settings.LlmSettings.OpenAiApiKey = SafeDecrypt(
            settings.LlmSettings.OpenAiApiKey,
            nameof(settings.LlmSettings.OpenAiApiKey));
        settings.LlmSettings.AzureOpenAiApiKey = SafeDecrypt(
            settings.LlmSettings.AzureOpenAiApiKey,
            nameof(settings.LlmSettings.AzureOpenAiApiKey));
    }

    private string SafeDecrypt(string cipherText, string fieldName)
    {
        try
        {
            var decrypted = _encryption.Decrypt(cipherText);
            if (_encryption.IsEncrypted(cipherText) &&
                string.Equals(cipherText, decrypted, StringComparison.Ordinal))
            {
                throw new System.Security.Cryptography.CryptographicException(
                    "Encrypted value could not be decrypted.");
            }
            return decrypted;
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
                ValidatePresetSettingsDocument(document);
                var settings = document.Deserialize(
                        SettingsJsonSerializerContext.Default.AppSettings)
                    ?? throw new JsonException("Settings document could not be deserialized.");

                ReplaceUnusedLlmModels(settings.LlmSettings);
                DecryptLegacyCredentials(settings);
                var credentialResolution = await ResolveStoredCredentialsAsync(
                        document,
                        settings,
                        ct)
                    .ConfigureAwait(false);
                var migrated = credentialResolution == CredentialResolution.Migrated;
                if (credentialResolution != CredentialResolution.LegacyPreserved)
                {
                    migrated |= MigrateLegacyRenamePatterns(document, settings);
                    migrated |= MigratePresetSettings(document, settings);
                }
                else
                {
                    PresetSettingsMigration.Apply(settings);
                }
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

    private async Task<CredentialResolution> ResolveStoredCredentialsAsync(
        JsonObject document,
        AppSettings settings,
        CancellationToken ct)
    {
        var legacy = ExtractCredentialValues(settings);
        try
        {
            var stored = await _credentialStore.LoadAsync(ct).ConfigureAwait(false);
            if (legacy.Count == 0)
            {
                ApplyCredentialValues(settings, stored);
                return CredentialResolution.Unchanged;
            }

            var merged = new Dictionary<string, string>(
                stored,
                StringComparer.Ordinal);
            foreach (var (key, value) in legacy)
                merged[key] = value;

            await _credentialStore.SaveAsync(merged, ct).ConfigureAwait(false);
            var verified = await _credentialStore.LoadAsync(ct).ConfigureAwait(false);
            if (!CredentialDictionariesEqual(merged, verified))
                throw new CredentialStorageException(
                    "Migrated credentials could not be verified after writing.");

            ClearCredentialValues(settings);
            ClearCredentialNodes(document);
            ApplyCredentialValues(settings, verified);
            return CredentialResolution.Migrated;
        }
        catch (CredentialStorageException ex) when (legacy.Count > 0)
        {
            _logger.LogWarning(
                ex,
                "Credentials could not be migrated to protected storage; legacy settings were preserved");
            ApplyCredentialValues(settings, legacy);
            return CredentialResolution.LegacyPreserved;
        }
        catch (CredentialStorageException ex)
        {
            throw new SettingsPersistenceException(
                "Protected credentials could not be loaded safely.",
                ex);
        }
    }

    private static IReadOnlyDictionary<string, string> ExtractCredentialValues(
        AppSettings settings)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        AddCredential(values, SecureCredentialKeys.TmdbApiKey, settings.ApiKeys.TmdbApiKey);
        AddCredential(values, SecureCredentialKeys.OmdbApiKey, settings.ApiKeys.OmdbApiKey);
        AddCredential(values, SecureCredentialKeys.TvdbApiKey, settings.ApiKeys.TvdbApiKey);
        AddCredential(values, SecureCredentialKeys.TvdbPin, settings.ApiKeys.TvdbPin);
        AddCredential(values, SecureCredentialKeys.OpenSubtitlesApiKey, settings.ApiKeys.OpenSubtitlesApiKey);
        AddCredential(values, SecureCredentialKeys.AcoustIdApiKey, settings.ApiKeys.AcoustIdApiKey);
        AddCredential(values, SecureCredentialKeys.AcoustIdUserKey, settings.ApiKeys.AcoustIdUserKey);
        AddCredential(values, SecureCredentialKeys.PlexToken, settings.Plex.Token);
        AddCredential(values, SecureCredentialKeys.JellyfinApiKey, settings.Jellyfin.ApiKey);
        AddCredential(values, SecureCredentialKeys.OpenAiApiKey, settings.LlmSettings.OpenAiApiKey);
        AddCredential(
            values,
            SecureCredentialKeys.AzureOpenAiApiKey,
            settings.LlmSettings.AzureOpenAiApiKey);
        return values;
    }

    private static void AddCredential(
        IDictionary<string, string> values,
        string key,
        string value)
    {
        if (!string.IsNullOrEmpty(value))
            values[key] = value;
    }

    private static void ApplyCredentialValues(
        AppSettings settings,
        IReadOnlyDictionary<string, string> values)
    {
        settings.ApiKeys.TmdbApiKey = GetCredential(values, SecureCredentialKeys.TmdbApiKey);
        settings.ApiKeys.OmdbApiKey = GetCredential(values, SecureCredentialKeys.OmdbApiKey);
        settings.ApiKeys.TvdbApiKey = GetCredential(values, SecureCredentialKeys.TvdbApiKey);
        settings.ApiKeys.TvdbPin = GetCredential(values, SecureCredentialKeys.TvdbPin);
        settings.ApiKeys.OpenSubtitlesApiKey = GetCredential(
            values,
            SecureCredentialKeys.OpenSubtitlesApiKey);
        settings.ApiKeys.AcoustIdApiKey = GetCredential(
            values,
            SecureCredentialKeys.AcoustIdApiKey);
        settings.ApiKeys.AcoustIdUserKey = GetCredential(
            values,
            SecureCredentialKeys.AcoustIdUserKey);
        settings.Plex.Token = GetCredential(values, SecureCredentialKeys.PlexToken);
        settings.Jellyfin.ApiKey = GetCredential(values, SecureCredentialKeys.JellyfinApiKey);
        settings.LlmSettings.OpenAiApiKey = GetCredential(
            values,
            SecureCredentialKeys.OpenAiApiKey);
        settings.LlmSettings.AzureOpenAiApiKey = GetCredential(
            values,
            SecureCredentialKeys.AzureOpenAiApiKey);
    }

    private static string GetCredential(
        IReadOnlyDictionary<string, string> values,
        string key) =>
        values.TryGetValue(key, out var value) ? value : string.Empty;

    private static void ClearCredentialValues(AppSettings settings) =>
        ApplyCredentialValues(
            settings,
            new Dictionary<string, string>(StringComparer.Ordinal));

    private static void ClearCredentialNodes(JsonObject document)
    {
        SetCredentialNode(document, "apiKeys", "tmdbApiKey");
        SetCredentialNode(document, "apiKeys", "omdbApiKey");
        SetCredentialNode(document, "apiKeys", "tvdbApiKey");
        SetCredentialNode(document, "apiKeys", "tvdbPin");
        SetCredentialNode(document, "apiKeys", "openSubtitlesApiKey");
        SetCredentialNode(document, "apiKeys", "acoustIdApiKey");
        SetCredentialNode(document, "apiKeys", "acoustIdUserKey");
        SetCredentialNode(document, "plex", "token");
        SetCredentialNode(document, "jellyfin", "apiKey");
        SetCredentialNode(document, "llmSettings", "openAiApiKey");
        SetCredentialNode(document, "llmSettings", "azureOpenAiApiKey");
    }

    private static void SetCredentialNode(
        JsonObject document,
        string groupName,
        string propertyName)
    {
        if (!TryGetPropertyValueIgnoreCase(document, groupName, out var groupNode) ||
            groupNode is not JsonObject group)
        {
            return;
        }

        if (TryGetPropertyValueIgnoreCase(group, propertyName, out _))
            SetCanonicalProperty(group, propertyName, string.Empty);
    }

    private static bool CredentialDictionariesEqual(
        IReadOnlyDictionary<string, string> expected,
        IReadOnlyDictionary<string, string> actual)
    {
        if (expected.Count != actual.Count)
            return false;

        return expected.All(entry =>
            actual.TryGetValue(entry.Key, out var value) &&
            string.Equals(entry.Value, value, StringComparison.Ordinal));
    }

    private enum CredentialResolution
    {
        Unchanged,
        Migrated,
        LegacyPreserved
    }

    // Versions before 1.3.0 saved these default models although no feature used them. While no
    // service is chosen they aren't the user's choice, so the current defaults apply.
    private static void ReplaceUnusedLlmModels(LlmConfiguration llm)
    {
        if (llm.Provider != LlmProviderType.None)
            return;
        if (llm.OpenAiModel == "gpt-4o")
            llm.OpenAiModel = LlmConfiguration.DefaultOpenAiModel;
        if (llm.OllamaModel == "llama3")
            llm.OllamaModel = LlmConfiguration.DefaultOllamaModel;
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

    private static bool MigratePresetSettings(
        JsonObject document,
        AppSettings settings)
    {
        var originalShortcuts = settings.Presets
            .Select(preset => preset.KeyboardShortcut)
            .ToArray();
        var shortcutMigrated = PresetShortcutPolicy.Migrate(settings.Presets);
        PresetSettingsMigration.Apply(settings);
        if (!shortcutMigrated)
            return false;

        var canonical = JsonSerializer.SerializeToNode(
                settings,
                SettingsJsonSerializerContext.Default.AppSettings) as JsonObject
            ?? throw new SettingsPersistenceException(
                "Settings migration could not serialize presets.");
        if (canonical["presets"] is not JsonArray canonicalPresets)
            throw new SettingsPersistenceException(
                "Settings migration could not serialize presets.");

        if (TryGetPropertyValueIgnoreCase(document, "presets", out var presetsValue) &&
            presetsValue is JsonArray presets)
        {
            for (var index = 0; index < presets.Count; index++)
            {
                if (index >= originalShortcuts.Length ||
                    string.Equals(
                        originalShortcuts[index],
                        settings.Presets[index].KeyboardShortcut,
                        StringComparison.OrdinalIgnoreCase) ||
                    presets[index] is not JsonObject preset)
                {
                    continue;
                }

                SetCanonicalProperty(
                    preset,
                    "keyboardShortcut",
                    JsonValue.Create(settings.Presets[index].KeyboardShortcut));
            }

            for (var index = presets.Count; index < canonicalPresets.Count; index++)
                presets.Add(canonicalPresets[index]!.DeepClone());

            SetCanonicalProperty(document, "presets", presets);
        }
        else
        {
            SetCanonicalProperty(
                document,
                "presets",
                canonicalPresets.DeepClone());
        }

        SetCanonicalProperty(
            document,
            "presetStarterSeedVersion",
            canonical["presetStarterSeedVersion"]?.DeepClone());
        return true;
    }

    private static void ValidatePresetSettingsDocument(JsonObject document)
    {
        var seedVersionProperties = document
            .Where(property => property.Key.Equals(
                "presetStarterSeedVersion",
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (seedVersionProperties.Length > 1)
            throw new SettingsPersistenceException(
                "Settings contain ambiguous preset seed version properties.");

        var presetsProperties = document
            .Where(property => property.Key.Equals(
                "presets",
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (presetsProperties.Length > 1)
            throw new SettingsPersistenceException(
                "Settings contain ambiguous presets properties.");
        if (presetsProperties.Length == 0)
            return;

        var presets = presetsProperties[0].Value as JsonArray
            ?? throw new SettingsPersistenceException(
                "Settings presets must be an array.");
        foreach (var (preset, index) in presets.Select((preset, index) => (preset, index)))
        {
            if (preset is not JsonObject presetObject)
                throw new SettingsPersistenceException(
                    $"Settings preset at index {index} must be an object.");

            ValidateUniquePresetProperty(
                presetObject,
                "name",
                index,
                rejectNull: true);
            ValidateUniquePresetProperty(
                presetObject,
                "keyboardShortcut",
                index,
                rejectNull: false);
        }
    }

    private static void ValidateUniquePresetProperty(
        JsonObject preset,
        string propertyName,
        int presetIndex,
        bool rejectNull)
    {
        var matchingProperties = preset
            .Where(property => property.Key.Equals(
                propertyName,
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matchingProperties.Length > 1)
            throw new SettingsPersistenceException(
                $"Settings preset at index {presetIndex} contains ambiguous '{propertyName}' properties.");
        if (rejectNull &&
            matchingProperties.Length == 1 &&
            matchingProperties[0].Value is null)
        {
            throw new SettingsPersistenceException(
                $"Settings preset at index {presetIndex} contains an invalid '{propertyName}' property.");
        }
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

    private async Task<FileStream> AcquireCrossProcessLockAsync(
        CancellationToken ct,
        bool deleteOnCloseWhenCreated = false)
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
                var deleteOnClose =
                    deleteOnCloseWhenCreated &&
                    !File.Exists(_settingsLockPath);
                var options = FileOptions.Asynchronous;
                if (deleteOnClose)
                    options |= FileOptions.DeleteOnClose;
                return new FileStream(
                    _settingsLockPath,
                    deleteOnClose ? FileMode.CreateNew : FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    options);
            }
            catch (IOException ex)
            {
                if (Stopwatch.GetElapsedTime(started) >= _crossProcessLockTimeout)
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
