using System.Text;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Infrastructure.Persistence;

namespace MediaMatch.Infrastructure.Tests.Persistence;

public sealed class SecureCredentialMigrationTests
{
    [Theory]
    [InlineData("PLAINTEXT-UNIQUE-MARKER", false)]
    [InlineData("ENCRYPTED-UNIQUE-MARKER", true)]
    public async Task LoadAsync_LegacyCredential_MigratesWithoutPlaintextAndIsIdempotent(
        string marker,
        bool encryptLegacyValue)
    {
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_secure_credentials_").FullName;
        try
        {
            var encryption = new PrefixEncryption();
            var persistedValue = encryptLegacyValue
                ? encryption.Encrypt(marker)
                : marker;
            var settingsPath = Path.Combine(directory, "settings.json");
            await File.WriteAllTextAsync(
                settingsPath,
                "{\"apiKeys\":{\"tmdbApiKey\":\"" + persistedValue + "\"}}");
            using var repository = new SettingsRepository(encryption, directory);

            var first = await repository.LoadAsync();
            var credentialsPath = Path.Combine(directory, "credentials.dat");
            var credentialsAfterFirstLoad = await File.ReadAllBytesAsync(credentialsPath);
            var settingsAfterFirstLoad = await File.ReadAllTextAsync(settingsPath);
            var second = await repository.LoadAsync();

            first.ApiKeys.TmdbApiKey.Should().Be(marker);
            second.ApiKeys.TmdbApiKey.Should().Be(marker);
            settingsAfterFirstLoad.Should().NotContain(marker);
            Encoding.UTF8.GetString(credentialsAfterFirstLoad).Should().NotContain(marker);
            (await File.ReadAllBytesAsync(credentialsPath))
                .Should().Equal(credentialsAfterFirstLoad);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadAsync_StoreWriteOrVerifyFailure_PreservesSettingsBytes(
        bool verifyFailure)
    {
        const string marker = "BYTE-IDENTICAL-SECRET-MARKER";
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_secure_failure_").FullName;
        try
        {
            var settingsPath = Path.Combine(directory, "settings.json");
            var original = Encoding.UTF8.GetBytes(
                "{\"themeMode\":2,\"apiKeys\":{\"omdbApiKey\":\"" + marker + "\"}}");
            await File.WriteAllBytesAsync(settingsPath, original);
            var store = new FailingCredentialStore(
                failWrite: !verifyFailure,
                corruptVerification: verifyFailure);
            using var repository = new SettingsRepository(
                new PrefixEncryption(),
                directory,
                credentialStore: store);

            var loaded = await repository.LoadAsync();

            loaded.ApiKeys.OmdbApiKey.Should().Be(marker);
            (await File.ReadAllBytesAsync(settingsPath)).Should().Equal(original);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SaveAsync_AllSecretKinds_NeverAppearInSettingsOrExceptionText()
    {
        const string marker = "ALL-SECRET-MARKER";
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_secret_scan_").FullName;
        try
        {
            var settings = new AppSettings();
            settings.ApiKeys.TmdbApiKey = marker;
            settings.ApiKeys.OmdbApiKey = marker;
            settings.ApiKeys.TvdbApiKey = marker;
            settings.ApiKeys.TvdbPin = marker;
            settings.ApiKeys.OpenSubtitlesApiKey = marker;
            settings.Plex.Token = marker;
            settings.Jellyfin.ApiKey = marker;
            settings.LlmSettings.OpenAiApiKey = marker;
            settings.LlmSettings.AzureOpenAiApiKey = marker;
            using var repository = new SettingsRepository(
                new PrefixEncryption(),
                directory);

            SettingsPersistenceException? error = null;
            try
            {
                await repository.SaveAsync(settings);
            }
            catch (SettingsPersistenceException ex)
            {
                error = ex;
            }

            error.Should().BeNull();
            var settingsText = await File.ReadAllTextAsync(
                Path.Combine(directory, "settings.json"));
            var credentialsText = await File.ReadAllTextAsync(
                Path.Combine(directory, "credentials.dat"));
            string.Join(
                    Environment.NewLine,
                    settingsText,
                    credentialsText,
                    error?.ToString())
                .Should()
                .NotContain(marker);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SaveAsync_StoreFailure_ExceptionAndPartialFiles_DoNotExposeSecret()
    {
        const string marker = "EXCEPTION-TEXT-SECRET-MARKER";
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_secret_failure_").FullName;
        try
        {
            var settings = new AppSettings();
            settings.ApiKeys.TmdbApiKey = marker;
            using var repository = new SettingsRepository(
                new PrefixEncryption(),
                directory,
                credentialStore: new FailingCredentialStore(
                    failWrite: true,
                    corruptVerification: false));

            var action = () => repository.SaveAsync(settings);

            var error = await action.Should().ThrowAsync<SettingsPersistenceException>();
            error.Which.ToString().Should().NotContain(marker);
            File.Exists(Path.Combine(directory, "settings.json")).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class PrefixEncryption : ISettingsEncryption
    {
        private const string Prefix = "ENC:";

        public string Encrypt(string plainText) =>
            Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(plainText));

        public string Decrypt(string cipherText)
        {
            if (!IsEncrypted(cipherText))
                return cipherText;

            return Encoding.UTF8.GetString(
                Convert.FromBase64String(cipherText[Prefix.Length..]));
        }

        public bool IsEncrypted(string value) =>
            value.StartsWith(Prefix, StringComparison.Ordinal);
    }

    private sealed class FailingCredentialStore(
        bool failWrite,
        bool corruptVerification) : ISecureCredentialStore
    {
        private Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public Task<IReadOnlyDictionary<string, string>> LoadAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(
                new Dictionary<string, string>(_values, StringComparer.Ordinal));

        public Task SaveAsync(
            IReadOnlyDictionary<string, string> credentials,
            CancellationToken ct = default)
        {
            if (failWrite)
                throw new CredentialStorageException("Synthetic write failure.");

            _values = new Dictionary<string, string>(
                credentials,
                StringComparer.Ordinal);
            if (corruptVerification && _values.Count > 0)
                _values[_values.Keys.First()] = "verification-mismatch";
            return Task.CompletedTask;
        }
    }
}
