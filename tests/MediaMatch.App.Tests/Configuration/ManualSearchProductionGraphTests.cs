using System.Collections.Concurrent;
using System.Net;
using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.Application.Pipeline;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace MediaMatch.App.Tests.Configuration;

/// <summary>
/// Exercises manual title search through the desktop composition root
/// (<c>AddMediaMatchInfrastructure</c> + <c>AddDesktopWorkflows</c>), which also
/// registers the NFO/XML sidecar providers that cannot search by title.
/// </summary>
public sealed class ManualSearchProductionGraphTests
{
    private const string TvFile = "Barry.S04E01.mkv";
    private const string MovieFile = "Barry.2020.mkv";

    [Theory]
    [InlineData(true, HttpStatusCode.TooManyRequests)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable)]
    [InlineData(false, HttpStatusCode.TooManyRequests)]
    [InlineData(false, HttpStatusCode.ServiceUnavailable)]
    public async Task ManualSearch_DesktopGraph_AllRemoteProvidersUnavailable_ReportsSearchFailure(
        bool tv,
        HttpStatusCode code)
    {
        using var graph = DesktopGraph.Create(new AppSettings(), _ => code);

        var (succeeded, status) = await graph.SearchAsync(tv ? TvFile : MovieFile, "Barry");

        graph.RequestedHosts.Should().Contain(tv ? "api.tvmaze.com" : "www.wikidata.org");
        status.Should().StartWith("Search failed");
        succeeded.Should().BeFalse();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.OK, true)]
    public async Task ManualSearch_DesktopGraph_TmdbOutcomeWithOtherProvidersUnavailable_DistinguishesFailureFromPartialSuccess(
        HttpStatusCode tmdbCode,
        bool expectedSuccess)
    {
        var settings = new AppSettings
        {
            ApiKeys = new ApiKeySettings { TmdbApiKey = "configured" }
        };
        using var graph = DesktopGraph.Create(
            settings,
            host => host == "api.themoviedb.org"
                ? tmdbCode
                : HttpStatusCode.ServiceUnavailable);

        var (succeeded, status) = await graph.SearchAsync(MovieFile, "Barry");

        graph.RequestedHosts.Should().Contain(["api.themoviedb.org", "www.wikidata.org"]);
        status.Should().StartWith(expectedSuccess ? "No matches found" : "Search failed");
        succeeded.Should().Be(expectedSuccess);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManualSearch_DesktopGraph_AllRemoteProvidersReturnEmpty_ReportsNoMatches(bool tv)
    {
        using var graph = DesktopGraph.Create(new AppSettings(), _ => HttpStatusCode.OK);

        var (succeeded, status) = await graph.SearchAsync(tv ? TvFile : MovieFile, "Barry");

        graph.RequestedHosts.Should().Contain(tv ? "api.tvmaze.com" : "www.wikidata.org");
        status.Should().StartWith("No matches found");
        succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManualSearch_DesktopGraph_PreCancelledToken_ThrowsOperationCanceled(bool tv)
    {
        using var graph = DesktopGraph.Create(new AppSettings(), _ => HttpStatusCode.OK);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var act = () => graph.Pipeline.SearchByTitleAsync(
            graph.PathFor(tv ? TvFile : MovieFile),
            "Barry",
            cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        graph.RequestedHosts.Should().BeEmpty();
    }

    private sealed class DesktopGraph : IDisposable
    {
        private readonly DirectoryInfo _directory;
        private readonly ServiceProvider _provider;
        private readonly ConcurrentQueue<string> _hosts;

        private DesktopGraph(
            DirectoryInfo directory,
            ServiceProvider provider,
            ConcurrentQueue<string> hosts)
        {
            _directory = directory;
            _provider = provider;
            _hosts = hosts;
            Pipeline = provider.GetRequiredService<IMatchingPipeline>()
                .Should().BeAssignableTo<IManualMatchSearchPipeline>().Subject;
        }

        public IManualMatchSearchPipeline Pipeline { get; }

        public IReadOnlyCollection<string> RequestedHosts => _hosts.ToArray();

        public static DesktopGraph Create(
            AppSettings settings,
            Func<string, HttpStatusCode> statusForHost)
        {
            var directory = Directory.CreateTempSubdirectory("mediamatch_manual_search_graph_");
            var hosts = new ConcurrentQueue<string>();
            var settingsRepository = new Mock<ISettingsRepository>();
            settingsRepository
                .Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(settings);
            var services = new ServiceCollection();
            services.AddMediaMatchInfrastructure(
                new ApiConfiguration { MaxRetries = 0 },
                appSettings: settings,
                persistentCacheDirectory: directory.FullName);
            foreach (var name in new[]
            {
                ProviderHttpClientNames.TvMaze,
                ProviderHttpClientNames.Wikidata,
                ProviderHttpClientNames.AniList,
                ProviderHttpClientNames.Jikan,
                ProviderHttpClientNames.Tmdb,
                ProviderHttpClientNames.Omdb,
                ProviderHttpClientNames.Tvdb,
                ProviderHttpClientNames.OpenSubtitles,
                ProviderHttpClientNames.AniDb,
                ProviderHttpClientNames.ImdbDatasets
            })
            {
                services.AddHttpClient(name)
                    .ConfigurePrimaryHttpMessageHandler(() =>
                        new StubProviderHandler(statusForHost, hosts));
            }

            services.AddSingleton(settingsRepository.Object);
            services.AddSingleton(Mock.Of<IFolderPickerService>());
            services.AddDesktopWorkflows();
            return new DesktopGraph(directory, services.BuildServiceProvider(), hosts);
        }

        public string PathFor(string fileName) => Path.Combine(_directory.FullName, fileName);

        public async Task<(bool Succeeded, string Status)> SearchAsync(string fileName, string query)
        {
            var path = PathFor(fileName);
            var vm = new MediaMatch.App.Dialogs.MatchSelectionViewModel();
            vm.LoadSuggestions(
                path,
                [],
                fileName == TvFile ? MediaType.TvSeries : MediaType.Movie);
            vm.ConfigureManualSearch((_, text, token) =>
                Pipeline.SearchByTitleAsync(path, text, token));
            vm.ManualSearchQuery = query;
            var succeeded = await vm.SearchAsync();
            return (succeeded, vm.SearchStatus);
        }

        public void Dispose()
        {
            _provider.Dispose();
            _directory.Delete(recursive: true);
        }
    }

    private sealed class StubProviderHandler(
        Func<string, HttpStatusCode> statusForHost,
        ConcurrentQueue<string> hosts) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var host = request.RequestUri!.Host;
            hosts.Enqueue(host);
            var code = statusForHost(host);
            return Task.FromResult(new HttpResponseMessage(code)
            {
                RequestMessage = request,
                Content = new StringContent(
                    code == HttpStatusCode.OK ? EmptyBodyFor(host) : "{}",
                    System.Text.Encoding.UTF8,
                    "application/json")
            });
        }

        private static string EmptyBodyFor(string host) => host switch
        {
            "api.tvmaze.com" => "[]",
            "api.jikan.moe" => "{\"data\":[]}",
            "graphql.anilist.co" => "{\"data\":{\"Page\":{\"media\":[]}}}",
            "www.wikidata.org" => "{\"search\":[]}",
            "api.themoviedb.org" => "{\"results\":[],\"total_results\":0}",
            _ => "{}"
        };
    }
}
