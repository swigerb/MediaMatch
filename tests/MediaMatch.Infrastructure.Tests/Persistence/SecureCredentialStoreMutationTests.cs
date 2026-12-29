using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Infrastructure.Persistence;
using Moq;

namespace MediaMatch.Infrastructure.Tests.Persistence;

public sealed class SecureCredentialStoreMutationTests
{
    [Fact]
    public async Task ClearCredentialRecovery_UnreadableCredential_RemovesRecoveryArchive()
    {
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_secure_clear_store_").FullName;
        try
        {
            var store = new FileSecureCredentialStore(
                new PrefixEncryption(),
                directory);
            await File.WriteAllTextAsync(
                Path.Combine(directory, "credentials.dat"),
                "NOT-VALID-CIPHERTEXT");

            await store.LoadAsync();

            store.CredentialRecoveryArchivePath.Should().NotBeNullOrWhiteSpace();
            store.ClearCredentialRecovery();
            store.CredentialRecoveryArchivePath.Should().BeNull();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveAndUpdateAsync_SettingsWriteFailure_RollsBackCredentialsAndRestoresBothFileHashes(
        bool updateApi)
    {
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_secure_rollback_").FullName;
        var settingsPath = Path.Combine(directory, "settings.json");
        var credentialsPath = Path.Combine(directory, "credentials.dat");
        try
        {
            var encryption = new PrefixEncryption();
            var store = new FileSecureCredentialStore(encryption, directory);
            using var repository = new SettingsRepository(
                encryption,
                directory,
                credentialStore: store);

            var before = new AppSettings();
            before.ApiKeys.OmdbApiKey = "OLD-CREDENTIAL";
            await repository.SaveAsync(before);

            var settingsHashBefore = await Sha256Async(settingsPath);
            var credentialsHashBefore = await Sha256Async(credentialsPath);

            var attributesBefore = File.GetAttributes(settingsPath);
            File.SetAttributes(settingsPath, attributesBefore | FileAttributes.ReadOnly);
            try
            {
                var changed = new AppSettings();
                changed.ApiKeys.OmdbApiKey = "NEW-CREDENTIAL";
                Func<Task> action = updateApi
                    ? async () => await repository.UpdateAsync(
                        settings => settings.ApiKeys.OmdbApiKey = "NEW-CREDENTIAL")
                    : async () => await repository.SaveAsync(changed);

                await action.Should().ThrowAsync<SettingsPersistenceException>();
            }
            finally
            {
                File.SetAttributes(settingsPath, attributesBefore);
            }

            (await Sha256Async(settingsPath)).Should().Equal(settingsHashBefore);
            (await Sha256Async(credentialsPath)).Should().Equal(credentialsHashBefore);
        }
        finally
        {
            if (File.Exists(settingsPath))
                File.SetAttributes(settingsPath, FileAttributes.Normal);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_LegacyPreservedMigrationFailure_PreservesLegacyRenamePatterns()
    {
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_secure_legacy_preserved_").FullName;
        var settingsPath = Path.Combine(directory, "settings.json");
        try
        {
            const string legacyMoviePattern =
                "{Name} ({Year})/{Name} ({Year}){extension}";
            const string legacyEpisodePattern =
                "{SeriesName}/Season {Season}/{SeriesName} - S{Season:D2}E{Episode:D2} - {Title}{extension}";
            var original = JsonSerializer.Serialize(new
            {
                apiKeys = new
                {
                    omdbApiKey = "LEGACY-OMDB-CREDENTIAL"
                },
                renamePatterns = new
                {
                    moviePattern = legacyMoviePattern,
                    seriesPattern = legacyEpisodePattern,
                    animePattern = legacyEpisodePattern
                }
            });
            await File.WriteAllTextAsync(settingsPath, original);

            var encryption = new PrefixEncryption();
            var store = new FailingMigrationCredentialStore(directory);
            using var repository = new SettingsRepository(
                encryption,
                directory,
                credentialStore: store);

            var loaded = await repository.LoadAsync();

            loaded.ApiKeys.OmdbApiKey.Should().Be("LEGACY-OMDB-CREDENTIAL");
            loaded.RenamePatterns.MoviePattern.Should().Be(legacyMoviePattern);
            loaded.RenamePatterns.SeriesPattern.Should().Be(legacyEpisodePattern);
            loaded.RenamePatterns.AnimePattern.Should().Be(legacyEpisodePattern);
            (await File.ReadAllTextAsync(settingsPath)).Should().Be(original);

            store.FailSave = false;
            var migrated = await repository.LoadAsync();
            migrated.RenamePatterns.MoviePattern.Should().NotBe(legacyMoviePattern);
            migrated.RenamePatterns.SeriesPattern.Should().NotBe(legacyEpisodePattern);
            migrated.RenamePatterns.AnimePattern.Should().NotBe(legacyEpisodePattern);

            var migratedSettingsHash = await Sha256Async(settingsPath);
            await repository.LoadAsync();
            (await Sha256Async(settingsPath)).Should().Equal(migratedSettingsHash);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_EncryptedCiphertextRemainsUnchanged_ThrowsSettingsPersistenceException()
    {
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_secure_decrypt_guard_").FullName;
        var settingsPath = Path.Combine(directory, "settings.json");
        try
        {
            var original = Encoding.UTF8.GetBytes(
                "{\"apiKeys\":{\"omdbApiKey\":\"ENC:UNCHANGED-CIPHERTEXT\"}}");
            await File.WriteAllBytesAsync(
                settingsPath,
                original);

            var encryption = new Mock<ISettingsEncryption>();
            encryption.Setup(service => service.IsEncrypted(
                    "ENC:UNCHANGED-CIPHERTEXT"))
                .Returns(true);
            encryption.Setup(service => service.Decrypt(
                    "ENC:UNCHANGED-CIPHERTEXT"))
                .Returns("ENC:UNCHANGED-CIPHERTEXT");
            var store = new FileSecureCredentialStore(encryption.Object, directory);
            using var repository = new SettingsRepository(
                encryption.Object,
                directory,
                credentialStore: store);

            var action = () => repository.LoadAsync();

            await action.Should().ThrowAsync<SettingsPersistenceException>();
            (await File.ReadAllBytesAsync(settingsPath)).Should().Equal(original);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_ReadDeniedButMoveAllowed_PreservesOriginalAndThrows()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_secure_read_acl_").FullName;
        var credentialsPath = Path.Combine(directory, "credentials.dat");
        FileSecurity? originalSecurity = null;
        try
        {
            var encryption = new PrefixEncryption();
            var store = new FileSecureCredentialStore(encryption, directory);
            await store.SaveAsync(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [SecureCredentialKeys.OmdbApiKey] = "ACL-READ-DENIED"
                });

            var originalHash = await Sha256Async(credentialsPath);
            var credentialFile = new FileInfo(credentialsPath);
            originalSecurity = credentialFile.GetAccessControl(
                AccessControlSections.Owner |
                AccessControlSections.Group |
                AccessControlSections.Access);
            var identity = WindowsIdentity.GetCurrent().User
                ?? throw new InvalidOperationException(
                    "Could not resolve the current Windows identity.");
            var deniedSecurity = new FileSecurity(
                credentialsPath,
                AccessControlSections.Access);
            var denyRule = new FileSystemAccessRule(
                identity,
                FileSystemRights.ReadData,
                InheritanceFlags.None,
                PropagationFlags.None,
                AccessControlType.Deny);
            deniedSecurity.AddAccessRule(denyRule);
            credentialFile.SetAccessControl(deniedSecurity);

            var action = () => store.LoadAsync();

            await action.Should().ThrowAsync<CredentialStorageException>();
            var restoredSecurity = credentialFile.GetAccessControl(
                AccessControlSections.Owner |
                AccessControlSections.Group |
                AccessControlSections.Access);
            restoredSecurity.RemoveAccessRuleSpecific(denyRule);
            credentialFile.SetAccessControl(restoredSecurity);
            originalSecurity = null;
            File.Exists(credentialsPath).Should().BeTrue();
            (await Sha256Async(credentialsPath)).Should().Equal(originalHash);
            Directory.GetFiles(directory, "credentials.unreadable-*.dat")
                .Should().BeEmpty();
        }
        finally
        {
            if (originalSecurity is not null && File.Exists(credentialsPath))
                new FileInfo(credentialsPath).SetAccessControl(originalSecurity);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_FileReleasedDuringBackoff_RetriesAndSucceeds()
    {
        var directory = Directory.CreateTempSubdirectory(
            "mediamatch_secure_retry_").FullName;
        var credentialsPath = Path.Combine(directory, "credentials.dat");
        try
        {
            var encryption = new PrefixEncryption();
            var store = new FileSecureCredentialStore(encryption, directory);
            await store.SaveAsync(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [SecureCredentialKeys.OmdbApiKey] = "RETRY-SUCCESS"
                });

            using var holder = new FileStream(
                credentialsPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None);
            var loadTask = store.LoadAsync();
            // The first read has already failed here. The store gives up after about 75 ms, so release the file at once.
            holder.Close();

            var loaded = await loadTask.WaitAsync(TimeSpan.FromSeconds(60));

            loaded[SecureCredentialKeys.OmdbApiKey].Should().Be("RETRY-SUCCESS");
            Directory.GetFiles(directory, "credentials.unreadable-*.dat")
                .Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<byte[]> Sha256Async(string path)
    {
        await using var stream = File.OpenRead(path);
        return await SHA256.HashDataAsync(stream);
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

    private sealed class FailingMigrationCredentialStore(
        string credentialsDirectory) : ISecureCredentialStore
    {
        private readonly string _credentialsPath =
            Path.Combine(credentialsDirectory, "credentials.dat");
        private readonly Dictionary<string, string> _values =
            new(StringComparer.Ordinal);

        public bool FailSave { get; set; } = true;

        public Task<IReadOnlyDictionary<string, string>> LoadAsync(
            CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(
                new Dictionary<string, string>(_values, StringComparer.Ordinal));
        }

        public Task SaveAsync(
            IReadOnlyDictionary<string, string> credentials,
            CancellationToken ct = default)
        {
            if (FailSave)
                throw new CredentialStorageException(
                    "Synthetic credential migration failure.");

            _values.Clear();
            foreach (var pair in credentials)
                _values[pair.Key] = pair.Value;
            return Task.CompletedTask;
        }
    }
}
