using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class CredentialedProviderLiveTests
{
    private const string OpenSubtitlesKeyVariable = "MEDIAMATCH_OPENSUBTITLES_API_KEY";
    private const string OmdbKeyVariable = "MEDIAMATCH_OMDB_API_KEY";
    private const string UnknownKey = "mediamatch-live-test-unknown-key";

    [CredentialedLiveFact(OpenSubtitlesKeyVariable)]
    public async Task OpenSubtitles_RealAndUnknownKeys_TestAsValidAndInvalid()
    {
        using var services = CreateServices();
        var validator = CreateValidator(services);

        var valid = await validator.ValidateAsync("opensubtitles", ReadKey(OpenSubtitlesKeyVariable));
        var invalid = await validator.ValidateAsync("opensubtitles", UnknownKey);

        valid.Status.Should().Be(ProviderKeyValidationStatus.Valid);
        invalid.Status.Should().Be(ProviderKeyValidationStatus.InvalidKey);
    }

    [CredentialedLiveFact(OpenSubtitlesKeyVariable)]
    public async Task OpenSubtitles_ApiKeyWithoutUserLogin_DownloadsSubRip()
    {
        using var services = CreateServices();
        var diagnostics = new ProviderFailureDiagnostics();
        var provider = new OpenSubtitlesProvider(
            ProviderHttpClients.CreateClient(services, ProviderHttpClientNames.OpenSubtitles),
            new ApiConfiguration(),
            new ApiKeySettings { OpenSubtitlesApiKey = ReadKey(OpenSubtitlesKeyVariable) },
            NullLogger<OpenSubtitlesProvider>.Instance,
            failureDiagnostics: diagnostics);
        using var failures = diagnostics.BeginScope();

        var results = await provider.SearchAsync("The Matrix", "en");
        results.Should().NotBeEmpty();
        await using var stream = await provider.DownloadAsync(results[0]);
        using var reader = new StreamReader(stream);
        var subtitle = await reader.ReadToEndAsync();

        subtitle.Should().Contain(" --> ");
        failures.Failures.Should().BeEmpty();
        provider.LastDownloadQuota.Should().NotBeNull();
        provider.LastDownloadQuota!.Remaining.Should().BeInRange(0, 99);
        provider.LastDownloadQuota.ResetsAtUtc.Should().NotBeNull();
    }

    // Searches use none of the daily downloads.
    [CredentialedLiveFact(OpenSubtitlesKeyVariable)]
    public async Task OpenSubtitles_PublishedReferenceVideo_HasTheReferenceHashAndIsAccepted()
    {
        var path = Path.Combine(Path.GetTempPath(), $"MediaMatch-breakdance-{Guid.NewGuid():N}.avi");
        try
        {
            using (var http = new HttpClient())
            {
                await using var source = await http.GetStreamAsync(
                    "https://opensubtitles.github.io/oshash/downloads/breakdance.avi");
                await using var target = File.Create(path);
                await source.CopyToAsync(target);
            }

            var hash = await OpenSubtitlesHash.TryComputeAsync(path);
            hash.Should().Be(new VideoFileHash("8e245d9679d31e12", 12_909_756));

            using var services = CreateServices();
            var diagnostics = new ProviderFailureDiagnostics();
            var provider = new OpenSubtitlesProvider(
                ProviderHttpClients.CreateClient(services, ProviderHttpClientNames.OpenSubtitles),
                new ApiConfiguration(),
                new ApiKeySettings { OpenSubtitlesApiKey = ReadKey(OpenSubtitlesKeyVariable) },
                NullLogger<OpenSubtitlesProvider>.Instance,
                failureDiagnostics: diagnostics);
            using var failures = diagnostics.BeginScope();

            var results = await provider.SearchByHashAsync(hash!.Value, hash.FileSize, "all");

            failures.Failures.Should().BeEmpty();
            results.Should().NotBeEmpty().And.OnlyContain(subtitle => subtitle.IsExactMatch);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [CredentialedLiveFact(OmdbKeyVariable)]
    public async Task Omdb_RealAndUnknownKeys_TestAsValidAndInvalid()
    {
        using var services = CreateServices();
        var validator = CreateValidator(services);

        var valid = await validator.ValidateAsync("omdb", ReadKey(OmdbKeyVariable));
        var invalid = await validator.ValidateAsync("omdb", UnknownKey);

        valid.Status.Should().Be(ProviderKeyValidationStatus.Valid);
        invalid.Status.Should().Be(ProviderKeyValidationStatus.InvalidKey);
    }

    [CredentialedLiveFact(OmdbKeyVariable)]
    public async Task Omdb_RealKey_FindsMovieAndSeriesCandidates()
    {
        using var services = CreateServices();
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var cacheDirectory = Path.Combine(Path.GetTempPath(), "MediaMatch-omdb-live", Guid.NewGuid().ToString("N"));
        try
        {
            var provider = new OmdbMetadataProvider(
                ProviderHttpClients.CreateClient(services, ProviderHttpClientNames.Omdb),
                new MetadataCache(memoryCache, persistentCacheDirectory: cacheDirectory),
                new ApiConfiguration { OmdbApiKey = ReadKey(OmdbKeyVariable) },
                NullLogger<OmdbMovieProvider>.Instance);

            var movies = await provider.SearchAsync("The Matrix", 1999);
            var series = await ((IEpisodeProvider)provider).SearchAsync("Shameless");

            movies.Should().Contain(movie => movie.Name == "The Matrix" && movie.Year == 1999);
            series.Should().Contain(result => result.Name.StartsWith("Shameless", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(cacheDirectory))
                Directory.Delete(cacheDirectory, recursive: true);
        }
    }

    private static ServiceProvider CreateServices()
    {
        var configuration = new ApiConfiguration();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(configuration);
        services.AddProviderHttpClients(configuration);
        return services.BuildServiceProvider();
    }

    private static ProviderKeyValidator CreateValidator(IServiceProvider services) =>
        new(services.GetRequiredService<IHttpClientFactory>(), new ApiConfiguration());

    private static string ReadKey(string variable) =>
        Environment.GetEnvironmentVariable(variable)!.Trim();

    public sealed class CredentialedLiveFactAttribute : FactAttribute
    {
        public CredentialedLiveFactAttribute(string keyVariable)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(keyVariable)))
                Skip = $"Set {keyVariable} to run this credentialed live provider test.";
        }
    }
}
