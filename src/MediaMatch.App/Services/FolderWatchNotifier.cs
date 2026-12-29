using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace MediaMatch.App.Services;

/// <summary>
/// Shows Windows notifications for the watched folder. Registration waits until this window watches, so that
/// Windows doesn't list the app under notifications for people who don't watch a folder.
/// </summary>
/// <param name="opened">Runs on a background thread when the user clicks a notification.</param>
internal sealed class FolderWatchNotifier(Action opened, ILogger logger) : IDisposable
{
    private const string Tag = "folder-watch";
    private bool _registered;

    /// <summary>
    /// Takes the clicks on notifications, also on those from an earlier run. Without this, a click on one of
    /// them starts another copy of the app.
    /// </summary>
    public void Listen()
    {
        if (_registered)
            return;
        try
        {
            if (!AppNotificationManager.IsSupported())
                return;
            var manager = AppNotificationManager.Default;
            // The handler has to be there first; otherwise a click still starts another copy.
            manager.NotificationInvoked += OnInvoked;
            Register(manager);
            _registered = true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not register for Windows notifications");
        }
    }

    public void Show(string message)
    {
        Listen();
        if (!_registered)
            return;
        try
        {
            // The tag makes a new notification replace the last one instead of piling up.
            AppNotificationManager.Default.Show(new AppNotificationBuilder().AddText(message).SetTag(Tag).BuildNotification());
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

    private void Register(AppNotificationManager manager)
    {
#if !MEDIAMATCH_STORE
        // Without a package, Windows would list the app under the name of its program file.
        try
        {
            manager.Register("Media Match", new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "StoreLogo.png")));
            return;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not give Windows the name for notifications");
        }
#endif
        manager.Register();
    }

    private void OnInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args) => opened();
}
