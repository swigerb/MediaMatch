using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class MediaServerConnectionViewModelTests
{
    private readonly AppSettings _settings = new();
    private readonly Mock<ISettingsRepository> _repository = new();
    private readonly Mock<IMediaServerConnectionTester> _tester = new();
    private readonly List<(string Message, SettingsStatusSeverity Severity)> _reports = [];

    public MediaServerConnectionViewModelTests()
    {
        _repository.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_settings);
        _repository.Setup(repo => repo.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>((update, _) => update(_settings))
            .Returns(Task.CompletedTask);
    }

    [Theory]
    [InlineData(null, "Connected", ProviderStatusTone.Success)]
    [InlineData(MediaServerProblem.SignInRefused, "Plex refused the sign-in.*", ProviderStatusTone.Critical)]
    [InlineData(MediaServerProblem.Unreachable, "Plex couldn't be reached.*", ProviderStatusTone.Caution)]
    [InlineData(MediaServerProblem.Redirected, "Plex redirects to https://nas.test.*", ProviderStatusTone.Caution)]
    [InlineData(MediaServerProblem.UnexpectedAnswer, "The server at this address isn't Plex.*", ProviderStatusTone.Caution)]
    public async Task Test_EachResult_ShowsItsOwnMessage(
        MediaServerProblem? problem, string message, ProviderStatusTone tone)
    {
        _tester.Setup(tester => tester.TestAsync(
                MediaServerKind.Plex, "http://nas:32400", "token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(problem is { } value ? new MediaServerFailure(value, Address: "https://nas.test") : null);
        var plex = Create(MediaServerKind.Plex);
        plex.Address = " nas:32400/web/index.html#!/home ";
        plex.Credential = " token ";

        await plex.TestCommand.ExecuteAsync(null);

        plex.TestStatus.Should().Match(message);
        plex.TestTone.Should().Be(tone);
        plex.StatusTone.Should().Be(ProviderStatusTone.Attention, "a test doesn't save");
    }

    [Fact]
    public async Task Test_ValuesEditedWhileWaiting_IgnoresTheOldAnswer()
    {
        var answer = new TaskCompletionSource<MediaServerFailure?>();
        _tester.Setup(tester => tester.TestAsync(It.IsAny<MediaServerKind>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(answer.Task);
        var plex = Create(MediaServerKind.Plex);
        plex.Address = "http://nas:32400";
        plex.Credential = "token";
        var test = plex.TestCommand.ExecuteAsync(null);
        plex.TestTone.Should().Be(ProviderStatusTone.Busy);

        plex.Credential = "other";
        answer.SetResult(null);
        await test;

        plex.TestStatus.Should().BeEmpty();
    }

    [Fact]
    public async Task Save_TypedAddress_StoresTheNormalizedConnectionAndKeepsTheTestResult()
    {
        var jellyfin = Create(MediaServerKind.Jellyfin);
        jellyfin.SaveCommand.CanExecute(null).Should().BeFalse();
        jellyfin.Address = "nas:8096/jellyfin/web/#/home";
        jellyfin.SaveCommand.CanExecute(null).Should().BeFalse("the API key is missing");
        jellyfin.Credential = " key ";
        await jellyfin.TestCommand.ExecuteAsync(null);

        await jellyfin.SaveCommand.ExecuteAsync(null);

        _settings.Jellyfin.Url.Should().Be("http://nas:8096/jellyfin");
        _settings.Jellyfin.ApiKey.Should().Be("key");
        _settings.Plex.Url.Should().BeEmpty();
        jellyfin.Address.Should().Be("http://nas:8096/jellyfin");
        jellyfin.StatusTone.Should().Be(ProviderStatusTone.Success);
        jellyfin.TestTone.Should().Be(ProviderStatusTone.Success);
        jellyfin.SaveCommand.CanExecute(null).Should().BeFalse();
        _reports.Should().ContainSingle().Which.Severity.Should().Be(SettingsStatusSeverity.Success);
    }

    [Theory]
    [InlineData("http://nas:32400/", true)]
    [InlineData("http://other:32400", false)]
    public async Task Save_Plex_KeepsLibraryNumbersOnlyForTheSameServer(string address, bool kept)
    {
        _settings.Plex = new() { Url = "http://nas:32400", Token = "old", LibrarySectionIds = ["2"] };
        var plex = Create(MediaServerKind.Plex);
        plex.Load(_settings.Plex.Url, _settings.Plex.Token);
        plex.Address = address;
        plex.Credential = "new";

        await plex.SaveCommand.ExecuteAsync(null);

        _settings.Plex.Token.Should().Be("new");
        _settings.Plex.LibrarySectionIds.Should().HaveCount(kept ? 1 : 0);
    }

    [Fact]
    public async Task Save_StorageFails_KeepsTheTypedValuesUnsaved()
    {
        _repository.Setup(repo => repo.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SettingsPersistenceException("disk"));
        var plex = Create(MediaServerKind.Plex);
        plex.Address = "http://nas:32400";
        plex.Credential = "token";

        await plex.SaveCommand.ExecuteAsync(null);

        plex.StatusTone.Should().Be(ProviderStatusTone.Attention);
        plex.SaveCommand.CanExecute(null).Should().BeTrue();
        _reports.Should().ContainSingle().Which.Severity.Should().Be(SettingsStatusSeverity.Error);
    }

    [Fact]
    public async Task Clear_SavedConnection_RemovesTheAddressAndToken()
    {
        _settings.Plex = new() { Url = "http://nas:32400", Token = "token", LibrarySectionIds = ["2"] };
        var plex = Create(MediaServerKind.Plex);
        plex.Load(_settings.Plex.Url, _settings.Plex.Token);

        await plex.ClearCommand.ExecuteAsync(null);

        _settings.Plex.Url.Should().BeEmpty();
        _settings.Plex.Token.Should().BeEmpty();
        _settings.Plex.LibrarySectionIds.Should().BeEmpty();
        plex.StatusTone.Should().Be(ProviderStatusTone.Neutral);
        plex.ClearCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public void InvalidAddress_IsShownAndCannotBeSaved()
    {
        var plex = Create(MediaServerKind.Plex);
        plex.Address = "ftp://nas";
        plex.Credential = "token";

        plex.StatusTone.Should().Be(ProviderStatusTone.Critical);
        plex.SaveCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task SettingsPage_LoadsConnectionsAndSavesTheRefreshChoice()
    {
        _settings.Jellyfin = new() { Url = "http://nas:8096", ApiKey = "key" };
        var page = new SettingsViewModel(_repository.Object, mediaServerTester: _tester.Object);
        await page.LoadSettingsCommand.ExecuteAsync(null);

        page.Jellyfin.Credential.Should().Be("key");
        page.Jellyfin.StatusTone.Should().Be(ProviderStatusTone.Success);
        page.RefreshMediaServersAfterRename.Should().BeFalse("the refresh is off by default");

        page.RefreshMediaServersAfterRename = true;
        await page.WaitForPendingSettingsSavesAsync();

        _settings.RefreshMediaServersAfterRename.Should().BeTrue();
    }

    private MediaServerConnectionViewModel Create(MediaServerKind server)
    {
        var connection = new MediaServerConnectionViewModel(
            server, _repository.Object, _tester.Object,
            (message, severity) => _reports.Add((message, severity)));
        connection.Load(string.Empty, string.Empty);
        return connection;
    }
}
