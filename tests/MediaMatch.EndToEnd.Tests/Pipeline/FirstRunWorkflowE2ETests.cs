using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Persistence;
using MediaMatch.Infrastructure.Providers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace MediaMatch.EndToEnd.Tests.Pipeline;

public sealed class FirstRunWorkflowE2ETests
{
    [Fact]
    public async Task TmdbKeySavedBeforeRestart_DefaultPreview_AppliesExactlyAndRefusesCollision()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_first_run_").FullName;
        try
        {
            var settingsDirectory = Path.Combine(root, "settings");
            var outputRoot = Path.Combine(root, "library");
            Directory.CreateDirectory(outputRoot);
            var encryption = new Mock<ISettingsEncryption>();
            encryption.Setup(instance => instance.Encrypt(It.IsAny<string>()))
                .Returns<string>(value => value);
            encryption.Setup(instance => instance.Decrypt(It.IsAny<string>()))
                .Returns<string>(value => value);

            using (var writer = new SettingsRepository(encryption.Object, settingsDirectory))
            {
                await writer.UpdateAsync(
                    settings => settings.ApiKeys.TmdbApiKey = "SYNTHETIC_TMDB_KEY");
            }

            // Simulate the restart that activates provider configuration in the GUI.
            AppSettings restartedSettings;
            using (var reader = new SettingsRepository(encryption.Object, settingsDirectory))
            {
                restartedSettings = await reader.LoadAsync();
            }

            const string searchJson = """
                {"results":[{"id":27205,"title":"Inception","original_title":"Inception","release_date":"2010-07-15","original_language":"en"}]}
                """;
            const string detailsJson = """
                {"id":27205,"title":"Inception","original_title":"Inception","release_date":"2010-07-15","overview":"A dream.","original_language":"en","vote_average":8.4,"runtime":148,"genres":[],"credits":{"cast":[],"crew":[]},"release_dates":{"results":[]}}
                """;
            var requestedUrls = new List<string>();
            var handler = new Mock<HttpMessageHandler>();
            handler.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
                {
                    var url = request.RequestUri!.ToString();
                    requestedUrls.Add(url);
                    var body = url.Contains("/search/movie", StringComparison.Ordinal)
                        ? searchJson
                        : detailsJson;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(body, Encoding.UTF8, "application/json")
                    };
                });
            var config = new ApiConfiguration
            {
                TmdbApiKey = restartedSettings.ApiKeys.TmdbApiKey
            };
            var provider = new TmdbMovieProvider(
                new MediaMatchHttpClient(
                    new HttpClient(handler.Object),
                    NullLogger<MediaMatchHttpClient>.Instance,
                    maxRetries: 0),
                new MetadataCache(new MemoryCache(new MemoryCacheOptions())),
                config,
                NullLogger<TmdbMovieProvider>.Instance);
            var pipeline = new MatchingPipeline([], [provider]);
            var previewService = new RenamePreviewService(
                pipeline,
                new ScribanExpressionEngine());
            var organizationService = new FileOrganizationService(
                previewService,
                new PhysicalFileSystem());
            var inputPath = Path.Combine(root, "Inception.2010.mkv");
            await File.WriteAllTextAsync(inputPath, "first-content");

            var plan = await previewService.PreviewPlanAsync(
                [inputPath],
                restartedSettings.RenamePatterns.MoviePattern,
                outputRoot,
                RenameAction.Move);
            var applied = await organizationService.ApplyAsync(plan);

            var destination = Path.Combine(
                outputRoot,
                "Inception (2010)",
                "Inception (2010).mkv");
            applied.Should().ContainSingle().Which.Success.Should().BeTrue();
            plan.Items[0].NewPath.Should().Be(destination);
            File.Exists(inputPath).Should().BeFalse();
            var destinationContents = await File.ReadAllTextAsync(destination);
            destinationContents.Should().Be("first-content");
            requestedUrls.Should().Contain(
                url => url.Contains("api_key=SYNTHETIC_TMDB_KEY", StringComparison.Ordinal));

            var conflictingInput = Path.Combine(root, "Inception.2010.release.mkv");
            await File.WriteAllTextAsync(conflictingInput, "second-content");
            var collisionPlan = await previewService.PreviewPlanAsync(
                [conflictingInput],
                restartedSettings.RenamePatterns.MoviePattern,
                outputRoot,
                RenameAction.Move);
            var collision = await organizationService.ApplyAsync(collisionPlan);

            collision.Should().ContainSingle().Which.Success.Should().BeFalse();
            File.ReadAllText(conflictingInput).Should().Be("second-content");
            File.ReadAllText(destination).Should().Be("first-content");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
