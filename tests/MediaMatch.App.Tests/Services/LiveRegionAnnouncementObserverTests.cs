using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;

namespace MediaMatch.App.Tests.Services;

public sealed class LiveRegionAnnouncementObserverTests
{
    [Fact]
    public void Policy_SuppressesDuplicateAndEmptyTextButAllowsARepeatedReturn()
    {
        var policy = new LiveRegionAnnouncementPolicy();

        policy.TryGetAnnouncement("Ready", out var first).Should().BeTrue();
        first.Should().Be("Ready");
        policy.TryGetAnnouncement("Ready", out _).Should().BeFalse();
        policy.TryGetAnnouncement(string.Empty, out _).Should().BeFalse();
        policy.TryGetAnnouncement("Ready", out var second).Should().BeTrue();
        second.Should().Be("Ready");
    }

    [Fact]
    public void AnnouncerPreparation_RejectsHiddenRegionsWithoutConsumingTheirText()
    {
        var policy = new LiveRegionAnnouncementPolicy();

        policy.TryGetAnnouncement(
                isLoadedAndVisible: false,
                text: "Completed.",
                out _)
            .Should().BeFalse();
        policy.TryGetAnnouncement(
                isLoadedAndVisible: true,
                text: "Completed.",
                out var announcement)
            .Should().BeTrue();
        announcement.Should().Be("Completed.");
    }

    [Fact]
    public void AnnouncerPreparation_AppliesDedupeToEveryRaise()
    {
        var policy = new LiveRegionAnnouncementPolicy();

        policy.TryGetAnnouncement(
                isLoadedAndVisible: true,
                text: "Completed.",
                out _)
            .Should().BeTrue();
        policy.TryGetAnnouncement(
                isLoadedAndVisible: true,
                text: "Completed.",
                out _)
            .Should().BeFalse();
    }

    [Fact]
    public void AnnouncerPreparation_ResetsDedupeWhileRegionIsHidden()
    {
        var policy = new LiveRegionAnnouncementPolicy();
        policy.TryGetAnnouncement(
                isLoadedAndVisible: true,
                text: "Completed.",
                out _)
            .Should().BeTrue();

        policy.TryGetAnnouncement(
                isLoadedAndVisible: false,
                text: string.Empty,
                out _)
            .Should().BeFalse();
        policy.TryGetAnnouncement(
                isLoadedAndVisible: true,
                text: "Completed.",
                out _)
            .Should().BeTrue();
    }

    [Fact]
    public void PropertyChanges_AnnounceDistinctNonEmptyTextOnceWhileAttached()
    {
        var viewModel = new ConsoleViewModel();
        var announcements = new List<string>();
        var policy = new LiveRegionAnnouncementPolicy();
        using var observer = new LiveRegionAnnouncementObserver(
            viewModel,
            nameof(ConsoleViewModel.LiveRegionText),
            () => viewModel.LiveRegionText,
            text =>
            {
                if (policy.TryGetAnnouncement(text, out var announcement))
                    announcements.Add(announcement);
            });

        observer.Attach();
        viewModel.LiveRegionText = "Completed.";
        viewModel.LiveRegionText = "Completed.";
        viewModel.LiveRegionText = string.Empty;
        viewModel.LiveRegionText = "Completed.";
        observer.Detach();
        viewModel.LiveRegionText = "Failed.";

        announcements.Should().Equal("Completed.", "Completed.");
    }

    [Fact]
    public void PropertyChanges_ForwardEmptyTextSoRaisePolicyCanReset()
    {
        var viewModel = new ConsoleViewModel();
        var observed = new List<string>();
        using var observer = new LiveRegionAnnouncementObserver(
            viewModel,
            nameof(ConsoleViewModel.LiveRegionText),
            () => viewModel.LiveRegionText,
            observed.Add);

        observer.Attach();
        viewModel.LiveRegionText = "Completed.";
        viewModel.LiveRegionText = string.Empty;

        observed.Should().Equal("Completed.", string.Empty);
    }

    [Fact]
    public void Attach_IsIdempotentAndAnnouncesEachNewSubscriptionTextOnce()
    {
        var viewModel = new ConsoleViewModel();
        var announcements = new List<string>();
        using var observer = new LiveRegionAnnouncementObserver(
            viewModel,
            nameof(ConsoleViewModel.LiveRegionText),
            () => viewModel.LiveRegionText,
            announcements.Add);

        observer.Attach();
        observer.Attach();
        viewModel.LiveRegionText = "Copied.";
        observer.Detach();
        observer.Attach();
        viewModel.LiveRegionText = "Cleared.";

        announcements.Should().Equal("Copied.", "Cleared.");
    }

    [Fact]
    public void PropertyChanges_DoNotForwardTheTextOnScreenWhenAttached()
    {
        var source = new RaisedText { Text = "Select at least one subtitle to download." };
        var forwarded = new List<string>();
        using var observer = new LiveRegionAnnouncementObserver(
            source,
            nameof(RaisedText.Text),
            () => source.Text,
            forwarded.Add);

        observer.Attach();
        source.Raise();
        source.Text = "Wait for the download to finish.";
        source.Raise();
        source.Raise();
        source.Text = "Select at least one subtitle to download.";
        source.Raise();

        forwarded.Should().Equal(
            "Wait for the download to finish.",
            "Select at least one subtitle to download.");
    }

    private sealed class RaisedText : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        public string Text { get; set; } = string.Empty;

        public void Raise() => PropertyChanged?.Invoke(this, new(nameof(Text)));
    }

    [Fact]
    public void HomeStatusPolicy_AnnouncesStartAndTerminalWhileSuppressingProgressFlood()
    {
        var policy = new HomeStatusAnnouncementPolicy();
        var provider = new object();
        policy.TryGetAnnouncement(provider, false, "Ready", out _).Should().BeFalse();
        policy.TryGetAnnouncement(provider, true, "Ready", out _).Should().BeFalse();
        policy.TryGetAnnouncement(provider, true, "Renaming 0/500...", out var started)
            .Should().BeTrue();
        started.Should().Be("Renaming 0/500...");

        for (var index = 1; index <= 500; index++)
        {
            policy.TryGetAnnouncement(
                provider,
                true,
                $"Renaming {index}/500...",
                out _).Should().BeFalse();
        }

        policy.TryGetAnnouncement(provider, false, "Done - 500 applied, 0 failed.", out var terminal)
            .Should().BeTrue();
        terminal.Should().Be("Done - 500 applied, 0 failed.");
        policy.TryGetAnnouncement(provider, false, "Ready", out _).Should().BeFalse();
    }

    [Fact]
    public void HomeStatusPolicy_UsesLatestTextAtStartAndSwitchingPanelsIsSilent()
    {
        var policy = new HomeStatusAnnouncementPolicy();
        var first = new object();
        var second = new object();
        policy.TryGetAnnouncement(first, false, "Ready", out _).Should().BeFalse();
        policy.TryGetAnnouncement(first, true, "Searching...", out var started)
            .Should().BeTrue();
        started.Should().Be("Searching...");

        policy.TryGetAnnouncement(second, true, "Searching episodes...", out _).Should().BeFalse();
        policy.TryGetAnnouncement(first, true, "Searching 2...", out _).Should().BeFalse();
        policy.TryGetAnnouncement(first, false, "Failed", out var terminal).Should().BeTrue();
        terminal.Should().Be("Failed");
    }

    [Theory]
    [InlineData("drop", "Scanning dropped files...", "No new supported media files were found in the dropped items.")]
    [InlineData("folder scan", "Scanning Shows...", "No files loaded. Add files to begin.")]
    [InlineData("match", "Matching 500 files...", "Preview ready: 500/500 valid.")]
    [InlineData("apply", "Applying 500 files...", "Done - 500 applied, 0 failed.")]
    [InlineData("undo", "Undoing...", "Reverted 500 operation(s).")]
    [InlineData("cancel", "Applying 500 files...", "Cancelled - 10 applied before cancellation.")]
    [InlineData("error", "Scanning Shows...", "Could not add the dropped items. Check Logs & Diagnostics for details.")]
    public void HomeStatusPolicy_AnnouncesTerminalAfterStatusIsSetBeforeBusyFallingEdge(
        string operation,
        string workingText,
        string terminalText)
    {
        var policy = new HomeStatusAnnouncementPolicy();
        var provider = new object();
        policy.TryGetAnnouncement(provider, false, "Ready", out _).Should().BeFalse();
        policy.TryGetAnnouncement(provider, true, workingText, out var started)
            .Should().BeTrue(operation);
        started.Should().Be(workingText);
        policy.TryGetAnnouncement(provider, true, terminalText, out _).Should().BeFalse();
        policy.TryGetAnnouncement(provider, false, terminalText, out var terminal)
            .Should().BeTrue(operation);
        terminal.Should().Be(terminalText, operation);
    }

    [Fact]
    public void HomeStatusPolicy_IgnoresMessagesOutsideAStartedOperation()
    {
        var policy = new HomeStatusAnnouncementPolicy();
        var provider = new object();

        policy.TryGetAnnouncement(provider, false, "Ready", out _).Should().BeFalse();
        policy.TryGetAnnouncement(
                provider,
                false,
                "Select at least one source file to match.",
                out _)
            .Should().BeFalse(
                "guidance outside an operation is deliberately visual-only");
    }

    [Fact]
    public void HomeStatusPolicy_RenameModeLeavesStartToInfoBarAndAnnouncesSettledStatus()
    {
        var policy = new HomeStatusAnnouncementPolicy();
        var provider = new object();
        var announcements = new List<string>();

        // HomePage passes isLoading: true for Rename because its InfoBar announces "Working" on open.
        Observe(false, "No files loaded. Add files to begin.");
        Observe(true, "Adding files from File Explorer...");
        Observe(true, "250 file(s) loaded");
        Observe(false, "500 file(s) loaded");
        Observe(true, "Matching 500 files...");
        Observe(false, "Preview ready: 500/500 valid.");
        Observe(false, "Review changed.");
        Observe(false, "499 file(s) loaded");
        Observe(false, "No files loaded. Add files to begin.");

        announcements.Should().Equal(
            "500 file(s) loaded",
            "Preview ready: 500/500 valid.",
            "499 file(s) loaded",
            "No files loaded. Add files to begin.");

        void Observe(bool isBusy, string text)
        {
            if (policy.TryGetAnnouncement(provider, isBusy, isLoading: true, text, out var announcement))
                announcements.Add(announcement);
        }
    }

    [Fact]
    public void HomeStatusPolicy_AnnouncesRepeatedLoadAndClearOnceThroughFakePeer()
    {
        var policy = new HomeStatusAnnouncementPolicy();
        var peerPolicy = new LiveRegionAnnouncementPolicy();
        var provider = new object();
        var peerEvents = new List<string>();

        Observe(provider, false, false, "No files loaded. Add files to begin.");
        Observe(provider, true, false, "No files loaded. Add files to begin.");
        Observe(provider, true, true, "Scanning Shows...");
        for (var count = 1; count <= 500; count++)
            Observe(provider, true, true, $"{count} file(s) loaded");
        Observe(provider, false, false, "500 file(s) loaded");
        peerEvents.Should().Equal("500 file(s) loaded");

        Observe(provider, false, false, "No files loaded. Add files to begin.");
        peerEvents.Should().Equal(
            "500 file(s) loaded",
            "No files loaded. Add files to begin.");

        Observe(provider, true, false, "No files loaded. Add files to begin.");
        Observe(provider, true, true, "Scanning Shows...");
        Observe(provider, true, true, "500 file(s) loaded");
        Observe(provider, false, false, "500 file(s) loaded");
        Observe(provider, false, false, "No files loaded. Add files to begin.");
        peerEvents.Should().Equal(
            "500 file(s) loaded",
            "No files loaded. Add files to begin.",
            "500 file(s) loaded",
            "No files loaded. Add files to begin.");

        void Observe(
            object currentProvider,
            bool isBusy,
            bool isLoading,
            string text)
        {
            if (policy.TryGetAnnouncement(
                    currentProvider,
                    isBusy,
                    isLoading,
                    text,
                    out var announcement) &&
                peerPolicy.TryGetAnnouncement(announcement, out var peerAnnouncement))
            {
                peerEvents.Add(peerAnnouncement);
            }
        }
    }

    [Fact]
    public void HomeStatusPolicy_RecognizesRealViewModelInventoryStatuses()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_policy_");
        try
        {
            var path = Path.Combine(root.FullName, "Movie-001.mkv");
            File.WriteAllText(path, string.Empty);
            var viewModel = new HomeViewModel();
            var emptyStatus = viewModel.StatusMessage;
            viewModel.AddFiles([path]);
            var loadedStatus = viewModel.StatusMessage;
            var policy = new HomeStatusAnnouncementPolicy();

            policy.TryGetAnnouncement(
                    viewModel,
                    false,
                    false,
                    emptyStatus,
                    out _)
                .Should().BeFalse();
            policy.TryGetAnnouncement(
                    viewModel,
                    false,
                    false,
                    loadedStatus,
                    out var loadedAnnouncement)
                .Should().BeTrue();
            loadedAnnouncement.Should().Be(loadedStatus);
            policy.TryGetAnnouncement(
                    viewModel,
                    false,
                    false,
                    emptyStatus,
                    out var emptyAnnouncement)
                .Should().BeTrue();
            emptyAnnouncement.Should().Be(emptyStatus);
        }
        finally
        {
            Directory.Delete(root.FullName, recursive: true);
        }
    }

    [Fact]
    public void HomeInventoryStatus_ChangesOnlyAtBatchBoundaries()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_home_announcements_");
        try
        {
            var paths = Enumerable.Range(0, 500)
                .Select(index => Path.Combine(root.FullName, $"Movie-{index:D3}.mkv"))
                .ToArray();
            foreach (var path in paths)
                File.WriteAllText(path, string.Empty);

            var viewModel = new HomeViewModel();
            var inventoryStatuses = new List<string>();
            viewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(HomeViewModel.StatusMessage) &&
                    (viewModel.StatusMessage.EndsWith(
                         "file(s) loaded",
                         StringComparison.Ordinal) ||
                     viewModel.StatusMessage ==
                         "No files loaded. Add files to begin."))
                {
                    inventoryStatuses.Add(viewModel.StatusMessage);
                }
            };

            viewModel.AddFiles(paths);
            inventoryStatuses.Should().Equal("500 file(s) loaded");
            viewModel.OriginalFiles.Select(file => file.SourceAutomationName)
                .Should().Equal(paths.Select(path =>
                    $"{Path.GetFileName(path)}, Video, pending match"));
            inventoryStatuses.Clear();

            viewModel.SetOriginalFilesSelected(true);
            foreach (var path in paths.Take(paths.Length - 1))
            {
                viewModel.RemoveSelectedCommand.Execute(
                    viewModel.OriginalFiles.Single(row => row.FilePath == path).RowKey);
            }
            inventoryStatuses.Clear();
            viewModel.RemoveSelectedCommand.Execute(viewModel.OriginalFiles[0].RowKey);

            inventoryStatuses.Should().Equal("No files loaded. Add files to begin.");
            viewModel.OriginalFiles.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root.FullName, recursive: true);
        }
    }
}

