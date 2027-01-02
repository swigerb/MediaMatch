using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Paths;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Observability;
using MediaMatch.Infrastructure.Persistence;
using MediaMatch.Infrastructure.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Windowing;
using Serilog;

namespace MediaMatch.App;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Microsoft.UI.Xaml.Application
{
    private static IServiceProvider _serviceProvider = null!;
    private static ThemeSettings? _themeSettings;
    private static FolderWatchNotifier? _folderWatchNotifier;
    private static readonly SettingsCloseFlushGate _settingsCloseFlushGate = new();

    /// <summary>
    /// Gets the main window instance for HWND access (folder pickers, etc.).
    /// </summary>
    public static MainWindow MainWindow { get; private set; } = null!;

    internal static bool IsHighContrastEnabled => _themeSettings?.HighContrast ?? false;

    /// <summary>
    /// Resolves a service from the DI container.
    /// </summary>
    public static T GetService<T>() where T : class
        => _serviceProvider.GetRequiredService<T>();

    public App()
    {
        UnhandledException += OnUnhandledException;
#if DEBUG
        DebugSettings.IsBindingTracingEnabled = true;
        DebugSettings.BindingFailed += (_, args) =>
            Log.Warning("XAML binding failed: {BindingMessage}", SensitiveDataRedactor.RedactText(args.Message));
#else
        // Tracing is on unless it is turned off.
        DebugSettings.IsBindingTracingEnabled = false;
#endif
        Log.Information("Startup phase {StartupPhase}", "XAML resources");
        InitializeComponent();
        Log.Information("Startup phase {StartupPhase}", "Service composition");
        _serviceProvider = ConfigureServices();
        Log.Information("Desktop services configured and validated");
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var startupSettings = _serviceProvider.GetRequiredService<SettingsStartupState>();
        // Set the type scale before any screen exists so everything is created at the saved size.
        TypeRampResources.Apply(startupSettings.LoadFailed ? FontScale.Medium : startupSettings.Settings.FontScale);

        Log.Information("Startup phase {StartupPhase}", "Main window");
        MainWindow = new MainWindow();
        MainWindow.AppWindow.Closing += OnMainWindowClosing;
        MainWindow.Closed += OnMainWindowClosed;
        MainWindow.Activate();
        var backgroundStart = IsStartedByWindows();
        if (backgroundStart)
            MainWindow.Minimize();
        _themeSettings = ThemeSettings.CreateForWindowId(MainWindow.AppWindow.Id);
        _themeSettings.Changed += OnThemeSettingsChanged;

        string initialPage;
        if (startupSettings.LoadFailed)
        {
            Log.Warning(
                startupSettings.LoadError,
                "Settings could not be loaded at startup; opening settings for recovery");
            MainWindow.NavigateToSettings();
            initialPage = "Settings recovery";
        }
        else
        {
            ApplySavedAppearance(startupSettings.Settings);

            var settingsRepo = _serviceProvider.GetRequiredService<ISettingsRepository>();
            var settingsExist = settingsRepo.SettingsFileExists();
            if (startupSettings.CredentialRecoveryOccurred)
            {
                MainWindow.NavigateToSettings();
                initialPage = "Settings credential recovery";
            }
            else if (!backgroundStart && !IsOpenedByNotification() &&
                Environment.GetCommandLineArgs() is not [_, "--explorer", ..] &&
                WalkthroughStartup.ShouldStart(settingsExist, startupSettings.Settings.HasSeenWalkthrough,
                    Environment.GetEnvironmentVariable, AppContext.TryGetSwitch("MediaMatch.UxCapture", out var capture) && capture))
            {
                MainWindow.NavigateToHome(firstRun: !settingsExist);
                MainWindow.OfferWalkthroughAfterSplash();
                initialPage = "Rename walkthrough";
            }
            else if (!settingsExist)
            {
                MainWindow.NavigateToHome(firstRun: true);
                initialPage = "First-run Rename";
            }
            else
            {
                MainWindow.NavigateToHome();
                initialPage = "Home";
            }
        }

        Log.Information("Startup navigation completed: {InitialPage}", initialPage);
        // Listen for actual theme changes to keep title bar in sync
        if (MainWindow.Content is FrameworkElement rootElement)
        {
            rootElement.ActualThemeChanged += (s, _) =>
            {
                if (s is FrameworkElement fe)
                    SettingsViewModel.UpdateTitleBarColors(fe.ActualTheme);
            };
            SettingsViewModel.UpdateTitleBarColors(rootElement.ActualTheme);
        }

        if (!startupSettings.LoadFailed && !startupSettings.CredentialRecoveryOccurred &&
            Environment.GetCommandLineArgs() is [_, "--explorer", .. var paths])
        {
            // Rename announces a load it watched start and finish; a load that settles before
            // the page subscribes would be silent for screen reader users.
            await MainWindow.WhenCurrentPageLoadedAsync();
            await GetService<HomeViewModel>().AddExplorerSelectionAsync(paths);
        }

        StartFolderWatch();
    }

    // Windows starts the app with this argument when someone clicks a notification while it is closed. For the
    // Store edition it is in Package.appxmanifest; otherwise the Windows App SDK registers it.
    private static bool IsOpenedByNotification() =>
        Environment.GetCommandLineArgs().Skip(1).Any(argument =>
            argument.StartsWith("----AppNotificationActivated", StringComparison.Ordinal));

    private static bool IsStartedByWindows()
    {
#if MEDIAMATCH_STORE
        // After a click on a notification, GetActivatedEventArgs ends the app unless it has registered for
        // notifications. The app does that later, and such a start is never the one at sign-in.
        if (IsOpenedByNotification())
            return false;
        try
        {
            return Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs().Kind ==
                Microsoft.Windows.AppLifecycle.ExtendedActivationKind.StartupTask;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not find out how the app was started");
            return false;
        }
#else
        return Environment.GetCommandLineArgs() is [_, RunKeyStartup.Argument];
#endif
    }

    private static void StartFolderWatch()
    {
        var watch = GetService<FolderWatchService>();
        _folderWatchNotifier = new FolderWatchNotifier(
            () => MainWindow.DispatcherQueue.TryEnqueue(MainWindow.BringToFront),
            GetService<ILogger<FolderWatchNotifier>>());
        // Windows waits for the app to take the click that opened it, even if this window won't watch.
        if (IsOpenedByNotification())
            _folderWatchNotifier.Listen();
        MainWindow.WatchedFiles.Follow(update => MainWindow.DispatcherQueue.TryEnqueue(() => update()));
        // A low priority lets the window finish first.
        watch.WatchingStarted += () => MainWindow.DispatcherQueue.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _folderWatchNotifier?.Listen());
        watch.NewsArrived += news => MainWindow.DispatcherQueue.TryEnqueue(() =>
        {
            if (!MainWindow.IsInForeground)
                _folderWatchNotifier?.Show(WatchedFilesViewModel.Describe(news.Waiting, news.Renamed));
        });
        watch.Start();
    }

    private static void OnThemeSettingsChanged(ThemeSettings sender, object args) =>
        TitleBarThemeRefresh.Dispatch(
            callback => MainWindow.DispatcherQueue.TryEnqueue(() => callback()),
            () =>
            {
                // High contrast changed; a cached page misses it until it is shown again.
                ThemeRefresh.Invalidate();
                if (MainWindow.Content is FrameworkElement rootElement)
                    SettingsViewModel.UpdateTitleBarColors(rootElement.ActualTheme);
            });

    private static void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        MainWindow.AppWindow.Closing -= OnMainWindowClosing;
        if (_themeSettings is not null)
        {
            _themeSettings.Changed -= OnThemeSettingsChanged;
            _themeSettings = null;
        }

        Log.Information("Main window closed");
    }

    private static async void OnMainWindowClosing(
        AppWindow sender,
        AppWindowClosingEventArgs args)
    {
        if (!_settingsCloseFlushGate.ShouldCancelClose)
            return;

        args.Cancel = true;
        if (!_settingsCloseFlushGate.TryBeginFlush())
            return;

        try
        {
            await _serviceProvider
                .GetRequiredService<SettingsPersistenceCoordinator>()
                .FlushAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not finish pending settings saves before closing");
        }
        finally
        {
            await StopFolderWatchAsync();
            _settingsCloseFlushGate.AllowClose();
            MainWindow.Close();
        }
    }

    private static async Task StopFolderWatchAsync()
    {
        try
        {
            _folderWatchNotifier?.Dispose();
            await _serviceProvider.GetRequiredService<FolderWatchService>().DisposeAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not stop watching the folder before closing");
        }
    }

#if !MEDIAMATCH_STORE
    // Closing the window from code skips OnMainWindowClosing, so save here.
    private static async Task CloseForUpdateAsync()
    {
        try
        {
            await _serviceProvider.GetRequiredService<SettingsPersistenceCoordinator>().FlushAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not finish pending settings saves before the update");
        }

        await StopFolderWatchAsync();
        MainWindow.DispatcherQueue.TryEnqueue(() =>
        {
            _settingsCloseFlushGate.AllowClose();
            MainWindow.Close();
        });
    }
#endif

    private static void ApplySavedAppearance(AppSettings settings) =>
        SettingsViewModel.ApplyTheme(settings.ThemeMode);

    private static IServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();
        var paths = new MediaMatchPaths();
        services.AddSingleton(paths);

        // Serilog as the ILoggerFactory backend
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddSerilog(dispose: false);
        });

        // Load persisted settings so API keys flow into provider singletons
        var encryption = new SettingsEncryption();
        var credentialStore = new FileSecureCredentialStore(
            encryption,
            paths.SettingsDirectory,
            onRecoveryWarning: warning =>
                Log.Warning("{CredentialStoreRecovery}", warning));
        var settingsRepo = new SettingsRepository(
            encryption,
            paths.SettingsDirectory,
            credentialStore: credentialStore);
        var startupSettings = SettingsStartupLoader.Load(settingsRepo);
        var savedSettings = startupSettings.Settings;
        if (startupSettings.LoadError is not null)
            Log.Error(startupSettings.LoadError, "Failed to load persisted settings during startup");

        var apiConfig = new ApiConfiguration
        {
            TmdbApiKey = savedSettings.ApiKeys.TmdbApiKey,
            OmdbApiKey = savedSettings.ApiKeys.OmdbApiKey,
            TvdbApiKey = savedSettings.ApiKeys.TvdbApiKey,
            TvdbPin = savedSettings.ApiKeys.TvdbPin,
            CacheTtlMinutes = savedSettings.CacheDurationMinutes
        };

        // Navigation
        services.AddSingleton<NavigationService>();
        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());
        services.AddSingleton<IDialogService>(new DialogService(
            () => MainWindow?.Content as FrameworkElement));

        // Infrastructure (HTTP clients, caching, metadata providers)
        services.AddMediaMatchInfrastructure(
            config: apiConfig,
            appSettings: savedSettings,
            persistentCacheDirectory: paths.CacheDirectory);
        services.AddMediaMatchSqliteCache(paths.CacheDirectory);
        services.AddMediaMatchLocalImdbIndex(paths.SettingsDirectory);

        services.AddDesktopWorkflows();
        services.AddSingleton<IFolderPickerService, FolderPickerService>();
        services.AddTransient<AboutViewModel>();
        services.AddTransient<HelpViewModel>();

#if !MEDIAMATCH_STORE
        services.AddSingleton<ThumbnailService>();
        services.AddSingleton<IExplorerMenu>(ExplorerMenu.ForCurrentApp());
        services.AddSingleton<IStartupRegistration>(RunKeyStartup.ForCurrentApp());
#else
        services.AddSingleton<IStartupRegistration, StoreStartupTask>();
#endif

        // Notification service
        services.AddSingleton<NotificationService>();

        // Settings persistence (re-register the instances we already created)
        services.AddSingleton<ISettingsEncryption>(encryption);
        services.AddSingleton<ISecureCredentialStore>(credentialStore);
        services.AddSingleton<ISettingsRepository>(sp =>
            new CoordinatedSettingsRepository(
                settingsRepo,
                sp.GetRequiredService<SettingsPersistenceCoordinator>()));
        services.AddSingleton(startupSettings);

#if !MEDIAMATCH_STORE
        services.AddHttpClient("GitHubReleases", client => client.Timeout = TimeSpan.FromSeconds(15))
            .AddTypedClient<IReleaseFeed>(client => new GitHubReleaseFeed(client, userAgentProduct: "MediaMatch-GUI"));
        services.AddTransient<IUpdateCheckService, UpdateCheckService>();
        services.AddTransient<UpdateViewModel>();
        services.AddSingleton<IAppUpdater>(sp => new AppUpdater(
            new VerifiedUpdateManager(AppUpdater.CreateSource()),
            sp.GetRequiredService<IMutationBoundary>(),
            isBusy: () => MainWindow.IsCommandRunning || sp.GetRequiredService<HomeViewModel>().ShellIsBusy,
            closeApp: CloseForUpdateAsync,
            logger: sp.GetRequiredService<ILogger<AppUpdater>>()));
#endif

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        SerilogConfig.LogUnhandledException(e.Exception, "XAML");
        Log.CloseAndFlush();
        e.Handled = false;
    }
}
