using FluentAssertions;
using MediaMatch.Uno;

namespace MediaMatch.App.Tests.Services;

public sealed class ConsoleNavigationActivationGateTests
{
    [Fact]
    public void TryBeginActivation_AutomationSelectRaisesItemInvokedTwiceInOneTurn_TogglesOnce()
    {
        var dispatcher = new ManualDispatcher();
        var gate = new ConsoleNavigationActivationGate(dispatcher.Enqueue);
        var isConsoleOpen = false;

        // SelectionItem.Select: Invoke() raises ItemInvoked, then the suppressed IsSelected undo raises it again.
        ActivateConsoleItem(gate, ref isConsoleOpen);
        ActivateConsoleItem(gate, ref isConsoleOpen);

        isConsoleOpen.Should().BeTrue();
    }

    [Fact]
    public void TryBeginActivation_AfterDispatcherTurnCompletes_AllowsNextActivationToClose()
    {
        var dispatcher = new ManualDispatcher();
        var gate = new ConsoleNavigationActivationGate(dispatcher.Enqueue);
        var isConsoleOpen = false;

        ActivateConsoleItem(gate, ref isConsoleOpen);
        ActivateConsoleItem(gate, ref isConsoleOpen);
        dispatcher.RunPending();
        ActivateConsoleItem(gate, ref isConsoleOpen);

        isConsoleOpen.Should().BeFalse();
    }

    [Fact]
    public void TryBeginActivation_ReleaseCannotBeQueued_DoesNotSuppressLaterActivations()
    {
        var gate = new ConsoleNavigationActivationGate(_ => false);

        gate.TryBeginActivation().Should().BeTrue();
        gate.TryBeginActivation().Should().BeTrue();
    }

    private static void ActivateConsoleItem(ConsoleNavigationActivationGate gate, ref bool isConsoleOpen)
    {
        if (gate.TryBeginActivation())
            isConsoleOpen = !isConsoleOpen;
    }

    private sealed class ManualDispatcher
    {
        private readonly Queue<Action> _pending = new();

        public bool Enqueue(Action action)
        {
            _pending.Enqueue(action);
            return true;
        }

        public void RunPending()
        {
            while (_pending.TryDequeue(out var action))
                action();
        }
    }
}
