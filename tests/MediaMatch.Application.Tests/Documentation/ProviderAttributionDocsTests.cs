using FluentAssertions;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure;
using MediaMatch.Infrastructure.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MediaMatch.Application.Tests.Documentation;

public sealed class ProviderAttributionDocsTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Fact]
    public void RegisteredProviders_AttributionMetadata_IsSyncedAcrossDocumentation()
    {
        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            $"mediamatch-attribution-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);

        try
        {
            var services = new ServiceCollection();
            services.AddMediaMatchInfrastructure(persistentCacheDirectory: tempDirectory);
            services.AddMediaMatchSqliteCache(tempDirectory);
            services.AddMediaMatchLocalImdbIndex(tempDirectory);
            services.AddMediaMatchApplication();

            using var provider = services.BuildServiceProvider();
            var registry = provider.GetRequiredService<IMediaProviderRegistry>();
            var providers = registry.Providers;

            providers.Should().NotBeEmpty();

            var readme = File.ReadAllText(Path.Combine(RepositoryRoot, "README.md"));
            var notices = File.ReadAllText(
                Path.Combine(RepositoryRoot, "THIRD_PARTY_NOTICES.md"));

            foreach (var metadataProvider in providers)
            {
                metadataProvider.AttributionText.Should().NotBeNullOrWhiteSpace(
                    $"{metadataProvider.DisplayName} should provide attribution text.");
                metadataProvider.AttributionUrl.Should().NotBeNullOrWhiteSpace(
                    $"{metadataProvider.DisplayName} should provide an attribution URL.");

                readme.Should().Contain(metadataProvider.AttributionText!,
                    $"{metadataProvider.DisplayName} attribution should appear in README.md.");
                notices.Should().Contain(metadataProvider.AttributionText!,
                    $"{metadataProvider.DisplayName} attribution should appear in THIRD_PARTY_NOTICES.md.");

                IsMarkdownLink(readme, metadataProvider.AttributionUrl!).Should().BeTrue(
                    $"{metadataProvider.DisplayName} attribution URL should be a link in README.md.");
                IsMarkdownLink(notices, metadataProvider.AttributionUrl!).Should().BeTrue(
                    $"{metadataProvider.DisplayName} attribution URL should be a link in THIRD_PARTY_NOTICES.md.");
            }
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    private static bool IsMarkdownLink(string document, string url) =>
        document.Contains($"({url})", StringComparison.Ordinal) ||
        document.Contains($"<{url}>", StringComparison.Ordinal);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var gitMarker = Path.Combine(directory.FullName, ".git");
            if ((Directory.Exists(gitMarker) || File.Exists(gitMarker)) &&
                File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate the MediaMatch repository root.");
    }
}
