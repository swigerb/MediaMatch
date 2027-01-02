using MediaMatch.Core.Configuration;

namespace MediaMatch.App.Services;

internal readonly record struct HomeWelcomeDismissal(long Id);

internal readonly record struct HomeWelcomePersistenceResult(
    SettingsPersistenceException? Failure,
    bool ShouldReportFailure);

/// <summary>Scopes the one-time welcome to the Rename workflow for the current cached session.</summary>
internal sealed class HomeNotificationState
{
    public bool IsWelcomeActive { get; private set; }

    public bool TryBeginWelcome(bool isFirstRun, string mode, int loadedFileCount)
    {
        if (!isFirstRun ||
            !string.Equals(mode, "rename", StringComparison.Ordinal) ||
            loadedFileCount > 0 ||
            _welcomeConsumed)
        {
            return false;
        }

        IsWelcomeActive = true;
        return true;
    }

    // Tour navigation is temporary. Do not consume the welcome as a user navigation would.
    public bool SuspendWelcomeForWalkthrough()
    {
        var wasActive = IsWelcomeActive;
        IsWelcomeActive = false;
        return wasActive;
    }

    public bool ScopeToMode(string mode)
    {
        if (string.Equals(mode, "rename", StringComparison.Ordinal))
            return false;

        InvalidatePendingDismissal();
        if (!IsWelcomeActive)
            return false;

        ConsumeWelcome();
        return true;
    }

    public bool ConsumeForWorkflowStart(int loadedFileCount)
    {
        if (loadedFileCount <= 0)
            return false;

        InvalidatePendingDismissal();
        if (!IsWelcomeActive)
            return false;

        ConsumeWelcome();
        return true;
    }

    public bool ConsumeForOperationNotification()
    {
        InvalidatePendingDismissal();
        if (!IsWelcomeActive)
            return false;

        ConsumeWelcome();
        return true;
    }

    public HomeWelcomeDismissal? BeginWelcomeDismissal()
    {
        if (!IsWelcomeActive)
            return null;

        ConsumeWelcome();
        var dismissal = new HomeWelcomeDismissal(++_dismissalSequence);
        _pendingDismissal = dismissal;
        return dismissal;
    }

    public bool IsDismissalCurrent(HomeWelcomeDismissal dismissal) =>
        _pendingDismissal == dismissal;

    public async Task<HomeWelcomePersistenceResult> PersistWelcomeDismissalAsync(
        HomeWelcomeDismissal dismissal,
        Func<Task> persistence)
    {
        try
        {
            await persistence();
        }
        catch (SettingsPersistenceException ex)
        {
            return new HomeWelcomePersistenceResult(
                ex,
                IsDismissalCurrent(dismissal));
        }

        return new HomeWelcomePersistenceResult(null, false);
    }

    public static bool ShouldShowWorkflowGuidance(string mode, bool isNotificationOpen, bool isWalking = false) =>
        string.Equals(mode, "rename", StringComparison.Ordinal) &&
        !isNotificationOpen && !isWalking;

    private bool _welcomeConsumed;
    private long _dismissalSequence;
    private HomeWelcomeDismissal? _pendingDismissal;

    private void InvalidatePendingDismissal() =>
        _pendingDismissal = null;

    private void ConsumeWelcome()
    {
        IsWelcomeActive = false;
        _welcomeConsumed = true;
    }
}
