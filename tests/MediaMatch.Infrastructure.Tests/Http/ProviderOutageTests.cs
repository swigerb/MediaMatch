using System.Net;
using System.Text;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace MediaMatch.Infrastructure.Tests.Http;

public sealed class ProviderOutageTests
{
    private const string Url = "https://api.test.local/search?q=";

    [Fact]
    public async Task Request_ServiceUnreachable_IsPausedAndLaterFilesDoNotWait()
    {
        using var host = new Host();
        host.Respond = _ => throw new HttpRequestException("refused");

        (await host.FailAsync("first")).Should().NotBeOfType<ProviderPausedException>();
        var attempts = host.Attempts;
        var before = host.Time.GetUtcNow();

        for (var file = 0; file < 300; file++)
            (await host.FailAsync($"file {file}", advance: false)).Should().BeOfType<ProviderPausedException>();

        host.Attempts.Should().Be(attempts);
        host.Time.GetUtcNow().Should().Be(before);
    }

    [Fact]
    public async Task Request_BriefFailureThatRetriesFix_DoesNotPause()
    {
        using var host = new Host();
        host.Respond = _ => host.Attempts <= 2
            ? throw new HttpRequestException("refused")
            : Json();

        await host.GetAsync("first");
        await host.GetAsync("second");

        host.IsPaused.Should().BeFalse();
        host.Attempts.Should().Be(4);
    }

    [Fact]
    public async Task Request_BriefDropHitsManyFilesAtOnce_DoesNotPause()
    {
        using var host = new Host(maxRetries: 0);
        host.Respond = _ => throw new HttpRequestException("refused");

        await Task.WhenAll(Enumerable.Range(0, 20).Select(file => host.FailAsync($"{file}")));

        host.Attempts.Should().Be(20);
        host.IsPaused.Should().BeFalse();
        host.Respond = _ => Json();
        await host.GetAsync("next");
    }

    [Fact]
    public async Task Request_FailuresFarApart_DoNotPause()
    {
        using var host = new Host(maxRetries: 0);
        host.Respond = _ => throw new HttpRequestException("refused");

        for (var file = 0; file < 5; file++)
        {
            await host.FailAsync($"{file}");
            host.Time.Advance(ProviderOutageTracker.FailureMemory + TimeSpan.FromSeconds(1));
        }

        host.Attempts.Should().Be(5);
        host.IsPaused.Should().BeFalse();
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Request_ServiceAnswersWithClientError_DoesNotPause(HttpStatusCode status)
    {
        using var host = new Host(maxRetries: 0);
        host.Respond = _ => new HttpResponseMessage(status);

        for (var file = 0; file < 10; file++)
        {
            try
            {
                await host.GetAsync($"{file}");
            }
            catch (HttpRequestException ex)
            {
                ex.Should().NotBeOfType<ProviderPausedException>();
            }

            host.Time.Advance(TimeSpan.FromSeconds(2));
        }

        host.Attempts.Should().Be(10);
        host.IsPaused.Should().BeFalse();
    }

    [Fact]
    public async Task Request_ServerErrorForOneQueryOnly_DoesNotPause()
    {
        using var host = new Host();
        host.Respond = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        await host.FailAsync("bad query");
        host.IsPaused.Should().BeFalse();

        await host.FailAsync("another query");
        host.IsPaused.Should().BeTrue();
    }

    [Fact]
    public async Task Request_ServiceNeverAnswers_IsPausedAfterTwoTimeouts()
    {
        using var host = new Host(timeoutSeconds: 10);
        host.RespondAsync = async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, host.Time, token);
            return Json();
        };

        await host.FailAsync("first");
        host.Attempts.Should().Be(1);
        host.IsPaused.Should().BeFalse();
        await host.FailAsync("second");

        host.Attempts.Should().Be(2);
        host.IsPaused.Should().BeTrue();
    }

    [Fact]
    public async Task Request_CallerCancels_DoesNotCountAsFailure()
    {
        using var host = new Host(timeoutSeconds: 60);
        host.RespondAsync = async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, host.Time, token);
            return Json();
        };

        for (var file = 0; file < 4; file++)
        {
            using var cancel = new CancellationTokenSource();
            var request = host.GetAsync($"{file}", cancel.Token);
            await host.WaitForAttemptsAsync(file + 1);
            host.Time.Advance(TimeSpan.FromSeconds(8));
            await cancel.CancelAsync();
            await ((Func<Task>)(() => request)).Should().ThrowAsync<OperationCanceledException>();
        }

        host.IsPaused.Should().BeFalse();
    }

    [Fact]
    public async Task Request_ServiceRecovers_IsUsedAgainWithoutRestart()
    {
        using var host = new Host();
        await host.PauseAsync();
        host.Respond = _ => Json();

        (await host.FailAsync("too early", advance: false)).Should().BeOfType<ProviderPausedException>();
        host.Time.Advance(ProviderOutageTracker.InitialPause);

        await host.GetAsync("test");
        await host.GetAsync("next");
        host.IsPaused.Should().BeFalse();
    }

    [Fact]
    public async Task Request_ServiceStillDownAfterPause_IsTriedOnceAndPausedLonger()
    {
        using var host = new Host();
        await host.PauseAsync();

        foreach (var pause in new[] { 30, 60, 120, 120 })
        {
            host.Time.Advance(TimeSpan.FromSeconds(pause - 1));
            host.IsPaused.Should().BeTrue();
            host.Time.Advance(TimeSpan.FromSeconds(1));
            var attempts = host.Attempts;

            await host.FailAsync("test", advance: false);

            host.Attempts.Should().Be(attempts + 1, "the test must not repeat the retry wait");
        }
    }

    [Fact]
    public async Task Request_ManyFilesWhenPauseEnds_OnlyOneTestsTheService()
    {
        using var host = new Host();
        await host.PauseAsync();
        host.Time.Advance(ProviderOutageTracker.InitialPause);
        var attempts = host.Attempts;
        var answer = new TaskCompletionSource<HttpResponseMessage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        host.RespondAsync = (_, _) => answer.Task;

        var requests = Enumerable.Range(0, 50)
            .Select(file => Task.Run(() => host.GetAsync($"{file}")))
            .ToArray();
        await Host.WaitUntilAsync(() => requests.Count(request => request.IsCompleted) == 49);

        host.Attempts.Should().Be(attempts + 1);
        requests.Count(request => request.Exception?.InnerException is ProviderPausedException).Should().Be(49);
        answer.SetResult(Json());
        await Task.WhenAny(Task.WhenAll(requests), Task.Delay(TimeSpan.FromSeconds(60)));
        requests.Count(request => request.IsCompletedSuccessfully).Should().Be(1);
        host.IsPaused.Should().BeFalse();
    }

    [Fact]
    public async Task Request_TestIsCancelled_AnotherRequestMayTest()
    {
        using var host = new Host();
        await host.PauseAsync();
        host.Time.Advance(ProviderOutageTracker.InitialPause);
        var attempts = host.Attempts;
        host.RespondAsync = async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, host.Time, token);
            return Json();
        };
        using var cancel = new CancellationTokenSource();
        var test = host.GetAsync("cancelled", cancel.Token);
        await host.WaitForAttemptsAsync(attempts + 1);
        await cancel.CancelAsync();
        await ((Func<Task>)(() => test)).Should().ThrowAsync<OperationCanceledException>();

        host.Respond = _ => Json();
        await host.GetAsync("next");

        host.IsPaused.Should().BeFalse();
    }

    [Fact]
    public async Task Request_OneHostIsDown_OtherHostsAndProvidersStillWork()
    {
        using var host = new Host();
        host.Respond = request => request.RequestUri!.Host == "api.test.local"
            ? throw new HttpRequestException("refused")
            : Json();
        await host.FailAsync("first");

        host.IsPaused.Should().BeTrue();
        await host.Client.GetStringAsync("https://files.test.local/subtitle");
        await host.CreateClient(ProviderHttpClientNames.Tvdb).GetStringAsync("https://tvdb.test.local/");
    }

    [Fact]
    public async Task KeyTest_ProviderIsPaused_IsStillSentAndEndsThePause()
    {
        using var host = new Host();
        await host.PauseAsync();
        host.Respond = _ => Json();

        // Key tests use the named client directly.
        using var response = await host.Services.GetRequiredService<IHttpClientFactory>()
            .CreateClient(ProviderHttpClientNames.Tmdb)
            .GetAsync(Url + "key");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.IsPaused.Should().BeFalse();
    }

    [Fact]
    public async Task Scope_ProviderPaused_NamesItOnceAlsoFromParallelAndNestedWork()
    {
        using var host = new Host();
        var diagnostics = host.Services.GetRequiredService<IProviderFailureDiagnostics>();
        host.Respond = _ => throw new HttpRequestException("refused");
        using var scope = diagnostics.BeginScope();

        await host.FailAsync("first");
        scope.SkippedProviders.Should().Equal("TMDB");
        using (diagnostics.BeginScope(captureUnavailable: true))
            await Task.WhenAll(Enumerable.Range(0, 10).Select(file => host.FailAsync($"{file}", advance: false)));

        scope.SkippedProviders.Should().Equal("TMDB");
        scope.Failures.Should().BeEmpty("a skipped service must not fail the command");
        ProviderSkipNotice.GetWarnings(scope).Should().ContainSingle().Which.Should().StartWith("Skipped TMDB");
    }

    private static HttpResponseMessage Json() => new(HttpStatusCode.OK)
    {
        Content = new StringContent("{}", Encoding.UTF8, "application/json")
    };

    /// <summary>The production client chain with a fake network and clock.</summary>
    private sealed class Host : HttpMessageHandler
    {
        private int _attempts;

        public Host(int maxRetries = 3, int timeoutSeconds = 30)
        {
            var services = new ServiceCollection();
            services.AddSingleton<TimeProvider>(Time);
            services.AddMediaMatchInfrastructure(
                new ApiConfiguration { MaxRetries = maxRetries, TimeoutSeconds = timeoutSeconds });
            foreach (var name in new[] { ProviderHttpClientNames.Tmdb, ProviderHttpClientNames.Tvdb })
                services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => this);
            Services = services.BuildServiceProvider();
            Client = CreateClient(ProviderHttpClientNames.Tmdb);
        }

        public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        public ServiceProvider Services { get; }

        public MediaMatchHttpClient Client { get; }

        public Func<HttpRequestMessage, HttpResponseMessage> Respond
        {
            set => RespondAsync = (request, _) => Task.FromResult(value(request));
        }

        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> RespondAsync { get; set; } =
            (_, _) => Task.FromResult(Json());

        public int Attempts => Volatile.Read(ref _attempts);

        public bool IsPaused => Services.GetRequiredService<ProviderOutageTracker>()
            .IsPaused(ProviderHttpClientNames.Tmdb, new Uri(Url));

        public MediaMatchHttpClient CreateClient(string provider) =>
            ProviderHttpClients.CreateClient(Services, provider);

        public async Task PauseAsync()
        {
            Respond = _ => throw new HttpRequestException("refused");
            await FailAsync("pause");
            IsPaused.Should().BeTrue();
        }

        /// <summary>Requests one title and moves the clock past retry waits.</summary>
        public async Task GetAsync(string title, CancellationToken ct = default)
        {
            var request = Client.GetStringAsync(Url + Uri.EscapeDataString(title), ct);
            if (!ct.CanBeCanceled)
                await AdvanceUntilDoneAsync(request);
            await request;
        }

        public async Task<HttpRequestException> FailAsync(string title, bool advance = true)
        {
            var request = Client.GetStringAsync(Url + Uri.EscapeDataString(title));
            if (advance)
                await AdvanceUntilDoneAsync(request);
            return (await ((Func<Task>)(() => request.WaitAsync(TimeSpan.FromSeconds(60))))
                .Should().ThrowAsync<HttpRequestException>()).Which;
        }

        public Task WaitForAttemptsAsync(int count) => WaitUntilAsync(() => Attempts >= count);

        public static async Task WaitUntilAsync(Func<bool> predicate)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            while (!predicate())
                await Task.Delay(1, timeout.Token);
        }

        private async Task AdvanceUntilDoneAsync(Task request)
        {
            for (var step = 0; step < 12_000 && !request.IsCompleted; step++)
            {
                await Task.WhenAny(request, Task.Delay(5));
                if (!request.IsCompleted)
                    Time.Advance(TimeSpan.FromMilliseconds(500));
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _attempts);
            return RespondAsync(request, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                Services?.Dispose();
            base.Dispose(disposing);
        }
    }
}
