using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.Core.Configuration;

namespace MediaMatch.App.Tests.Services;

public sealed class HomeNotificationStateTests
{
    [Fact]
    public void Welcome_FirstRunRename_IsShownOnceAndConsumedByOtherMode()
    {
        var state = new HomeNotificationState();

        state.TryBeginWelcome(isFirstRun: true, "rename", loadedFileCount: 0)
            .Should().BeTrue();
        state.IsWelcomeActive.Should().BeTrue();

        state.ScopeToMode("episodes").Should().BeTrue();
        state.IsWelcomeActive.Should().BeFalse();
        state.TryBeginWelcome(isFirstRun: true, "rename", loadedFileCount: 0)
            .Should().BeFalse("Back must not replay the consumed first-run welcome");
    }

    [Fact]
    public void Welcome_TemporaryTourNavigation_RestoresOnlyAnActiveWelcome()
    {
        var state = new HomeNotificationState();
        state.SuspendWelcomeForWalkthrough().Should().BeFalse("resetting the tour isn't a new install");
        state.TryBeginWelcome(isFirstRun: true, "rename", loadedFileCount: 0).Should().BeTrue();

        var restore = state.SuspendWelcomeForWalkthrough();
        state.IsWelcomeActive.Should().BeFalse();
        HomeNotificationState.ShouldShowWorkflowGuidance("rename", isNotificationOpen: false, isWalking: true)
            .Should().BeFalse("the tour already has a step counter");
        state.ScopeToMode("episodes");
        state.ScopeToMode("subtitles");

        state.TryBeginWelcome(restore, "rename", loadedFileCount: 0).Should().BeTrue();
        state.BeginWelcomeDismissal().Should().NotBeNull();
        state.SuspendWelcomeForWalkthrough().Should().BeFalse("a dismissed welcome must not return");
    }

    [Fact]
    public void Welcome_WorkflowStart_ConsumesWelcomeAndRestoresGuidance()
    {
        var state = new HomeNotificationState();
        state.TryBeginWelcome(isFirstRun: true, "rename", loadedFileCount: 0)
            .Should().BeTrue();

        HomeNotificationState.ShouldShowWorkflowGuidance("rename", isNotificationOpen: true)
            .Should().BeFalse();
        state.ConsumeForWorkflowStart(loadedFileCount: 1).Should().BeTrue();
        HomeNotificationState.ShouldShowWorkflowGuidance("rename", isNotificationOpen: false)
            .Should().BeTrue();
        state.TryBeginWelcome(isFirstRun: true, "rename", loadedFileCount: 1)
            .Should().BeFalse();
    }

    [Fact]
    public void Welcome_OperationError_TakesPriorityWithoutReopeningOnReturn()
    {
        var state = new HomeNotificationState();
        state.TryBeginWelcome(isFirstRun: true, "rename", loadedFileCount: 0)
            .Should().BeTrue();

        state.ConsumeForOperationNotification().Should().BeTrue();
        state.IsWelcomeActive.Should().BeFalse();
        HomeNotificationState.ShouldShowWorkflowGuidance("rename", isNotificationOpen: true)
            .Should().BeFalse();
        state.TryBeginWelcome(isFirstRun: true, "rename", loadedFileCount: 0)
            .Should().BeFalse("an operation notification has displaced the welcome");
    }

    [Fact]
    public void Guidance_IsScopedToRename()
    {
        HomeNotificationState.ShouldShowWorkflowGuidance("rename", isNotificationOpen: false)
            .Should().BeTrue();
        HomeNotificationState.ShouldShowWorkflowGuidance("filter", isNotificationOpen: false)
            .Should().BeFalse();
    }

    [Fact]
    public async Task WelcomeDismissal_LatePersistenceFailureAfterOperation_DoesNotReportWarning()
    {
        var state = BeginWelcome();
        var dismissal = state.BeginWelcomeDismissal();
        dismissal.Should().NotBeNull();
        var persistence = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var completion = state.PersistWelcomeDismissalAsync(
            dismissal!.Value,
            async () =>
            {
                await persistence.Task;
                throw new SettingsPersistenceException("save failed");
            });
        completion.IsCompleted.Should().BeFalse();

        state.ConsumeForOperationNotification().Should().BeFalse(
            "the welcome was already dismissed, but the operation still supersedes its save");
        persistence.SetResult();

        var result = await completion;
        result.Failure.Should().BeOfType<SettingsPersistenceException>();
        result.ShouldReportFailure.Should().BeFalse();
        state.IsDismissalCurrent(dismissal.Value).Should().BeFalse();
    }

    [Fact]
    public async Task WelcomeDismissal_LatePersistenceFailureAfterNavigation_DoesNotReportWarning()
    {
        var state = BeginWelcome();
        var dismissal = state.BeginWelcomeDismissal();
        var persistence = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = state.PersistWelcomeDismissalAsync(
            dismissal!.Value,
            async () =>
            {
                await persistence.Task;
                throw new SettingsPersistenceException("save failed");
            });

        state.ScopeToMode("non-rename").Should().BeFalse(
            "the welcome is already consumed, but leaving still invalidates its pending save");
        persistence.SetResult();

        var result = await completion;
        result.ShouldReportFailure.Should().BeFalse();
        state.TryBeginWelcome(isFirstRun: true, "rename", loadedFileCount: 0)
            .Should().BeFalse("cached Back must not replay the welcome");
    }

    [Fact]
    public async Task WelcomeDismissal_CurrentPersistenceFailure_ReportsWarning()
    {
        var state = BeginWelcome();
        var dismissal = state.BeginWelcomeDismissal();

        var result = await state.PersistWelcomeDismissalAsync(
            dismissal!.Value,
            () => throw new SettingsPersistenceException("save failed"));

        result.Failure.Should().BeOfType<SettingsPersistenceException>();
        result.ShouldReportFailure.Should().BeTrue();
    }

    private static HomeNotificationState BeginWelcome()
    {
        var state = new HomeNotificationState();
        state.TryBeginWelcome(isFirstRun: true, "rename", loadedFileCount: 0)
            .Should().BeTrue();
        return state;
    }
}
