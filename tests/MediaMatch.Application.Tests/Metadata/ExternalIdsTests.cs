using FluentAssertions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;

namespace MediaMatch.Application.Tests.Metadata;

public sealed class ExternalIdsTests
{
    [Theory]
    [InlineData(ExternalIdType.Imdb, "1234567", "tt1234567")]
    [InlineData(ExternalIdType.Tmdb, "00042", "42")]
    [InlineData(ExternalIdType.Wikidata, "q123", "Q123")]
    public void TryNormalize_ValidValue_ReturnsCanonical(
        ExternalIdType type,
        string value,
        string expected)
    {
        ExternalIds.TryNormalize(type, value, out var normalized).Should().BeTrue();

        normalized.Should().Be(expected);
    }

    [Fact]
    public void Merge_ConflictingValue_ReportsConflictWithoutOverwrite()
    {
        var original = ExternalIds.Create(ExternalIdType.Imdb, "tt1111111");

        var result = original.Merge(
            ExternalIds.Create(ExternalIdType.Imdb, "tt2222222"));

        result.Ids.ImdbId.Should().Be("tt1111111");
        result.Conflicts.Should().ContainSingle().Which.Should().Be(
            new ExternalIdConflict(
                ExternalIdType.Imdb,
                "tt1111111",
                "tt2222222"));
    }
}
