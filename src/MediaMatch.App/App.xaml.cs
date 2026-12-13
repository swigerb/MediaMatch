using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure;
using MediaMatch.Infrastructure.Observability;
using MediaMatch.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Serilog;

namespace MediaMatch.App;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Microsoft.UI.Xaml.Application
{
    private static IServiceProvider _serviceProvider = null!;

    /// <summary>
    /// Gets the main window instance for HWND access (folder pickers, etc.).
    /// </summary>
    public static MainWindow MainWindow { get; private set; } = null!;

    /// <summary>
    /// Resolves a service from the DI container.
    /// </summary>
    public static T GetService<T>() where T : class
        => _serviceProvider.GetRequiredService<T>();

    public App()
    {
        // Initialize Serilog as early as possible
        SerilogConfig.Initialize(enableConsole: true, debugMode: false);

        InitializeComponent();

        // Global unhandled exception handler
        UnhandledException += OnUnhandledException;

        _serviceProvider = ConfigureServices();

        Log.Information("MediaMatch application started");
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new MainWindow();
        MainWindow.Activate();

        // Apply saved theme and font scale
        await ApplySavedAppearanceAsync();

        // On first launch (no settings file), navigate to Settings with welcome banner
        var settingsRepo = _serviceProvider.GetRequiredService<ISettingsRepository>();
        if (!settingsRepo.SettingsFileExists())
        {
            MainWindow.NavigateToSettings(firstRun: true);
        }

        // Listen for actual theme changes to keep title bar in sync
        if (MainWindow.Content is FrameworkElement rootElement)
        {
            rootElement.ActualThemeChanged += (s, _) =>
            {
                if (s is FrameworkElement fe)
                    SettingsViewModel.UpdateTitleBarColors(fe.ActualTheme);
            };
        }

        // Fire-and-forget update check — don't block app launch
        _ = CheckForUpdatesAsync();
    }

    private static async Task ApplySavedAppearanceAsync()
    {
        try
        {
            var settingsRepo = _serviceProvider.GetRequiredService<ISettingsRepository>();
            var settings = await settingsRepo.LoadAsync();

            SettingsViewModel.ApplyTheme(settings.ThemeMode);
            SettingsViewModel.ApplyFontScale(settings.FontScale);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to apply saved appearance settings");
        }
    }

    private static async Task CheckForUpdatesAsync()
    {
        try
        {
            var updateService = _serviceProvider.GetRequiredService<IUpdateCheckService>();
            await updateService.CheckForUpdatesAsync();

            if (updateService.IsUpdateAvailable)
            {
                Log.Information("Update available: v{Version}", updateService.LatestVersion);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Background update check failed");
        }
    }

    private static IServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Serilog as the ILoggerFactory backend
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddSerilog(dispose: true);
        });

        // Load persisted settings so API keys flow into provider singletons
        var encryption = new SettingsEncryption();
        var settingsRepo = new SettingsRepository(encryption);
        // Sync-over-async: DI container setup requires synchronous registration.
        // Safe here because no SynchronizationContext exists yet during startup.
        var savedSettings = settingsRepo.SettingsFileExists()
            ? settingsRepo.LoadAsync().GetAwaiter().GetResult()
            : new AppSettings();

        var apiConfig = new ApiConfiguration
        {
            TmdbApiKey = savedSettings.ApiKeys.TmdbApiKey,
            TvdbApiKey = savedSettings.ApiKeys.TvdbApiKey
        };

        // Navigation
        services.AddSingleton<NavigationService>();
        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());

        // Infrastructure (HTTP clients, caching, metadata providers)
        services.AddMediaMatchInfrastructure(config: apiConfig, appSettings: savedSettings);

        // Application services
        services.AddSingleton<IExpressionEngine, ScribanExpressionEngine>();
        services.AddSingleton<IMatchingPipeline, MatchingPipeline>();
        services.AddSingleton<IRenamePreviewService, RenamePreviewService>();
        services.AddSingleton<IFileSystem, PhysicalFileSystem>();
        services.AddSingleton<IFileOrganizationService, FileOrganizationService>();
        services.AddSingleton<IBatchOperationService, BatchOperationService>();
        services.AddSingleton<UndoService>();
        services.AddSingleton<IUndoService>(sp => sp.GetRequiredService<UndoService>());
        services.AddSingleton<IUndoJournalService>(sp => sp.GetRequiredService<UndoService>());
        services.AddSingleton<MetadataProviderChain>();
        services.AddSingleton<Application.Detection.MusicDetector>();

        // Phase 2/6 services
        services.AddSingleton<IChecksumService, ChecksumService>();
        services.AddSingleton<ISubtitleDownloadService, SubtitleDownloadService>();
        services.AddSingleton<IFolderPickerService, FolderPickerService>();
        services.AddSingleton<IMediaInfoService, MediaInfoService>();
        services.AddSingleton<IMediaAnalysisService, MediaAnalysisService>();

        // ViewModels
        services.AddSingleton<HomeViewModel>(sp => new HomeViewModel(
            sp.GetRequiredService<IBatchOperationService>(),
            sp.GetRequiredService<IUndoService>(),
            sp.GetRequiredService<IMatchingPipeline>(),
            sp.GetRequiredService<ILogger<HomeViewModel>>(),
            sp.GetRequiredService<ISettingsRepository>(),
            sp.GetRequiredService<IRenamePreviewService>()));
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<AboutViewModel>();
        services.AddTransient<HistoryViewModel>();
        services.AddTransient<ExpressionEditorViewModel>();
        services.AddTransient<PresetEditorViewModel>();

        // Mode panel ViewModels
        services.AddTransient<EpisodesPanelViewModel>(sp => new EpisodesPanelViewModel(
            sp.GetService<IEpisodeProvider>(),
            sp.GetRequiredService<ILogger<EpisodesPanelViewModel>>()));
        services.AddTransient<SubtitlePanelViewModel>(sp => new SubtitlePanelViewModel(
            sp.GetService<ISubtitleProvider>(),
            sp.GetRequiredService<ISubtitleDownloadService>(),
            sp.GetRequiredService<IFolderPickerService>(),
            sp.GetRequiredService<ILogger<SubtitlePanelViewModel>>()));
        services.AddTransient<SfvPanelViewModel>(sp => new SfvPanelViewModel(
            sp.GetRequiredService<IChecksumService>(),
            sp.GetRequiredService<ILogger<SfvPanelViewModel>>()));
        services.AddTransient<FilterPanelViewModel>(sp => new FilterPanelViewModel(
            sp.GetRequiredService<IMediaAnalysisService>(),
            sp.GetRequiredService<ILogger<FilterPanelViewModel>>()));
        services.AddTransient<ListPanelViewModel>(sp => new ListPanelViewModel(
            sp.GetRequiredService<IExpressionEngine>(),
            sp.GetRequiredService<ILogger<ListPanelViewModel>>()));
        services.AddTransient<MediaInfoInspectorViewModel>(sp => new MediaInfoInspectorViewModel(
            sp.GetRequiredService<IMediaInfoService>(),
            sp.GetRequiredService<ILogger<MediaInfoInspectorViewModel>>()));

        // Thumbnail service
        services.AddSingleton<ThumbnailService>();

        // Notification service
        services.AddSingleton<NotificationService>();

        // Settings persistence (re-register the instances we already created)
        services.AddSingleton<ISettingsEncryption>(encryption);
        services.AddSingleton<ISettingsRepository>(settingsRepo);

        // Update services
        services.AddSingleton<IUpdateCheckService, UpdateCheckService>();
        services.AddTransient<UpdateViewModel>();

        return services.BuildServiceProvider();
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        Log.Fatal(e.Exception, "Unhandled exception");
        Log.CloseAndFlush();
        e.Handled = true;
    }
}