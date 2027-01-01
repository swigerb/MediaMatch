using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HomeLiveMatchTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mediamatch_live_").FullName;
    private readonly GatedProvider _provider = new();
    private readonly HomeViewModel _home;
    private readonly string _alpha;
    private readonly string _bravo;
    private readonly string _charlie;
    private readonly string _subtitle;

    public HomeLiveMatchTests()
    {
        // Every video has its own folder, so each one is previewed as a group of its own.
        _alpha = AddFile("Alpha.2010.mkv");
        _bravo = AddFile("Bravo.2010.mkv");
        _charlie = AddFile("Charlie.2010.mkv");
        _subtitle = Path.ChangeExtension(_alpha, ".en.srt");
        File.WriteAllText(_subtitle, "subtitle");

        var settings = new Mock<ISettingsRepository>();
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppSettings());
        var pipeline = new MatchingPipeline([], [_provider]);
        _home = new HomeViewModel(
            Mock.Of<IBatchOperationService>(),
            Mock.Of<IUndoService>(),
            null,
            null,
            settings.Object,
            new RenamePreviewService(pipeline, new ScribanExpressionEngine()));
        _home.AddFiles([_alpha, _subtitle, _bravo, _charlie]);
    }

    [Fact]
    public async Task Match_FilesFinishOutOfOrder_ShowsEachRowInFileOrderAndUnlocksApplyAtTheEnd()
    {
        var match = _home.MatchCommand.ExecuteAsync(null);

        _provider.Release("Charlie");
        await WaitForRowsAsync(_charlie);
        var charlie = _home.MatchedFiles.Single();
        charlie.IsMatched.Should().BeTrue();
        _provider.Release("Alpha");
        await WaitForRowsAsync(_alpha, _charlie);

        _home.IsProcessing.Should().BeTrue();
        _home.CanApplyRenames.Should().BeFalse();
        _home.RenameCommand.CanExecute(null).Should().BeFalse();
        _home.HasSelectableReviewedFiles.Should().BeFalse();
        _home.MatchedFiles.Should().OnlyContain(row => !row.IsSelected);
        _home.PairedReviewRows.Select(row => row.HasReview).Should().Equal(true, false, false, true);

        _provider.Release("Bravo");
        await match.WaitAsync(TimeSpan.FromSeconds(60));

        _home.MatchedFiles.Select(row => row.FilePath)
            .Should().BeEquivalentTo([_alpha, _subtitle, _bravo, _charlie]);
        _home.MatchedFiles.Should().Contain(charlie).And.OnlyContain(row => row.IsMatched && row.IsSelected);
        _home.CanApplyRenames.Should().BeTrue();
    }

    [Fact]
    public async Task ClearMatches_WhileRowsArrive_LeavesNoRowsAndIgnoresLateMatches()
    {
        var match = _home.MatchCommand.ExecuteAsync(null);
        _provider.Release("Bravo");
        await WaitForRowsAsync(_bravo);

        _home.ClearMatchesCommand.Execute(null);

        _home.MatchedFiles.Should().BeEmpty();
        _home.IsProcessing.Should().BeFalse();
        _provider.Release("Alpha");
        _provider.Release("Charlie");
        await match.WaitAsync(TimeSpan.FromSeconds(60));
        _home.MatchedFiles.Should().BeEmpty();
        _home.PairedReviewRows.Should().OnlyContain(row => !row.HasReview);
        _home.CanApplyRenames.Should().BeFalse();
    }

    [Fact]
    public async Task ClearList_WhileRowsArrive_ShowsTheEmptyListAndIgnoresLateMatches()
    {
        _home.RemoveFromListPrompt = (_, _) =>
            Task.FromResult(new HomeViewModel.RemoveFromListAnswer(Remove: true, DontAskAgain: false));
        var match = _home.MatchCommand.ExecuteAsync(null);
        _provider.Release("Bravo");
        await WaitForRowsAsync(_bravo);
        _home.ClearFilesCommand.CanExecute(null).Should().BeTrue("the list can be cleared during a match");

        await _home.ClearFilesCommand.ExecuteAsync(null);

        _home.IsProcessing.Should().BeFalse();
        _home.OriginalFiles.Should().BeEmpty();
        _provider.Release("Alpha");
        _provider.Release("Charlie");
        await match.WaitAsync(TimeSpan.FromSeconds(60));
        _home.MatchedFiles.Should().BeEmpty();
        _home.PairedReviewRows.Should().BeEmpty();
        _home.ShowEmptyState.Should().BeTrue();
        _home.CanApplyRenames.Should().BeFalse();
        _home.TestPlanCommand.CanExecute(null).Should().BeFalse();
        _home.StatusMessage.Should().Be("List cleared. Nothing was deleted from disk. Add files to begin.");
        new[] { _alpha, _subtitle, _bravo, _charlie }.Should().OnlyContain(path => File.Exists(path));
    }

    [Fact]
    public async Task RemoveCheckedFiles_WhileRowsArrive_RemovesTheRowsAndStopsTheMatch()
    {
        // Only checked rows are matched, so the match previews Bravo and Charlie.
        _home.PairedReviewRows.Single(row => row.Source?.FilePath == _alpha).IsIncluded = false;
        _home.PairedReviewRows.Single(row => row.Source?.FilePath == _subtitle).IsIncluded = false;
        _home.CheckedFileCount.Should().Be(2);
        var match = _home.MatchCommand.ExecuteAsync(null);
        _provider.Release("Bravo");
        await WaitForRowsAsync(_bravo);
        _home.CheckedFileCount.Should().Be(2, "while a match runs, its results are thrown away, so rows count by their file check");
        _home.RemoveCheckedFilesLabel.Should().Be("Remove checked files (2)");
        _home.RemoveCheckedFilesCommand.CanExecute(null).Should().BeTrue();

        await _home.RemoveCheckedFilesCommand.ExecuteAsync(null);

        _home.IsProcessing.Should().BeFalse();
        _home.OriginalFiles.Select(row => row.FilePath).Should().Equal(_alpha, _subtitle);
        _provider.Release("Charlie");
        await match.WaitAsync(TimeSpan.FromSeconds(60));
        _home.MatchedFiles.Should().BeEmpty("the match for the old list is stopped, not finished");
        _home.PairedReviewRows.Should().HaveCount(2).And.OnlyContain(row => !row.HasReview);
        _home.CanApplyRenames.Should().BeFalse();
        _home.StatusMessage.Should().Be("Removed 2 files from the list. Nothing was deleted from disk.");
        new[] { _bravo, _charlie }.Should().OnlyContain(path => File.Exists(path));
    }

    [Fact]
    public async Task RemoveCheckedFiles_ResultArrivesWhileAsking_RemovesTheConfirmedRows()
    {
        var prompts = new List<int>();
        _home.RemoveFromListPrompt = async (pending, _) =>
        {
            prompts.Add(pending);
            _provider.Release("Bravo");
            await WaitForRowsAsync(_bravo);
            _home.CheckedFileCount.Should().Be(4, "a result that arrives during the question does not change the count");
            return new HomeViewModel.RemoveFromListAnswer(Remove: true, DontAskAgain: false);
        };
        _home.CheckedFileCount.Should().Be(4);
        var match = _home.MatchCommand.ExecuteAsync(null);

        await _home.RemoveCheckedFilesCommand.ExecuteAsync(null);

        prompts.Should().Equal(4);
        _home.IsProcessing.Should().BeFalse();
        _home.OriginalFiles.Should().BeEmpty();
        _home.StatusMessage.Should().Be("Removed 4 files from the list. Nothing was deleted from disk.");
        _provider.Release("Alpha");
        _provider.Release("Charlie");
        await match.WaitAsync(TimeSpan.FromSeconds(60));
        _home.MatchedFiles.Should().BeEmpty();
        _home.PairedReviewRows.Should().BeEmpty();
        _home.ShowEmptyState.Should().BeTrue();
        new[] { _alpha, _subtitle, _bravo, _charlie }.Should().OnlyContain(path => File.Exists(path));
    }

    [Fact]
    public async Task Match_TwoFilesWithOneDestination_ShowsTheConflictBeforeApply()
    {
        var duplicate = Path.Combine(Path.GetDirectoryName(_bravo)!, "Bravo.2010.1080p.mkv");
        File.WriteAllText(duplicate, "other");
        _home.AddFiles([duplicate]);
        var match = _home.MatchCommand.ExecuteAsync(null);
        _provider.Release("Bravo");
        await WaitForRowsAsync(_bravo, duplicate);
        _provider.Release("Alpha");
        _provider.Release("Charlie");
        await match.WaitAsync(TimeSpan.FromSeconds(60));

        _home.MatchedFiles.Where(row => row.FilePath == _bravo || row.FilePath == duplicate)
            .Should().OnlyContain(row => row.IsConflict && !row.IsSelected);
        _home.MatchedFiles.Single(row => row.FilePath == _charlie).IsSelected.Should().BeTrue();
    }

    private string AddFile(string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, Path.GetFileNameWithoutExtension(name)));
        var path = Path.Combine(folder.FullName, name);
        File.WriteAllText(path, name);
        return path;
    }

    private async Task WaitForRowsAsync(params string[] expected)
    {
        for (var attempt = 0; attempt < 6_000; attempt++)
        {
            try
            {
                if (_home.MatchedFiles.Select(row => row.FilePath).SequenceEqual(expected))
                    break;
            }
            catch (InvalidOperationException)
            {
                // Without a UI thread, a row can arrive during this read.
            }
            await Task.Delay(10);
        }

        _home.MatchedFiles.Select(row => row.FilePath).Should().Equal(expected);
        // The row is in the list a moment before its update ends.
        await Task.Delay(50);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class GatedProvider : IMovieProvider
    {
        private readonly Dictionary<string, TaskCompletionSource> _gates =
            new[] { "Alpha", "Bravo", "Charlie" }.ToDictionary(
                name => name,
                _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        public string Name => "Fixture";

        public void Release(string title) => _gates[title].TrySetResult();

        // Finishes even after a cancellation, like a provider that does not cooperate.
        public async Task<IReadOnlyList<Movie>> SearchAsync(
            string query, int? year = null, CancellationToken ct = default)
        {
            if (!_gates.TryGetValue(query, out var gate))
                return [];
            await gate.Task;
            return [new Movie(query, 2010, TmdbId: query.Length)];
        }

        public Task<MovieInfo> GetMovieInfoAsync(Movie movie, CancellationToken ct = default) =>
            Task.FromResult(new MovieInfo(
                movie.Name, movie.Year, movie.TmdbId, null, null, null, null, null, null, null, [], [], []));
    }
}
