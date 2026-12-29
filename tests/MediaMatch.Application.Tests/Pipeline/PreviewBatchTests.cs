using System.Collections.Concurrent;
using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;

namespace MediaMatch.Application.Tests.Pipeline;

public sealed class PreviewBatchTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "preview-batch");

    [Fact]
    public async Task PreviewPlanAsync_FilesFinishOutOfOrder_MatchesOneFileAtATimeInInputOrder()
    {
        var files = Files(24);
        var sut = Service(new FakeProvider(
            index => Task.Delay((24 - index) % 5 * 5),
            index => index % 6 == 1 ? throw new HttpRequestException("down") : index % 6 != 2));

        var batch = await Preview(sut, files);
        var single = new List<FileOrganizationResult>();
        foreach (var file in files)
            single.AddRange((await Preview(sut, [file])).Items);

        batch.Items.Select(item => item.OriginalPath).Should().Equal(files);
        batch.Items.Should().BeEquivalentTo(single, options => options.WithStrictOrdering());
        batch.Items.Select(item => item.Success).Should().Contain([true, false]);
    }

    [Fact]
    public async Task PreviewPlanAsync_LargeBatch_RunsFourFilesAtOnceAndReportsEach()
    {
        var files = Files(12);
        var provider = new GatedProvider();
        var reports = new Reports();
        var preview = Preview(Service(provider), files, new PreviewBatch(reports));

        await provider.WaitForStartedAsync(4);
        provider.MaxActive.Should().Be(4);
        reports.Items.Should().BeEmpty();
        provider.Release(2);
        await reports.WaitAsync(2);
        preview.IsCompleted.Should().BeFalse();
        provider.Release(100);
        var plan = await preview.WaitAsync(TimeSpan.FromSeconds(10));

        provider.MaxActive.Should().Be(4);
        reports.Items.Should().BeEquivalentTo(plan.Items);
    }

    [Fact]
    public async Task PreviewGroupsAsync_ManySingleFileGroups_ShareOneLimit()
    {
        var files = Files(10);
        var provider = new GatedProvider();
        var sut = Service(provider);
        var batch = new PreviewBatch();
        var preview = PreviewBatch.PreviewGroupsAsync(
            files, (file, token) => Preview(sut, [file], batch, token));

        await provider.WaitForStartedAsync(4);
        provider.Release(100);
        var plans = await preview.WaitAsync(TimeSpan.FromSeconds(10));

        provider.MaxActive.Should().Be(4);
        plans.Select(plan => plan.Items.Single().OriginalPath).Should().Equal(files);
    }

    [Fact]
    public async Task PreviewPlanAsync_Cancelled_StopsWithoutStartingOrReportingMoreFiles()
    {
        using var cancellation = new CancellationTokenSource();
        var provider = new GatedProvider();
        var reports = new Reports();
        var preview = Preview(Service(provider), Files(50), new PreviewBatch(reports), cancellation.Token);
        await provider.WaitForStartedAsync(4);

        await cancellation.CancelAsync();
        var act = () => preview.WaitAsync(TimeSpan.FromSeconds(10));

        await act.Should().ThrowAsync<OperationCanceledException>();
        provider.Started.Should().Be(4);
        reports.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task PreviewGroupsAsync_OneGroupFails_CancelsTheOthersAndKeepsTheReason()
    {
        var act = () => PreviewBatch.PreviewGroupsAsync<int, int>(
                Enumerable.Range(0, 3),
                async (index, token) =>
                {
                    if (index == 1)
                        throw new NotSupportedException("reason");
                    await Task.Delay(Timeout.Infinite, token);
                    return index;
                })
            .WaitAsync(TimeSpan.FromSeconds(10));

        await act.Should().ThrowAsync<NotSupportedException>().WithMessage("reason");
    }

    [Fact]
    public async Task ProcessBatchAsync_FilesFinishOutOfOrder_KeepsInputOrder()
    {
        var pipeline = new MatchingPipeline(
            [], [new FakeProvider(index => Task.Delay((8 - index) * 5), _ => true)]);

        var results = await pipeline.ProcessBatchAsync(Files(8));

        results.Select(result => result.Movie!.Name)
            .Should().Equal(Enumerable.Range(0, 8).Select(Title));
    }

    private static string Title(int index) => $"Film {(char)('A' + index % 26)}{(char)('A' + index / 26)}x";

    private static string[] Files(int count) =>
        Enumerable.Range(0, count)
            .Select(index => Path.Combine(Root, $"{Title(index).Replace(' ', '.')}.2010.mkv"))
            .ToArray();

    private static RenamePreviewService Service(IMovieProvider provider) =>
        new(new MatchingPipeline([], [provider]), new ScribanExpressionEngine());

    private static Task<FileOrganizationPlan> Preview(
        RenamePreviewService service,
        IReadOnlyList<string> files,
        PreviewBatch? batch = null,
        CancellationToken ct = default) =>
        service.PreviewPlanAsync(
            files,
            "{n} ({y})",
            Root,
            RenameAction.Move,
            new MatchingOptions { DeferCompanionExpansion = true, PreviewBatch = batch },
            ct);

    private sealed class Reports : IProgress<FileOrganizationResult>
    {
        private readonly SemaphoreSlim _reported = new(0);

        public ConcurrentQueue<FileOrganizationResult> Items { get; } = new();

        public void Report(FileOrganizationResult value)
        {
            Items.Enqueue(value);
            _reported.Release();
        }

        public async Task WaitAsync(int count)
        {
            for (var index = 0; index < count; index++)
                (await _reported.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();
        }
    }

    private class FakeProvider(Func<int, Task> delay, Func<int, bool> hasMatch) : IMovieProvider
    {
        public string Name => "Fixture";

        public virtual async Task<IReadOnlyList<Movie>> SearchAsync(
            string query, int? year = null, CancellationToken ct = default)
        {
            var index = Enumerable.Range(0, 100).First(value => Title(value) == query);
            await delay(index);
            return hasMatch(index) ? [new Movie(query, 2010, TmdbId: index + 1)] : [];
        }

        public Task<MovieInfo> GetMovieInfoAsync(Movie movie, CancellationToken ct = default) =>
            Task.FromResult(new MovieInfo(
                movie.Name, movie.Year, movie.TmdbId, null, null, null, null, null, null, null, [], [], []));
    }

    private sealed class GatedProvider() : FakeProvider(_ => Task.CompletedTask, _ => true)
    {
        private readonly SemaphoreSlim _gate = new(0);
        private readonly SemaphoreSlim _entered = new(0);
        private int _active;
        private int _maxActive;
        private int _started;

        public int MaxActive => Volatile.Read(ref _maxActive);
        public int Started => Volatile.Read(ref _started);

        public void Release(int count) => _gate.Release(count);

        public async Task WaitForStartedAsync(int count)
        {
            for (var index = 0; index < count; index++)
                (await _entered.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();
        }

        public override async Task<IReadOnlyList<Movie>> SearchAsync(
            string query, int? year = null, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _started);
            var active = Interlocked.Increment(ref _active);
            int seen;
            while ((seen = MaxActive) < active)
                Interlocked.CompareExchange(ref _maxActive, active, seen);
            _entered.Release();
            try
            {
                await _gate.WaitAsync(ct);
                return await base.SearchAsync(query, year, ct);
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }
}
