using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace MediaMatch.App.Services;

/// <summary>
/// Shows Windows notifications for the watched folder. Registration waits until the first one, so that
/// Windows doesn't list the app under notifications for people who don't watch a folder.
/// </summary>
/// <param name="opened">Runs on a background thread when the user clicks a notification.</param>
internal sealed class FolderWatchNotifier(Action opened, ILogger logger) : IDisposable
{
    private const string Tag = "folder-watch";
    private bool _registered;

    public void Show(string message)
    {
        try
        {
            if (!AppNotificationManager.IsSupported())
                return;
            var manager = AppNotificationManager.Default;
            if (!_registered)
            {
                // The handler has to be there first; otherwise a click starts another copy of the app.
                manager.NotificationInvoked += OnInvoked;
                manager.Register();
                _registered = true;
            }

            // The tag makes a new notification replace the last one instead of piling up.
            manager.Show(new AppNotificationBuilder().AddText(message).SetTag(Tag).BuildNotification());
        }
        catch (Exception ex)
        {
            // The bar in the app shows the same, so a missing notification is no reason to stop.
            logger.LogWarning(ex, "Could not show a Windows notification");
        }
    }

    public void Dispose()
    {
        if (!_registered)
            return;
        try
        {
            AppNotificationManager.Default.Unregister();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not unregister Windows notifications");
        }
    }

    private void OnInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args) => opened();
}
