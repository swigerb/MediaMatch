using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;
using Moq;
using System.Collections.Concurrent;
using System.Globalization;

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
    public async Task ConfirmationDialogs_KeepTheirCommandEnabledAndOpenOnlyOnce()
    {
        var fixture = CreateFixture(
            new LocalImdbIndexStatus(true, 25, DateTimeOffset.UtcNow, 4096, false, false, 1));
        await fixture.ViewModel.LoadAsync();
        var terms = new TaskCompletionSource<bool>();
        var remove = new TaskCompletionSource<bool>();
        var dialogs = 0;
        fixture.ViewModel.ConfirmTermsAsync = () => { dialogs++; return terms.Task; };
        fixture.ViewModel.ConfirmRemoveAsync = () => { dialogs++; return remove.Task; };

        // Native validation: a dialog closing over a disabled button sent focus to the title-bar Back button.
        var download = fixture.ViewModel.DownloadIndexCommand.ExecuteAsync(null);
        fixture.ViewModel.DownloadIndexCommand.CanExecute(null).Should().BeTrue();
        var repeatedDownload = fixture.ViewModel.DownloadIndexCommand.ExecuteAsync(null);
        var removeDuringTerms = fixture.ViewModel.RemoveIndexCommand.ExecuteAsync(null);
        dialogs.Should().Be(1);
        terms.SetResult(false);
        await Task.WhenAll(download, repeatedDownload, removeDuringTerms);

        var removal = fixture.ViewModel.RemoveIndexCommand.ExecuteAsync(null);
        fixture.ViewModel.RemoveIndexCommand.CanExecute(null).Should().BeTrue();
        var downloadDuringRemove = fixture.ViewModel.DownloadIndexCommand.ExecuteAsync(null);
        dialogs.Should().Be(2);
        remove.SetResult(false);
        await Task.WhenAll(removal, downloadDuringRemove);

        fixture.ViewModel.IsBusy.Should().BeFalse();
        fixture.Index.Verify(
            service => service.RemoveAsync(It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task LoadAsync_CorruptIndex_OffersSafeRepairAndRemoval()
    {
        var settings = new AppSettings();
        var index = new Mock<ILocalImdbIndexService>();
        index.SetupGet(service => service.IsInstalled).Returns(true);
        index.Setup(service => service.GetStatusAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidDataException(
                @"SQLite Error 26 at C:\private\profile\imdb.db"));
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(service => service.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        var live = new Mock<ILiveSettingsService>();
        var commands = new LocalImdbIndexCommandService(
            index.Object,
            repository.Object,
            live.Object);
        var viewModel = new LocalImdbIndexViewModel(
            index.Object,
            commands,
            repository.Object);

        await viewModel.LoadAsync();

        viewModel.HasError.Should().BeTrue();
        viewModel.NeedsRepair.Should().BeTrue();
        viewModel.IsInstalled.Should().BeTrue();
        viewModel.CanRemove.Should().BeTrue();
        viewModel.DownloadActionText.Should().Be("Repair / Re-download");
        viewModel.ErrorText.Should()
            .Contain("damaged")
            .And.NotContain("SQLite")
            .And.NotContain(".db")
            .And.NotContain(@"C:\");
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

    [Fact]
    public void DownloadIndexAsync_ProgressReportsNumericPercentUnderGermanCulture()
    {
        var fixture = CreateFixture(
            new LocalImdbIndexStatus(false, 0, null, 0, false, false),
            new LocalImdbIndexStatus(true, 25, DateTimeOffset.UtcNow, 4096, true, false, 1));
        fixture.ViewModel.ConfirmTermsAsync = () => Task.FromResult(true);
        fixture.Index.Setup(service => service.UpdateAsync(
                It.IsAny<LocalImdbIndexOptions>(),
                true,
                It.IsAny<IProgress<LocalImdbIndexProgress>?>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (
                LocalImdbIndexOptions _,
                bool _,
                IProgress<LocalImdbIndexProgress>? progress,
                CancellationToken _) =>
            {
                progress?.Report(new(
                    "Downloading",
                    1_000_000_000,
                    10_000_000_000,
                    "Downloading... 1.000,0 / 10.000,0 MB"));
                await Task.Yield();
                return new LocalImdbIndexStatus(
                    true,
                    25,
                    DateTimeOffset.UtcNow,
                    4096,
                    true,
                    false,
                    1);
            });
        var percentages = new List<double?>();
        fixture.ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName ==
                nameof(LocalImdbIndexViewModel.DownloadPercent))
            {
                percentages.Add(fixture.ViewModel.DownloadPercent);
            }
        };
        var previousCulture = CultureInfo.CurrentCulture;
        var context = new PumpingSynchronizationContext();
        try
        {
            CultureInfo.CurrentCulture =
                CultureInfo.GetCultureInfo("de-DE");

            context.Run(fixture.ViewModel.DownloadIndexAsync);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }

        percentages.Should().Contain(10);
        fixture.ViewModel.DownloadPercent.Should().BeNull();
        fixture.ViewModel.DownloadBarValue.Should().Be(0);
    }

    [Fact]
    public void DownloadIndexAsync_InterleavedStream_KeepsDownloadAndIndexBarsSeparate()
    {
        var fixture = CreateFixture(
            new LocalImdbIndexStatus(false, 0, null, 0, false, false),
            new LocalImdbIndexStatus(true, 3, DateTimeOffset.UtcNow, 4096, false, false, 1));
        fixture.ViewModel.ConfirmTermsAsync = () => Task.FromResult(true);
        var snapshots = new List<(double? Download, bool DownloadBusy, string Stage, bool IndexBusy)>();
        fixture.Index.Setup(service => service.UpdateAsync(
                It.IsAny<LocalImdbIndexOptions>(),
                true,
                It.IsAny<IProgress<LocalImdbIndexProgress>?>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (
                LocalImdbIndexOptions _,
                bool _,
                IProgress<LocalImdbIndexProgress>? progress,
                CancellationToken _) =>
            {
                var updates = new LocalImdbIndexProgress[]
                {
                    new("Downloading", 0, null, "Downloading IMDb title dataset..."),
                    new("Downloading", 100, 1_000, "Downloading..."),
                    new("Indexing", 0, null, "Indexing titles..."),
                    new("Downloading", 500, 1_000, "Downloading..."),
                    new("Indexing", 50_000, null, "Indexing 50,000 titles..."),
                    new("Downloading", 1_000, 1_000, "Downloading..."),
                    new("Indexing", 100_000, null, "Indexing 100,000 titles..."),
                    new("Finalizing", 3, 3, "Rebuilding search index...")
                };
                foreach (var update in updates)
                {
                    progress?.Report(update);
                    await Task.Yield();
                    snapshots.Add((
                        fixture.ViewModel.DownloadPercent,
                        fixture.ViewModel.IsDownloadIndeterminate,
                        fixture.ViewModel.IndexStage,
                        fixture.ViewModel.IsIndexIndeterminate));
                }
                return new LocalImdbIndexStatus(true, 3, DateTimeOffset.UtcNow, 4096, false, false, 1);
            });

        new PumpingSynchronizationContext().Run(fixture.ViewModel.DownloadIndexAsync);

        snapshots.Should().Equal(
            (0d, false, "Waiting", false),
            (10d, false, "Waiting", false),
            (10d, false, "Indexing", true),
            (50d, false, "Indexing", true),
            (50d, false, "Indexing", true),
            (100d, false, "Indexing", true),
            (100d, false, "Indexing", true),
            (100d, false, "Rebuilding", true));
        snapshots.Should().OnlyContain(
            snapshot => !snapshot.DownloadBusy,
            "a sized download never flips to an indeterminate bar while indexing runs");
        fixture.ViewModel.IsBusy.Should().BeFalse();
        fixture.ViewModel.DownloadText.Should().BeEmpty();
        fixture.ViewModel.IndexText.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CancelDownload_EitherPhase_AsksFirstAndDescribesTheInstalledIndex(bool installed, bool indexing)
    {
        var status = installed
            ? new LocalImdbIndexStatus(true, 25, DateTimeOffset.UtcNow, 4096, false, false, 1)
            : new LocalImdbIndexStatus(false, 0, null, 0, false, false);
        var fixture = CreateFixture(status);
        var viewModel = fixture.ViewModel;
        viewModel.ConfirmTermsAsync = () => Task.FromResult(true);
        var phases = new List<string>();
        fixture.Index.Setup(service => service.UpdateAsync(
                It.IsAny<LocalImdbIndexOptions>(),
                true,
                It.IsAny<IProgress<LocalImdbIndexProgress>?>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (
                LocalImdbIndexOptions _,
                bool _,
                IProgress<LocalImdbIndexProgress>? progress,
                CancellationToken ct) =>
            {
                progress!.Report(new("Downloading", 500, 1_000, "Downloading..."));
                await Task.Yield();
                phases.Add(viewModel.CardStatusText);
                if (indexing)
                {
                    progress.Report(new("Downloading", 1_000, 1_000, "Downloading..."));
                    await Task.Yield();
                    phases.Add(viewModel.CardStatusText);
                }

                viewModel.CancelDownload();
                viewModel.IsConfirmingCancel.Should().BeTrue();
                ct.IsCancellationRequested.Should().BeFalse("asking must not stop the update");
                viewModel.CancelPromptText.Should().Contain(installed ? "already installed stays" : "No index is installed");
                viewModel.KeepDownloading();
                viewModel.IsConfirmingCancel.Should().BeFalse();
                viewModel.ConfirmCancel();
                ct.IsCancellationRequested.Should().BeFalse("only an open question can be confirmed");

                viewModel.CancelDownload();
                viewModel.ConfirmCancel();
                phases.Add(viewModel.CardStatusText);
                ct.ThrowIfCancellationRequested();
                return status;
            });

        var context = new PumpingSynchronizationContext();
        context.Run(viewModel.LoadAsync);
        context.Run(viewModel.DownloadIndexAsync);

        phases.Should().Equal(indexing
            ? ["Downloading…", "Indexing…", "Cancelling…"]
            : ["Downloading…", "Cancelling…"]);
        viewModel.CardStatusText.Should().StartWith("Cancelled. ")
            .And.Contain(installed ? "Installed: 25 titles" : "No index is installed.");
        viewModel.IsInstalled.Should().Be(installed);
        viewModel.HasError.Should().BeFalse();
        viewModel.IsBusy.Should().BeFalse();
        viewModel.IsConfirmingCancel.Should().BeFalse();
        fixture.Repository.Verify(
            service => service.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData(true, "The previous index was preserved.")]
    [InlineData(false, "No index is installed.")]
    public async Task DownloadIndexAsync_FailsThenRetrySucceeds_ReplacesTheErrorWithTheInstalledCount(
        bool installed,
        string expected)
    {
        var before = installed
            ? new LocalImdbIndexStatus(true, 25, DateTimeOffset.UtcNow, 4096, false, false, 1)
            : new LocalImdbIndexStatus(false, 0, null, 0, false, false);
        var after = new LocalImdbIndexStatus(true, 30, DateTimeOffset.UtcNow, 4096, false, false, 1);
        var fixture = CreateFixture(before, before, after);
        fixture.Index.SetupSequence(service => service.UpdateAsync(
                It.IsAny<LocalImdbIndexOptions>(),
                true,
                It.IsAny<IProgress<LocalImdbIndexProgress>?>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("offline"))
            .ReturnsAsync(after);
        fixture.ViewModel.ConfirmTermsAsync = () => Task.FromResult(true);
        await fixture.ViewModel.LoadAsync();

        await fixture.ViewModel.DownloadIndexAsync();

        fixture.ViewModel.HasError.Should().BeTrue();
        fixture.ViewModel.ErrorText.Should().Contain(expected);
        fixture.ViewModel.CardStatusText.Should().Contain(installed ? "25 titles" : "Not installed");
        fixture.ViewModel.IsUpdating.Should().BeFalse();

        await fixture.ViewModel.DownloadIndexAsync();

        fixture.ViewModel.HasError.Should().BeFalse();
        fixture.ViewModel.CardStatusText.Should().Contain("30 titles");
    }

    [Fact]
    public void AllOperations_AsynchronousFakes_RaisePropertyChangesOnUiThread()
    {
        var missing = new LocalImdbIndexStatus(false, 0, null, 0, false, false);
        var installed = new LocalImdbIndexStatus(
            true,
            25,
            DateTimeOffset.UtcNow,
            4096,
            false,
            false,
            1);
        var statuses = new Queue<LocalImdbIndexStatus>([missing, installed, missing]);
        var settings = new AppSettings();
        settings.Metadata.LocalImdbIndex.IncludeTv = true;
        var index = new Mock<ILocalImdbIndexService>();
        index.Setup(service => service.GetStatusAsync(It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await Task.Delay(10);
                return statuses.Dequeue();
            });
        index.Setup(service => service.UpdateAsync(
                It.IsAny<LocalImdbIndexOptions>(),
                true,
                It.IsAny<IProgress<LocalImdbIndexProgress>?>(),
                It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await Task.Delay(10);
                return installed;
            });
        index.Setup(service => service.RemoveAsync(It.IsAny<CancellationToken>()))
            .Returns(async () => await Task.Delay(10));
        var repository = new Mock<ISettingsRepository>();
        repository.Setup(service => service.LoadAsync(It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await Task.Delay(10);
                return settings;
            });
        repository.Setup(service => service.UpdateAsync(
                It.IsAny<Action<AppSettings>>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (Action<AppSettings> update, CancellationToken _) =>
            {
                await Task.Delay(10);
                update(settings);
            });
        var live = new Mock<ILiveSettingsService>();
        live.Setup(service => service.ApplySavedAsync(It.IsAny<CancellationToken>()))
            .Returns(async () => await Task.Delay(10));
        var commands = new LocalImdbIndexCommandService(
            index.Object,
            repository.Object,
            live.Object);
        var viewModel = new LocalImdbIndexViewModel(
            index.Object,
            commands,
            repository.Object);
        viewModel.ConfirmTermsAsync = async () =>
        {
            await Task.Delay(10);
            return true;
        };
        viewModel.ConfirmRemoveAsync = async () =>
        {
            await Task.Delay(10);
            return true;
        };
        var uiThread = Environment.CurrentManagedThreadId;
        var changes = new ConcurrentBag<(string? Property, int Thread)>();
        viewModel.PropertyChanged += (_, args) =>
            changes.Add((args.PropertyName, Environment.CurrentManagedThreadId));
        var context = new PumpingSynchronizationContext();

        context.Run(viewModel.LoadAsync);
        context.Run(viewModel.DownloadIndexAsync);
        context.Run(viewModel.RemoveIndexAsync);

        changes.Should().NotBeEmpty();
        changes.Should().OnlyContain(change => change.Thread == uiThread);
        changes.Select(change => change.Property)
            .Should().Contain([
                nameof(viewModel.IncludeTv),
                nameof(viewModel.IsInstalled),
                nameof(viewModel.IsBusy),
                nameof(viewModel.DownloadText),
                nameof(viewModel.StatusText)
            ]);
        viewModel.HasError.Should().BeFalse();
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

    private sealed class PumpingSynchronizationContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _work =
            [];

        public override void Post(SendOrPostCallback d, object? state) =>
            _work.Add((d, state));

        public void Run(Func<Task> operation)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                var task = operation();
                while (!task.IsCompleted)
                {
                    if (_work.TryTake(out var item, millisecondsTimeout: 25))
                        item.Callback(item.State);
                }
                task.GetAwaiter().GetResult();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }
    }
}
