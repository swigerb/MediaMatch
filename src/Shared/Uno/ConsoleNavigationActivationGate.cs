namespace MediaMatch.Uno;

/// <summary>
/// Collapses the duplicate <c>ItemInvoked</c> notifications NavigationView raises for one activation
/// of a <c>SelectsOnInvoked="False"</c> item. A UI Automation <c>SelectionItem.Select</c> first invokes
/// the item and then sets <c>IsSelected</c>, whose suppressed-selection undo raises <c>ItemInvoked</c>
/// again in the same dispatcher turn; without this gate the console toggles open and immediately closed.
/// </summary>
internal sealed class ConsoleNavigationActivationGate
{
    private readonly Func<Action, bool> _scheduleRelease;
    private bool _isActivationPending;

    /// <param name="scheduleRelease">
    /// Queues the release callback to run after the current dispatcher turn and returns whether it was queued.
    /// </param>
    public ConsoleNavigationActivationGate(Func<Action, bool> scheduleRelease) =>
        _scheduleRelease = scheduleRelease ?? throw new ArgumentNullException(nameof(scheduleRelease));

    public bool TryBeginActivation()
    {
        if (_isActivationPending)
            return false;

        _isActivationPending = true;
        if (!_scheduleRelease(Release))
            _isActivationPending = false;

        return true;
    }

    private void Release() => _isActivationPending = false;
}
