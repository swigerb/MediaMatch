using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MediaMatch.App.Services;

internal static class LiveRegionAnnouncer
{
    private static readonly ConditionalWeakTable<
        FrameworkElement,
        LiveRegionAnnouncementPolicy> Policies = new();

    public static void Raise(
        FrameworkElement region,
        string? text,
        Func<AutomationPeer?>? resolveCurrentPeer = null)
    {
        ArgumentNullException.ThrowIfNull(region);
        if (region is InfoBar)
            return;

        var policy = Policies.GetValue(region, static _ => new());
        if (!policy.TryGetAnnouncement(
                IsLoadedAndVisible(region),
                text,
                out _))
        {
            return;
        }

        region.DispatcherQueue.TryEnqueue(() =>
        {
            if (IsLoadedAndVisible(region))
            {
                // A deferred presentation may have been invalidated while queued.
                var peer = resolveCurrentPeer is null
                    ? FrameworkElementAutomationPeer.FromElement(region)
                    : resolveCurrentPeer();
                peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        });
    }

    private static bool IsLoadedAndVisible(FrameworkElement region)
    {
        if (!region.IsLoaded)
            return false;

        for (DependencyObject? current = region;
             current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement { Visibility: Visibility.Collapsed })
                return false;
        }

        return true;
    }
}

