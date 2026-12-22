using System.Text.Json.Nodes;
using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Infrastructure.Persistence;

namespace MediaMatch.App.Tests.Configuration;

public sealed class SettingsStartupStateTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("""{"presets":[{"name":"Mine","keyboardShortcut":"Ctrl+1"}]}""")]
    [InlineData("""{"presets":[{"name":"Mine","keyboardShortcut":"Ctrl+Shift+1"}]}""")]
    public async Task SavePresetsAsync_AfterDeletingStarter_DoesNotResurrectIt(
        string? profile)
    {
        var directory = Directory.CreateTempSubdirectory("mm_presets_").FullName;
        try
        {
            if (profile is not null)
                await File.WriteAllTextAsync(
                    Path.Combine(directory, "settings.json"),
                    profile);
            using var repository = new SettingsRepository(
                new PassthroughEncryption(),
                directory);
            var initial = await repository.LoadAsync();
            initial.Presets.RemoveAll(preset => preset.Name == "Plex Movies")
                .Should().Be(1);

            await PresetManagerSession.SavePresetsAsync(
                repository,
                initial.Presets);
            using var reopened = new SettingsRepository(
                new PassthroughEncryption(),
                directory);
            var reloaded = await reopened.LoadAsync();

            reloaded.Presets.Select(preset => preset.Name)
                .Should().Equal(initial.Presets.Select(preset => preset.Name));
            var document = JsonNode.Parse(
                await File.ReadAllTextAsync(Path.Combine(directory, "settings.json")))!;
            document["presetStarterSeedVersion"]!.GetValue<int>()
                .Should().Be(PresetStarterCatalog.CurrentSeedVersion);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_LegacyShortcut_PreservesExactUnknownPresetFields()
    {
        var directory = Directory.CreateTempSubdirectory("mm_presets_").FullName;
        try
        {
            var path = Path.Combine(directory, "settings.json");
            await File.WriteAllTextAsync(
                path,
                """{"presets":[{"name":"Mine","keyboardShortcut":"Ctrl+1","futureField":{"exact":["user-value",42,null]}}],"futureRoot":true}""");
            using var repository = new SettingsRepository(
                new PassthroughEncryption(),
                directory);

            var loaded = await repository.LoadAsync();

            loaded.Presets.Single(preset => preset.Name == "Mine")
                .KeyboardShortcut.Should().Be("Ctrl+Shift+1");
            await PresetManagerSession.SavePresetsAsync(
                repository,
                loaded.Presets);
            var document = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
            document["presets"]![0]!["futureField"]!.ToJsonString()
                .Should().Be("""{"exact":["user-value",42,null]}""");
            document["futureRoot"]!.GetValue<bool>().Should().BeTrue();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_UserPresetNamedLikeStarter_PreservesDestinationPolicy()
    {
        var directory = Directory.CreateTempSubdirectory("mm_presets_").FullName;
        try
        {
            var path = Path.Combine(directory, "settings.json");
            await File.WriteAllTextAsync(
                path,
                """{"outputFolders":{"moviesRoot":"library"},"presets":[{"name":"Simple In-Place","renamePattern":"","outputFolder":"","inPlace":false,"includeFilter":"*.avi"}]}""");
            using var repository = new SettingsRepository(
                new PassthroughEncryption(),
                directory);

            var loaded = await repository.LoadAsync();

            loaded.OutputFolders.MoviesRoot.Should().Be("library");
            var userPreset = loaded.Presets.Single(
                preset => preset.Name == "Simple In-Place");
            userPreset.IncludeFilter.Should().Be("*.avi");
            userPreset.InPlace.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_FreshProfile_DoesNotCreateFilesOrDirectory()
    {
        var parent = Directory.CreateTempSubdirectory("mm_fresh_").FullName;
        try
        {
            var directory = Path.Combine(parent, "settings");
            using var repository = new SettingsRepository(
                new PassthroughEncryption(),
                directory);

            var settings = await repository.LoadAsync();

            settings.Presets.Should().HaveCount(4);
            Directory.Exists(directory).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public async Task Load_CorruptSettings_ReturnsRecoverableFailureWithoutReplacingFile()
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_startup_settings_").FullName;
        var path = Path.Combine(directory, "settings.json");
        const string contents = """{"themeMode":""";
        try
        {
            await File.WriteAllTextAsync(path, contents);
            using var repository = new SettingsRepository(new PassthroughEncryption(), directory);

            var result = SettingsStartupLoader.Load(repository);

            result.LoadFailed.Should().BeTrue();
            result.LoadError.Should().NotBeNull();
            result.Settings.ThemeMode.Should().Be(ThemeMode.System);
            (await File.ReadAllTextAsync(path)).Should().Be(contents);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"presets":null}""")]
    [InlineData("""{"presets":[null,{"name":"Valid"}]}""")]
    [InlineData("""{"presets":[{"name":null,"keyboardShortcut":"Ctrl+1"}]}""")]
    [InlineData("""{"presets":[{"name":null}],"presetStarterSeedVersion":1}""")]
    [InlineData("""{"presets":[{"name":"A","keyboardShortcut":"Ctrl+1"}],"Presets":[{"name":"B","keyboardShortcut":"Ctrl+2","futureField":7}]}""")]
    public async Task Load_InvalidPresetShape_ReturnsRecoveryStateWithoutReplacingFile(
        string contents)
    {
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_startup_presets_").FullName;
        var path = Path.Combine(directory, "settings.json");
        try
        {
            await File.WriteAllTextAsync(path, contents);
            var original = await File.ReadAllBytesAsync(path);
            using var repository = new SettingsRepository(
                new PassthroughEncryption(),
                directory);

            var result = SettingsStartupLoader.Load(repository);

            result.LoadFailed.Should().BeTrue();
            result.LoadError.Should().BeOfType<SettingsPersistenceException>();
            result.Settings.ThemeMode.Should().Be(ThemeMode.System);
            (await File.ReadAllBytesAsync(path)).Should().Equal(original);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Load_LockedSettings_ReturnsRecoverableFailure()
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_startup_locked_").FullName;
        var path = Path.Combine(directory, "settings.json");
        try
        {
            await File.WriteAllTextAsync(path, "{}");
            await using var exclusive = new FileStream(
                path,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None);
            using var repository = new SettingsRepository(new PassthroughEncryption(), directory);

            var result = SettingsStartupLoader.Load(repository);

            result.LoadFailed.Should().BeTrue();
            result.LoadError.Should().NotBeNull();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Load_UnreadableCredentials_ReturnsStartupRecoveryState()
    {
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_startup_credentials_").FullName;
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory, "settings.json"),
                "{}");
            var credentialPath = Path.Combine(directory, "credentials.dat");
            var original = "not-json-or-encrypted";
            await File.WriteAllTextAsync(credentialPath, original);
            var encryption = new PassthroughEncryption();
            var store = new FileSecureCredentialStore(encryption, directory);
            using var repository = new SettingsRepository(
                encryption,
                directory,
                credentialStore: store);

            var result = SettingsStartupLoader.Load(repository);

            result.LoadFailed.Should().BeFalse();
            result.CredentialRecoveryOccurred.Should().BeTrue();
            result.CredentialRecoveryArchivePath.Should().NotBeNullOrWhiteSpace();
            File.Exists(credentialPath).Should().BeFalse();
            (await File.ReadAllTextAsync(result.CredentialRecoveryArchivePath!))
                .Should().Be(original);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class PassthroughEncryption : ISettingsEncryption
    {
        public string Encrypt(string plainText) => plainText;

        public string Decrypt(string cipherText) => cipherText;

        public bool IsEncrypted(string value) => false;
    }
}
