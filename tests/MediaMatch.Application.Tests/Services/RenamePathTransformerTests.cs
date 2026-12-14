using System.Text.RegularExpressions;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Tests.Services;

public sealed class RenamePathTransformerTests
{
    [Fact]
    public void Apply_LowerSceneAndAfterReplacements_TransformsContainedPlan()
    {
        var output = Directory.CreateTempSubdirectory("mediamatch_transform_").FullName;
        try
        {
            var source = Path.Combine(output, "input.mkv");
            var destination = Path.Combine(output, "The Movie 2020", "The Movie 2020.MKV");
            File.WriteAllText(source, "reviewed bytes");
            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                output,
                RenameAction.Move,
                [
                    new FileOrganizationResult(
                        source,
                        destination,
                        1,
                        MediaType.Movie,
                        [],
                        true)
                ]);

            var transformed = RenamePathTransformer.Apply(
                plan,
                new RenamePathTransformOptions(
                    Lowercase: true,
                    SceneStyle: true,
                    ReplacementsAfter: [ReplacementRule.Parse("The=Release")]));

            transformed.Items.Should().ContainSingle();
            transformed.Items[0].NewPath.Should().Be(
                Path.Combine(output, "release.movie.2020", "release.movie.2020.mkv"));
            transformed.Items[0].Success.Should().BeTrue();
            File.ReadAllText(source).Should().Be("reviewed bytes");
            File.Exists(transformed.Items[0].NewPath).Should().BeFalse();
            Directory.Exists(Path.GetDirectoryName(transformed.Items[0].NewPath!))
                .Should().BeFalse();
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    [Fact]
    public void ApplyBeforeTemplate_UsesRegexReplacementWithoutChangingPathRoot()
    {
        var transformed = RenamePathTransformer.ApplyBeforeTemplate(
            "{n} ({y})",
            [@"\((.*?)\)=$1"]);

        transformed.Should().Be("{n} {y}");
    }

    [Fact]
    public void ApplyBeforeTemplate_EncodedEqualsSearch_MatchesLiteralEquals()
    {
        var transformed = RenamePathTransformer.ApplyBeforeTemplate(
            "A=B",
            [@"A\x3D=X"]);

        transformed.Should().Be("XB");
    }

    [Fact]
    public void ApplyReplacementRules_LookbehindAndEquals_AreLiteralTypedRules()
    {
        var transformed = RenamePathTransformer.ApplyReplacementRulePairs(
            "Season 01 A=B",
            [
                new ReplacementRule(@"(?<=Season )0", ""),
                new ReplacementRule("A=B", "C")
            ]);

        transformed.Should().Be("Season 1 C");
    }

    [Fact]
    public void ApplyReplacementRulePairs_CatastrophicRegexTimesOutAtOneSecond()
    {
        var action = () => RenamePathTransformer.ApplyReplacementRulePairs(
            new string('a', 30) + "!",
            [new ReplacementRule("(a+)+$", "x")]);

        action.Should().Throw<RegexMatchTimeoutException>();
    }

    [Fact]
    public void ValidateReplacementRules_RejectsMalformedRegexAndSeparator()
    {
        var errors = RenamePathTransformer.ValidateReplacementRules(
            ["missing-separator", "[=value"]);

        errors.Should().HaveCount(2);
        errors[0].Should().Contain("SEARCH=REPLACEMENT");
        errors[1].Should().Contain("Invalid replacement expression");
    }
}
