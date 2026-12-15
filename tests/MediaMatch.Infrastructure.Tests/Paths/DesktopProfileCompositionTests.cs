using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Paths;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Observability;
using MediaMatch.Infrastructure.Persistence;
using MediaMatch.Infrastructure.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MediaMatch.Infrastructure.Tests.Paths;

[Collection("Global diagnostics")]
public sealed class DesktopProfileCompositionTests
{
    [Fact]
    public async Task EnvironmentOverrides_RouteSettingsLogsCacheAndIndexThroughDi()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_profile_composition_");
        var profileDirectory = Path.Combine(root.FullName, "profile");
        var logDirectory = Path.Combine(root.FullName, "logs");
        var previousSettingsDirectory =
            Environment.GetEnvironmentVariable(MediaMatchPaths.SettingsDirectoryVariable);
        var previousLogDirectory =
            Environment.GetEnvironmentVariable(MediaMatchPaths.LogDirectoryVariable);

        try
        {
            Environment.SetEnvironmentVariable(
                MediaMatchPaths.SettingsDirectoryVariable,
                profileDirectory);
            Environment.SetEnvironmentVariable(
                MediaMatchPaths.LogDirectoryVariable,
                logDirectory);

            var paths = new MediaMatchPaths();
            paths.SettingsDirectory.Should().Be(Path.GetFullPath(profileDirectory));
            paths.LogDirectory.Should().Be(Path.GetFullPath(logDirectory));
            paths.SettingsFilePath.Should().Be(
                Path.Combine(Path.GetFullPath(profileDirectory), "settings.json"));
            paths.CacheDirectory.Should().Be(
                Path.Combine(Path.GetFullPath(profileDirectory), "cache"));
            paths.IndexDirectory.Should().Be(
                Path.Combine(Path.GetFullPath(profileDirectory), "index"));

            Directory.CreateDirectory(paths.IndexDirectory);
            await File.WriteAllBytesAsync(
                Path.Combine(paths.IndexDirectory, "imdb.db"),
                [1, 2, 3]);

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddHttpClient();
            services.AddSingleton(paths);
            services.AddSingleton<ISettingsEncryption, PassthroughEncryption>();
            services.AddSingleton<ISecureCredentialStore>(sp =>
                new FileSecureCredentialStore(
                    sp.GetRequiredService<ISettingsEncryption>()));
            services.AddSingleton<ISettingsRepository>(sp =>
                new SettingsRepository(
                    sp.GetRequiredService<ISettingsEncryption>(),
                    credentialStore: sp.GetRequiredService<ISecureCredentialStore>()));
            services.AddMediaMatchSqliteCache(paths.CacheDirectory);
            services.AddMediaMatchLocalImdbIndex();

            await using var provider = services.BuildServiceProvider();
            provider.GetRequiredService<ISettingsRepository>()
                .Should().BeOfType<SettingsRepository>()
                .Which.SettingsDirectory.Should().Be(paths.SettingsDirectory);
            var settings = new AppSettings
            {
                ApiKeys = new ApiKeySettings
                {
                    TmdbApiKey = "isolated-key"
                }
            };
            await provider.GetRequiredService<ISettingsRepository>()
                .SaveAsync(settings);

            (await provider.GetRequiredService<IMetadataCacheStore>()
                .ValidateAsync()).Should().BeTrue();
            provider.GetRequiredService<ILocalImdbIndexService>()
                .IsInstalled.Should().BeTrue();

            using (var logger = SerilogConfig
                       .CreateConfiguration(enableConsole: false)
                       .CreateLogger())
            {
                logger.Information("Isolated desktop profile");
            }

            File.Exists(paths.SettingsFilePath).Should().BeTrue();
            File.Exists(paths.CredentialFilePath).Should().BeTrue();
            File.Exists(Path.Combine(paths.CacheDirectory, "metadata.db"))
                .Should().BeTrue();
            File.Exists(Path.Combine(paths.IndexDirectory, "imdb.db"))
                .Should().BeTrue();
            Directory.GetFiles(paths.LogDirectory, "*.log")
                .Should().ContainSingle();
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                MediaMatchPaths.SettingsDirectoryVariable,
                previousSettingsDirectory);
            Environment.SetEnvironmentVariable(
                MediaMatchPaths.LogDirectoryVariable,
                previousLogDirectory);
            root.Delete(recursive: true);
        }
    }

    private sealed class PassthroughEncryption : ISettingsEncryption
    {
        public string Encrypt(string plainText) => plainText;

        public string Decrypt(string cipherText) => cipherText;

        public bool IsEncrypted(string value) => false;
    }
}
