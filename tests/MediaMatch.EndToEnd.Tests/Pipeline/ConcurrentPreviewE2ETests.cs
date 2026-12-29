using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Web;
using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.EndToEnd.Tests.Fixtures;
using MediaMatch.Infrastructure;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.DependencyInjection;

namespace MediaMatch.EndToEnd.Tests.Pipeline;

public sealed class ConcurrentPreviewE2ETests
{
    [Fact]
    public async Task PreviewPlan_MixedBatch_MatchesOneFileAtATimeWithoutRepeatingRequests()
    {
        using var temp = new TempDirectoryFixture();
        var files = Enumerable.Range(1, 8)
            .Select(episode => $"Signal.S01E{episode:00}.mkv")
            .Concat(Enumerable.Range(0, 12).Select(index => $"Film.{(char)('A' + index)}x.2010.mkv"))
            .Append("Unknown.Thing.1999.mkv")
            .Select(temp.CreateFile)
            .ToArray();

        var one = new FixtureHandler();
        var single = new List<FileOrganizationResult>();
        using (var services = CreateServices(one))
        {
            foreach (var file in files)
                single.AddRange((await PreviewAsync(services, temp, [file])).Items);
        }

        var many = new FixtureHandler();
        IReadOnlyList<FileOrganizationResult> batch;
        using (var services = CreateServices(many))
            batch = (await PreviewAsync(services, temp, files)).Items;

        batch.Should().BeEquivalentTo(single, options => options.WithStrictOrdering());
        batch.Count(item => item.Success).Should().Be(files.Length - 1);
        batch[3].NewPath.Should().EndWith("Signal - S01E04 - Part 4.mkv");
        many.Requests.Should().BeEquivalentTo(one.Requests);
        many.Requests.Count(url => url.Contains("search/shows", StringComparison.Ordinal)).Should().Be(1);
        many.MaxActive.Should().BeInRange(2, 4);
    }

    private static Task<FileOrganizationPlan> PreviewAsync(
        IServiceProvider services,
        TempDirectoryFixture temp,
        IReadOnlyList<string> files) =>
        services.GetRequiredService<RenamePreviewService>().PreviewPlanAsync(
            files,
            "{plex}",
            temp.RootPath,
            RenameAction.Test,
            new MatchingOptions { DeferCompanionExpansion = true });

    private static ServiceProvider CreateServices(FixtureHandler handler)
    {
        var services = new ServiceCollection();
        services.AddMediaMatchInfrastructure(
            new ApiConfiguration { MaxRetries = 0 },
            appSettings: new AppSettings { ApiKeys = new ApiKeySettings { TmdbApiKey = "test-key" } });
        services.ConfigureHttpClientDefaults(client =>
            client.ConfigurePrimaryHttpMessageHandler(() => handler));
        services.AddSingleton<IExpressionEngine, ScribanExpressionEngine>();
        services.AddSingleton<IMatchingPipeline, MatchingPipeline>();
        services.AddSingleton<RenamePreviewService>();
        return services.BuildServiceProvider();
    }

    private sealed class FixtureHandler : HttpMessageHandler
    {
        private int _active;
        private int _maxActive;

        public ConcurrentQueue<string> Requests { get; } = new();

        public int MaxActive => _maxActive;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Enqueue(uri.PathAndQuery);
            var active = Interlocked.Increment(ref _active);
            int seen;
            while ((seen = Volatile.Read(ref _maxActive)) < active)
                Interlocked.CompareExchange(ref _maxActive, active, seen);
            try
            {
                await Task.Delay(30, cancellationToken);
                return Respond(uri) is { } body
                    ? new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(body, Encoding.UTF8, "application/json")
                    }
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        private static string? Respond(Uri uri)
        {
            var path = uri.AbsolutePath;
            var query = HttpUtility.ParseQueryString(uri.Query);
            if (path.EndsWith("/search/movie", StringComparison.Ordinal))
            {
                var title = query["query"]!;
                return title.StartsWith("Film", StringComparison.Ordinal)
                    ? $$"""{"results":[{"id":{{(int)title[5]}},"title":"{{title}}","release_date":"2010-01-01"}]}"""
                    : """{"results":[]}""";
            }

            if (path.Contains("/movie/", StringComparison.Ordinal))
            {
                var id = int.Parse(path[(path.LastIndexOf('/') + 1)..]);
                return $$"""{"id":{{id}},"title":"Film {{(char)id}}x","release_date":"2010-01-01"}""";
            }

            if (path.EndsWith("/search/shows", StringComparison.Ordinal))
                return """[{"score":1,"show":{"id":7,"name":"Signal","premiered":"2015-01-01"}}]""";
            if (path.EndsWith("/shows/7/episodes", StringComparison.Ordinal))
                return $"[{string.Join(',', Enumerable.Range(1, 8).Select(number =>
                    $$"""{"id":{{number}},"name":"Part {{number}}","season":1,"number":{{number}}}"""))}]";
            return path.EndsWith("/shows/7", StringComparison.Ordinal)
                ? """{"id":7,"name":"Signal","premiered":"2015-01-01"}"""
                : null;
        }
    }
}
