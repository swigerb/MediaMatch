using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Infrastructure.Persistence;

namespace MediaMatch.App.Tests.Configuration;

public sealed class SettingsStartupStateTests
{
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
