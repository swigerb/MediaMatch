using FluentAssertions;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.EndToEnd.Tests.Fixtures;

namespace MediaMatch.EndToEnd.Tests.Pipeline;

/// <summary>
/// E2E: an episode range keeps its numbers and every title from the filename to the new name.
/// </summary>
public sealed class MultiEpisodeRenameE2ETests : IDisposable
{
    private const string Pattern = "{n} - {s00e00} - {t}";
    private readonly MediaMatchFixture _fixture = new();
    private readonly string _root =
        Directory.CreateTempSubdirectory("mediamatch_multi_episode_").FullName;

    [Theory]
    [InlineData("Breaking.Bad.S01E01-E02.mkv", "Breaking Bad - S01E01-E02 - Pilot & Cat's in the Bag.mkv")]
    [InlineData("Breaking.Bad.S01E01E02.mkv", "Breaking Bad - S01E01-E02 - Pilot & Cat's in the Bag.mkv")]
    [InlineData("Breaking.Bad.S01E01E02E03.mkv", "Breaking Bad - S01E01-E03 - Pilot & Cat's in the Bag & And the Bag's in the River.mkv")]
    [InlineData("Breaking.Bad.S01E03E04.mkv", "Breaking Bad - S01E03-E04 - And the Bag's in the River.mkv")]
    [InlineData("Breaking.Bad.S01E02.mkv", "Breaking Bad - S01E02 - Cat's in the Bag.mkv")]
    public async Task PreviewPlan_EpisodeRange_KeepsNumbersAndTitlesInOrder(
        string fileName,
        string expectedName)
    {
        SetupEpisodes();
        var source = await CreateFileAsync(fileName);

        var plan = await _fixture.CreatePreviewService().PreviewPlanAsync(
            [source], Pattern, _root, RenameAction.Move);

        var item = plan.Items.Should().ContainSingle().Subject;
        item.Success.Should().BeTrue(string.Join("; ", item.Warnings));
        Path.GetFileName(item.NewPath).Should().Be(expectedName);
    }

    [Theory]
    [InlineData("Breaking.Bad.S01E04-E05.mkv")]
    [InlineData("Breaking.Bad.S01E03-E01.mkv")]
    [InlineData("Breaking.Bad.S01E01E03.mkv")]
    [InlineData("Breaking.Bad.S01E04-S02E01.mkv")]
    public async Task PreviewPlan_RangeThatCannotBeLookedUp_IsNotRenamedAsOneEpisode(string fileName)
    {
        SetupEpisodes();
        var source = await CreateFileAsync(fileName);

        var plan = await _fixture.CreatePreviewService().PreviewPlanAsync(
            [source], Pattern, _root, RenameAction.Move);

        var item = plan.Items.Should().ContainSingle().Subject;
        item.Success.Should().BeFalse();
        item.NewPath.Should().BeNull();
    }

    public void Dispose()
    {
        _fixture.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    // The provider returns the episodes out of order, and episode 4 has no title.
    private void SetupEpisodes() =>
        _fixture.SetupEpisodeProvider(
            "Breaking Bad",
            1,
            [
                new Episode("Breaking Bad", 1, 3, "And the Bag's in the River"),
                new Episode("Breaking Bad", 1, 2, "Cat's in the Bag"),
                new Episode("Breaking Bad", 1, 4, string.Empty),
                new Episode("Breaking Bad", 1, 1, "Pilot"),
                new Episode("Breaking Bad", 2, 1, "Seven Thirty-Seven")
            ]);

    private async Task<string> CreateFileAsync(string fileName)
    {
        var path = Path.Combine(_root, fileName);
        await File.WriteAllTextAsync(path, "fixture");
        return path;
    }
}
