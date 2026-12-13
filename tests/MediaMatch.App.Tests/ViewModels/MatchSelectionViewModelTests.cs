using FluentAssertions;
using MediaMatch.App.Dialogs;
using MediaMatch.Core.Enums;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class MatchSelectionViewModelTests
{
    [Theory]
    [InlineData("")]
    [InlineData("not-an-id")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    public void TryCreateSelection_InvalidProviderId_ReturnsAccessibleValidation(
        string providerId)
    {
        var sut = CreateProviderIdViewModel(MediaType.Movie);
        sut.ProviderId = providerId;

        var valid = sut.TryCreateSelection(out var selection);

        valid.Should().BeFalse();
        selection.Should().BeNull();
        sut.ValidationMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryCreateSelection_UnknownMediaType_RequiresExplicitTypeAndDatasource()
    {
        var sut = CreateProviderIdViewModel(MediaType.Unknown);
        sut.ProviderId = "42";

        sut.TryCreateSelection(out _).Should().BeFalse();
        sut.ValidationMessage.Should().Contain("Movie or TV");

        sut.SelectedMediaTypeName = "TV";
        sut.SelectedProviderName = "TVDb";
        sut.TryCreateSelection(out var selection).Should().BeTrue();

        selection.Should().NotBeNull();
        selection!.ProviderName.Should().Be("TVDb");
        selection.ProviderId.Should().Be("42");
        selection.MediaType.Should().Be(MediaType.TvSeries);
    }

    [Fact]
    public void TryCreateSelection_ProviderOutsideMediaType_IsRejected()
    {
        var sut = CreateProviderIdViewModel(MediaType.Movie);
        sut.ProviderId = "42";
        sut.SelectedProviderName = "TVDb";

        sut.TryCreateSelection(out var selection).Should().BeFalse();

        selection.Should().BeNull();
        sut.ValidationMessage.Should().Contain("datasource");
    }

    private static MatchSelectionViewModel CreateProviderIdViewModel(
        MediaType mediaType)
    {
        var sut = new MatchSelectionViewModel();
        sut.LoadSuggestions(
            "source.mkv",
            [],
            mediaType,
            new Dictionary<MediaType, IReadOnlyList<string>>
            {
                [MediaType.Movie] = ["TMDb"],
                [MediaType.TvSeries] = ["TMDb", "TVDb"]
            },
            providerIdOnly: true);
        return sut;
    }
}
