using System.Runtime.CompilerServices;
using FluentAssertions;
using MediaMatch.App.ViewModels;
using Microsoft.Extensions.Logging;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class ConsoleViewModelTests
{
    [Fact]
    public void HistoryNavigation_WithDraft_PreservesAndRestoresDraft()
    {
        var viewModel = new ConsoleViewModel(
            new StaticExecutor(),
            outputRetention: 1);
        AddToHistory(viewModel, "scan first");
        AddToHistory(viewModel, "scan second");

        viewModel.InputText = "unfinished draft";

        viewModel.NavigateHistoryPrevious().Should().BeTrue();
        viewModel.InputText.Should().Be("scan second");
        viewModel.NavigateHistoryPrevious().Should().BeTrue();
        viewModel.InputText.Should().Be("scan first");
        viewModel.NavigateHistoryPrevious().Should().BeFalse();
        viewModel.NavigateHistoryNext().Should().BeTrue();
        viewModel.InputText.Should().Be("scan second");
        viewModel.NavigateHistoryNext().Should().BeTrue();
        viewModel.InputText.Should().Be("unfinished draft");
        viewModel.NavigateHistoryNext().Should().BeFalse();
    }

    [Fact]
    public void History_WithAdjacentDuplicatesAndCapacity_IsBoundedAndDeduplicated()
    {
        var viewModel = new ConsoleViewModel(
            new StaticExecutor(),
            historyRetention: 3);

        AddToHistory(viewModel, "scan one");
        AddToHistory(viewModel, "scan one");
        AddToHistory(viewModel, "scan two");
        AddToHistory(viewModel, "scan three");
        AddToHistory(viewModel, "scan four");

        viewModel.History.Should().Equal("scan two", "scan three", "scan four");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_TypingDuringExecution_PreservesNextDraft(bool fail)
    {
        var executor = new SlowExecutor();
        var viewModel = new ConsoleViewModel(executor) { InputText = "scan first" };

        var execution = viewModel.ExecuteCommand.ExecuteAsync(null);
        var inputAtSubmission = viewModel.InputText;
        viewModel.InputText = "next draft ";
        var canSubmitDuringExecution = viewModel.ExecuteCommand.CanExecute(null);
        if (fail)
            executor.Release.SetException(new InvalidOperationException("Scan failed"));
        else
            executor.Release.SetResult();
        await execution.WaitAsync(TimeSpan.FromSeconds(60));

        inputAtSubmission.Should().BeEmpty();
        canSubmitDuringExecution.Should().BeFalse();
        viewModel.InputText.Should().Be("next draft ");
        viewModel.ExecuteCommand.CanExecute(null).Should().BeTrue();
        viewModel.History.Should().Equal("scan first");
        viewModel.StatusText.Should().Be(fail ? "Failed (exit 1)" : "Completed (exit 0)");
    }

    [Fact]
    public async Task ExecuteAsync_CompletesWhileBrowsingHistory_DownRestoresNextDraft()
    {
        var dispatcher = new GatedFinalFlushDispatcher();
        var viewModel = new ConsoleViewModel(
            new StaticExecutor(new ConsoleEntry(ConsoleEntryKind.Info, "Finished")),
            dispatcher: dispatcher) { InputText = "scan first" };

        var execution = viewModel.ExecuteAsync();
        await dispatcher.FinalFlushBlocked.Task.WaitAsync(TimeSpan.FromSeconds(60));
        viewModel.InputText = "draft input";
        var recalled = viewModel.NavigateHistoryPrevious();
        dispatcher.ReleaseFinalFlush.SetResult();
        await execution.WaitAsync(TimeSpan.FromSeconds(60));

        recalled.Should().BeTrue();
        viewModel.InputText.Should().Be("scan first");
        viewModel.NavigateHistoryNext().Should().BeTrue();
        viewModel.InputText.Should().Be("draft input");
        viewModel.NavigateHistoryNext().Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_TenThousandEntries_RetainsNewestInOrder()
    {
        var viewModel = new ConsoleViewModel(
            new NumberedExecutor(10_000),
            outputRetention: 128);
        viewModel.InputText = "scan library";
        var maximumEntryCount = 0;
        viewModel.Entries.CollectionChanged += (_, _) =>
            maximumEntryCount = Math.Max(maximumEntryCount, viewModel.Entries.Count);

        await viewModel.ExecuteAsync();

        viewModel.Entries.Should().HaveCount(128);
        viewModel.Entries.Select(entry => entry.Text)
            .Should().Equal(Enumerable.Range(9_872, 128).Select(index => $"event {index}"));
        viewModel.DiscardedEntryCount.Should().Be(9_873);
        maximumEntryCount.Should().Be(128,
            "retention must be applied before a batch is appended on the UI thread");
        viewModel.StatusText.Should().Be("Completed (exit 0)");
        viewModel.LiveRegionText.Should().Contain("exit code 0");
    }

    [Fact]
    public async Task ExecuteAsync_ProgressFlood_CoalescesLatestAndBoundsUiAppends()
    {
        var dispatcher = new CountingDispatcher();
        var viewModel = new ConsoleViewModel(
            new ProgressFloodExecutor(10_000),
            dispatcher,
            outputRetention: 8,
            outputFlushInterval: TimeSpan.FromSeconds(5));
        var addedEntries = 0;
        viewModel.Entries.CollectionChanged += (_, args) =>
        {
            if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add)
                addedEntries += args.NewItems?.Count ?? 0;
        };
        viewModel.InputText = "scan library";

        await viewModel.ExecuteAsync();

        dispatcher.InvocationCount.Should().Be(2,
            "the command framing and the coalesced progress batch are each dispatched once");
        addedEntries.Should().Be(2);
        viewModel.Entries.Select(entry => entry.Text)
            .Should().Equal("> scan library", "Scan 9999");
        viewModel.DiscardedEntryCount.Should().Be(0,
            "superseded progress updates are not retained output entries");
        viewModel.RetentionStatus.Should().Be("2 entries shown.");
    }

    [Fact]
    public async Task ExecuteAsync_ProgressFromDifferentOperations_IsNotCoalesced()
    {
        var viewModel = new ConsoleViewModel(
            new StaticExecutor(
                new ConsoleEntry(ConsoleEntryKind.Progress, "Scan 1", progressKey: "Scan"),
                new ConsoleEntry(ConsoleEntryKind.Progress, "Scan 2", progressKey: "Scan"),
                new ConsoleEntry(ConsoleEntryKind.Progress, "Hash 1", progressKey: "Hash")));
        viewModel.InputText = "scan library";

        await viewModel.ExecuteAsync();

        viewModel.Entries.Select(entry => entry.Text).Should().Equal(
            "> scan library",
            "Scan 2",
            "Hash 1");
    }

    [Fact]
    public async Task ExecuteAsync_BatchLargerThanRetention_TrimsBeforeDispatchAndCountsEveryDiscard()
    {
        var viewModel = new ConsoleViewModel(
            new NumberedExecutor(35),
            outputRetention: 8);
        var maximumEntryCount = 0;
        viewModel.Entries.CollectionChanged += (_, _) =>
            maximumEntryCount = Math.Max(maximumEntryCount, viewModel.Entries.Count);
        viewModel.InputText = "scan library";

        await viewModel.ExecuteAsync();

        viewModel.Entries.Select(entry => entry.Text)
            .Should().Equal(Enumerable.Range(27, 8).Select(index => $"event {index}"));
        viewModel.DiscardedEntryCount.Should().Be(28);
        maximumEntryCount.Should().Be(8,
            "retention below the 32-entry flush threshold exercises pre-dispatch trimming");
    }

    [Fact]
    public async Task SelectNextWorkAsync_BothReady_PrioritizesFlushTimer()
    {
        var moveNextTask = Task.FromResult(false);
        var flushTask = Task.CompletedTask;

        var selected = await ConsoleViewModel.SelectNextWorkAsync(
            moveNextTask,
            flushTask);

        selected.Should().BeSameAs(flushTask);
    }

    [Fact]
    public async Task ExecuteAsync_ProgressAndAttentionEntries_PreservesLatestOrderAndErrors()
    {
        var viewModel = new ConsoleViewModel(
            new ProgressAttentionExecutor(),
            outputRetention: 16);
        viewModel.InputText = "scan library";

        await viewModel.ExecuteAsync();

        viewModel.Entries.Select(entry => entry.Kind).Should().Equal(
            ConsoleEntryKind.Info,
            ConsoleEntryKind.Info,
            ConsoleEntryKind.Progress,
            ConsoleEntryKind.Error,
            ConsoleEntryKind.Progress,
            ConsoleEntryKind.Warning);
        viewModel.Entries.Select(entry => entry.Text).Should().Equal(
            "> scan library",
            "between updates",
            "Scan 2",
            "fatal detail",
            "Scan 3",
            "warning detail");
        viewModel.DiscardedEntryCount.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_SlowInfoOutput_FlushesBeforeCompletion()
    {
        var dispatcher = new SignalingDispatcher();
        var executor = new SlowExecutor();
        var viewModel = new ConsoleViewModel(
            executor,
            dispatcher: dispatcher,
            outputFlushInterval: TimeSpan.FromMilliseconds(20));
        viewModel.InputText = "match library";

        var execution = viewModel.ExecuteAsync();
        await dispatcher.SecondInvocation.Task.WaitAsync(TimeSpan.FromSeconds(60));

        execution.IsCompleted.Should().BeFalse();
        viewModel.Entries.Should().Contain(entry => entry.Text == "Still working");

        executor.Release.TrySetResult();
        await execution;
    }

    [Fact]
    public async Task ExecuteAsync_AttentionEntries_LeaveDedicatedLiveRegionForTerminalStatus()
    {
        var viewModel = new ConsoleViewModel(new StaticExecutor(
            new ConsoleEntry(ConsoleEntryKind.Progress, "Matching 1 of 2"),
            new ConsoleEntry(ConsoleEntryKind.Progress, "Matching 2 of 2"),
            new ConsoleEntry(ConsoleEntryKind.Warning, "Provider key missing")));
        viewModel.InputText = "match library";
        var liveChanges = new List<string>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ConsoleViewModel.LiveRegionText))
                liveChanges.Add(viewModel.LiveRegionText);
        };

        await viewModel.ExecuteAsync();

        liveChanges.Should().ContainSingle()
            .Which.Should().Contain("Command completed with exit code 0")
            .And.Contain(viewModel.RetentionStatus);
    }

    [Fact]
    public async Task ExecuteAsync_AttentionFlood_AnnouncesOnlyTerminalStatus()
    {
        var warnings = Enumerable.Range(0, 500)
            .Select(index => new ConsoleEntry(ConsoleEntryKind.Warning, $"Warning {index}"))
            .ToArray();
        var viewModel = new ConsoleViewModel(new StaticExecutor(warnings));
        viewModel.InputText = "match library";
        var liveChanges = new List<string>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ConsoleViewModel.LiveRegionText))
                liveChanges.Add(viewModel.LiveRegionText);
        };

        await viewModel.ExecuteAsync();

        liveChanges.Should().ContainSingle()
            .Which.Should().Contain("Command completed with exit code 0");
    }

    [Fact]
    public async Task ExecuteAsync_IdenticalRepeatedCompletion_ClearsBeforeTerminalAnnouncement()
    {
        var viewModel = new ConsoleViewModel(new StaticExecutor());
        var announcements = new List<string>();
        var policy = new MediaMatch.App.Services.LiveRegionAnnouncementPolicy();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ConsoleViewModel.LiveRegionText) &&
                policy.TryGetAnnouncement(viewModel.LiveRegionText, out var announcement))
            {
                announcements.Add(announcement);
            }
        };

        viewModel.InputText = "match library";
        await viewModel.ExecuteAsync();
        viewModel.Entries.Clear();
        viewModel.DiscardedEntryCount = 0;
        viewModel.InputText = "match library";
        await viewModel.ExecuteAsync();

        announcements.Should().HaveCount(2)
            .And.OnlyContain(text => text.Contains("Command completed with exit code 0"));
    }

    [Fact]
    public async Task ClearOutput_WithHistory_RemovesOnlyVisibleOutput()
    {
        var viewModel = new ConsoleViewModel(
            new StaticExecutor(new ConsoleEntry(ConsoleEntryKind.Info, "matched")));
        AddToHistory(viewModel, "scan library");

        viewModel.ClearOutput();

        viewModel.Entries.Should().BeEmpty();
        viewModel.History.Should().Equal("scan library");
        viewModel.DiscardedEntryCount.Should().Be(0);
        viewModel.LiveRegionText.Should().BeEmpty();
    }

    [Fact]
    public async Task ClearOutput_DuringCommand_KeepsConsumerAliveUntilCompletion()
    {
        var dispatcher = new SignalingDispatcher();
        var executor = new SlowExecutor();
        var viewModel = new ConsoleViewModel(
            executor,
            dispatcher: dispatcher,
            outputFlushInterval: TimeSpan.FromMilliseconds(20));
        viewModel.InputText = "scan library";

        var execution = viewModel.ExecuteAsync();
        await dispatcher.SecondInvocation.Task.WaitAsync(TimeSpan.FromSeconds(60));
        viewModel.ClearOutput();
        executor.Release.TrySetResult();
        await execution.WaitAsync(TimeSpan.FromSeconds(60));

        viewModel.StatusText.Should().Be("Completed (exit 0)");
        executor.CancellationObserved.Should().BeFalse();
        viewModel.Entries.Should().BeEmpty(
            "clearing output is not a consumer stop and no later entries were produced");
    }

    [Fact]
    public async Task CopyOutputAsync_SanitizesSecretsAndAnsiAndPreservesDiffNames()
    {
        var clipboard = new RecordingClipboard();
        var viewModel = new ConsoleViewModel(
            new StaticExecutor(
                new ConsoleEntry(ConsoleEntryKind.Warning, "\u001b[31m--api-key hunter2\u001b[0m"),
                ConsoleEntry.Diff("Old Name.mkv", "New Name (2026).mkv"),
                new ConsoleEntry(
                    ConsoleEntryKind.Info,
                    "provider response used bearer-token",
                    isSensitive: true)),
            clipboard: clipboard);
        viewModel.InputText = "config set tmdb-api-key hunter2";

        await viewModel.ExecuteAsync();
        await viewModel.CopyOutputAsync();

        viewModel.StatusText.Should().Be("Output copied");
        viewModel.LiveRegionText.Should().Be("Output copied");
        clipboard.Text.Should().NotContain("hunter2");
        clipboard.Text.Should().NotContain("bearer-token");
        clipboard.Text.Should().NotContain("\u001b");
        clipboard.Text.Should().Contain("<redacted>");
        clipboard.Text.Should().Contain("Old Name.mkv -> New Name (2026).mkv");
        clipboard.Text.Should().Contain("[redacted sensitive output]");
        viewModel.Entries.Select(entry =>
                $"{entry.Text} {entry.OldName} {entry.NewName} " +
                $"{entry.DisplayText} {entry.AccessibilityText}")
            .Should().OnlyContain(text =>
                !text.Contains("hunter2", StringComparison.Ordinal) &&
                !text.Contains("bearer-token", StringComparison.Ordinal) &&
                !text.Contains("\u001b", StringComparison.Ordinal));
        viewModel.History.Should().ContainSingle()
            .Which.Should().NotContain("hunter2");
    }

    [Fact]
    public async Task CopyOutputAsync_NoEntries_AnnouncesNoOutput()
    {
        var viewModel = new ConsoleViewModel(
            new StaticExecutor(),
            clipboard: new RecordingClipboard());
        var announcements = new List<string>();
        var policy = new MediaMatch.App.Services.LiveRegionAnnouncementPolicy();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ConsoleViewModel.LiveRegionText) &&
                policy.TryGetAnnouncement(viewModel.LiveRegionText, out var announcement))
            {
                announcements.Add(announcement);
            }
        };

        await viewModel.CopyOutputAsync();

        viewModel.StatusText.Should().Be("No output to copy");
        viewModel.LiveRegionText.Should().Be("No output to copy");
        announcements.Should().ContainSingle().Which.Should().Be("No output to copy");
    }

    [Fact]
    public async Task CopyOutputAsync_ClipboardFailure_AnnouncesFailureWithoutException()
    {
        var clipboardException = new InvalidOperationException("clipboard secret");
        var viewModel = new ConsoleViewModel(
            new StaticExecutor(),
            clipboard: new ThrowingClipboard(clipboardException));
        var announcements = new List<string>();
        var policy = new MediaMatch.App.Services.LiveRegionAnnouncementPolicy();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ConsoleViewModel.LiveRegionText) &&
                policy.TryGetAnnouncement(viewModel.LiveRegionText, out var announcement))
            {
                announcements.Add(announcement);
            }
        };

        await viewModel.CopyOutputAsync();

        viewModel.StatusText.Should().Be("Copy failed");
        viewModel.IsStatusError.Should().BeTrue();
        viewModel.StatusAccessibilityName.Should().Be("Command status error: Copy failed");
        viewModel.LiveRegionText.Should().Be("Copy failed");
        announcements.Should().ContainSingle().Which.Should().Be("Copy failed");
        viewModel.LiveRegionText.Should().NotContain("clipboard secret");
    }

    [Fact]
    public async Task StatusErrorState_ResetsAfterStatusBecomesNonError()
    {
        var viewModel = new ConsoleViewModel(
            new StaticExecutor(),
            clipboard: new ThrowingClipboard(new InvalidOperationException("copy failed")));

        await viewModel.CopyOutputAsync();
        viewModel.IsStatusError.Should().BeTrue();

        viewModel.StatusText = "No output to copy";

        viewModel.IsStatusError.Should().BeFalse();
        viewModel.StatusAccessibilityName.Should().Be("Command status: No output to copy");
    }

    [Fact]
    public void StatusText_Changed_NotifiesBothErrorBindings()
    {
        var viewModel = new ConsoleViewModel(new StaticExecutor());
        var changedProperties = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);

        viewModel.StatusText = "Usage error (exit 2)";
        viewModel.StatusText = "Completed (exit 0)";

        changedProperties.Count(
                name => name == nameof(ConsoleViewModel.StatusText))
            .Should().Be(2);
        changedProperties.Count(
                name => name == nameof(ConsoleViewModel.IsStatusError))
            .Should().Be(2);
        changedProperties.Count(
                name => name == nameof(ConsoleViewModel.StatusAccessibilityName))
            .Should().Be(2);
    }

    [Fact]
    public async Task CopyOutputAsync_RepeatedIdenticalOutcome_AnnouncesEachAction()
    {
        var viewModel = new ConsoleViewModel(
            new StaticExecutor(),
            clipboard: new RecordingClipboard());
        var announcements = new List<string>();
        var policy = new MediaMatch.App.Services.LiveRegionAnnouncementPolicy();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ConsoleViewModel.LiveRegionText) &&
                policy.TryGetAnnouncement(viewModel.LiveRegionText, out var announcement))
            {
                announcements.Add(announcement);
            }
        };

        await viewModel.CopyOutputAsync();
        await viewModel.CopyOutputAsync();

        announcements.Should().Equal("No output to copy", "No output to copy");
    }

    [Theory]
    [InlineData(519, "NarrowEntryLayout")]
    [InlineData(520, "NarrowEntryLayout")]
    [InlineData(699.9, "NarrowEntryLayout")]
    [InlineData(700, "WideEntryLayout")]
    [InlineData(1280, "WideEntryLayout")]
    public void ConsolePaneLayoutPolicy_SelectsExpectedEntryState(
        double paneWidth,
        string expectedState) =>
        ConsolePaneLayoutPolicy.EntryLayoutState(paneWidth).Should().Be(expectedState);

    [Fact]
    public void ConsolePaneLayoutPolicy_MinimumWindow_ReservesWorkspaceAndConsole()
    {
        var available = ConsolePaneLayoutPolicy.AvailableConsoleHeight(
            viewportHeight: 640,
            titleHeight: 48,
            footerHeight: 40,
            splitterHeight: 8);

        available.Should().Be(244);
        ConsolePaneLayoutPolicy.ClampConsoleHeight(0, available)
            .Should().Be(220);
        (ConsolePaneLayoutPolicy.MinimumWorkspaceHeight + 8 + available)
            .Should().BeLessThanOrEqualTo(640 - 48 - 40);
    }

    [Fact]
    public void ConsolePaneHeightState_RepeatedEndAndWindowResize_PreservesManualRestoreHeight()
    {
        var state = new ConsolePaneHeightState(240);

        state.Resize(320, 520);
        state.ApplySplitterTarget(
            ConsolePaneSplitterTarget.Maximum, state.Height, 0, 520);
        state.ApplySplitterTarget(
            ConsolePaneSplitterTarget.Maximum, state.Height, 0, 520);
        state.Reflow(520);

        state.Height.Should().Be(520);
        state.IsExpanded.Should().BeTrue();
        state.RestoreHeight.Should().Be(320);

        state.ToggleExpanded(520);

        state.Height.Should().Be(320);
        state.IsExpanded.Should().BeFalse();
        state.RestoreHeight.Should().Be(320);
    }

    [Fact]
    public void ConsolePaneHeightState_RepeatedToggleAndCompactReflow_RestoresPreferredHeight()
    {
        var state = new ConsolePaneHeightState(240);
        state.Resize(320, 520);

        state.ToggleExpanded(520);
        state.Reflow(244);
        state.ToggleExpanded(244);
        state.Reflow(520);

        state.Height.Should().Be(320);
        state.PreferredHeight.Should().Be(320);
        state.IsExpanded.Should().BeFalse();

        state.ToggleExpanded(520);
        state.Resize(260, 520);

        state.Height.Should().Be(260);
        state.PreferredHeight.Should().Be(260);
        state.IsExpanded.Should().BeFalse();
    }

    [Theory]
    [InlineData(520, 444)]
    [InlineData(728, 652)]
    [InlineData(1280, 908)]
    public void ContentDialogLayoutPolicy_DiagnosticsWidthClearsViewportChrome(
        double viewportWidth,
        double expectedContentWidth)
    {
        var contentWidth =
            ContentDialogLayoutPolicy.DiagnosticsContentWidth(viewportWidth);

        contentWidth.Should().Be(expectedContentWidth);
        foreach (var horizontalBorder in new[] { 2, 4 })
        {
            var outerWidth = contentWidth
                + ContentDialogLayoutPolicy.DiagnosticsHorizontalPadding
                + horizontalBorder;
            outerWidth.Should().BeLessThanOrEqualTo(
                ContentDialogLayoutPolicy.DiagnosticsMaximumOuterWidth);
            if (viewportWidth < 1000)
                outerWidth.Should().BeLessThanOrEqualTo(
                    viewportWidth
                    - ContentDialogLayoutPolicy.DiagnosticsViewportClearance);
        }
    }

    [Theory]
    [InlineData("Apply move to 2 file(s) from reviewed plan rename.json?", "Confirm rename plan")]
    [InlineData("Remove the local IMDb index? This disables offline IMDb matching.", "Confirm local IMDb index removal")]
    [InlineData("Run an external command?", "Confirm command action")]
    public void ConsoleInteractionPresentation_ConfirmationTitle_UsesSafeTaskSpecificCopy(
        string prompt,
        string expected) =>
        ConsoleInteractionPresentation.ConfirmationTitle(prompt).Should().Be(expected);

    [Fact]
    public async Task ExecuteAsync_Failure_KeepsRawExceptionOutOfObservableStateAndLogsIt()
    {
        var logger = new RecordingLogger<ConsoleViewModel>();
        var viewModel = new ConsoleViewModel(
            new ThrowingExecutor(
                new InvalidOperationException("provider rejected bearer-secret")),
            logger: logger);
        viewModel.InputText = "match library";

        await viewModel.ExecuteAsync();

        viewModel.Entries.Should().Contain(entry =>
            entry.Kind == ConsoleEntryKind.Error &&
            entry.Text == "Command failed. See MediaMatch diagnostics for details.");
        viewModel.Entries.Should().OnlyContain(entry =>
            !entry.Text.Contains("bearer-secret", StringComparison.Ordinal));
        viewModel.BuildCopyText().Should().NotContain("bearer-secret");
        viewModel.LiveRegionText.Should().NotContain("bearer-secret");
        logger.Exception.Should().NotBeNull();
        logger.Exception!.Message.Should().Contain("bearer-secret");
    }

    [Fact]
    public async Task Cancel_WhileExecutorIsRunning_ReportsCancellation()
    {
        var executor = new BlockingExecutor();
        var viewModel = new ConsoleViewModel(executor);
        viewModel.InputText = "match library";

        var execution = viewModel.ExecuteAsync();
        await executor.Started.Task;
        viewModel.Cancel();
        await execution;

        executor.CancellationObserved.Task.IsCompletedSuccessfully.Should().BeTrue();
        viewModel.IsBusy.Should().BeFalse();
        viewModel.StatusText.Should().Be("Cancelled (exit 130)");
        viewModel.Entries.Last().Text.Should().Be("Exit code: 130.");
        viewModel.Entries.Should().Contain(entry =>
            entry.Kind == ConsoleEntryKind.Cancelled &&
            entry.Text == "Command cancelled.");
    }

    [Fact]
    public async Task Dispose_WhileExecutorIsRunning_CancelsExecution()
    {
        var executor = new BlockingExecutor();
        var viewModel = new ConsoleViewModel(executor);
        viewModel.InputText = "match library";

        var execution = viewModel.ExecuteAsync();
        await executor.Started.Task;
        viewModel.Dispose();
        await execution;

        executor.CancellationObserved.Task.IsCompletedSuccessfully.Should().BeTrue();
        viewModel.StatusText.Should().Be("Cancelled (exit 130)");
    }

    [Fact]
    public async Task Cancel_AfterEnumerationCompletes_DoesNotMarkCompletedRunCanceled()
    {
        var dispatcher = new GatedFinalFlushDispatcher();
        var viewModel = new ConsoleViewModel(
            new StaticExecutor(new ConsoleEntry(ConsoleEntryKind.Info, "Finished")),
            dispatcher: dispatcher);
        viewModel.InputText = "match library";

        var execution = viewModel.ExecuteAsync();
        await dispatcher.FinalFlushBlocked.Task.WaitAsync(TimeSpan.FromSeconds(60));

        viewModel.Cancel();
        dispatcher.ReleaseFinalFlush.TrySetResult();
        await execution;

        viewModel.StatusText.Should().Be("Completed (exit 0)");
        viewModel.Entries.Should().Contain(entry => entry.Text == "Finished");
        viewModel.Entries.Should().NotContain(entry => entry.Text == "Command cancelled.");
    }

    [Fact]
    public async Task Cancel_DuringAttentionFlush_WaitsForDelayedProducerBeforeReleasingBusy()
    {
        var executor = new DelayedCancellationExecutor(ConsoleEntryKind.Progress);
        var dispatcher = new GatedFlushDispatcher();
        var viewModel = new ConsoleViewModel(
            executor,
            dispatcher: dispatcher,
            outputFlushInterval: TimeSpan.FromMilliseconds(5));
        viewModel.InputText = "match first";

        var execution = viewModel.ExecuteAsync();
        await dispatcher.FlushBlocked.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await executor.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(60));

        viewModel.Cancel();
        dispatcher.ReleaseFlush.TrySetResult();
        await executor.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(60));

        viewModel.IsBusy.Should().BeTrue();
        viewModel.InputText = "match second";
        await viewModel.ExecuteAsync();
        executor.InvocationCount.Should().Be(1);

        executor.ReleaseProducer.TrySetResult();
        await execution.WaitAsync(TimeSpan.FromSeconds(60));

        executor.Stopped.Task.IsCompletedSuccessfully.Should().BeTrue();
        viewModel.IsBusy.Should().BeFalse();
        viewModel.InputText.Should().Be("match second");
        viewModel.History.Should().Equal("match first");
        viewModel.StatusText.Should().Be("Cancelled (exit 130)");
        viewModel.Entries.Should().Contain(entry =>
            entry.Kind == ConsoleEntryKind.Cancelled &&
            entry.Text == "Command cancelled.");
    }

    [Fact]
    public async Task Dispose_DuringTimedFlush_WaitsForDelayedProducerBeforeReleasingBusy()
    {
        var executor = new DelayedCancellationExecutor(ConsoleEntryKind.Info);
        var dispatcher = new GatedFlushDispatcher();
        var viewModel = new ConsoleViewModel(
            executor,
            dispatcher: dispatcher,
            outputFlushInterval: TimeSpan.FromMilliseconds(5));
        viewModel.InputText = "scan first";

        var execution = viewModel.ExecuteAsync();
        await dispatcher.FlushBlocked.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await executor.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(60));

        viewModel.Dispose();
        dispatcher.ReleaseFlush.TrySetResult();
        await executor.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(60));

        viewModel.IsBusy.Should().BeTrue();
        viewModel.InputText = "scan second";
        await viewModel.ExecuteAsync();
        executor.InvocationCount.Should().Be(1);

        executor.ReleaseProducer.TrySetResult();
        await execution.WaitAsync(TimeSpan.FromSeconds(60));

        executor.Stopped.Task.IsCompletedSuccessfully.Should().BeTrue();
        viewModel.IsBusy.Should().BeFalse();
        viewModel.StatusText.Should().Be("Cancelled (exit 130)");
    }

    [Theory]
    [InlineData(0, "Completed (exit 0)", false)]
    [InlineData(1, "Failed (exit 1)", true)]
    [InlineData(2, "Usage error (exit 2)", true)]
    [InlineData(130, "Cancelled (exit 130)", false)]
    public async Task ExecuteAsync_ResultExitCode_ControlsStatus(
        int exitCode,
        string expectedStatus,
        bool expectedIsError)
    {
        var viewModel = new ConsoleViewModel(
            new StaticExecutor(new ConsoleEntry(
                ConsoleEntryKind.Info,
                "Result",
                exitCode: exitCode)));
        viewModel.InputText = "match library";

        await viewModel.ExecuteAsync();

        viewModel.StatusText.Should().Be(expectedStatus);
        viewModel.IsStatusError.Should().Be(expectedIsError);
        viewModel.StatusAccessibilityName.Should().Be(expectedIsError
            ? $"Command status error: {expectedStatus}"
            : $"Command status: {expectedStatus}");
    }

    [Fact]
    public async Task BuildCopyText_JsonEnvelope_RemainsContiguousWithinCommandFraming()
    {
        var json = "{\"command\":\"scan\",\"exitCode\":0}";
        var viewModel = new ConsoleViewModel(
            new StaticExecutor(
                new ConsoleEntry(
                    ConsoleEntryKind.Success,
                    json,
                    severityLabel: "JSON",
                    copyAsRaw: true,
                    exitCode: 0),
                new ConsoleEntry(
                    ConsoleEntryKind.Success,
                    "Exit code: 0.",
                    exitCode: 0)));
        viewModel.InputText = "scan sample.mkv --json";

        await viewModel.ExecuteAsync();

        var copy = viewModel.BuildCopyText();
        var lines = copy.Split(Environment.NewLine);
        lines[0].Should().MatchRegex(@"^\d{2}:\d{2}:\d{2} \[INFO\] > scan sample\.mkv --json$");
        lines[1].Should().Be(json);
        lines[2].Should().MatchRegex(@"^\d{2}:\d{2}:\d{2} \[OK\] Exit code: 0\.$");
    }

    [Fact]
    public void Sanitize_ProseAndCredentialValues_OnlyRedactsCredentials()
    {
        var prose = "Dump effective non-secret configuration.";
        ConsoleTextSanitizer.Sanitize(prose).Should().Be(prose);
        ConsoleTextSanitizer.Sanitize(
                "--api-key MEDIAMATCH_SYNTHETIC_SECRET_MARKER")
            .Should().Be("--api-key <redacted>");
        ConsoleTextSanitizer.Sanitize(
                """{"tmdb_api_key":"MEDIAMATCH_SYNTHETIC_SECRET_MARKER"}""")
            .Should().Be("""{"tmdb_api_key":"<redacted>"}""");
    }

    [Theory]
    [InlineData("--pattern: Invalid pattern: Unknown or unavailable token: \\u003Cinput\\u003E(1,9) : error : The variable or function \\u0060bogus_token\\u0060 was not found")]
    [InlineData("--pattern: Invalid pattern: Unknown or unavailable token: <input>(1,9) : error : The variable or function `bogus_token` was not found")]
    public void Sanitize_TemplateDiagnosticLocation_IsNotRedacted(string diagnostic)
    {
        var envelope = $$"""{"errors":["{{diagnostic.Replace("\"", "\\\"")}}"]}""";

        ConsoleTextSanitizer.Sanitize(diagnostic).Should().Be(diagnostic);
        ConsoleTextSanitizer.Sanitize(envelope).Should().Be(envelope);
    }

    [Theory]
    [InlineData("token: MEDIAMATCH_SYNTHETIC_SECRET_MARKER", "token: <redacted>")]
    [InlineData("api_key=MEDIAMATCH_SYNTHETIC_SECRET_MARKER", "api_key=<redacted>")]
    [InlineData("""{"plex_token": "MEDIAMATCH_SYNTHETIC_SECRET_MARKER"}""", """{"plex_token": "<redacted>"}""")]
    [InlineData("token: <input>MEDIAMATCH_SYNTHETIC_SECRET_MARKER", "token: <redacted>")]
    [InlineData("token: <input>(1,9)MEDIAMATCH_SYNTHETIC_SECRET_MARKER", "token: <redacted>")]
    [InlineData("token: \\u003Cinput\\u003E(1,9)MEDIAMATCH_SYNTHETIC_SECRET_MARKER", "token: <redacted>")]
    public void Sanitize_CredentialValuesNearTemplateDiagnosticFix_RemainRedacted(string input, string expected) =>
        ConsoleTextSanitizer.Sanitize(input).Should().Be(expected);

    [Fact]
    public void Sanitize_JsonEnvelopeWithNonStringCredentialValues_RemainsParseable()
    {
        var json = """
            {
              "tmdb_api_key": null,
              "plexTokenConfigured": true,
              "secretCount": 2,
              "items": [{ "apiKey": "MEDIAMATCH_SYNTHETIC_SECRET_MARKER" }],
              "exitCode": 0
            }
            """;

        var sanitized = ConsoleTextSanitizer.Sanitize(json);

        sanitized.Should().NotContain("MEDIAMATCH_SYNTHETIC_SECRET_MARKER");
        using var document = System.Text.Json.JsonDocument.Parse(sanitized);
        document.RootElement.GetProperty("exitCode").GetInt32().Should().Be(0);
        document.RootElement.GetProperty("items")[0].GetProperty("apiKey").GetString()
            .Should().Be("<redacted>");
    }

    [Fact]
    public void ConsolePaneXaml_UsesVirtualizedOutputAndAccessibleActionsOnEveryDesktop()
    {
        var root = FindRepositoryRoot();
        var paths = new[]
        {
            "src/MediaMatch.App/Controls/CommandConsolePane.xaml",
            "src/MediaMatch.App.Linux/Controls/CommandConsolePane.xaml",
            "src/MediaMatch.App.macOS/Controls/CommandConsolePane.xaml"
        };

        foreach (var path in paths)
        {
            var xaml = File.ReadAllText(Path.Combine(root, path));

            xaml.Should().Contain("<ListView");
            xaml.Should().Contain("<ItemsStackPanel");
            xaml.Should().Contain("CommandConsoleInput");
            xaml.Should().Contain("CommandConsoleClearButton");
            xaml.Should().Contain("CommandConsoleCopyButton");
            xaml.Should().Contain("CommandConsoleToggleButton");
            xaml.Should().Contain("AutomationProperties.LiveSetting=\"Polite\"");
            xaml.Should().Contain("AutomationProperties.AccessibilityView=\"Raw\"");
            xaml.Should().Contain("CornerRadius=\"{ThemeResource ControlCornerRadius}\"");
            xaml.Should().Contain("<LineBreak />");
            xaml.Should().NotContain("&#x2028;");
            xaml.Should().NotContain("KeyDown=\"CommandInput_KeyDown\"");
            xaml.Should().Contain("ConsoleMonospaceFontFamily");
            xaml.Should().NotMatchRegex(@"(?i)#[0-9a-f]{6,8}");
            xaml.Should().NotContain("TextFillColorTertiaryBrush");
            xaml.Should().Contain("x:Name=\"NarrowEntryLayout\"")
                .And.Contain("Target=\"EntryTimestamp.Visibility\" Value=\"Collapsed\"")
                .And.Contain("Target=\"EntrySeverity.Visibility\" Value=\"Collapsed\"")
                .And.Contain("Target=\"EntryMessage.(Grid.ColumnSpan)\" Value=\"3\"");
            xaml.Should().Contain("x:Name=\"ConsoleEntryRoot\"")
                .And.Contain("SizeChanged=\"CommandConsolePane_SizeChanged\"");

            var document = System.Xml.Linq.XDocument.Parse(xaml);
            var xamlNamespace = System.Xml.Linq.XNamespace.Get(
                "http://schemas.microsoft.com/winfx/2006/xaml");
            var entryRoot = document.Descendants()
                .Single(element =>
                    (string?)element.Attribute(xamlNamespace + "Name") ==
                    "ConsoleEntryRoot");
            var contentRoot = entryRoot.Elements()
                .Single(element =>
                    element.Name.LocalName == "Grid" &&
                    (string?)element.Attribute("ColumnSpacing") == "8");
            var columns = contentRoot.Elements()
                .Single(element => element.Name.LocalName == "Grid.ColumnDefinitions")
                .Elements().ToArray();
            foreach (var name in new[] { "EntryTimestamp", "EntrySeverity" })
            {
                var label = contentRoot.Elements()
                    .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == name);
                var column = (int)label.Attribute("Grid.Column")!;
                ((string?)columns[column].Attribute("Width")).Should().Be("Auto",
                    $"{path} must fit the complete {name} in the platform font");
            }

            var cancelled = contentRoot.Descendants()
                .Where(element => (string?)element.Attribute("Visibility") == "{Binding IsCancelled}");
            cancelled.Should().Contain(element =>
                element.Name.LocalName == "FontIcon" &&
                (string?)element.Attribute("Glyph") == "{Binding SeverityIcon}", path);
            cancelled.Should().Contain(element =>
                element.Name.LocalName == "TextBlock" &&
                (string?)element.Parent!.Attribute(xamlNamespace + "Name") == "EntryMessage" &&
                (string?)element.Attribute("Text") == "{Binding Text}" &&
                (string?)element.Attribute("IsTextSelectionEnabled") == "True" &&
                (string?)element.Attribute("TextWrapping") == "Wrap",
                $"{path} must show cancellation even when narrow mode hides the severity label");

            var visualStateGroups = entryRoot.Descendants()
                .Single(element =>
                    element.Name.LocalName == "VisualStateManager.VisualStateGroups");

            visualStateGroups.Parent.Should().BeSameAs(
                contentRoot,
                "VisualStateManager resolves UserControl groups from its content root");
            entryRoot.Elements().Should().NotContain(element =>
                element.Name.LocalName == "VisualStateManager.VisualStateGroups");

            var namedTargets = contentRoot.Descendants()
                .Select(element => (string?)element.Attribute(xamlNamespace + "Name"))
                .Where(name => name is not null)
                .ToHashSet(StringComparer.Ordinal);
            visualStateGroups.Descendants()
                .Where(element => element.Name.LocalName == "Setter")
                .Select(element => (string?)element.Attribute("Target"))
                .Where(target => target is not null)
                .Select(target => target!.Split('.', '(')[0])
                .Should().OnlyContain(target => namedTargets.Contains(target),
                    "each VisualState setter target must stay in the content-root name scope");

            document.Descendants()
                .Where(element => element.Name.LocalName == "DataTemplate")
                .Should().OnlyContain(template =>
                    !template.Descendants()
                        .Any(element => element.Name.LocalName == "AdaptiveTrigger"),
                    "a DataTemplate item cannot determine the pane width or fire its adaptive state");

            var codeBehind = File.ReadAllText(Path.Combine(
                root,
                Path.ChangeExtension(path, ".xaml.cs")));
            codeBehind.Should()
                .Contain("handledEventsToo: true")
                .And.Contain("OutputList.ContainerContentChanging")
                .And.Contain("ConsolePaneLayoutPolicy.EntryLayoutState(ActualWidth)")
                .And.Contain("container.ContentTemplateRoot is Control");
            var loadedStart = codeBehind.IndexOf(
                "private void CommandConsolePane_Loaded",
                StringComparison.Ordinal);
            var unloadedStart = codeBehind.IndexOf(
                "private void CommandConsolePane_Unloaded",
                loadedStart,
                StringComparison.Ordinal);
            loadedStart.Should().BeGreaterThanOrEqualTo(0);
            unloadedStart.Should().BeGreaterThan(loadedStart);
            codeBehind[loadedStart..unloadedStart].Should().Contain(
                "UpdateConsoleEntryLayouts();",
                "realized entries must be refreshed when a pane is loaded again");
        }

        File.ReadAllText(Path.Combine(root, "src/MediaMatch.App/App.xaml"))
            .Should().Contain("<FontFamily x:Key=\"ConsoleMonospaceFontFamily\">Cascadia Mono</FontFamily>");
        File.ReadAllText(Path.Combine(root, "src/MediaMatch.App.Linux/App.xaml"))
            .Should().Contain("<FontFamily x:Key=\"ConsoleMonospaceFontFamily\">DejaVu Sans Mono</FontFamily>");
        File.ReadAllText(Path.Combine(root, "src/MediaMatch.App.macOS/App.xaml"))
            .Should().Contain("<FontFamily x:Key=\"ConsoleMonospaceFontFamily\">Menlo</FontFamily>");
    }

    private static void AddToHistory(ConsoleViewModel viewModel, string command)
    {
        viewModel.InputText = command;
        viewModel.ExecuteAsync().GetAwaiter().GetResult();
    }

    private static string FindRepositoryRoot()
    {
        foreach (var start in new[]
                 {
                     Directory.GetCurrentDirectory(),
                     AppContext.BaseDirectory
                 })
        {
            for (var directory = new DirectoryInfo(start);
                 directory is not null;
                 directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")))
                    return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not locate the MediaMatch repository root.");
    }

    private sealed class StaticExecutor(params ConsoleEntry[] entries) : IConsoleCommandExecutor
    {
        public async IAsyncEnumerable<ConsoleEntry> ExecuteAsync(
            string commandLine,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return entry;
            }
        }
    }

    private sealed class NumberedExecutor(int count) : IConsoleCommandExecutor
    {
        public async IAsyncEnumerable<ConsoleEntry> ExecuteAsync(
            string commandLine,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            for (var index = 0; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new ConsoleEntry(
                    ConsoleEntryKind.Info,
                    $"event {index}");
            }
        }
    }

    private sealed class ProgressFloodExecutor(int count) : IConsoleCommandExecutor
    {
        public async IAsyncEnumerable<ConsoleEntry> ExecuteAsync(
            string commandLine,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            for (var index = 0; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new ConsoleEntry(
                    ConsoleEntryKind.Progress,
                    $"Scan {index}",
                    progressKey: "Scan");
            }
        }
    }

    private sealed class ProgressAttentionExecutor : IConsoleCommandExecutor
    {
        public async IAsyncEnumerable<ConsoleEntry> ExecuteAsync(
            string commandLine,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return Progress("Scan 1");
            yield return new ConsoleEntry(ConsoleEntryKind.Info, "between updates");
            yield return Progress("Scan 2");
            yield return new ConsoleEntry(ConsoleEntryKind.Error, "fatal detail");
            yield return Progress("Scan 3");
            yield return new ConsoleEntry(ConsoleEntryKind.Warning, "warning detail");
        }

        private static ConsoleEntry Progress(string text) =>
            new(ConsoleEntryKind.Progress, text, progressKey: "Scan");
    }

    private sealed class BlockingExecutor : IConsoleCommandExecutor
    {
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource CancellationObserved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async IAsyncEnumerable<ConsoleEntry> ExecuteAsync(
            string commandLine,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            yield return new ConsoleEntry(ConsoleEntryKind.Progress, "Started");
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                CancellationObserved.TrySetResult();
                throw;
            }
        }
    }

    private sealed class DelayedCancellationExecutor(ConsoleEntryKind entryKind)
        : IConsoleCommandExecutor
    {
        private int _invocationCount;

        public int InvocationCount => _invocationCount;

        public TaskCompletionSource Blocked { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource CancellationObserved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseProducer { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Stopped { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async IAsyncEnumerable<ConsoleEntry> ExecuteAsync(
            string commandLine,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _invocationCount);
            yield return new ConsoleEntry(entryKind, "First entry");
            Blocked.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                CancellationObserved.TrySetResult();
                await ReleaseProducer.Task;
                throw;
            }
            finally
            {
                Stopped.TrySetResult();
            }
        }
    }

    private sealed class SlowExecutor : IConsoleCommandExecutor
    {
        public bool CancellationObserved { get; private set; }

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async IAsyncEnumerable<ConsoleEntry> ExecuteAsync(
            string commandLine,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ConsoleEntry(ConsoleEntryKind.Info, "Still working");
            try
            {
                await Release.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                CancellationObserved = true;
                throw;
            }
        }
    }

    private sealed class ThrowingExecutor(Exception exception) : IConsoleCommandExecutor
    {
        public async IAsyncEnumerable<ConsoleEntry> ExecuteAsync(
            string commandLine,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            if (exception is not null)
                throw exception;
            yield break;
        }
    }

    private sealed class RecordingClipboard : IConsoleClipboard
    {
        public string Text { get; private set; } = string.Empty;

        public Task SetTextAsync(string text)
        {
            Text = text;
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingClipboard(Exception exception) : IConsoleClipboard
    {
        public Task SetTextAsync(string text) =>
            Task.FromException(exception);
    }

    private sealed class CountingDispatcher : IConsoleUiDispatcher
    {
        private int _invocationCount;

        public int InvocationCount => _invocationCount;

        public Task InvokeAsync(
            Action action,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            action();
            Interlocked.Increment(ref _invocationCount);
            return Task.CompletedTask;
        }
    }

    private sealed class SignalingDispatcher : IConsoleUiDispatcher
    {
        private int _invocations;

        public TaskCompletionSource SecondInvocation { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task InvokeAsync(
            Action action,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            action();
            if (Interlocked.Increment(ref _invocations) == 2)
                SecondInvocation.TrySetResult();
            return Task.CompletedTask;
        }
    }

    private sealed class GatedFinalFlushDispatcher : IConsoleUiDispatcher
    {
        private int _invocations;

        public TaskCompletionSource FinalFlushBlocked { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseFinalFlush { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task InvokeAsync(
            Action action,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref _invocations) == 2)
            {
                FinalFlushBlocked.TrySetResult();
                await ReleaseFinalFlush.Task.WaitAsync(cancellationToken);
            }

            action();
        }
    }

    private sealed class GatedFlushDispatcher : IConsoleUiDispatcher
    {
        private int _invocations;

        public TaskCompletionSource FlushBlocked { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseFlush { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task InvokeAsync(
            Action action,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _invocations) == 2)
            {
                FlushBlocked.TrySetResult();
                await ReleaseFlush.Task;
                cancellationToken.ThrowIfCancellationRequested();
            }

            action();
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public Exception? Exception { get; private set; }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
            null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Exception = exception;
        }
    }
}
