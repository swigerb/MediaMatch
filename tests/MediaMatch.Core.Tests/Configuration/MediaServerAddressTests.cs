using FluentAssertions;
using MediaMatch.Core.Configuration;

namespace MediaMatch.Core.Tests.Configuration;

public sealed class MediaServerAddressTests
{
    [Theory]
    [InlineData("http://192.168.1.20:32400", "http://192.168.1.20:32400")]
    [InlineData(" 192.168.1.20:32400/ ", "http://192.168.1.20:32400")]
    [InlineData("nas:8096", "http://nas:8096")]
    [InlineData("https://media.example.com/jellyfin/", "https://media.example.com/jellyfin")]
    [InlineData("https://media.example.com/jellyfin/web/#/home", "https://media.example.com/jellyfin")]
    [InlineData("http://nas:32400/web/index.html#!/settings", "http://nas:32400")]
    [InlineData("http://nas:32400/web", "http://nas:32400")]
    [InlineData("http://nas:8096/?a=b", "http://nas:8096")]
    [InlineData("http://nas/website", "http://nas/website")]
    [InlineData("http://[fe80::1]:8096", "http://[fe80::1]:8096")]
    public void TryNormalize_ServerAddress_KeepsOnlyTheBase(string typed, string expected)
    {
        MediaServerAddress.TryNormalize(typed, out var address).Should().BeTrue();
        address.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("ftp://nas")]
    [InlineData("http://")]
    [InlineData("my server")]
    [InlineData("http://user:secret@nas:8096")]
    public void TryNormalize_NotAServerAddress_ReturnsFalse(string? typed) =>
        MediaServerAddress.TryNormalize(typed, out _).Should().BeFalse();
}
