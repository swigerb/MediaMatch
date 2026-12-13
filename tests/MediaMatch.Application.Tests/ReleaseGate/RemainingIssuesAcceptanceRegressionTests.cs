using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.ReleaseGate;

public sealed class RemainingIssuesAcceptanceRegressionTests
{
    [Fact]
    public async Task ApprovedThreeEpisodePlan_CopiesExactPreviewDestinationsWithoutRematching()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_gate11_").FullName;
        try
        {
            var sources = Enumerable.Range(1, 3)
                .Select(index => Path.Combine(root, $"episode-{index}.mkv"))
                .ToList();
            for (var index = 0; index < sources.Count; index++)
                await File.WriteAllTextAsync(sources[index], $"episode-{index + 1}");

            var pipeline = new Mock<IMatchingPipeline>();
            pipeline
                .Setup(p => p.ProcessAsync(sources[0], It.IsAny<CancellationToken>()))
                .ReturnsAsync(MatchEpisode("One", 1));
            pipeline
                .Setup(p => p.ProcessAsync(sources[1], It.IsAny<CancellationToken>()))
                .ReturnsAsync(MatchEpisode("Two", 2));
            pipeline
                .Setup(p => p.ProcessAsync(sources[2], It.IsAny<CancellationToken>()))
                .ReturnsAsync(MatchEpisode("Three", 3));

            var preview = new RenamePreviewService(
                pipeline.Object,
                new ScribanExpressionEngine());
            var plan = await preview.PreviewPlanAsync(
                sources,
                "{n}/Season {s}/{n} - S{s00e00} - {t}",
                root,
                RenameAction.Copy);
            var fileSystem = new PhysicalFileSystem();
            var organization = new FileOrganizationService(preview, fileSystem);
            var reviewedDestinations = plan.Items.Select(item => item.NewPath).ToArray();

            var results = await organization.ApplyAsync(plan);

            results.Should().OnlyContain(result => result.Success);
            results.Select(result => result.NewPath).Should().Equal(reviewedDestinations);
            results.Select(result => result.NewPath).Should().OnlyHaveUniqueItems();
            for (var index = 0; index < results.Count; index++)
            {
                var result = results[index];
                result.NewPath.Should().NotBeNull();
                var destination = result.NewPath!;
                File.Exists(destination).Should().BeTrue();
                (await File.ReadAllTextAsync(destination)).Should().Be($"episode-{index + 1}");
                (await File.ReadAllTextAsync(sources[index])).Should().Be($"episode-{index + 1}");
            }
            foreach (var source in sources)
                pipeline.Verify(
                    p => p.ProcessAsync(source, It.IsAny<CancellationToken>()),
                    Times.Once);
            pipeline.Verify(
                p => p.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Exactly(3));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CopyToPreexistingDestination_PreservesBytesAndSource()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_gate12_").FullName;
        try
        {
            var source = Path.Combine(root, "source.mkv");
            var destination = Path.Combine(root, "preexisting.mkv");
            await File.WriteAllTextAsync(source, "source");
            await File.WriteAllTextAsync(destination, "pre-existing");

            var organization = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(),
                new PhysicalFileSystem());
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Copy,
                [new FileOrganizationResult(
                    source,
                    destination,
                    0.9f,
                    MediaType.Movie,
                    [],
                    true)]);

            var results = await organization.ApplyAsync(plan);

            results.Should().ContainSingle();
            results[0].Success.Should().BeFalse();
            (await File.ReadAllTextAsync(source)).Should().Be("source");
            (await File.ReadAllTextAsync(destination)).Should().Be("pre-existing");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ClearHistory_PreservesThreeRenamedFilesAndPersistsEmptyJournal()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_gate13_").FullName;
        try
        {
            var fileSystem = new PhysicalFileSystem();
            var journalPath = Path.Combine(root, "undo.json");
            using var undo = new UndoService(fileSystem, journalPath: journalPath);
            var sessionId = Guid.NewGuid();
            var entries = new List<UndoEntry>();

            for (var index = 1; index <= 3; index++)
            {
                var original = Path.Combine(root, $"original-{index}.mkv");
                var renamed = Path.Combine(root, $"renamed-{index}.mkv");
                await File.WriteAllTextAsync(original, $"payload-{index}");
                fileSystem.MoveFile(original, renamed);
                entries.Add(new UndoEntry(
                    original,
                    renamed,
                    DateTimeOffset.UtcNow,
                    MediaType.Movie,
                    Action: RenameAction.Move));
            }

            await undo.RecordAsync(entries, sessionId);
            await undo.ClearAsync();

            (await undo.GetJournalAsync()).Should().BeEmpty();
            File.Exists(journalPath).Should().BeTrue();
            for (var index = 1; index <= 3; index++)
            {
                var renamed = Path.Combine(root, $"renamed-{index}.mkv");
                File.Exists(renamed).Should().BeTrue();
                (await File.ReadAllTextAsync(renamed)).Should().Be($"payload-{index}");
                File.Exists(Path.Combine(root, $"original-{index}.mkv")).Should().BeFalse();
            }
            using var reloaded = new UndoService(fileSystem, journalPath: journalPath);
            (await reloaded.GetJournalAsync()).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task UndoSelectedSession_RestoresOnlySessionAAndLeavesSessionB()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_gate14_").FullName;
        try
        {
            var fileSystem = new PhysicalFileSystem();
            var journalPath = Path.Combine(root, "undo.json");
            using var undo = new UndoService(fileSystem, journalPath: journalPath);
            var sessionA = Guid.NewGuid();
            var sessionB = Guid.NewGuid();
            var aEntries = new List<UndoEntry>();
            var bEntries = new List<UndoEntry>();

            for (var index = 1; index <= 2; index++)
            {
                var original = Path.Combine(root, $"a-original-{index}.mkv");
                var renamed = Path.Combine(root, $"a-renamed-{index}.mkv");
                await File.WriteAllTextAsync(original, $"a-{index}");
                fileSystem.MoveFile(original, renamed);
                aEntries.Add(new UndoEntry(
                    original, renamed, DateTimeOffset.UtcNow, MediaType.Movie,
                    Action: RenameAction.Move));
            }
            for (var index = 1; index <= 3; index++)
            {
                var original = Path.Combine(root, $"b-original-{index}.mkv");
                var renamed = Path.Combine(root, $"b-renamed-{index}.mkv");
                await File.WriteAllTextAsync(original, $"b-{index}");
                fileSystem.MoveFile(original, renamed);
                bEntries.Add(new UndoEntry(
                    original, renamed, DateTimeOffset.UtcNow, MediaType.Movie,
                    Action: RenameAction.Move));
            }

            await undo.RecordAsync(aEntries, sessionA);
            await undo.RecordAsync(bEntries, sessionB);

            var result = await undo.UndoSessionAsync(sessionA);

            result.SucceededCount.Should().Be(2);
            for (var index = 1; index <= 2; index++)
            {
                (await File.ReadAllTextAsync(Path.Combine(root, $"a-original-{index}.mkv")))
                    .Should().Be($"a-{index}");
                File.Exists(Path.Combine(root, $"a-renamed-{index}.mkv")).Should().BeFalse();
            }
            for (var index = 1; index <= 3; index++)
            {
                (await File.ReadAllTextAsync(Path.Combine(root, $"b-renamed-{index}.mkv")))
                    .Should().Be($"b-{index}");
                File.Exists(Path.Combine(root, $"b-original-{index}.mkv")).Should().BeFalse();
            }
            var journal = await undo.GetJournalAsync();
            journal.Should().HaveCount(3);
            journal.Should().OnlyContain(entry => entry.SessionId == sessionB);
            using var reloaded = new UndoService(fileSystem, journalPath: journalPath);
            (await reloaded.GetJournalAsync()).Should().BeEquivalentTo(journal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CorruptJournal_IsRejectedAndPreservedWithoutReplacingIt()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_gate15_").FullName;
        try
        {
            var journalPath = Path.Combine(root, "undo.json");
            var corrupt = "{ this is not valid journal json";
            await File.WriteAllTextAsync(journalPath, corrupt);
            using var undo = new UndoService(new PhysicalFileSystem(), journalPath: journalPath);

            var act = () => undo.GetJournalAsync();

            await act.Should().ThrowAsync<InvalidDataException>();
            (await File.ReadAllTextAsync(journalPath)).Should().Be(corrupt);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DuplicateDestinationPlan_IsRejectedBeforeAnyFileMutation()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_gate30_").FullName;
        try
        {
            var firstSource = Path.Combine(root, "a.mkv");
            var secondSource = Path.Combine(root, "b.mkv");
            var sharedDestination = Path.Combine(root, "shared.mkv");
            await File.WriteAllTextAsync(firstSource, "a");
            await File.WriteAllTextAsync(secondSource, "b");

            var organization = new FileOrganizationService(
                Mock.Of<IRenamePreviewService>(),
                new PhysicalFileSystem());
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                root,
                RenameAction.Move,
                [
                    new FileOrganizationResult(firstSource, sharedDestination, 0.9f, MediaType.Movie, [], true),
                    new FileOrganizationResult(secondSource, sharedDestination, 0.9f, MediaType.Movie, [], true)
                ]);

            var results = await organization.ApplyAsync(plan);

            results.Should().HaveCount(2);
            results.Should().OnlyContain(result => !result.Success);
            results.Should().OnlyContain(result =>
                result.Warnings.Any(warning => warning.Contains("duplicated", StringComparison.OrdinalIgnoreCase)));
            (await File.ReadAllTextAsync(firstSource)).Should().Be("a");
            (await File.ReadAllTextAsync(secondSource)).Should().Be("b");
            File.Exists(sharedDestination).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static MatchResult MatchEpisode(string title, int episode) =>
        new(
            MediaType.TvSeries,
            0.95f,
            "AcceptanceProvider",
            Episode: new Episode("Acceptance Show", 1, episode, title));
}
