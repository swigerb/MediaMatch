using FluentAssertions;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class RenamePreviewServiceTests
{
    private readonly Mock<IMatchingPipeline> _pipeline = new();
    private readonly IExpressionEngine _expressionEngine = new ScribanExpressionEngine();

    private RenamePreviewService CreateService() =>
        new(_pipeline.Object, _expressionEngine);

    [Fact]
    public async Task PreviewAsync_ProbedTechnicalTokens_UseContainerValuesNotFilename()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_probe_preview_").FullName;
        try
        {
            var source = Path.Combine(root, "Barry.1080p.10bit.mkv");
            var mediaInfo = new Mock<IMediaInfoService>();
            mediaInfo
                .Setup(service => service.GetMediaInfoAsync(
                    source,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MediaInfoResult
                {
                    FilePath = source,
                    VideoStreams =
                    [
                        new Dictionary<string, string>
                        {
                            ["Height"] = "720",
                            ["PixFmt"] = "yuv420p"
                        }
                    ],
                    AudioStreams =
                    [
                        new Dictionary<string, string>
                        {
                            ["Channels"] = "6"
                        }
                    ]
                });
            _pipeline
                .Setup(pipeline => pipeline.ProcessAsync(
                    source,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "Fixture",
                    Movie: new Movie("Barry", 2018)));
            var sut = new RenamePreviewService(
                _pipeline.Object,
                _expressionEngine,
                mediaInfoService: mediaInfo.Object);

            var results = await sut.PreviewAsync(
                [source],
                "{n} [{resolution} {acf} {bitdepth}] {plex}");

            results.Should().ContainSingle();
            results[0].Success.Should().BeTrue();
            results[0].NewPath.Should().Be(
                Path.Combine(root, "Barry [720p 5.1 8bit] Barry (2018).mkv"));
            results[0].NewPath.Should().NotContain("1080p");
            results[0].NewPath.Should().NotContain("10bit");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewAsync_MissingProbe_DoesNotInventTechnicalValues()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_missing_probe_").FullName;
        try
        {
            var source = Path.Combine(root, "Barry.1080p.mkv");
            var mediaInfo = new Mock<IMediaInfoService>();
            mediaInfo
                .Setup(service => service.GetMediaInfoAsync(
                    source,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((MediaInfoResult?)null);
            _pipeline
                .Setup(pipeline => pipeline.ProcessAsync(
                    source,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "Fixture",
                    Movie: new Movie("Barry", 2018)));
            var sut = new RenamePreviewService(
                _pipeline.Object,
                _expressionEngine,
                mediaInfoService: mediaInfo.Object);

            var results = await sut.PreviewAsync([source], "{n} [{resolution}]");

            results.Should().ContainSingle();
            results[0].Success.Should().BeFalse();
            results[0].Warnings.Should().Contain(warning =>
                warning.Contains("resolution", StringComparison.OrdinalIgnoreCase));
            results[0].NewPath.Should().BeNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("Fate/Zero", "{n}", "Fate-Zero")]
    [InlineData("Name. ", "{n}", "Name")]
    [InlineData("Bad:Name?*", "{n}", "Bad-Name--")]
    [InlineData("Dexter: Resurrection", "{n}", "Dexter Resurrection")]
    [InlineData("Title : Part Two", "{n}", "Title Part Two")]
    [InlineData("Countdown 12:30", "{n}", "Countdown 12-30")]
    [InlineData("Ends With:", "{n}", "Ends With")]
    public async Task PreviewPlanAsync_MetadataNameRequiringSanitization_ProducesContainedName(
        string metadataName,
        string pattern,
        string expectedName)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_sanitized_preview_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            await File.WriteAllTextAsync(source, "original");
            _pipeline
                .Setup(p => p.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "Fixture",
                    Movie: new Movie(metadataName, 2026)));

            var plan = await CreateService().PreviewPlanAsync(
                [source],
                pattern,
                root,
                RenameAction.Move);

            plan.Items.Should().ContainSingle();
            plan.Items[0].Success.Should().BeTrue();
            plan.Items[0].NewPath.Should().Be(
                Path.Combine(root, $"{expectedName}.mkv"));
            (await File.ReadAllTextAsync(source)).Should().Be("original");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewPlanAsync_MissingLeadingGenreToken_DoesNotCreateRootedDestination()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_missing_leading_token_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            await File.WriteAllTextAsync(source, "original");
            _pipeline
                .Setup(p => p.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "Fixture",
                    Movie: new Movie("Safe Name", 2026),
                    MovieInfo: new MovieInfo(
                        "Safe Name",
                        2026,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        [],
                        [],
                        [])));

            var plan = await CreateService().PreviewPlanAsync(
                [source],
                "{genre}/{n} ({y})",
                root,
                RenameAction.Move);

            plan.Items.Should().ContainSingle();
            plan.Items[0].Success.Should().BeFalse();
            plan.Items[0].NewPath.Should().NotBeNull();
            (await File.ReadAllTextAsync(source)).Should().Be("original");
            Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
                .Should().ContainSingle(path => path == source);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyAsync_PlanOutputRootChangedAfterPreview_RejectsAndPreservesOriginal()
    {
        var tempRoot = Directory.CreateTempSubdirectory("mediamatch_preview_recheck_").FullName;
        try
        {
            var previewRoot = Directory.CreateDirectory(
                Path.Combine(tempRoot, "preview-output")).FullName;
            var changedRoot = Directory.CreateDirectory(
                Path.Combine(tempRoot, "changed-output")).FullName;
            var outside = Directory.CreateDirectory(
                Path.Combine(tempRoot, "outside")).FullName;
            var source = Path.Combine(tempRoot, "source.mkv");
            await File.WriteAllTextAsync(source, "original");
            _pipeline
                .Setup(p => p.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "Fixture",
                    Movie: new Movie("Safe Name", 2026)));

            var preview = await CreateService().PreviewPlanAsync(
                [source],
                "{n} ({y})",
                previewRoot,
                RenameAction.Move);
            preview.Items.Should().ContainSingle();
            preview.Items[0].NewPath.Should().NotBeNull();

            var mutatedRootPlan = new FileOrganizationPlan(
                Guid.NewGuid(),
                changedRoot,
                RenameAction.Move,
                [
                    preview.Items[0] with
                    {
                        NewPath = Path.Combine(outside, "escaped.mkv")
                    }
                ]);
            var organization = new FileOrganizationService(
                CreateService(),
                new PhysicalFileSystem());

            var results = await organization.ApplyAsync(mutatedRootPlan);

            results.Should().ContainSingle();
            results[0].Success.Should().BeFalse();
            (await File.ReadAllTextAsync(source)).Should().Be("original");
            File.Exists(preview.Items[0].NewPath).Should().BeFalse();
            File.Exists(Path.Combine(outside, "escaped.mkv")).Should().BeFalse();
            Directory.GetFileSystemEntries(outside).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewAsync_EpisodeMatch_GeneratesCorrectPath()
    {
        var matchResult = new MatchResult(
            MediaType.TvSeries, 0.9f, "TestProvider",
            Episode: new Episode("Breaking Bad", 1, 2, "Cat's in the Bag..."),
            SeriesInfo: new SeriesInfo(
                "Breaking Bad", "1", null, null, null, null, null, [],
                StartDate: new SimpleDate(2008, 1, 20)));

        _pipeline
            .Setup(p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(matchResult);

        var sut = CreateService();
        var results = await sut.PreviewAsync(
            ["Breaking.Bad.S01E02.mkv"],
            "{n} - {s00e00} - {t}");

        results.Should().HaveCount(1);
        var result = results[0];
        result.Success.Should().BeTrue();
        result.NewPath.Should().Contain("Breaking Bad - S01E02 - Cat's in the Bag");
        result.NewPath.Should().EndWith(".mkv");
        result.MatchConfidence.Should().Be(0.9f);
    }

    [Fact]
    public async Task PreviewAsync_MovieMatch_GeneratesCorrectPath()
    {
        var matchResult = new MatchResult(
            MediaType.Movie, 0.85f, "TestProvider",
            Movie: new Movie("Inception", 2010, TmdbId: 27205));

        _pipeline
            .Setup(p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(matchResult);

        var sut = CreateService();
        var results = await sut.PreviewAsync(
            ["Inception.2010.mkv"],
            "{n} ({y})");

        results.Should().HaveCount(1);
        var result = results[0];
        result.Success.Should().BeTrue();
        result.NewPath.Should().Contain("Inception (2010)");
    }

    [Fact]
    public async Task PreviewPlanAsync_BeforeReplacement_UsesTransformedLookupAndFnButRawIdentity()
    {
        var provider = new Mock<IMovieProvider>();
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
        provider.Setup(candidate => candidate.SearchAsync(
                "The Matrix",
                1999,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("The Matrix", 1999, TmdbId: 603)]);
        provider.Setup(candidate => candidate.GetMovieInfoAsync(
                It.Is<Movie>(movie => movie.Name == "The Matrix"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MovieInfo(
                "The Matrix",
                1999,
                603,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                []));
        var pipeline = new MatchingPipeline([], [provider.Object]);
        var sut = new RenamePreviewService(pipeline, new ScribanExpressionEngine());
        var root = Directory.CreateTempSubdirectory("mediamatch_preview_transform_");
        var source = Path.Combine(root.FullName, "The.Matrixx.1999.mkv");
        await File.WriteAllTextAsync(source, "unchanged-source");

        try
        {
            var plan = await sut.PreviewPlanAsync(
                [source],
                "{n} ({y}) - {fn} - {ext}",
                root.FullName,
                RenameAction.Test,
                new ParsedMetadataTransformOptions(
                    [
                        ReplacementRule.Parse("Matrixx=MATRIX"),
                        ReplacementRule.Parse("MATRIX=Matrix")
                    ]));

            plan.Items.Should().ContainSingle();
            var item = plan.Items[0];
            item.Success.Should().BeTrue();
            item.OriginalPath.Should().Be(source);
            item.NewPath.Should().Be(
                Path.Combine(
                    root.FullName,
                    "The Matrix (1999) - The.Matrix.1999 - .mkv"));
            item.NewPath.Should().EndWith(".mkv");
            item.NewPath.Should().NotContain("Matrixx");
            File.ReadAllText(source).Should().Be("unchanged-source");
            provider.Verify(candidate => candidate.SearchAsync(
                "The Matrix",
                1999,
                It.IsAny<CancellationToken>()),
                Times.Once);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PreviewPlanAsync_DotOnlyReplacement_FnUsesTransformedRawStemAndKeepsRawBindings()
    {
        var provider = new Mock<IMovieProvider>();
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
        provider.Setup(candidate => candidate.SearchAsync(
                "The Matrix",
                1999,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("The Matrix", 1999, TmdbId: 603)]);
        provider.Setup(candidate => candidate.GetMovieInfoAsync(
                It.IsAny<Movie>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MovieInfo(
                "The Matrix",
                1999,
                603,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                []));
        var pipeline = new MatchingPipeline([], [provider.Object]);
        var sut = new RenamePreviewService(pipeline, new ScribanExpressionEngine());
        var root = Directory.CreateTempSubdirectory("mediamatch_preview_fn_boundary_");
        var source = Path.Combine(root.FullName, "The.Matrixx.1999.mkv");
        await File.WriteAllBytesAsync(source, [0x01, 0x02, 0x03]);
        var sourceBytes = await File.ReadAllBytesAsync(source);

        try
        {
            var plan = await sut.PreviewPlanAsync(
                [source],
                "{fn}-{n}-{ext}-{extension}",
                root.FullName,
                RenameAction.Test,
                new ParsedMetadataTransformOptions(
                    [
                        ReplacementRule.Parse(@"\.= "),
                        ReplacementRule.Parse("Matrixx=Matrix")
                    ]));

            plan.Items.Should().ContainSingle();
            var item = plan.Items[0];
            item.Success.Should().BeTrue();
            item.OriginalPath.Should().Be(source);
            item.NewPath.Should().Be(
                Path.Combine(
                    root.FullName,
                    "The Matrix 1999-The Matrix-.mkv-.mkv"));
            item.NewPath.Should().EndWith(".mkv");
            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);

            var bindings = MediaBindings.ForMovie(
                new Movie("The Matrix", 1999),
                filePath: source,
                parsedOriginalFileNameStem: "The Matrix 1999");
            bindings.GetValue("fn").Should().Be("The Matrix 1999");
            bindings.GetValue("file").Should().Be(source);
            bindings.GetValue("ext").Should().Be(".mkv");
            bindings.GetValue("extension").Should().Be(".mkv");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PreviewPlanAsync_DottedMkvSuffixReplacement_DoesNotChangeRawStem()
    {
        var provider = new Mock<IMovieProvider>();
        provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
        provider.Setup(candidate => candidate.SearchAsync(
                "The Matrix",
                1999,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new Movie("The Matrix", 1999, TmdbId: 603)]);
        provider.Setup(candidate => candidate.GetMovieInfoAsync(
                It.IsAny<Movie>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MovieInfo(
                "The Matrix",
                1999,
                603,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                []));
        var pipeline = new MatchingPipeline([], [provider.Object]);
        var sut = new RenamePreviewService(pipeline, new ScribanExpressionEngine());
        var root = Directory.CreateTempSubdirectory("mediamatch_preview_suffix_boundary_");
        var source = Path.Combine(root.FullName, "The.Matrixx.1999.mkv");
        await File.WriteAllBytesAsync(source, [0x04, 0x05, 0x06]);
        var sourceBytes = await File.ReadAllBytesAsync(source);

        try
        {
            var plan = await sut.PreviewPlanAsync(
                [source],
                "{fn}-{n}-{ext}-{extension}",
                root.FullName,
                RenameAction.Test,
                new ParsedMetadataTransformOptions(
                    [
                        ReplacementRule.Parse(@"\.mkv=TAIL"),
                        ReplacementRule.Parse("Matrixx=Matrix")
                    ]));

            plan.Items.Should().ContainSingle();
            var item = plan.Items[0];
            item.Success.Should().BeTrue();
            item.OriginalPath.Should().Be(source);
            item.NewPath.Should().Be(
                Path.Combine(
                    root.FullName,
                    "The.Matrix.1999-The Matrix-.mkv-.mkv"));
            item.NewPath.Should().EndWith(".mkv");
            (await File.ReadAllBytesAsync(source)).Should().Equal(sourceBytes);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PreviewPlanAsync_UnavailableOptionalToken_CleansEmptyPunctuation()
    {
        _pipeline
            .Setup(p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchResult(
                MediaType.TvSeries,
                0.9f,
                "TestProvider",
                Episode: new Episode("Show", 1, 1, string.Empty)));
        var root = Directory.CreateTempSubdirectory("mediamatch_optional_").FullName;
        try
        {
            var result = await CreateService().PreviewPlanAsync(
                [Path.Combine(root, "Show.S01E01.mkv")],
                "{n} - {s00e00} - {t}",
                root,
                RenameAction.Move);

            result.Items.Should().ContainSingle();
            result.Items[0].Success.Should().BeTrue();
            result.Items[0].NewPath.Should().Be(
                Path.Combine(root, "Show - S01E01.mkv"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewPlanAsync_ExplicitEmptyPattern_DoesNotFallBack()
    {
        _pipeline
            .Setup(p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchResult(
                MediaType.Movie,
                0.9f,
                "TestProvider",
                Movie: new Movie("Dune", 2021)));
        var root = Directory.CreateTempSubdirectory("mediamatch_empty_pattern_").FullName;
        try
        {
            var result = await CreateService().PreviewPlanAsync(
                [Path.Combine(root, "Dune.2021.mkv")],
                string.Empty,
                root,
                RenameAction.Test);

            result.Items.Should().ContainSingle();
            result.Items[0].Success.Should().BeFalse();
            result.Items[0].Warnings.Should().Contain("Pattern produced empty result");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewAsync_NoMatch_ReturnsFailedResult()
    {
        _pipeline
            .Setup(p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MatchResult.NoMatch(MediaType.Unknown));

        var sut = CreateService();
        var results = await sut.PreviewAsync(["unknown.file"], "{n}");

        results.Should().HaveCount(1);
        results[0].Success.Should().BeFalse();
        results[0].Warnings.Should().Contain(w => w.Contains("No match"));
        results[0].Warnings.Should().NotContain(w => w.Contains("Low confidence"));
    }

    [Fact]
    public async Task PreviewAsync_InvalidPattern_ReturnsFailedResults()
    {
        var sut = CreateService();
        var results = await sut.PreviewAsync(
            ["file.mkv"],
            "{{invalid unclosed");

        results.Should().HaveCount(1);
        results[0].Success.Should().BeFalse();
        results[0].Warnings.Should().NotBeEmpty();
    }

    [Fact]
    public async Task PreviewAsync_EmptyFileList_ReturnsEmptyResults()
    {
        var sut = CreateService();
        var results = await sut.PreviewAsync([], "{n}");

        results.Should().BeEmpty();
    }

    [Fact]
    public async Task Invoker_MalformedBeforeReplacement_IsExplicitAndMakesNoPreviewCall()
    {
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);

        var action = () => ParsedMetadataRenamePreviewInvoker.PreviewPlanAsync(
            preview.Object,
            ["source.mkv"],
            "{n}",
            "library",
            RenameAction.Test,
            new ParsedMetadataTransformOptions([ReplacementRule.Parse("[=broken")]));

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*--replace-before*Invalid replacement expression*");
        preview.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Invoker_ReplacementsWithoutParsedCapability_IsExplicitAndMakesNoPreviewCall()
    {
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);

        var action = () => ParsedMetadataRenamePreviewInvoker.PreviewPlanAsync(
            preview.Object,
            ["source.mkv"],
            "{n}",
            "library",
            RenameAction.Test,
            new ParsedMetadataTransformOptions([ReplacementRule.Parse("broken=fixed")]));

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Parsed metadata replacements are unavailable*");
        preview.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PreviewAsync_LowConfidence_IncludesWarning()
    {
        var matchResult = new MatchResult(
            MediaType.Movie, 0.3f, "TestProvider",
            Movie: new Movie("Maybe", 2020));

        _pipeline
            .Setup(p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(matchResult);

        var sut = CreateService();
        var results = await sut.PreviewAsync(["maybe.mkv"], "{n} ({y})");

        results[0].Success.Should().BeFalse();
        results[0].Warnings.Should().Contain(w => w.Contains("Low confidence"));
    }

    [Fact]
    public async Task PreviewAsync_AmbiguousMatch_PreservesCandidatesAndBlocksPreview()
    {
        var candidates = new List<MatchIdentity>
        {
            new(MediaType.Movie, "Dune", 1984, null, null, null, "TMDb", "841", Confidence: 0.86f),
            new(MediaType.Movie, "Dune", 2021, null, null, null, "TMDb", "438631", Confidence: 0.86f)
        };
        _pipeline
            .Setup(p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MatchResult(
                MediaType.Movie,
                0.86f,
                "TMDb",
                Candidates: candidates));

        var results = await CreateService().PreviewAsync(["Dune.mkv"], "{n} ({y})");

        results.Should().ContainSingle();
        results[0].Success.Should().BeFalse();
        results[0].NewPath.Should().BeNull();
        results[0].Identity.Should().BeNull();
        results[0].Candidates.Should().BeEquivalentTo(candidates);
        results[0].Warnings.Should().ContainSingle(
            warning => warning.Contains("Ambiguous", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PreviewSelectedAsync_ProviderId_UsesExactPipelineWithoutSearch()
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_exact_preview_");
        try
        {
            var input = Path.Combine(directory.FullName, "Dune.2021.mkv");
            await File.WriteAllTextAsync(input, "source");
            var provider = new Mock<IMovieProvider>(MockBehavior.Strict);
            provider.SetupGet(candidate => candidate.Name).Returns("TMDb");
            provider.As<IProviderIdentity>()
                .SetupGet(candidate => candidate.ProviderId)
                .Returns("tmdb");
            provider
                .Setup(candidate => candidate.GetMovieInfoAsync(
                    It.Is<Movie>(movie =>
                        movie.TmdbId == 42 &&
                        movie.Name == "Dune"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MovieInfo(
                    "Dune: Exact",
                    2021,
                    42,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    [],
                    [],
                    []));
            var pipeline = new MatchingPipeline([], [provider.Object]);
            var sut = new RenamePreviewService(
                pipeline,
                new ScribanExpressionEngine());

            var preview = await ((IMatchSelectionPreviewService)sut)
                .PreviewSelectedAsync(
                    input,
                    new MatchSelection(
                        "TMDb",
                        providerId: "42",
                        title: "Dune",
                        year: 2021),
                    "{n} ({y})",
                    directory.FullName);

            preview.Success.Should().BeTrue();
            preview.Identity!.ProviderId.Should().Be("42");
            preview.Identity.Title.Should().Be("Dune: Exact");
            preview.NewPath.Should().EndWith("Dune Exact (2021).mkv");
            preview.Candidates.Should().ContainSingle();
            provider.Verify(
                candidate => candidate.SearchAsync(
                    It.IsAny<string>(),
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PreviewAsync_MultipleFiles_ReturnsResultsForEach()
    {
        var episodeMatch = new MatchResult(
            MediaType.TvSeries, 0.9f, "Provider",
            Episode: new Episode("Show", 1, 1, "Pilot"));
        var movieMatch = new MatchResult(
            MediaType.Movie, 0.85f, "Provider",
            Movie: new Movie("Film", 2020));

        var callCount = 0;
        _pipeline
            .Setup(p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => callCount++ == 0 ? episodeMatch : movieMatch);

        var sut = CreateService();
        var results = await sut.PreviewAsync(
            ["Show.S01E01.mkv", "Film.2020.mkv"],
            "{n}");

        results.Should().HaveCount(2);
        results[0].Success.Should().BeTrue();
        results[1].Success.Should().BeTrue();
    }

    [Fact]
    public async Task PreviewAsync_Cancellation_Throws()
    {
        var cts = new CancellationTokenSource();
        cts.Cancel();

        var sut = CreateService();
        var act = () => sut.PreviewAsync(["file.mkv"], "{n}", cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task PreviewAsync_PreservesFileExtension()
    {
        var matchResult = new MatchResult(
            MediaType.Movie, 0.9f, "Provider",
            Movie: new Movie("Test", 2020));

        _pipeline
            .Setup(p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(matchResult);

        var sut = CreateService();
        var results = await sut.PreviewAsync(["test.mp4"], "{n}");

        results[0].NewPath.Should().EndWith(".mp4");
    }

    [Fact]
    public async Task PreviewAsync_NullPattern_ThrowsArgumentException()
    {
        var sut = CreateService();
        var act = () => sut.PreviewAsync(["file.mkv"], null!);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task PreviewAsync_ScribanHelpers_WorkInPattern()
    {
        var matchResult = new MatchResult(
            MediaType.TvSeries, 0.9f, "Provider",
            Episode: new Episode("breaking bad", 1, 2, "Test"));

        _pipeline
            .Setup(p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(matchResult);

        var sut = CreateService();
        var results = await sut.PreviewAsync(
            ["show.S01E02.mkv"],
            "{{mm.upper_first n}} - {s00e00}");

        results[0].Success.Should().BeTrue();
        results[0].NewPath.Should().Contain("Breaking bad - S01E02");
    }

    [Fact]
    public async Task PreviewPlanAsync_SanitizedEpisodeTitle_WarnsWithFieldNameNotTokenSyntax()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_sanitize_warning_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            await File.WriteAllTextAsync(source, "original");
            _pipeline
                .Setup(p => p.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.TvSeries,
                    0.95f,
                    "Fixture",
                    Episode: new Episode("Breaking Bad", 1, 2, "Cat's in the Bag...")));

            var plan = await CreateService().PreviewPlanAsync(
                [source],
                "{n} - {s00e00} - {t} - {{t}}",
                root,
                RenameAction.Move);

            plan.Items.Should().ContainSingle();
            plan.Items[0].Success.Should().BeTrue();
            plan.Items[0].Warnings.Should().ContainSingle().Which.Should().Be(
                "Episode title was adjusted for safe file naming: " +
                "'Cat's in the Bag...' became 'Cat's in the Bag'");
            plan.Items[0].Warnings.Should().OnlyContain(
                warning => !warning.Contains('{') && !warning.Contains('}'));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewPlanAsync_SeriesNameWithTitleColon_DropsColonInFolderAndFileWithoutBlockingSelection()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_colon_preview_").FullName;
        try
        {
            var source = Path.Combine(root, "Dexter.Resurrection.S02E09.1080p.x265-ELiTE.mkv");
            await File.WriteAllTextAsync(source, "original");
            _pipeline
                .Setup(p => p.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.TvSeries,
                    0.95f,
                    "TVmaze",
                    Episode: new Episode(
                        "Dexter: Resurrection",
                        2,
                        9,
                        "Credit Where Credit Is Due")));

            var plan = await CreateService().PreviewPlanAsync(
                [source],
                "{n}/Season {s00}/{n} - {s00e00} - {t}",
                root,
                RenameAction.Move);

            plan.Items.Should().ContainSingle();
            plan.Items[0].Success.Should().BeTrue();
            plan.Items[0].NewPath.Should().Be(Path.Combine(
                root,
                "Dexter Resurrection",
                "Season 02",
                "Dexter Resurrection - S02E09 - Credit Where Credit Is Due.mkv"));
            // A warning would leave the row unchecked after Match, so a corrected
            // title separator stays silent like other plain character replacements.
            plan.Items[0].Warnings.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SanitizedBindings_UnknownToken_WarnsWithGenericPhrasingWithoutBraces()
    {
        var wrapperType = typeof(RenamePreviewService).Assembly
            .GetType("MediaMatch.Application.Services.RenamePreviewService+SanitizedMediaBindings");
        wrapperType.Should().NotBeNull();
        var inner = new Mock<IMediaBindings>();
        inner.Setup(b => b.HasBinding(It.IsAny<string>())).Returns(false);
        inner.Setup(b => b.GetValue("customField")).Returns("AC/DC");
        var warnings = new List<string>();
        var bindings = (IMediaBindings)Activator.CreateInstance(
            wrapperType!,
            inner.Object,
            "{customField}",
            warnings)!;

        bindings.GetValue("customField").Should().Be("AC-DC");
        bindings.GetValue("customField");

        warnings.Should().ContainSingle().Which.Should().Be(
            "A metadata value was adjusted for safe file naming: 'AC/DC' became 'AC-DC'");
    }

    [Fact]
    public async Task PreviewPlanAsync_MetadataPathSyntax_IsSanitizedWithinOutputRoot()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_preview_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            await File.WriteAllTextAsync(source, "original");
            _pipeline
                .Setup(p => p.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.9f,
                    "Provider",
                    Movie: new Movie("Fate/Zero: ???", 2006)));

            var sut = CreateService();
            var plan = await sut.PreviewPlanAsync(
                [source],
                "{n}",
                root,
                RenameAction.Move);

            plan.Items.Should().ContainSingle();
            plan.Items[0].Success.Should().BeTrue();
            Path.GetDirectoryName(plan.Items[0].NewPath).Should().Be(root);
            Path.GetFileName(plan.Items[0].NewPath).Should().Be("Fate-Zero ---.mkv");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviewPlanAsync_ReviewedVideo_ExpandsCompanionDestinations(bool inPlace)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_companion_preview_").FullName;
        try
        {
            var source = Path.Combine(root, "Inception.2010.mkv");
            var subtitle = Path.Combine(root, "Inception.2010.en.forced.srt");
            var nfo = Path.Combine(root, "Inception.2010.nfo");
            var artwork = Path.Combine(root, "Inception.2010-poster.jpg");
            await File.WriteAllTextAsync(source, "video");
            await File.WriteAllTextAsync(subtitle, "subtitle");
            await File.WriteAllTextAsync(nfo, "nfo");
            await File.WriteAllTextAsync(artwork, "artwork");
            var outputRoot = Path.Combine(root, "library");
            _pipeline
                .Setup(p => p.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "TMDb",
                    Movie: new Movie("Inception", 2010, TmdbId: 27205)));

            var plan = await CreateService().PreviewPlanAsync(
                [source],
                inPlace ? "library/{n} ({y})" : "{n} ({y})",
                inPlace ? root : outputRoot,
                RenameAction.Move,
                new MatchingOptions { DeferCompanionExpansion = inPlace });

            if (inPlace)
            {
                plan.Items.Should().ContainSingle().Which.NewPath.Should().Be(
                    Path.Combine(outputRoot, "Inception (2010).mkv"));
                plan = CompanionPlanBuilder.Expand(
                    RenamePlanDestinationNormalizer.Normalize(plan, inPlace: true),
                    includeSubtitles: true,
                    includeSidecars: true);
                outputRoot = root;
            }

            plan.Items.Should().HaveCount(4);
            plan.Items.Select(item => item.UnitId).Distinct().Should().ContainSingle()
                .Which.Should().NotBe(Guid.Empty);
            plan.Items.Single(item => item.OriginalPath == source).NewPath.Should().Be(
                Path.Combine(outputRoot, "Inception (2010).mkv"));
            plan.Items.Single(item => item.OriginalPath == subtitle).NewPath.Should().Be(
                Path.Combine(outputRoot, "Inception (2010).en.forced.srt"));
            plan.Items.Single(item => item.OriginalPath == nfo).NewPath.Should().Be(
                Path.Combine(outputRoot, "Inception (2010).nfo"));
            plan.Items.Single(item => item.OriginalPath == artwork).NewPath.Should().Be(
                Path.Combine(outputRoot, "Inception (2010)-poster.jpg"));
            _pipeline.Verify(
                pipeline => pipeline.ProcessAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("nested//escape")]
    [InlineData("CON")]
    [InlineData(@"C:\escape")]
    public async Task PreviewPlanAsync_UnsafeTemplateDestination_ReturnsFailedResult(
        string pattern)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_preview_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            await File.WriteAllTextAsync(source, "original");
            _pipeline
                .Setup(p => p.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.9f,
                    "Provider",
                    Movie: new Movie("Safe", 2020)));

            var plan = await CreateService().PreviewPlanAsync(
                [source],
                pattern,
                root,
                RenameAction.Move);

            plan.Items[0].Success.Should().BeFalse();
            var contents = await File.ReadAllTextAsync(source);
            contents.Should().Be("original");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewPlanAsync_DefaultMovieTemplate_IsContainedAndIdempotent()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_default_").FullName;
        try
        {
            var source = Path.Combine(root, "Inception.2010.mkv");
            await File.WriteAllTextAsync(source, "movie");
            _pipeline
                .Setup(p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "TMDb",
                    Movie: new Movie("Inception", 2010, TmdbId: 27205)));
            var sut = CreateService();
            var pattern = new AppSettings().RenamePatterns.MoviePattern;

            var first = await sut.PreviewPlanAsync(
                [source],
                pattern,
                root,
                RenameAction.Move);
            var organization = new FileOrganizationService(
                sut,
                new PhysicalFileSystem());
            var firstApply = await organization.ApplyAsync(first);
            var second = await sut.PreviewPlanAsync(
                [first.Items[0].NewPath!],
                pattern,
                root,
                RenameAction.Move);
            var secondApply = await organization.ApplyAsync(second);

            first.Items[0].Success.Should().BeTrue();
            firstApply[0].Success.Should().BeTrue();
            File.Exists(first.Items[0].NewPath).Should().BeTrue();
            second.Items[0].Success.Should().BeTrue();
            second.Items[0].NewPath.Should().Be(first.Items[0].NewPath);
            second.Items[0].NewPath.Should().StartWith(root);
            secondApply[0].Warnings.Should().Contain(
                warning => warning.Contains("identical", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewPlanAsync_UnknownRequiredToken_ReturnsActionableFailure()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_token_").FullName;
        try
        {
            var source = Path.Combine(root, "movie.mkv");
            _pipeline
                .Setup(p => p.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.9f,
                    "TMDb",
                    Movie: new Movie("Movie", 2020)));

            var plan = await CreateService().PreviewPlanAsync(
                [source],
                "{unknown}/{n}",
                root,
                RenameAction.Move);

            plan.Items[0].Success.Should().BeFalse();
            plan.Items[0].Warnings.Should().ContainSingle(
                warning => warning.Contains("unknown") &&
                    warning.Contains("token", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewPlanAsync_UnknownScribanToken_ReturnsActionableFailure()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_scriban_token_").FullName;
        try
        {
            var source = Path.Combine(root, "movie.mkv");
            _pipeline
                .Setup(p => p.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "TMDb",
                    Movie: new Movie("Movie", 2020)));

            var plan = await CreateService().PreviewPlanAsync(
                [source],
                "{{unknown}}/{n}",
                root,
                RenameAction.Move);

            plan.Items[0].Success.Should().BeFalse();
            plan.Items[0].Warnings.Should().ContainSingle(
                warning => warning.Contains("unknown") &&
                    warning.Contains("token", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewPlanAsync_MissingRequiredYear_ReturnsActionableFailure()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_missing_year_").FullName;
        try
        {
            var source = Path.Combine(root, "movie.mkv");
            _pipeline
                .Setup(p => p.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "NFO",
                    Movie: new Movie("Movie", 0)));

            var plan = await CreateService().PreviewPlanAsync(
                [source],
                "{n} ({y})",
                root,
                RenameAction.Move);

            plan.Items[0].Success.Should().BeFalse();
            plan.Items[0].Warnings.Should().ContainSingle(
                warning => warning.Contains("y") &&
                    warning.Contains("token", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewPlanAsync_MultiEpisode_CarriesRangeIntoFinalPath()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_range_").FullName;
        try
        {
            var source = Path.Combine(root, "Show.S01E01E03.mkv");
            var episode = new Episode(
                "Show",
                1,
                1,
                "First & Second & Third",
                EndEpisode: 3);
            _pipeline
                .Setup(p => p.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.TvSeries,
                    0.95f,
                    "TVDb",
                    Episode: episode,
                    EndEpisode: 3));

            var plan = await CreateService().PreviewPlanAsync(
                [source],
                "{n}/Season {s00}/{n} - {s00e00} - {t}",
                root,
                RenameAction.Move);

            plan.Items[0].Success.Should().BeTrue();
            plan.Items[0].NewPath.Should().Contain("S01E01-E03");
            plan.Items[0].Identity!.EndEpisode.Should().Be(3);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreviewPlanAsync_AllEpisodeDefaults_AreContainedAndIdempotent(bool anime)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_episode_default_").FullName;
        try
        {
            var source = Path.Combine(root, "Show.S02E05.mkv");
            _pipeline
                .Setup(p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    anime ? MediaType.Anime : MediaType.TvSeries,
                    0.95f,
                    anime ? "AniDB" : "TVDb",
                    Episode: new Episode("Show", 2, 5, "Episode")));
            var settings = new AppSettings();
            var pattern = anime
                ? settings.RenamePatterns.AnimePattern
                : settings.RenamePatterns.SeriesPattern;
            var sut = CreateService();

            var first = await sut.PreviewPlanAsync(
                [source],
                pattern,
                root,
                RenameAction.Move);
            var second = await sut.PreviewPlanAsync(
                [first.Items[0].NewPath!],
                pattern,
                root,
                RenameAction.Move);

            first.Items[0].Success.Should().BeTrue();
            second.Items[0].Success.Should().BeTrue();
            second.Items[0].NewPath.Should().Be(first.Items[0].NewPath);
            Path.GetDirectoryName(second.Items[0].NewPath)!.Should().StartWith(root);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewPlanAsync_EscapingTemplate_ApplyCreatesNothingOutsideRoot()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_escape_").FullName;
        try
        {
            var outputRoot = Path.Combine(root, "library");
            var source = Path.Combine(root, "source.mkv");
            var escapedName = $"escaped-{Guid.NewGuid():N}";
            var escapedPath = Path.Combine(root, escapedName + ".mkv");
            Directory.CreateDirectory(outputRoot);
            await File.WriteAllTextAsync(source, "original");
            _pipeline
                .Setup(p => p.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.9f,
                    "Provider",
                    Movie: new Movie("Movie", 2020)));
            var plan = await CreateService().PreviewPlanAsync(
                [source],
                "../" + escapedName,
                outputRoot,
                RenameAction.Move);
            var organization = new FileOrganizationService(
                new Mock<IRenamePreviewService>().Object,
                new PhysicalFileSystem());

            var results = await organization.ApplyAsync(plan);

            results[0].Success.Should().BeFalse();
            File.Exists(escapedPath).Should().BeFalse();
            File.ReadAllText(source).Should().Be("original");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PreviewPlanAsync_AlternatingProviderIdentity_BindsAppliedDestinationToOneMatch()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_identity_").FullName;
        try
        {
            var source = Path.Combine(root, "unknown.mkv");
            var first = new MatchResult(
                MediaType.Movie,
                0.95f,
                "TMDb",
                Movie: new Movie("First Identity", 2020, TmdbId: 101));
            var second = new MatchResult(
                MediaType.Movie,
                0.95f,
                "TMDb",
                Movie: new Movie("Second Identity", 2021, TmdbId: 202));
            _pipeline
                .SetupSequence(pipeline => pipeline.ProcessAsync(
                    source,
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(first)
                .ReturnsAsync(second);
            var previewService = CreateService();

            var plan = await previewService.PreviewPlanAsync(
                [source],
                "{n} ({y})",
                root,
                RenameAction.Move);
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(fs => fs.FileExists(It.IsAny<string>())).Returns(false);
            var organization = new FileOrganizationService(previewService, fileSystem.Object);
            var applied = await organization.ApplyAsync(plan);

            plan.Items.Should().ContainSingle();
            plan.Items[0].Identity.Should().NotBeNull();
            var identity = plan.Items[0].Identity!;
            identity.Title.Should().Be("First Identity");
            identity.ProviderId.Should().Be("101");
            plan.Items[0].NewPath.Should().Contain("First Identity (2020)");
            plan.Items[0].NewPath.Should().NotContain("Second Identity");
            applied[0].Identity.Should().Be(plan.Items[0].Identity);
            fileSystem.Verify(
                fs => fs.MoveFile(
                    source,
                    plan.Items[0].NewPath!),
                Times.Once);
            _pipeline.Verify(
                pipeline => pipeline.ProcessAsync(
                    source,
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
