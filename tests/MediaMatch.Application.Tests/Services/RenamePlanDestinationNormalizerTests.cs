using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Tests.Services;

public sealed class RenamePlanDestinationNormalizerTests
{
    [Fact]
    public void Normalize_InPlace_FlattensIntoEachSourceFolderWithinCommonRoot()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_in_place_plan_normalizer_").FullName;
        var firstDirectory = Directory.CreateDirectory(
            Path.Combine(root, "Show", "Season 04")).FullName;
        var secondDirectory = Directory.CreateDirectory(
            Path.Combine(root, "Show", "Season 03")).FullName;
        var first = Path.Combine(firstDirectory, "Barry.S04E01.mkv");
        var second = Path.Combine(secondDirectory, "Barry.S03E01.mkv");
        var plan = new FileOrganizationPlan(
            Guid.NewGuid(),
            root,
            RenameAction.Move,
            [
                Result(first, Path.Combine(root, "Barry", "Season 04", "Barry - S04E01.mkv")),
                Result(second, Path.Combine(root, "Barry", "Season 03", "Barry - S03E01.mkv"))
            ]);

        try
        {
            var normalized = RenamePlanDestinationNormalizer.Normalize(plan, inPlace: true);

            normalized.Items.Select(item => item.NewPath).Should().Equal(
                Path.Combine(firstDirectory, "Barry - S04E01.mkv"),
                Path.Combine(secondDirectory, "Barry - S03E01.mkv"));
            normalized.Items.Should().OnlyContain(item => item.Success);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Normalize_ExplicitRoot_PreservesGeneratedNestedPathExactly()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_explicit_plan_normalizer_").FullName;
        var source = Path.Combine(root, "incoming", "Movie.mkv");
        var destination = Path.Combine(root, "library", "Movie (2026)", "Movie (2026).mkv");
        var plan = new FileOrganizationPlan(
            Guid.NewGuid(),
            Path.Combine(root, "library"),
            RenameAction.Move,
            [Result(source, destination)]);

        try
        {
            RenamePlanDestinationNormalizer
                .Normalize(plan, inPlace: false)
                .Should()
                .BeSameAs(plan);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void GetCommonSourceRoot_MultipleParents_UsesOneContainmentRoot()
    {
        var root = Directory.CreateTempSubdirectory(
            "mediamatch_common_plan_root_").FullName;
        var paths = new[]
        {
            Path.Combine(root, "One", "A.mkv"),
            Path.Combine(root, "Two", "Nested", "B.mkv")
        };

        try
        {
            RenamePlanDestinationNormalizer
                .GetCommonSourceRoot(paths)
                .Should()
                .Be(root);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Prompt_IncludesActionCountAndRepresentativeFilenames()
    {
        var planPath = Path.Combine(Path.GetTempPath(), "episode review.json");
        var items = new[]
        {
            Result(
                Path.Combine(Path.GetTempPath(), "old.mkv"),
                Path.Combine(Path.GetTempPath(), "new.mkv"))
        };

        var prompt = ReviewedPlanConfirmation.Prompt(
            planPath,
            RenameAction.Move,
            items);

        prompt.Should().Contain("move to 1 file(s)");
        prompt.Should().Contain("episode review.json").And.NotContain(planPath);
        prompt.Should().Contain("First: old.mkv -> new.mkv.");
    }

    private static FileOrganizationResult Result(string original, string destination) =>
        new(
            original,
            destination,
            1,
            MediaType.Movie,
            [],
            Success: true);
}
