using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Platform;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class HelperToolSettingsTests
{
    // Any real program on this computer; the check itself is mocked.
    private static readonly string Program = Environment.ProcessPath!;

    private readonly AppSettings _settings = new();
    private readonly HelperToolLocator _tools = new(searchPath: () => null, installFolders: []);
    private readonly Mock<IHelperToolRunner> _runner = new();
    private readonly Mock<ISettingsRepository> _repository = new();

    public HelperToolSettingsTests()
    {
        _repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_settings);
        _repository
            .Setup(repo => repo.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>((update, _) => update(_settings))
            .Returns(Task.CompletedTask);
    }

    [Fact]
    public async Task ChosenTool_IsCheckedSavedAndUsedAtOnce_AndCanBeCleared()
    {
        var viewModel = await LoadAsync("ffprobe version 8.0");
        viewModel.FfprobeStatus.Should().StartWith("Not found.");
        viewModel.HasFfprobePath.Should().BeFalse();

        await viewModel.SaveHelperToolAsync(HelperTool.Ffprobe, Program);

        _settings.HelperTools.FfprobePath.Should().Be(Program);
        _settings.HelperTools.FfmpegPath.Should().BeEmpty();
        _tools.Find(HelperTool.Ffprobe).Should().Be(Program);
        viewModel.HasFfprobePath.Should().BeTrue();
        viewModel.FfprobeStatus.Should().Contain(Program);
        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Success);

        await viewModel.ClearFfprobeCommand.ExecuteAsync(null);

        _settings.HelperTools.FfprobePath.Should().BeEmpty();
        _tools.Find(HelperTool.Ffprobe).Should().BeNull();
    }

    [Fact]
    public async Task ChosenFileThatIsNotTheTool_IsNotSaved()
    {
        var viewModel = await LoadAsync("something else");

        await viewModel.SaveHelperToolAsync(HelperTool.Ffmpeg, Program);

        _settings.HelperTools.FfmpegPath.Should().BeEmpty();
        viewModel.FfmpegPath.Should().BeEmpty();
        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
    }

    [Fact]
    public async Task ChosenToolThatWasRemoved_IsShownAsUnusable()
    {
        _settings.HelperTools.FfmpegPath = Path.Combine(Path.GetTempPath(), "removed", "ffmpeg.exe");

        var viewModel = await LoadAsync("");

        viewModel.FfmpegPath.Should().Be(_settings.HelperTools.FfmpegPath);
        viewModel.FfmpegStatus.Should().StartWith("The chosen file can't be used.");
    }

    [Fact]
    public async Task MusicSettings_FpcalcKeyAndFolder_AreSavedAndCleared()
    {
        var viewModel = await LoadAsync("fpcalc version 1.6.2");
        viewModel.FpcalcStatus.Should().Contain("Chromaprint");
        viewModel.SaveAcoustIdUserKeyCommand.CanExecute(null).Should().BeFalse();

        await viewModel.SaveHelperToolAsync(HelperTool.Fpcalc, Program);
        viewModel.AcoustIdUserKey = " my-key ";
        await viewModel.SaveAcoustIdUserKeyCommand.ExecuteAsync(null);
        await viewModel.SaveMusicOutputFolderAsync("/music");

        _settings.HelperTools.FpcalcPath.Should().Be(Program);
        _settings.ApiKeys.AcoustIdUserKey.Should().Be("my-key");
        _settings.OutputFolders.MusicRoot.Should().Be("/music");
        viewModel.HasMusicOutputFolder.Should().BeTrue();
        viewModel.SaveAcoustIdUserKeyCommand.CanExecute(null).Should().BeFalse();

        await viewModel.ClearFpcalcCommand.ExecuteAsync(null);
        await viewModel.ClearAcoustIdUserKeyCommand.ExecuteAsync(null);
        await viewModel.ClearMusicOutputFolderCommand.ExecuteAsync(null);

        _settings.HelperTools.FpcalcPath.Should().BeEmpty();
        _settings.ApiKeys.AcoustIdUserKey.Should().BeEmpty();
        _settings.OutputFolders.MusicRoot.Should().BeEmpty();
    }

    private async Task<SettingsViewModel> LoadAsync(string output)
    {
        _runner
            .Setup(runner => runner.RunAsync(It.IsAny<HelperToolRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HelperToolResult(HelperToolOutcome.Exited, 0, output));
        var viewModel = new SettingsViewModel(
            _repository.Object, helperTools: _tools, helperToolRunner: _runner.Object);
        await viewModel.LoadSettingsCommand.ExecuteAsync(null);
        return viewModel;
    }
}
