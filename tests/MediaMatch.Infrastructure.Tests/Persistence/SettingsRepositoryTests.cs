using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Infrastructure.Persistence;
using Moq;

namespace MediaMatch.Infrastructure.Tests.Persistence;

/// <summary>
/// Passthrough encryption for testing — returns values unchanged.
/// </summary>
internal sealed class PassthroughEncryption : ISettingsEncryption
{
    public int EncryptCallCount { get; private set; }
    public int DecryptCallCount { get; private set; }

    public string Encrypt(string plainText)
    {
        EncryptCallCount++;
        return plainText;
    }

    public string Decrypt(string cipherText)
    {
        DecryptCallCount++;
        return cipherText;
    }

    public bool IsEncrypted(string value) => false;
}

public sealed class SettingsRepositoryTests
{
    [Fact]
    public void PassthroughEncryption_Encrypt_ReturnsOriginal()
    {
        var enc = new PassthroughEncryption();

        enc.Encrypt("api-key-123").Should().Be("api-key-123");
        enc.EncryptCallCount.Should().Be(1);
    }

    [Fact]
    public void PassthroughEncryption_Decrypt_ReturnsOriginal()
    {
        var enc = new PassthroughEncryption();

        enc.Decrypt("api-key-123").Should().Be("api-key-123");
        enc.DecryptCallCount.Should().Be(1);
    }

    [Fact]
    public void PassthroughEncryption_IsEncrypted_ReturnsFalse()
    {
        var enc = new PassthroughEncryption();

        enc.IsEncrypted("anything").Should().BeFalse();
    }

    [Fact]
    public void MockEncryption_EncryptDecrypt_CalledCorrectly()
    {
        var mock = new Mock<ISettingsEncryption>();
        mock.Setup(e => e.Encrypt(It.IsAny<string>())).Returns<string>(s => $"ENC:{s}");
        mock.Setup(e => e.Decrypt(It.IsAny<string>())).Returns<string>(s => s.Replace("ENC:", ""));
        mock.Setup(e => e.IsEncrypted(It.IsAny<string>())).Returns<string>(s => s.StartsWith("ENC:"));

        var encrypted = mock.Object.Encrypt("secret");
        var decrypted = mock.Object.Decrypt(encrypted);

        encrypted.Should().Be("ENC:secret");
        decrypted.Should().Be("secret");
        mock.Verify(e => e.Encrypt("secret"), Times.Once);
        mock.Verify(e => e.Decrypt("ENC:secret"), Times.Once);
    }

    [Theory]
    [InlineData(0, "gpt-6-luna", "gemma4:e2b")]
    [InlineData(1, "gpt-4o", "llama3")]
    public async Task LoadAsync_OldAiModelDefaults_AreReplacedOnlyWhileNoServiceIsChosen(
        int provider, string openAiModel, string ollamaModel)
    {
        var dir = CreateTempSettingsDir();
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(dir, "settings.json"),
                $$$"""{"llmSettings":{"provider":{{{provider}}},"openAiModel":"gpt-4o","ollamaModel":"llama3","maxTokens":500}}""");
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);

            var settings = await repo.LoadAsync();

            settings.LlmSettings.OpenAiModel.Should().Be(openAiModel);
            settings.LlmSettings.OllamaModel.Should().Be(ollamaModel);
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task UpdateAsync_EpisodeColumns_RoundTripsWithoutReplacingOtherSettings()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            var path = Path.Combine(dir, "settings.json");
            await File.WriteAllTextAsync(path, """{"cacheDurationMinutes":35,"futureOption":true}""");
            using (var repo = new SettingsRepository(new PassthroughEncryption(), dir))
            {
                (await repo.LoadAsync()).EpisodeColumns.Should().BeNull();
                await repo.UpdateAsync(settings => settings.EpisodeColumns = ["Title", "AirDate"]);
            }

            using var reopened = new SettingsRepository(new PassthroughEncryption(), dir);
            var settings = await reopened.LoadAsync();
            settings.EpisodeColumns.Should().Equal("Title", "AirDate");
            settings.CacheDurationMinutes.Should().Be(35);
            JsonNode.Parse(await File.ReadAllTextAsync(path))!["futureOption"]!.GetValue<bool>().Should().BeTrue();
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task LoadAsync_MigratesPresetShortcutsAndSeedsMissingStarters()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(dir, "settings.json"),
                """
                {
                  "presets": [
                    { "name": "Legacy A", "keyboardShortcut": "Ctrl+1" },
                    { "name": "Legacy B", "keyboardShortcut": "Ctrl+NumPad1" }
                  ]
                }
                """);
            using var repo = new SettingsRepository(
                new PassthroughEncryption(),
                dir);

            var settings = await repo.LoadAsync();

            settings.Presets.Single(preset => preset.Name == "Legacy A")
                .KeyboardShortcut.Should().Be("Ctrl+Shift+1");
            settings.Presets.Single(preset => preset.Name == "Legacy B")
                .KeyboardShortcut.Should().BeEmpty();
            settings.Presets.Select(preset => preset.Name).Should().Contain(
                "Plex TV Shows",
                "Plex Movies",
                "Jellyfin TV Shows",
                "Simple In-Place");

            var persisted = JsonNode.Parse(
                await File.ReadAllTextAsync(Path.Combine(dir, "settings.json")))!
                .AsObject();
            persisted["presetStarterSeedVersion"]!.GetValue<int>()
                .Should().Be(PresetStarterCatalog.CurrentSeedVersion);
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Theory]
    [InlineData("""{"presets":null}""")]
    [InlineData("""{"presets":[null,{"name":"Valid"}]}""")]
    [InlineData("""{"presets":[{"name":null,"keyboardShortcut":"Ctrl+1"}]}""")]
    [InlineData("""{"presets":[{"name":null}],"presetStarterSeedVersion":1}""")]
    [InlineData("""{"presets":[{"name":"A","keyboardShortcut":"Ctrl+1"}],"Presets":[{"name":"B","keyboardShortcut":"Ctrl+2","futureField":7}]}""")]
    [InlineData("""{"presets":[{"name":"A","Name":"B","keyboardShortcut":"Ctrl+1"}]}""")]
    public async Task LoadAsync_InvalidPresetShape_FailsWithoutReplacingSettingsOrCredentials(
        string contents)
    {
        var dir = CreateTempSettingsDir();
        try
        {
            var path = Path.Combine(dir, "settings.json");
            await File.WriteAllTextAsync(path, contents);
            var original = await File.ReadAllBytesAsync(path);
            var encryption = new PassthroughEncryption();
            var store = new FileSecureCredentialStore(encryption, dir);
            await store.SaveAsync(new Dictionary<string, string>
            {
                [SecureCredentialKeys.TmdbApiKey] = "stored-credential"
            });
            var credentialPath = Path.Combine(dir, "credentials.dat");
            var originalCredentials = await File.ReadAllBytesAsync(credentialPath);
            using var repo = new SettingsRepository(
                encryption,
                dir,
                credentialStore: store);

            var action = () => repo.LoadAsync();

            await action.Should().ThrowAsync<SettingsPersistenceException>();
            (await File.ReadAllBytesAsync(path)).Should().Equal(original);
            (await File.ReadAllBytesAsync(credentialPath)).Should()
                .Equal(originalCredentials);
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task LoadAsync_NullableShortcut_PreservesValidDataCredentialsAndUnknownFields()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            var path = Path.Combine(dir, "settings.json");
            await File.WriteAllTextAsync(
                path,
                """{"presets":[{"name":"Mine","keyboardShortcut":null,"futureField":{"exact":["user",42,null]}}],"presetStarterSeedVersion":1,"futureRoot":true}""");
            var encryption = new PassthroughEncryption();
            var store = new FileSecureCredentialStore(encryption, dir);
            await store.SaveAsync(new Dictionary<string, string>
            {
                [SecureCredentialKeys.TmdbApiKey] = "stored-credential"
            });
            var credentialPath = Path.Combine(dir, "credentials.dat");
            var originalCredentials = await File.ReadAllBytesAsync(credentialPath);
            using var repo = new SettingsRepository(
                encryption,
                dir,
                credentialStore: store);

            var settings = await repo.LoadAsync();

            settings.ApiKeys.TmdbApiKey.Should().Be("stored-credential");
            settings.Presets.Should().ContainSingle()
                .Which.KeyboardShortcut.Should().BeEmpty();
            var persisted = JsonNode.Parse(
                await File.ReadAllTextAsync(path))!.AsObject();
            persisted["futureRoot"]!.GetValue<bool>().Should().BeTrue();
            persisted["presets"]![0]!["futureField"]!.ToJsonString()
                .Should().Be("""{"exact":["user",42,null]}""");
            (await File.ReadAllBytesAsync(credentialPath)).Should()
                .Equal(originalCredentials);
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task LoadAsync_NoLegacyPresetShortcut_SeedsInMemoryWithoutChangingBytes()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            var path = Path.Combine(dir, "settings.json");
            var original =
                "{\"cacheDurationMinutes\":77,\"futureSetting\":{\"keep\":\"exactly\"}}\n"u8.ToArray();
            await File.WriteAllBytesAsync(path, original);
            using var repo = new SettingsRepository(
                new PassthroughEncryption(),
                dir);

            var settings = await repo.LoadAsync();

            settings.Presets.Select(preset => preset.Name).Should().Equal(
                "Plex TV Shows",
                "Plex Movies",
                "Jellyfin TV Shows",
                "Simple In-Place");
            (await File.ReadAllBytesAsync(path)).Should().Equal(original);
            Directory.GetFiles(dir).Should().Equal(path);
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public void AppSettings_DefaultValues_AreCorrect()
    {
        var settings = new AppSettings();

        settings.CacheDurationMinutes.Should().Be(60);
        settings.ApiKeys.Should().NotBeNull();
        settings.ApiKeys.TmdbApiKey.Should().BeEmpty();
        settings.ApiKeys.TvdbApiKey.Should().BeEmpty();
        settings.ApiKeys.OpenSubtitlesApiKey.Should().BeEmpty();
        settings.RenamePatterns.Should().NotBeNull();
        settings.OutputFolders.Should().NotBeNull();
    }

    // ── Real SettingsRepository round-trip integration tests ───────────────

    private static string CreateTempSettingsDir() =>
        Directory.CreateTempSubdirectory("mediamatch_settings_").FullName;

    private static void SafeDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch { /* best effort cleanup */ }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SuccessfulAtomicWrite_ClearsRecoveryOnlyForExplicitCredentials(
        bool update)
    {
        var dir = CreateTempSettingsDir();
        try
        {
            var encryption = new PassthroughEncryption();
            var store = new FileSecureCredentialStore(encryption, dir);
            using var repo = new SettingsRepository(
                encryption,
                dir,
                credentialStore: store);
            await File.WriteAllTextAsync(
                Path.Combine(dir, "credentials.dat"),
                "NOT-VALID-CREDENTIAL-JSON");

            await repo.LoadAsync();
            repo.CredentialRecoveryArchivePath.Should().NotBeNullOrWhiteSpace();

            if (update)
            {
                await repo.UpdateAsync(settings =>
                    settings.ThemeMode = ThemeMode.Dark);
            }
            else
            {
                await repo.SaveAsync(new AppSettings
                {
                    ThemeMode = ThemeMode.Dark
                });
            }

            if (update)
            {
                repo.CredentialRecoveryArchivePath
                    .Should().NotBeNullOrWhiteSpace(
                        "a preference-only update must not mutate recovered credentials");
            }
            else
            {
                repo.CredentialRecoveryArchivePath.Should().BeNull();
            }
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task UpdateAsync_PreferenceOnly_DoesNotRewriteCredentialStore()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            var store = new Mock<ISecureCredentialStore>();
            store.Setup(service => service.LoadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Dictionary<string, string>());
            using var repo = new SettingsRepository(
                new PassthroughEncryption(),
                dir,
                credentialStore: store.Object);

            await repo.UpdateAsync(
                settings => settings.ThemeMode = ThemeMode.Dark);

            store.Verify(
                service => service.SaveAsync(
                    It.IsAny<IReadOnlyDictionary<string, string>>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveAndUpdateAsync_FailedAtomicWrite_PreservesCredentialRecovery(
        bool update)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var dir = CreateTempSettingsDir();
        var settingsPath = Path.Combine(dir, "settings.json");
        var credentialsPath = Path.Combine(dir, "credentials.dat");
        try
        {
            var encryption = new PassthroughEncryption();
            var store = new FileSecureCredentialStore(encryption, dir);
            using var repo = new SettingsRepository(
                encryption,
                dir,
                credentialStore: store);
            await store.SaveAsync(new Dictionary<string, string>
            {
                [SecureCredentialKeys.OmdbApiKey] = "OLD-CREDENTIAL"
            });
            await File.WriteAllTextAsync(settingsPath, "{}");
            await repo.LoadAsync();

            await File.WriteAllTextAsync(
                credentialsPath,
                "NOT-VALID-CREDENTIAL-JSON");
            await repo.LoadAsync();
            repo.CredentialRecoveryArchivePath.Should().NotBeNullOrWhiteSpace();

            await store.SaveAsync(new Dictionary<string, string>
            {
                [SecureCredentialKeys.OmdbApiKey] = "OLD-CREDENTIAL"
            });
            var credentialsBefore = await File.ReadAllBytesAsync(credentialsPath);
            var attributesBefore = File.GetAttributes(settingsPath);
            File.SetAttributes(settingsPath, attributesBefore | FileAttributes.ReadOnly);

            Func<Task> action = update
                ? async () => await repo.UpdateAsync(settings =>
                    settings.ApiKeys.OmdbApiKey = "NEW-CREDENTIAL")
                : async () => await repo.SaveAsync(new AppSettings
                {
                    ApiKeys =
                    {
                        OmdbApiKey = "NEW-CREDENTIAL"
                    }
                });

            try
            {
                await action.Should().ThrowAsync<SettingsPersistenceException>();
            }
            finally
            {
                File.SetAttributes(settingsPath, attributesBefore);
            }

            repo.CredentialRecoveryArchivePath.Should().NotBeNullOrWhiteSpace();
            (await File.ReadAllBytesAsync(credentialsPath)).Should()
                .Equal(credentialsBefore);
        }
        finally
        {
            if (File.Exists(settingsPath))
                File.SetAttributes(settingsPath, FileAttributes.Normal);
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task SaveLoad_RoundTrip_PreservesAllFields()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);

            var original = new AppSettings
            {
                CacheDurationMinutes = 1234,
                ThemeMode = ThemeMode.Dark,
                FontScale = FontScale.Large,
                EnableOpportunisticMode = false,
                MultiEpisodeNaming = MultiEpisodeNamingStrategy.Jellyfin,
                PreferLocalMetadata = false,
                MusicRenamePattern = "{artist}/{album}/{track}.{ext}",
                PresetStarterSeedVersion = PresetStarterCatalog.CurrentSeedVersion,
            };
            original.ApiKeys.TmdbApiKey = "tmdb-secret";
            original.ApiKeys.TvdbApiKey = "tvdb-secret";
            original.ApiKeys.TvdbPin = "tvdb-pin";
            original.ApiKeys.OpenSubtitlesApiKey = "os-secret";
            original.ApiKeys.AcoustIdApiKey = "acoust-secret";
            original.RenamePatterns.MoviePattern = "MOVIE-{n}";
            original.RenamePatterns.SeriesPattern = "SERIES-{n}";
            original.RenamePatterns.AnimePattern = "ANIME-{n}";
            original.RenamePatterns.NamingStyle = "Jellyfin";
            original.OutputFolders.MoviesRoot = "/out/movies";
            original.OutputFolders.SeriesRoot = "/out/series";
            original.Presets.Add(new PresetDefinitionSettings
            {
                Name = "TV Plex",
                RenamePattern = "{n}/Season {s}/{t}",
                OutputFolder = "/plex/tv",
                Datasource = "tvdb",
                Language = "en",
                EpisodeOrder = "airdate",
                MatchMode = "strict",
                RenameActionType = RenameAction.Copy,
                InputFolder = "/input",
                IncludeFilter = "*.mkv",
                ExcludeDirectories = ["Samples", "Extras"],
                KeyboardShortcut = "Ctrl+1",
                PostActions = { "plex-refresh" },
            });
            original.Plex.Url = "http://plex:32400";
            original.Plex.Token = "plex-token";
            original.Plex.LibrarySectionIds.Add("1");
            original.Jellyfin.Url = "http://jelly:8096";
            original.Jellyfin.ApiKey = "jelly-key";
            original.PostProcessActions.Add(new PostProcessActionSettings
            {
                Name = "thumbnail",
                Enabled = true,
                Config = "high",
            });

            await repo.SaveAsync(original);
            var loaded = await repo.LoadAsync();

            loaded.CacheDurationMinutes.Should().Be(1234);
            loaded.ThemeMode.Should().Be(ThemeMode.Dark);
            loaded.FontScale.Should().Be(FontScale.Large);
            loaded.EnableOpportunisticMode.Should().BeFalse();
            loaded.MultiEpisodeNaming.Should().Be(MultiEpisodeNamingStrategy.Jellyfin);
            loaded.PreferLocalMetadata.Should().BeFalse();
            loaded.MusicRenamePattern.Should().Be("{artist}/{album}/{track}.{ext}");

            loaded.ApiKeys.TmdbApiKey.Should().Be("tmdb-secret");
            loaded.ApiKeys.TvdbApiKey.Should().Be("tvdb-secret");
            loaded.ApiKeys.TvdbPin.Should().Be("tvdb-pin");
            loaded.ApiKeys.OpenSubtitlesApiKey.Should().Be("os-secret");

            loaded.RenamePatterns.MoviePattern.Should().Be("MOVIE-{n}");
            loaded.RenamePatterns.SeriesPattern.Should().Be("SERIES-{n}");
            loaded.RenamePatterns.AnimePattern.Should().Be("ANIME-{n}");
            loaded.RenamePatterns.NamingStyle.Should().Be("Jellyfin");
            loaded.OutputFolders.MoviesRoot.Should().Be("/out/movies");
            loaded.OutputFolders.SeriesRoot.Should().Be("/out/series");

            loaded.Presets.Should().HaveCount(1);
            var preset = loaded.Presets[0];
            preset.Name.Should().Be("TV Plex");
            preset.RenamePattern.Should().Be("{n}/Season {s}/{t}");
            preset.OutputFolder.Should().Be("/plex/tv");
            preset.Datasource.Should().Be("tvdb");
            preset.MatchMode.Should().Be("strict");
            preset.RenameActionType.Should().Be(RenameAction.Copy);
            preset.ExcludeDirectories.Should().Equal("Samples", "Extras");
            preset.PostActions.Should().ContainSingle().Which.Should().Be("plex-refresh");

            loaded.Plex.Url.Should().Be("http://plex:32400");
            loaded.Plex.Token.Should().Be("plex-token");
            loaded.Plex.LibrarySectionIds.Should().ContainSingle().Which.Should().Be("1");
            loaded.Jellyfin.Url.Should().Be("http://jelly:8096");
            loaded.Jellyfin.ApiKey.Should().Be("jelly-key");

            loaded.PostProcessActions.Should().ContainSingle()
                .Which.Should().BeEquivalentTo(new { Name = "thumbnail", Enabled = true, Config = "high" });
        }
        finally { SafeDelete(dir); }
    }

    [Fact]
    public async Task SaveAsync_EncryptsApiKeysOnDisk_WithoutMutatingInMemorySettings()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            var encryption = new Mock<ISettingsEncryption>();
            encryption.Setup(e => e.Encrypt(It.IsAny<string>())).Returns<string>(s => $"ENC:{s}");
            encryption.Setup(e => e.Decrypt(It.IsAny<string>())).Returns<string>(s =>
                s.StartsWith("ENC:") ? s["ENC:".Length..] : s);

            using var repo = new SettingsRepository(encryption.Object, dir);

            var settings = new AppSettings();
            settings.ApiKeys.TmdbApiKey = "tmdb-plain";

            await repo.SaveAsync(settings);

            // In-memory settings must NOT be mutated by save
            settings.ApiKeys.TmdbApiKey.Should().Be("tmdb-plain");

            // Settings JSON contains only placeholders; the protected store contains the value.
            var raw = await File.ReadAllTextAsync(Path.Combine(dir, "settings.json"));
            raw.Should().NotContain("tmdb-plain");
            var credentialStore = await File.ReadAllTextAsync(
                Path.Combine(dir, "credentials.dat"));
            credentialStore.Should().StartWith("ENC:");

            // Loaded settings should be decrypted
            var loaded = await repo.LoadAsync();
            loaded.ApiKeys.TmdbApiKey.Should().Be("tmdb-plain");
        }
        finally { SafeDelete(dir); }
    }

    [Fact]
    public async Task LoadAsync_CorruptJson_ThrowsWithoutReplacingFile()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "settings.json"), "{ this is not : valid json ::}");

            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);

            var act = () => repo.LoadAsync();

            await act.Should().ThrowAsync<SettingsPersistenceException>();
            var contents = await File.ReadAllTextAsync(Path.Combine(dir, "settings.json"));
            contents.Should().Be("{ this is not : valid json ::}");
        }
        finally { SafeDelete(dir); }
    }

    [Fact]
    public async Task LoadAsync_MissingFile_ReturnsDefaults()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);

            repo.SettingsFileExists().Should().BeFalse();
            var loaded = await repo.LoadAsync();

            loaded.CacheDurationMinutes.Should().Be(60);
            loaded.Presets.Select(preset => preset.Name).Should().Equal(
                "Plex TV Shows",
                "Plex Movies",
                "Jellyfin TV Shows",
                "Simple In-Place");
            Directory.GetFiles(dir).Should().BeEmpty();
        }
        finally { SafeDelete(dir); }
    }

    [Fact]
    public async Task SaveAsync_DoesNotLeaveTempFile()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);

            await repo.SaveAsync(new AppSettings { CacheDurationMinutes = 99 });

            File.Exists(Path.Combine(dir, "settings.json")).Should().BeTrue();
            File.Exists(Path.Combine(dir, "settings.json.tmp")).Should().BeFalse(
                "atomic write should rename the .tmp file, not leave it behind");
        }
        finally { SafeDelete(dir); }
    }

    [Fact]
    public async Task SaveAsync_OverwritesExistingFile()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);

            await repo.SaveAsync(new AppSettings { CacheDurationMinutes = 10 });
            await repo.SaveAsync(new AppSettings { CacheDurationMinutes = 20 });

            var loaded = await repo.LoadAsync();
            loaded.CacheDurationMinutes.Should().Be(20);
        }
        finally { SafeDelete(dir); }
    }

    [Fact]
    public async Task SettingsFileExists_TrueAfterSave()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);
            repo.SettingsFileExists().Should().BeFalse();

            await repo.SaveAsync(new AppSettings());

            repo.SettingsFileExists().Should().BeTrue();
        }
        finally { SafeDelete(dir); }
    }

    [Fact]
    public async Task UpdateAsync_ConcurrentChanges_PreserveUnrelatedAndUnknownSettings()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);
            var initial = new AppSettings
            {
                CacheDurationMinutes = 75,
                ThemeMode = ThemeMode.Light,
                FontScale = FontScale.Small,
                PresetStarterSeedVersion = PresetStarterCatalog.CurrentSeedVersion
            };
            initial.Plex.Url = "https://plex.local";
            initial.Plex.Token = "plex-token";
            initial.Presets.Add(new PresetDefinitionSettings { Name = "Existing preset" });
            var testJsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                WriteIndented = true
            };
            var document = JsonSerializer.SerializeToNode(initial, testJsonOptions)!.AsObject();
            document["futureRootSetting"] = "keep-me";
            document["futureNullSetting"] = null;
            document["outputFolders"]!["futureOutputSetting"] = "keep-this-too";
            await File.WriteAllTextAsync(
                Path.Combine(dir, "settings.json"),
                document.ToJsonString(testJsonOptions));

            await Task.WhenAll(
                repo.UpdateAsync(settings => settings.ThemeMode = ThemeMode.Dark),
                repo.UpdateAsync(settings => settings.CacheDurationMinutes = 90));

            var loaded = await repo.LoadAsync();
            loaded.ThemeMode.Should().Be(ThemeMode.Dark);
            loaded.CacheDurationMinutes.Should().Be(90);
            loaded.Plex.Url.Should().Be("https://plex.local");
            loaded.Plex.Token.Should().Be("plex-token");
            loaded.Presets.Should().ContainSingle()
                .Which.Name.Should().Be("Existing preset");

            var raw = JsonNode.Parse(
                await File.ReadAllTextAsync(Path.Combine(dir, "settings.json")))!
                .AsObject();
            raw["futureRootSetting"]!.GetValue<string>().Should().Be("keep-me");
            raw.ContainsKey("futureNullSetting").Should().BeTrue();
            raw["futureNullSetting"].Should().BeNull();
            raw["outputFolders"]!["futureOutputSetting"]!.GetValue<string>()
                .Should().Be("keep-this-too");
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task UpdateAsync_ConcurrentProcesses_PreserveAllIndependentChanges()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);
            await repo.SaveAsync(new AppSettings());

            var startGate = Path.Combine(dir, "start-writers.gate");
            var probePath = Path.Combine(
                AppContext.BaseDirectory,
                "SettingsWriterProbe",
                "MediaMatch.SettingsWriterProbe.dll");
            var dotnetHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
            var processes = Enumerable.Range(0, 4)
                .Select(index => StartWriterProcess(
                    dotnetHost,
                    probePath,
                    dir,
                    startGate,
                    $"writer-{index}"))
                .ToArray();

            await File.WriteAllTextAsync(startGate, "start");
            var errors = new List<string>();
            foreach (var process in processes)
            {
                using (process)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await process.WaitForExitAsync(timeout.Token);
                    var error = await process.StandardError.ReadToEndAsync();
                    if (process.ExitCode != 0)
                        errors.Add($"writer exited {process.ExitCode}: {error}");
                }
            }

            errors.Should().BeEmpty();
            var loaded = await repo.LoadAsync();
            loaded.Plex.LibrarySectionIds.Should()
                .HaveCount(32)
                .And.OnlyHaveUniqueItems();
            for (var writer = 0; writer < 4; writer++)
            {
                for (var update = 0; update < 8; update++)
                {
                    loaded.Plex.LibrarySectionIds.Should().Contain($"writer-{writer}-{update}");
                }
            }
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task UpdateAsync_HeldCrossProcessLock_ThrowsSettingsPersistenceException()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            using var repo = new SettingsRepository(
                new PassthroughEncryption(),
                dir,
                logger: null,
                credentialStore: null,
                crossProcessLockTimeout: TimeSpan.Zero);
            await using var heldLock = new FileStream(
                Path.Combine(dir, "settings.lock"),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));

            var act = () => repo.UpdateAsync(_ => { }, timeout.Token);

            await act.Should().ThrowAsync<SettingsPersistenceException>()
                .WithMessage("*currently locked*");
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task SaveAsync_InterruptedReplace_PreservesExistingDocument()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var dir = CreateTempSettingsDir();
        try
        {
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);
            await repo.SaveAsync(new AppSettings { CacheDurationMinutes = 42 });
            var settingsPath = Path.Combine(dir, "settings.json");
            await using var blocker = new FileStream(
                settingsPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);

            var act = () => repo.SaveAsync(new AppSettings { CacheDurationMinutes = 99 });

            await act.Should().ThrowAsync<SettingsPersistenceException>();
            blocker.Position = 0;
            using var reader = new StreamReader(blocker, leaveOpen: true);
            var preserved = await reader.ReadToEndAsync();
            preserved.Should().Contain("\"cacheDurationMinutes\": 42");
            Directory.GetFiles(dir, "settings.json.*.tmp").Should().BeEmpty();
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task SaveAsync_CorruptExistingDocument_RefusesDestructiveReplacement()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            var path = Path.Combine(dir, "settings.json");
            const string corrupt = """{"themeMode":""";
            await File.WriteAllTextAsync(path, corrupt);
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);

            var act = () => repo.SaveAsync(new AppSettings { ThemeMode = ThemeMode.Dark });

            await act.Should().ThrowAsync<SettingsPersistenceException>();
            var contents = await File.ReadAllTextAsync(path);
            contents.Should().Be(corrupt);
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Theory]
    [InlineData(
        "moviePattern",
        "{Name} ({Year})/{Name} ({Year}){extension}",
        "{n} ({y})/{n} ({y}){extension}")]
    [InlineData(
        "seriesPattern",
        "{SeriesName}/Season {Season}/{SeriesName} - S{Season:D2}E{Episode:D2} - {Title}{extension}",
        "{n}/Season {s00}/{n} - {s00e00} - {t}{extension}")]
    [InlineData(
        "animePattern",
        "{SeriesName}/Season {Season}/{SeriesName} - S{Season:D2}E{Episode:D2} - {Title}{extension}",
        "{n}/Season {s00}/{n} - {s00e00} - {t}{extension}")]
    public async Task LoadAsync_ExactLegacyDefaultPattern_MigratesAndPersists(
        string propertyName,
        string legacyPattern,
        string supportedPattern)
    {
        var dir = CreateTempSettingsDir();
        try
        {
            var path = Path.Combine(dir, "settings.json");
            var baseline = new JsonObject
            {
                ["renamePatterns"] = new JsonObject
                {
                    [propertyName] = legacyPattern,
                    ["futurePatternMetadata"] = "keep"
                },
                ["futureRootSetting"] = 42
            };
            await File.WriteAllTextAsync(path, baseline.ToJsonString());
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);

            var loaded = await repo.LoadAsync();
            var migrated = propertyName switch
            {
                "moviePattern" => loaded.RenamePatterns.MoviePattern,
                "seriesPattern" => loaded.RenamePatterns.SeriesPattern,
                "animePattern" => loaded.RenamePatterns.AnimePattern,
                _ => throw new InvalidOperationException()
            };

            migrated.Should().Be(supportedPattern);
            var persisted = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            persisted["renamePatterns"]![propertyName]!.GetValue<string>()
                .Should().Be(supportedPattern);
            persisted["renamePatterns"]!["futurePatternMetadata"]!.GetValue<string>()
                .Should().Be("keep");
            persisted["futureRootSetting"]!.GetValue<int>().Should().Be(42);
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task LoadAsync_CustomPatternThatResemblesLegacyDefault_IsPreserved()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            var path = Path.Combine(dir, "settings.json");
            const string custom =
                "{Name} ({Year})/{Name} ({Year}){extension} - custom";
            await File.WriteAllTextAsync(path, $$"""
                {
                  "renamePatterns": {
                    "moviePattern": "{{custom}}"
                  }
                }
                """);
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);

            var loaded = await repo.LoadAsync();

            loaded.RenamePatterns.MoviePattern.Should().Be(custom);
            JsonNode.Parse(await File.ReadAllTextAsync(path))!
                ["renamePatterns"]!["moviePattern"]!.GetValue<string>()
                .Should().Be(custom);
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task SaveAndUpdate_PreserveUnknownFieldsIncludingArraysAndNulls()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);
            var initial = new AppSettings();
            initial.PresetStarterSeedVersion =
                PresetStarterCatalog.CurrentSeedVersion;
            initial.Presets.Add(new PresetDefinitionSettings
            {
                Name = "Existing",
                RenamePattern = "before"
            });
            await repo.SaveAsync(initial);

            var settingsPath = Path.Combine(dir, "settings.json");
            var document = JsonNode.Parse(await File.ReadAllTextAsync(settingsPath))!.AsObject();
            document["futureNullSetting"] = null;
            document["presets"]![0]!["futurePresetSetting"] = "keep-extension";
            await File.WriteAllTextAsync(settingsPath, document.ToJsonString());

            await repo.UpdateAsync(settings =>
                settings.Presets[0].RenamePattern = "updated");
            var loaded = await repo.LoadAsync();
            await repo.SaveAsync(loaded);

            var persisted = JsonNode.Parse(await File.ReadAllTextAsync(settingsPath))!.AsObject();
            persisted.ContainsKey("futureNullSetting").Should().BeTrue();
            persisted["futureNullSetting"].Should().BeNull();
            persisted["presets"]![0]!["renamePattern"]!.GetValue<string>()
                .Should().Be("updated");
            persisted["presets"]![0]!["futurePresetSetting"]!.GetValue<string>()
                .Should().Be("keep-extension");
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task UpdateAsync_ArrayRemovalAndNullClearing_DoNotRestoreUnknownOrKnownValues()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            var path = Path.Combine(dir, "settings.json");
            await File.WriteAllTextAsync(path, """
                {
                  "presets": [
                    { "name": "A", "futureField": "belongs-to-A" },
                    { "name": "B" }
                  ],
                  "presetStarterSeedVersion": 1,
                  "postProcessActions": [
                    {
                      "name": "custom-script",
                      "enabled": true,
                      "config": "C:\\old\\evil.ps1"
                    }
                  ]
                }
                """);
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);

            await repo.UpdateAsync(settings => settings.Presets.RemoveAt(0));
            await repo.UpdateAsync(settings =>
                settings.PostProcessActions[0].Config = null);

            var persisted = JsonNode.Parse(
                await File.ReadAllTextAsync(path))!.AsObject();
            var presets = persisted["presets"]!.AsArray();
            presets.Should().ContainSingle();
            presets[0]!["name"]!.GetValue<string>().Should().Be("B");
            presets[0]!.AsObject().ContainsKey("futureField").Should().BeFalse();
            var config = persisted["postProcessActions"]![0]!;
            config.AsObject().ContainsKey("config").Should().BeTrue();
            config["config"].Should().BeNull();

            var reloaded = await repo.LoadAsync();
            reloaded.Presets.Should().ContainSingle()
                .Which.Name.Should().Be("B");
            reloaded.PostProcessActions.Should().ContainSingle()
                .Which.Config.Should().BeNull();
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task UpdateAsync_ClearConfig_WritesExplicitNullAndPreservesItemIdentity()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            var path = Path.Combine(dir, "settings.json");
            await File.WriteAllTextAsync(path, """
                {
                  "postProcessActions": [
                    {
                      "name": "custom-script",
                      "enabled": true,
                      "config": "C:\\old\\script.ps1",
                      "futureMetadata": "belongs-to-custom-script"
                    }
                  ]
                }
                """);
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);

            await repo.UpdateAsync(settings =>
                settings.PostProcessActions.Single(action => action.Name == "custom-script")
                    .Config = null);

            var persisted = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            var action = persisted["postProcessActions"]![0]!.AsObject();
            action.ContainsKey("config").Should().BeTrue();
            action["config"].Should().BeNull();
            action["futureMetadata"]!.GetValue<string>().Should()
                .Be("belongs-to-custom-script");
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task SaveAndUpdate_NestedUnknownProperties_RoundTripByStableArrayKey()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);
            var initial = new AppSettings();
            initial.PresetStarterSeedVersion =
                PresetStarterCatalog.CurrentSeedVersion;
            initial.Presets.Add(new PresetDefinitionSettings
            {
                Name = "B",
                RenamePattern = "before"
            });
            await repo.SaveAsync(initial);

            var path = Path.Combine(dir, "settings.json");
            var document = JsonNode.Parse(
                await File.ReadAllTextAsync(path))!.AsObject();
            document["presets"]![0]!["id"] = "future-identity";
            document["presets"]![0]!["futureMetadata"] = JsonNode.Parse("""
                {
                  "owner": "B",
                  "channels": [
                    { "id": "main", "futureFlag": true }
                  ]
                }
                """);
            await File.WriteAllTextAsync(path, document.ToJsonString());

            await repo.UpdateAsync(settings =>
                settings.Presets[0].RenamePattern = "after");
            var loaded = await repo.LoadAsync();
            await repo.SaveAsync(loaded);

            var persisted = JsonNode.Parse(
                await File.ReadAllTextAsync(path))!.AsObject();
            var metadata = persisted["presets"]![0]!["futureMetadata"]!;
            metadata["owner"]!.GetValue<string>().Should().Be("B");
            metadata["channels"]![0]!["futureFlag"]!
                .GetValue<bool>().Should().BeTrue();
            persisted["presets"]![0]!["renamePattern"]!
                .GetValue<string>().Should().Be("after");
            persisted["presets"]![0]!["id"]!
                .GetValue<string>().Should().Be("future-identity");
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task UpdateAsync_NewDuplicateName_DoesNotCopyUnknownDataIntoAnotherPreset()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            var path = Path.Combine(dir, "settings.json");
            await File.WriteAllTextAsync(path, """
                {
                  "presets": [{ "name": "A", "futureField": "belongs-to-original-A" }],
                  "presetStarterSeedVersion": 1
                }
                """);
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);

            await repo.UpdateAsync(settings =>
                settings.Presets.Add(new PresetDefinitionSettings { Name = "A" }));

            var persisted = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            var presets = persisted["presets"]!.AsArray();
            presets.Should().HaveCount(2);
            presets.Should().OnlyContain(item => !item!.AsObject().ContainsKey("futureField"));
        }
        finally
        {
            SafeDelete(dir);
        }
    }

    [Fact]
    public async Task UpdateAsync_PartialChange_PreservesUnrelatedExistingSettings()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            using var repo = new SettingsRepository(new PassthroughEncryption(), dir);
            var original = new AppSettings
            {
                CacheDurationMinutes = 123,
                ThemeMode = ThemeMode.Dark,
            };
            original.OutputFolders.MoviesRoot = "/keep/movies";
            original.Plex.Url = "http://keep-plex";
            await repo.SaveAsync(original);

            await repo.UpdateAsync(settings => settings.ThemeMode = ThemeMode.Light);

            var loaded = await repo.LoadAsync();
            loaded.CacheDurationMinutes.Should().Be(123);
            loaded.OutputFolders.MoviesRoot.Should().Be("/keep/movies");
            loaded.Plex.Url.Should().Be("http://keep-plex");
        }
        finally { SafeDelete(dir); }
    }

    [Fact]
    public async Task SaveAsync_CredentialValues_AreNotWrittenInPlaintext()
    {
        var dir = CreateTempSettingsDir();
        try
        {
            var encryption = new Mock<ISettingsEncryption>();
            encryption.Setup(e => e.Encrypt(It.IsAny<string>()))
                .Returns<string>(value => value switch
                {
                    "tmdb-super-secret" => "ENC-TMDB",
                    "plex-super-secret" => "ENC-PLEX",
                    "jellyfin-super-secret" => "ENC-JELLYFIN",
                    _ => value
                });
            encryption.Setup(e => e.Decrypt(It.IsAny<string>()))
                .Returns<string>(value => value);

            using var repo = new SettingsRepository(encryption.Object, dir);
            var settings = new AppSettings();
            settings.ApiKeys.TmdbApiKey = "tmdb-super-secret";
            settings.Plex.Token = "plex-super-secret";
            settings.Jellyfin.ApiKey = "jellyfin-super-secret";

            await repo.SaveAsync(settings);

            var raw = await File.ReadAllTextAsync(Path.Combine(dir, "settings.json"));
            raw.Should().NotContain("tmdb-super-secret");
            raw.Should().NotContain("plex-super-secret");
            raw.Should().NotContain("jellyfin-super-secret");
        }
        finally { SafeDelete(dir); }
    }

    private static Process StartWriterProcess(
        string dotnetHost,
        string probePath,
        string settingsDirectory,
        string startGate,
        string writerId)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = dotnetHost,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(probePath);
        startInfo.ArgumentList.Add(settingsDirectory);
        startInfo.ArgumentList.Add(startGate);
        startInfo.ArgumentList.Add(writerId);

        return Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start settings writer probe.");
    }
}
