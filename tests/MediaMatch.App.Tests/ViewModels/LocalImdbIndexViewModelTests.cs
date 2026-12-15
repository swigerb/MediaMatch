using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class LocalImdbIndexViewModelTests
{
    [Fact]
    public async Task DownloadIndexAsync_TermsDeclined_DoesNotDownload()
    {
        var fixture = CreateFixture(
            new LocalImdbIndexStatus(false, 0, null, 0, false, false));
        fixture.ViewModel.ConfirmTermsAsync = () => Task.FromResult(false);

        await fixture.ViewModel.DownloadIndexAsync();

        fixture.Index.Verify(
            service => service.UpdateAsync(
                It.IsAny<LocalImdbIndexOptions>(),
                It.IsAny<bool>(),
                It.IsAny<IProgress<LocalImdbIndexProgress>?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        fixture.ViewModel.IsBusy.Should().BeFalse();
    }

    [Fact]
    public async Task DownloadIndexAsync_TermsAccepted_RefreshesInstalledStatusAndSettings()
    {
        var fixture = CreateFixture(
            new LocalImdbIndexStatus(false, 0, null, 0, false, false),
            new LocalImdbIndexStatus(
                true,
                25,
                DateTimeOffset.UtcNow,
                4096,
                true,
                false,
                1));
        fixture.ViewModel.ConfirmTermsAsync = () => Task.FromResult(true);
        await fixture.ViewModel.LoadAsync();
        fixture.ViewModel.IncludeTv = true;

        await fixture.ViewModel.DownloadIndexAsync();

        fixture.Index.Verify(
            service => service.UpdateAsync(
                new LocalImdbIndexOptions(true, false),
                true,
                It.IsAny<IProgress<LocalImdbIndexProgress>?>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
        fixture.Settings.Metadata.LocalImdbIndex.Enabled.Should().BeTrue();
        fixture.Settings.Metadata.LocalImdbIndex.IncludeTv.Should().BeTrue();
        fixture.Live.Verify(
            service => service.ApplySavedAsync(It.IsAny<CancellationToken>()),
            Times.Once);
        fixture.ViewModel.IsInstalled.Should().BeTrue();
        fixture.ViewModel.StatusText.Should().Contain("25 titles");
    }

    [Fact]
    public async Task RemoveIndexAsync_Confirmed_RemovesAndDisablesLocalIndex()
    {
        var fixture = CreateFixture(
            new LocalImdbIndexStatus(
                true,
                25,
                DateTimeOffset.UtcNow,
                4096,
                false,
                false,
                1),
            new LocalImdbIndexStatus(false, 0, null, 0, false, false));
        fixture.Settings.Metadata.LocalImdbIndex.Enabled = true;
        fixture.ViewModel.ConfirmRemoveAsync = () => Task.FromResult(true);
        await fixture.ViewModel.LoadAsync();

        await fixture.ViewModel.RemoveIndexAsync();

        fixture.Index.Verify(
            service => service.RemoveAsync(It.IsAny<CancellationToken>()),
            Times.Once);
        fixture.Settings.Metadata.LocalImdbIndex.Enabled.Should().BeFalse();
        fixture.ViewModel.IsInstalled.Should().BeFalse();
        fixture.ViewModel.StatusText.Should().Be("Not installed");
    }

    private static Fixture CreateFixture(params LocalImdbIndexStatus[] statuses)
    {
        var queue = new Queue<LocalImdbIndexStatus>(statuses);
        var settings = new AppSettings();
        var index = new Mock<ILocalImdbIndexService>();
        index.Setup(service => service.GetStatusAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => queue.Count > 1 ? queue.Dequeue() : queue.Peek());
        index.Setup(service => service.UpdateAsync(
                It.IsAny<LocalImdbIndexOptions>(),
                true,
                It.IsAny<IProgress<LocalImdbIndexProgress>?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => statuses.Last());
        index.Setup(service => service.RemoveAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(service => service.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        repository.Setup(service => service.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>((update, _) => update(settings))
            .Returns(Task.CompletedTask);
        var live = new Mock<ILiveSettingsService>();
        var commands = new LocalImdbIndexCommandService(
            index.Object,
            repository.Object,
            live.Object);
        var viewModel = new LocalImdbIndexViewModel(
            index.Object,
            commands,
            repository.Object);
        return new(viewModel, index, repository, live, settings);
    }

    private sealed record Fixture(
        LocalImdbIndexViewModel ViewModel,
        Mock<ILocalImdbIndexService> Index,
        Mock<ISettingsRepository> Repository,
        Mock<ILiveSettingsService> Live,
        AppSettings Settings);
}
