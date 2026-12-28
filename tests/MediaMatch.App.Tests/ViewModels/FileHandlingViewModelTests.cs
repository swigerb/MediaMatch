using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class FileHandlingViewModelTests
{
    [Fact]
    public async Task FileHandlingToggles_Change_SaveImmediately()
    {
        var settings = new AppSettings();
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(settings);
        repository.Setup(repo => repo.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>((update, _) => update(settings))
            .Returns(Task.CompletedTask);
        var viewModel = new SettingsViewModel(repository.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        viewModel.RenameCompanionFiles.Should().BeTrue();
        viewModel.RemoveEmptySourceFolders.Should().BeFalse();
        settings.SavedFiles.GetActionNames().Should().BeEmpty();

        viewModel.RenameCompanionFiles = false;
        viewModel.RemoveEmptySourceFolders = true;
        viewModel.SaveNfoFiles = true;
        viewModel.SaveBackgrounds = true;
        await viewModel.WaitForPendingSettingsSavesAsync();

        settings.RenameCompanionFiles.Should().BeFalse();
        settings.RemoveEmptySourceFolders.Should().BeTrue();
        settings.SavedFiles.GetActionNames().Should().BeEquivalentTo("nfo", "background");
    }

    [Fact]
    public void HistorySession_CheckingOneUnitMember_ChecksTheWholeUnitOnly()
    {
        var unit = Guid.NewGuid();
        var session = new HistorySessionViewModel(
            [Entry("a.mkv", unit), Entry("a.en.srt", unit), Entry("b.mkv", Guid.NewGuid())]);

        session.DisplayEntries.Single(entry => entry.NewFileName == "a.en.srt").IsChecked = true;
        session.CheckedEntries.Select(entry => entry.NewFileName).Should().BeEquivalentTo("a.mkv", "a.en.srt");

        session.DisplayEntries.Single(entry => entry.NewFileName == "a.mkv").IsChecked = false;
        session.CheckedEntries.Should().BeEmpty();
    }

    [Fact]
    public void HistorySession_AddedFile_FollowsItsVideoButCanBeCheckedAlone()
    {
        var added = new UndoEntry("/library/a.mkv", "/library/a.jpg", DateTimeOffset.UtcNow, MediaType.Movie,
            EntryId: Guid.NewGuid(), SessionId: _session, Action: RenameAction.Copy, IsAddedFile: true);
        var session = new HistorySessionViewModel(
            [Entry("a.mkv", Guid.Empty), added, Entry("b.mkv", Guid.Empty)]);
        var picture = session.DisplayEntries.Single(entry => entry.NewFileName == "a.jpg");
        var video = session.DisplayEntries.Single(entry => entry.NewFileName == "a.mkv");

        picture.IsChecked = true;
        session.CheckedEntries.Should().Equal(picture);

        picture.IsChecked = false;
        video.IsChecked = true;
        session.CheckedEntries.Select(entry => entry.NewFileName).Should().BeEquivalentTo("a.mkv", "a.jpg");
    }

    [Fact]
    public void HistoryEntry_RemovedFolders_AreShownUntilReverted()
    {
        var entry = Entry("a.mkv", Guid.Empty) with { RemovedDirectories = ["/incoming/Show"] };

        new HistoryEntryViewModel(entry).HasRemovedFolders.Should().BeTrue();
        new HistoryEntryViewModel(entry with { State = UndoEntryState.Undone }).HasRemovedFolders.Should().BeFalse();
    }

    private static readonly Guid _session = Guid.NewGuid();

    private static UndoEntry Entry(string name, Guid unit) =>
        new($"/incoming/{name}", $"/library/{name}", DateTimeOffset.UtcNow, MediaType.Movie,
            EntryId: Guid.NewGuid(), SessionId: _session, UnitId: unit);
}
