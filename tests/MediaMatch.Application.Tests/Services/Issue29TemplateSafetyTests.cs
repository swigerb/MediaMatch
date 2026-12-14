using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class Issue29TemplateSafetyTests
{
    [Theory]
    [InlineData("{unknown}/{n}", "unknown")]
    [InlineData("{n} ({y})", "y")]
    public async Task PreviewAndApply_UnknownOrMissingToken_MakesNoMutation(
        string pattern,
        string actionableToken)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_invalid_").FullName;
        var journalPath = Path.Combine(root, "undo.json");
        try
        {
            var source = Path.Combine(root, "movie.mkv");
            await File.WriteAllTextAsync(source, "original");

            var pipeline = new Mock<IMatchingPipeline>();
            pipeline
                .Setup(value => value.ProcessAsync(source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "TMDb",
                    Movie: pattern.Contains("{y}", StringComparison.Ordinal)
                        ? new Movie("Movie", 0)
                        : new Movie("Movie", 2020)));
            var preview = new RenamePreviewService(
                pipeline.Object,
                new ScribanExpressionEngine());

            var plan = await preview.PreviewPlanAsync(
                [source],
                pattern,
                root,
                RenameAction.Move);

            plan.Items.Should().ContainSingle();
            plan.Items[0].Success.Should().BeFalse();
            plan.Items[0].Warnings.Should().ContainSingle(
                warning => warning.Contains(actionableToken, StringComparison.OrdinalIgnoreCase) &&
                    warning.Contains("token", StringComparison.OrdinalIgnoreCase));

            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);
            var organization = new FileOrganizationService(
                preview,
                new PhysicalFileSystem(),
                undoJournal: undo);
            var results = await organization.ApplyAsync(plan);

            results.Should().ContainSingle();
            results[0].Success.Should().BeFalse();
            (await File.ReadAllTextAsync(source)).Should().Be("original");
            File.Exists(journalPath).Should().BeFalse();
            (await undo.GetJournalAsync()).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SecondApply_OfOrganizedDefaultMovie_IsNoOpWithoutNewJournalMutation()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_issue29_idempotent_").FullName;
        var outputRoot = Directory.CreateDirectory(Path.Combine(root, "library")).FullName;
        var journalPath = Path.Combine(root, "undo.json");
        try
        {
            var source = Path.Combine(root, "Inception.2010.mkv");
            await File.WriteAllTextAsync(source, "movie");

            var pipeline = new Mock<IMatchingPipeline>();
            pipeline
                .Setup(value => value.ProcessAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MatchResult(
                    MediaType.Movie,
                    0.95f,
                    "TMDb",
                    Movie: new Movie("Inception", 2010, TmdbId: 27205)));
            var preview = new RenamePreviewService(
                pipeline.Object,
                new ScribanExpressionEngine());
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);
            var organization = new FileOrganizationService(
                preview,
                new PhysicalFileSystem(),
                undoJournal: undo);

            var pattern = new AppSettings().RenamePatterns.MoviePattern;
            var first = await preview.PreviewPlanAsync(
                [source],
                pattern,
                outputRoot,
                RenameAction.Move);
            var firstApply = await organization.ApplyAsync(first);
            var firstJournal = await undo.GetJournalAsync();

            var organizedPath = first.Items[0].NewPath!;
            var second = await preview.PreviewPlanAsync(
                [organizedPath],
                pattern,
                outputRoot,
                RenameAction.Move);
            var secondApply = await organization.ApplyAsync(second);
            var secondJournal = await undo.GetJournalAsync();

            firstApply.Should().ContainSingle().Which.Success.Should().BeTrue();
            second.Items[0].NewPath.Should().Be(organizedPath);
            secondApply.Should().ContainSingle();
            secondApply[0].Warnings.Should().Contain(
                warning => warning.Contains("identical", StringComparison.OrdinalIgnoreCase));
            firstJournal.Should().ContainSingle();
            secondJournal.Should().HaveCount(firstJournal.Count);
            secondJournal.Should().OnlyContain(
                entry => entry.SessionId == firstJournal[0].SessionId &&
                    entry.NewPath == firstJournal[0].NewPath);
            Directory.EnumerateFiles(outputRoot, "*", SearchOption.AllDirectories)
                .Should().ContainSingle(path =>
                    DestinationPathSafetyPublicEquivalent.PathEquals(path, organizedPath));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static class DestinationPathSafetyPublicEquivalent
    {
        public static bool PathEquals(string left, string right) =>
            string.Equals(
                Path.GetFullPath(left),
                Path.GetFullPath(right),
                OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal);
    }
}
