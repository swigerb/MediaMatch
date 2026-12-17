using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.ReleaseGate;

public sealed class RenameSafetyRegressionTests
{
    [Theory]
    [InlineData(RenameAction.Copy)]
    [InlineData(RenameAction.Move)]
    public async Task ApplyAsync_ReviewedEpisodePlan_DoesNotLookupAgain(
        RenameAction action)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_apply_counter_").FullName;
        try
        {
            var source = Path.Combine(root, "Breaking.Bad.S01E01.1080p.mkv");
            var outputRoot = Path.Combine(root, "library");
            var payload = new byte[] { 0x10, 0x20, 0x30, 0x40 };
            await File.WriteAllBytesAsync(source, payload);
            var checksum = new ChecksumService();
            var sourceHash = await checksum.ComputeAsync(
                source,
                ChecksumAlgorithm.Sha256);
            var provider = new CountingEpisodeProvider();
            var pipeline = new MatchingPipeline([provider], []);
            var preview = new RenamePreviewService(
                pipeline,
                new ScribanExpressionEngine());
            var plan = await preview.PreviewPlanAsync(
                [source],
                "{n} - {s00e00} - {t}{extension}",
                outputRoot,
                action);

            plan.Items.Should().ContainSingle();
            plan.Items[0].Success.Should().BeTrue();
            plan.Items[0].Identity.Should().NotBeNull();
            plan.Items[0].Identity!.Title.Should().Be("Breaking Bad");
            plan.Items[0].Identity!.ProviderId.Should().Be("169");
            plan.Items[0].Identity!.Season.Should().Be(1);
            plan.Items[0].Identity!.EpisodeNumber.Should().Be(1);
            plan.Items[0].Identity!.EpisodeTitle.Should().Be("Pilot");
            provider.SearchCount.Should().BeGreaterThanOrEqualTo(1);
            provider.CacheMissFetchCount.Should().BeGreaterThanOrEqualTo(1);

            var destination = Path.Combine(
                outputRoot,
                "Breaking Bad - S01E01 - Pilot.mkv");
            plan.Items[0].NewPath.Should().Be(destination);
            var lookupsAfterPreview = provider.SearchCount;
            var fetchesAfterPreview = provider.CacheMissFetchCount;
            var journalPath = Path.Combine(root, "undo.json");
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);
            var organization = new FileOrganizationService(
                preview,
                new PhysicalFileSystem(),
                undoJournal: undo);

            var results = await organization.ApplyAsync(plan);

            provider.SearchCount.Should().Be(lookupsAfterPreview);
            provider.CacheMissFetchCount.Should().Be(fetchesAfterPreview);
            results.Should().BeEquivalentTo(plan.Items);
            File.Exists(source).Should().Be(action == RenameAction.Copy);
            File.Exists(destination).Should().BeTrue();
            (await checksum.ComputeAsync(
                destination,
                ChecksumAlgorithm.Sha256)).Should().Be(sourceHash);
            (await File.ReadAllBytesAsync(destination)).Should().Equal(payload);

            var journal = await undo.GetJournalAsync();
            journal.Should().ContainSingle();
            journal[0].SessionId.Should().Be(plan.Id);
            journal[0].OriginalPath.Should().Be(source);
            journal[0].NewPath.Should().Be(destination);
            journal[0].Action.Should().Be(action);
            journal[0].MediaType.Should().Be(MediaType.TvSeries);
            journal[0].State.Should().Be(UndoEntryState.Committed);
            journal[0].EntryId.Should().NotBeEmpty();
            journal[0].DestinationLength.Should().Be(payload.Length);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    public static TheoryData<UnsafeIdentityCase> UnsafeIdentityCases => new()
    {
        new(
            "Show.S01E05.mkv",
            "Show",
            2,
            5,
            "Unrelated Movie",
            2001),
        new(
            "Show.mkv",
            "Show",
            1,
            5,
            "Unrelated Movie",
            2001),
        new(
            "Real.Movie.2019.mkv",
            "Show",
            1,
            1,
            "Home Video",
            2005),
        new(
            "Real.Movie.2019.mkv",
            "Show",
            1,
            1,
            "Different Movie",
            2019),
        new(
            "Real.Movie.2019.mkv",
            "Show",
            1,
            1,
            "Real Movie",
            2020)
    };

    [Theory]
    [MemberData(nameof(UnsafeIdentityCases))]
    public async Task PreviewAndApply_UnsafeIdentity_LeavesRealFileSystemUnchanged(
        UnsafeIdentityCase testCase)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_unsafe_identity_").FullName;
        try
        {
            var output = Path.Combine(root, "output");
            var source = Path.Combine(root, testCase.FileName);
            const string payload = "original-media-payload";
            await File.WriteAllTextAsync(source, payload);
            var episodeProvider = new Mock<IEpisodeProvider>();
            episodeProvider.Setup(provider => provider.Name).Returns("fixture-tv");
            episodeProvider.Setup(provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([new SearchResult(testCase.SeriesName, 42)]);
            episodeProvider.Setup(provider => provider.GetEpisodesAsync(
                    It.IsAny<SearchResult>(),
                    It.IsAny<SortOrder>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new Episode(
                        testCase.SeriesName,
                        testCase.ProviderSeason,
                        testCase.ProviderEpisode,
                        "Candidate")
                ]);
            episodeProvider.Setup(provider => provider.GetSeriesInfoAsync(
                    It.IsAny<SearchResult>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SeriesInfo(
                    testCase.SeriesName,
                    "42",
                    null,
                    null,
                    null,
                    null,
                    null,
                    []));
            var movieProvider = new Mock<IMovieProvider>();
            movieProvider.Setup(provider => provider.Name).Returns("fixture-movie");
            movieProvider.Setup(provider => provider.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new Movie(testCase.MovieTitle, testCase.MovieYear)
                ]);
            var pipeline = new MatchingPipeline(
                [episodeProvider.Object],
                [movieProvider.Object]);
            var preview = new RenamePreviewService(
                pipeline,
                new ScribanExpressionEngine());
            var organization = new FileOrganizationService(
                preview,
                new PhysicalFileSystem());

            var plan = await preview.PreviewPlanAsync(
                [source],
                "{n} ({y})",
                output,
                RenameAction.Move);
            var previewBeforeApply = await File.ReadAllTextAsync(source);
            var results = await organization.ApplyAsync(plan);

            plan.Items.Should().ContainSingle()
                .Which.Success.Should().BeFalse();
            results.Should().ContainSingle()
                .Which.Success.Should().BeFalse();
            previewBeforeApply.Should().Be(payload);
            (await File.ReadAllTextAsync(source)).Should().Be(payload);
            Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
                .Should().Equal(source);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_DestinationOutsideOutputRoot_IsRejected()
    {
        var tempRoot = Directory.CreateTempSubdirectory("mediamatch_gate10_").FullName;
        try
        {
            var outside = Directory.CreateDirectory(Path.Combine(tempRoot, "outside")).FullName;
            var outputRoot = Directory.CreateDirectory(Path.Combine(tempRoot, "output")).FullName;
            var source = Path.Combine(outputRoot, "source.mkv");
            await File.WriteAllTextAsync(source, "source");
            var escapedDestination = Path.Combine(outside, "escaped.mkv");

            var preview = new Mock<IRenamePreviewService>();
            var fileSystem = new Mock<IFileSystem>();
            var sut = new FileOrganizationService(preview.Object, fileSystem.Object);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                outputRoot,
                RenameAction.Move,
                [new FileOrganizationResult(
                    source, escapedDestination, 0.9f, MediaType.Movie, [], true)]);

            var results = await sut.ApplyAsync(plan);

            results.Should().ContainSingle();
            results[0].Success.Should().BeFalse();
            fileSystem.Verify(f => f.MoveFile(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            File.Exists(escapedDestination).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_PreexistingDestination_IsNotOverwritten()
    {
        var tempRoot = Directory.CreateTempSubdirectory("mediamatch_gate12_").FullName;
        try
        {
            var source = Path.Combine(tempRoot, "source.mkv");
            var destination = Path.Combine(tempRoot, "existing.mkv");
            await File.WriteAllTextAsync(source, "source");
            await File.WriteAllTextAsync(destination, "preexisting");

            var preview = new Mock<IRenamePreviewService>();
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(f => f.FileExists(destination)).Returns(true);
            var sut = new FileOrganizationService(preview.Object, fileSystem.Object);
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                tempRoot,
                RenameAction.Copy,
                [new FileOrganizationResult(
                    source, destination, 0.9f, MediaType.Movie, [], true)]);

            var results = await sut.ApplyAsync(plan);

            results.Should().ContainSingle();
            results[0].Success.Should().BeFalse();
            fileSystem.Verify(f => f.CopyFile(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            (await File.ReadAllTextAsync(destination)).Should().Be("preexisting");
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData(RenameAction.Move)]
    [InlineData(RenameAction.Copy)]
    [InlineData(RenameAction.Hardlink)]
    [InlineData(RenameAction.Symlink)]
    [InlineData(RenameAction.Reflink)]
    [InlineData(RenameAction.Clone)]
    public async Task ApplyAsync_EveryAction_PreexistingDestination_PreservesBytes(
        RenameAction action)
    {
        var tempRoot = Directory.CreateTempSubdirectory("mediamatch_gate12_actions_").FullName;
        try
        {
            var source = Path.Combine(tempRoot, "source.bin");
            var destination = Path.Combine(tempRoot, "existing.bin");
            await File.WriteAllBytesAsync(source, [0x10, 0x20, 0x30]);
            await File.WriteAllBytesAsync(destination, [0xA1, 0xB2, 0xC3]);

            var organization = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(),
                new PhysicalFileSystem());
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                tempRoot,
                action,
                [new FileOrganizationResult(
                    source,
                    destination,
                    1,
                    MediaType.Movie,
                    [],
                    true)]);

            var results = await organization.ApplyAsync(plan);

            results.Should().ContainSingle();
            results[0].Success.Should().BeFalse();
            (await File.ReadAllBytesAsync(source)).Should().Equal(0x10, 0x20, 0x30);
            (await File.ReadAllBytesAsync(destination)).Should().Equal(0xA1, 0xB2, 0xC3);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    public sealed record UnsafeIdentityCase(
        string FileName,
        string SeriesName,
        int ProviderSeason,
        int ProviderEpisode,
        string MovieTitle,
        int MovieYear);

    private sealed class CountingEpisodeProvider : IEpisodeProvider
    {
        public string Name => "Counting TV";

        public int SearchCount { get; private set; }

        public int CacheMissFetchCount { get; private set; }

        public Task<IReadOnlyList<SearchResult>> SearchAsync(
            string query,
            CancellationToken ct = default)
        {
            SearchCount++;
            CacheMissFetchCount++;
            query.Should().Be("Breaking Bad");
            return Task.FromResult<IReadOnlyList<SearchResult>>(
                [new SearchResult("Breaking Bad", 169)]);
        }

        public Task<IReadOnlyList<Episode>> GetEpisodesAsync(
            SearchResult series,
            SortOrder sortOrder = SortOrder.Airdate,
            CancellationToken ct = default)
        {
            CacheMissFetchCount++;
            series.Id.Should().Be(169);
            return Task.FromResult<IReadOnlyList<Episode>>(
                [new Episode(
                    "Breaking Bad",
                    1,
                    1,
                    "Pilot",
                    SeriesId: "169")]);
        }

        public Task<SeriesInfo> GetSeriesInfoAsync(
            SearchResult series,
            CancellationToken ct = default)
        {
            CacheMissFetchCount++;
            series.Id.Should().Be(169);
            return Task.FromResult(new SeriesInfo(
                "Breaking Bad",
                "169",
                null,
                null,
                null,
                null,
                null,
                []));
        }
    }
}
