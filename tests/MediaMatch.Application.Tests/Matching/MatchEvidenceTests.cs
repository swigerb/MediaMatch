using FluentAssertions;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Tests.Matching;

public sealed class MatchEvidenceTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("  WALL—E\t", "wall e")]
    [InlineData("Café™", "café")]
    [InlineData("!!!", "")]
    public void NormalizeName_UsesCoreNormalizationForEdgeCases(
        string value,
        string expected)
    {
        Normalization.NormalizeName(value).Should().Be(expected);
        global::MediaMatch.Core.Matching.TitleSimilarity.Normalize(value)
            .Should().Be(expected);
    }

    [Fact]
    public void NormalizeName_Null_ReturnsEmpty()
    {
        Normalization.NormalizeName(null!).Should().BeEmpty();
        global::MediaMatch.Core.Matching.TitleSimilarity.Normalize(null)
            .Should().BeEmpty();
    }

    [Theory]
    [InlineData("Spider-Man", "Spider Man")]
    [InlineData("WALL-E", "WALL E")]
    [InlineData("Amélie", "Amélie")]
    [InlineData("The 400 Blows", "The 400 Blows")]
    [InlineData("Show: The Beginning", "Show The Beginning")]
    public void TitleSimilarity_NormalizationMatches_RepresentativeCorpus(
        string detected,
        string provider)
    {
        MatchEvidence.TitleSimilarity(detected, provider).Should().Be(1f);
    }

    [Theory]
    [InlineData("Home Video", "Home Alone")]
    [InlineData("Dark", "Darker")]
    [InlineData("The Batman", "Batman Begins")]
    [InlineData("Blade Runner", "Blade Runner 2049")]
    [InlineData("Alien", "Aliens")]
    public void TitleSimilarity_NearMisses_DoNotReachIdentityThreshold(
        string detected,
        string provider)
    {
        MatchEvidence.TitleSimilarity(detected, provider).Should().BeLessThan(1f);
    }

    [Theory]
    [InlineData("Real Movie 2019", "Real Movie", 2019, true)]
    [InlineData("Real Movie 2019", "Real Movie", 2020, false)]
    [InlineData("Home Video", "Home Video", 2005, true)]
    [InlineData("Home Video", "Different Video", 2005, false)]
    public void MovieConfidence_RequiresTitleAndWhenPresentYear(
        string title,
        string providerTitle,
        int providerYear,
        bool expected)
    {
        int? parsedYear = title.EndsWith("2019", StringComparison.Ordinal)
            ? 2019
            : title.EndsWith("2005", StringComparison.Ordinal)
                ? 2005
                : null;
        var release = new ReleaseInfo(
            title,
            title.Replace("2019", string.Empty).Replace("2005", string.Empty).Trim(),
            null,
            parsedYear,
            VideoQuality.Unknown,
            null,
            null,
            null,
            null,
            null);

        var confidence = MatchEvidence.MovieConfidence(
            release,
            new Movie(providerTitle, providerYear));

        (confidence >= 0.85f).Should().Be(expected);
    }
}
