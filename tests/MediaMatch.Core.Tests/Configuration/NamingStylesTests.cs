using FluentAssertions;
using MediaMatch.Core.Configuration;

namespace MediaMatch.Core.Tests.Configuration;

public sealed class NamingStylesTests
{
    private const string Movie = RenameSettings.DefaultMoviePattern;
    private const string Series = RenameSettings.DefaultSeriesPattern;
    private const string Anime = RenameSettings.DefaultAnimePattern;

    [Theory]
    [InlineData("Plex", NamingStyles.Plex)]
    [InlineData("Jellyfin", NamingStyles.Jellyfin)]
    [InlineData("kodi", NamingStyles.Kodi)]
    [InlineData("", NamingStyles.Plex)]
    [InlineData(null, NamingStyles.Plex)]
    [InlineData("Simple In-Place", NamingStyles.Plex)]
    [InlineData("Unknown", NamingStyles.Plex)]
    public void Resolve_LibraryDefaultPatterns_ReturnsSavedLibraryStyleOrPlex(
        string? saved,
        string expected) =>
        NamingStyles.Resolve(saved, Movie, Series, Anime).Should().Be(expected);

    [Theory]
    [InlineData("Simple In-Place")]
    [InlineData("Plex")]
    [InlineData("")]
    public void Resolve_InPlacePatterns_ReturnsSimpleInPlace(string saved) =>
        NamingStyles.Resolve(
                saved,
                NamingStyles.InPlaceMoviePattern,
                NamingStyles.InPlaceSeriesPattern,
                NamingStyles.InPlaceAnimePattern)
            .Should().Be(NamingStyles.SimpleInPlace);

    [Theory]
    [InlineData("Plex", "{n}{extension}", Series, Anime)]
    [InlineData("Jellyfin", Movie, "{n} {s00e00}{extension}", Anime)]
    [InlineData("Simple In-Place", NamingStyles.InPlaceMoviePattern, NamingStyles.InPlaceSeriesPattern, Anime)]
    [InlineData("", "{n}{extension}", "{n}{extension}", "{n}{extension}")]
    public void Resolve_PatternsThatMatchNoStyle_ReturnsCustom(
        string saved,
        string movie,
        string series,
        string anime) =>
        NamingStyles.Resolve(saved, movie, series, anime).Should().Be(NamingStyles.Custom);

    [Fact]
    public void Resolve_SavedCustom_StaysCustomWhenPatternsMatchAStyle() =>
        NamingStyles.Resolve(NamingStyles.Custom, Movie, Series, Anime)
            .Should().Be(NamingStyles.Custom);
}
