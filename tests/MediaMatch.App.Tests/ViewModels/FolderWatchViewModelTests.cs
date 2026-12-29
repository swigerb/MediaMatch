using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class FolderWatchViewModelTests
{
    private readonly Mock<ISettingsRepository> _repository = new();
    private readonly Mock<IFolderPickerService> _picker = new();
    private readonly Mock<IStartupRegistration> _startup = new();
    private readonly List<string> _problems = [];
    private readonly AppSettings _settings = new();
    private readonly FolderWatchViewModel _viewModel;

    public FolderWatchViewModelTests()
    {
        _repository.Setup(item => item.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_settings);
        _repository.Setup(item => item.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>((update, _) => update(_settings))
            .Returns(Task.CompletedTask);
        _viewModel = new FolderWatchViewModel(
            _repository.Object, (message, _) => _problems.Add(message), null, _picker.Object, _startup.Object);
    }

    [Fact]
    public void FreshSettings_NothingIsWatchedOrRenamed()
    {
        _settings.FolderWatch.Should().BeEquivalentTo(new
        {
            Enabled = false, Folder = "", RenameAutomatically = false, Action = RenameAction.Move
        });
    }

    [Fact]
    public async Task LoadAsync_SavedChoices_AreShownWithoutSaving()
    {
        _startup.Setup(item => item.GetAsync()).ReturnsAsync(StartupState.TurnedOffInWindows);
        await _viewModel.LoadAsync(new FolderWatchSettings
        {
            Enabled = true, Folder = "/downloads", RenameAutomatically = true, Action = RenameAction.Hardlink
        });

        _viewModel.IsEnabled.Should().BeTrue();
        _viewModel.Folder.Should().Be("/downloads");
        _viewModel.RenameAutomatically.Should().BeTrue();
        _viewModel.ActionIndex.Should().Be(2);
        _viewModel.StartsWithWindows.Should().BeFalse();
        _viewModel.StartupDescription.Should().StartWith("Turned off in Windows.");
        _repository.Verify(item => item.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task IsEnabled_NoFolderYet_AsksForOne()
    {
        await _viewModel.LoadAsync(_settings.FolderWatch);
        _viewModel.IsEnabled = true;
        await _viewModel.LastChange;
        _viewModel.IsEnabled.Should().BeFalse("no folder was chosen");
        _settings.FolderWatch.Enabled.Should().BeFalse();

        _picker.Setup(item => item.PickFolderAsync()).ReturnsAsync("/downloads");
        _viewModel.IsEnabled = true;
        await _viewModel.LastChange;

        _settings.FolderWatch.Enabled.Should().BeTrue();
        _settings.FolderWatch.Folder.Should().Be("/downloads");
        _settings.FolderWatch.RenameAutomatically.Should().BeFalse();
    }

    [Fact]
    public async Task Changes_AreSavedAtOnce()
    {
        await _viewModel.LoadAsync(new FolderWatchSettings { Enabled = true, Folder = "/downloads" });
        _viewModel.RenameAutomatically = true;
        await _viewModel.LastChange;
        _viewModel.ActionIndex = 1;
        await _viewModel.LastChange;

        _settings.FolderWatch.RenameAutomatically.Should().BeTrue();
        _settings.FolderWatch.Action.Should().Be(RenameAction.Copy);
    }

    [Fact]
    public async Task SaveFails_ShowsWhatIsStillInEffect()
    {
        _settings.FolderWatch = new FolderWatchSettings { Enabled = true, Folder = "/downloads", RenameAutomatically = true };
        await _viewModel.LoadAsync(_settings.FolderWatch);
        _repository.Setup(item => item.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException());

        _viewModel.RenameAutomatically = false;
        await _viewModel.LastChange;

        _viewModel.RenameAutomatically.Should().BeTrue("automatic renaming is still on");
        _problems.Should().ContainSingle();
    }

    [Fact]
    public async Task StartsWithWindows_ShowsWhatWindowsMadeOfIt()
    {
        await _viewModel.LoadAsync(_settings.FolderWatch);
        _startup.Setup(item => item.SetAsync(true)).ReturnsAsync(StartupState.On);
        _viewModel.StartsWithWindows = true;
        await _viewModel.LastChange;
        _viewModel.StartsWithWindows.Should().BeTrue();

        _startup.Setup(item => item.SetAsync(false)).ThrowsAsync(new UnauthorizedAccessException());
        _viewModel.StartsWithWindows = false;
        await _viewModel.LastChange;

        _viewModel.StartsWithWindows.Should().BeTrue();
        _problems.Should().ContainSingle();
    }

    [Fact]
    public async Task Browse_WholeWindowsDrive_IsRefused()
    {
        if (!OperatingSystem.IsWindows())
            return;

        await _viewModel.LoadAsync(_settings.FolderWatch);
        _picker.Setup(item => item.PickFolderAsync()).ReturnsAsync(Path.GetPathRoot(Environment.SystemDirectory));
        await _viewModel.BrowseCommand.ExecuteAsync(null);

        _viewModel.Folder.Should().BeEmpty();
        _problems.Should().ContainSingle();
    }

    [Theory]
    [InlineData(1, 0, "1 new file is ready to review.")]
    [InlineData(3, 1, "3 new files are ready to review. 1 file was renamed automatically.")]
    [InlineData(0, 2, "2 files were renamed automatically.")]
    public void Describe_CountsFiles(int waiting, int renamed, string expected) =>
        WatchedFilesViewModel.Describe(waiting, renamed).Should().Be(expected);
}
