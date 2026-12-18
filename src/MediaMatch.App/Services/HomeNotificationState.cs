namespace MediaMatch.App.Services;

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

    public bool ScopeToMode(string mode)
    {
        if (!IsWelcomeActive ||
            string.Equals(mode, "rename", StringComparison.Ordinal))
        {
            return false;
        }

        ConsumeWelcome();
        return true;
    }

    public bool ConsumeForWorkflowStart(int loadedFileCount)
    {
        if (!IsWelcomeActive || loadedFileCount <= 0)
            return false;

        ConsumeWelcome();
        return true;
    }

    public bool ConsumeForOperationNotification()
    {
        if (!IsWelcomeActive)
            return false;

        ConsumeWelcome();
        return true;
    }

    public bool ConsumeForDismissal()
    {
        if (!IsWelcomeActive)
            return false;

        ConsumeWelcome();
        return true;
    }

    public static bool ShouldShowWorkflowGuidance(string mode, bool isNotificationOpen) =>
        string.Equals(mode, "rename", StringComparison.Ordinal) &&
        !isNotificationOpen;

    private bool _welcomeConsumed;

    private void ConsumeWelcome()
    {
        IsWelcomeActive = false;
        _welcomeConsumed = true;
    }
}
