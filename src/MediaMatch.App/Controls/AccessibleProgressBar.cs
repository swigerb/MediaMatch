using MediaMatch.App.Services;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Controls;

/// <summary>A progress bar whose busy, paused or error state is spoken as a separate word.</summary>
public sealed partial class AccessibleProgressBar : ProgressBar
{
    protected override AutomationPeer OnCreateAutomationPeer() =>
        new AccessibleProgressBarAutomationPeer(this);

    private sealed partial class AccessibleProgressBarAutomationPeer(AccessibleProgressBar owner)
        : ProgressBarAutomationPeer(owner)
    {
        protected override string GetNameCore() =>
            ProgressBarAccessibleName.Separate(
                base.GetNameCore(),
                AutomationProperties.GetName(Owner));
    }
}
