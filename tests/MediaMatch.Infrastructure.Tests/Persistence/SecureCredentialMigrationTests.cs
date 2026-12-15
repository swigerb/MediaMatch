using System.Text;
using System.Security.Cryptography;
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

    [Fact]
    public async Task LoadAsync_CorruptCredentialStore_PreservesOriginalAndAllowsSave()
    {
        const string marker = "CORRUPT-CREDENTIAL-BYTES";
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_corrupt_credentials_").FullName;
        try
        {
            var settingsPath = Path.Combine(directory, "settings.json");
            var settingsBytes = Encoding.UTF8.GetBytes(
                """{"themeMode":2,"apiKeys":{"tmdbApiKey":""}}""");
            await File.WriteAllBytesAsync(settingsPath, settingsBytes);
            var credentialPath = Path.Combine(directory, "credentials.dat");
            var corruptBytes = Encoding.UTF8.GetBytes(marker);
            await File.WriteAllBytesAsync(credentialPath, corruptBytes);
            string? recoveryWarning = null;
            var store = new FileSecureCredentialStore(
                new PrefixEncryption(),
                directory,
                warning => recoveryWarning = warning);
            using var repository = new SettingsRepository(
                new PrefixEncryption(),
                directory,
                credentialStore: store);

            var loaded = await repository.LoadAsync();

            loaded.ApiKeys.TmdbApiKey.Should().BeEmpty();
            (await File.ReadAllBytesAsync(settingsPath)).Should().Equal(settingsBytes);
            var archive = Directory.GetFiles(
                    directory,
                    "credentials.unreadable-*.dat")
                .Should()
                .ContainSingle()
                .Which;
            (await File.ReadAllBytesAsync(archive)).Should().Equal(corruptBytes);
            File.Exists(credentialPath).Should().BeFalse();
            recoveryWarning.Should().NotBeNull()
                .And.NotContain(marker);

            loaded.ApiKeys.TmdbApiKey = "replacement-key";
            await repository.SaveAsync(loaded);

            var reloaded = await repository.LoadAsync();
            reloaded.ApiKeys.TmdbApiKey.Should().Be("replacement-key");
            (await File.ReadAllBytesAsync(archive)).Should().Equal(corruptBytes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_ForeignDpapiCredentialStore_PreservesOriginalAndAllowsSave()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_foreign_dpapi_").FullName;
        try
        {
            var settingsPath = Path.Combine(directory, "settings.json");
            var settingsBytes = Encoding.UTF8.GetBytes(
                """{"themeMode":1,"apiKeys":{"omdbApiKey":""}}""");
            await File.WriteAllBytesAsync(settingsPath, settingsBytes);
            var credentialPath = Path.Combine(directory, "credentials.dat");
#pragma warning disable CA1416
            var foreignBytes = ProtectedData.Protect(
                Encoding.UTF8.GetBytes("""{"providers.omdb.api_key":"foreign-key"}"""),
                optionalEntropy: Encoding.UTF8.GetBytes("foreign-user-entropy"),
                DataProtectionScope.CurrentUser);
#pragma warning restore CA1416
            var original = "ENC:" + Convert.ToBase64String(foreignBytes);
            await File.WriteAllTextAsync(credentialPath, original);
#pragma warning disable CA1416
            var encryption = new SettingsEncryption();
#pragma warning restore CA1416
            var store = new FileSecureCredentialStore(encryption, directory);
            using var repository = new SettingsRepository(
                encryption,
                directory,
                credentialStore: store);

            var loaded = await repository.LoadAsync();

            loaded.ApiKeys.OmdbApiKey.Should().BeEmpty();
            (await File.ReadAllBytesAsync(settingsPath)).Should().Equal(settingsBytes);
            var archive = Directory.GetFiles(
                    directory,
                    "credentials.unreadable-*.dat")
                .Should()
                .ContainSingle()
                .Which;
            (await File.ReadAllTextAsync(archive)).Should().Be(original);

            loaded.ApiKeys.OmdbApiKey = "replacement-omdb-key";
            await repository.SaveAsync(loaded);

            var reloaded = await repository.LoadAsync();
            reloaded.ApiKeys.OmdbApiKey.Should().Be("replacement-omdb-key");
            (await File.ReadAllTextAsync(archive)).Should().Be(original);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_LockedCredentialStore_FailsWithoutMovingOriginal()
    {
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_locked_credentials_").FullName;
        try
        {
            var credentialPath = Path.Combine(directory, "credentials.dat");
            var original = "locked-valid-ciphertext";
            await File.WriteAllTextAsync(credentialPath, original);
            await using var blocker = new FileStream(
                credentialPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None);
            var store = new FileSecureCredentialStore(
                new PassthroughEncryption(),
                directory);

            var action = () => store.LoadAsync();

            await action.Should().ThrowAsync<CredentialStorageException>();
            File.Exists(credentialPath).Should().BeTrue();
            blocker.Position = 0;
            using var reader = new StreamReader(blocker, leaveOpen: true);
            (await reader.ReadToEndAsync()).Should().Be(original);
            Directory.GetFiles(
                    directory,
                    "credentials.unreadable-*.dat")
                .Should()
                .BeEmpty();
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

    private sealed class PassthroughEncryption : ISettingsEncryption
    {
        public string Encrypt(string plainText) => plainText;

        public string Decrypt(string cipherText) => cipherText;

        public bool IsEncrypted(string value) => false;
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
