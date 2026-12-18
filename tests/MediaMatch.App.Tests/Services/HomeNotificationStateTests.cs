using FluentAssertions;
using MediaMatch.App.Services;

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
}
