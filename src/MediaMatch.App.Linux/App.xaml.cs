using MediaMatch.Application.Detection;
using MediaMatch.Application;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Paths;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure;
using MediaMatch.Infrastructure.Http;
using MediaMatch.Infrastructure.Sqlite;
using MediaMatch.Infrastructure.Persistence;
using MediaMatch.Infrastructure.Unix;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Serilog;
using MediaMatch.Commands;
using MediaMatch.App.Linux.Services;

namespace MediaMatch.App.Linux;

/// <summary>
/// Linux application entry point. Mirrors the macOS/Windows App.xaml.cs composition root
/// but uses Unix-specific infrastructure services (AES encryption, POSIX hard links).
/// </summary>
public partial class App : Microsoft.UI.Xaml.Application
{
    private static IServiceProvider _serviceProvider = null!;

    /// <summary>
    /// Gets the main window instance.
    /// </summary>
    public static MainWindow MainWindow { get; private set; } = null!;

    /// <summary>
    /// Resolves a service from the DI container.
    /// </summary>
    public static T GetService<T>() where T : class
        => _serviceProvider.GetRequiredService<T>();

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
        _serviceProvider = ConfigureServices();
        Log.Information("MediaMatch Linux application started");
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new MainWindow();
        MainWindow.Activate();
#if DEBUG
        if (MediaMatch.Uno.PortableHomePageCoordinator.IsNativePickerSmokeEnabled)
        {
            try
            {
                await MediaMatch.Uno.PortableHomePageCoordinator.RunNativePickerSmokeAsync(
                    _serviceProvider);
                Environment.ExitCode = 0;
            }
            catch (Exception ex)
            {
                Environment.ExitCode = 1;
                Log.Fatal(ex, "MediaMatch native picker smoke failed");
            }
            finally
            {
                await ExitSmokeAsync();
            }

            return;
        }
#endif

        if (MediaMatch.Uno.PortableHomePageCoordinator.IsRuntimeSmokeEnabled)
        {
            try
            {
                await MediaMatch.Uno.PortableHomePageCoordinator.RunRuntimeSmokeAsync(_serviceProvider);
                Environment.ExitCode = 0;
            }
            catch (Exception ex)
            {
                Environment.ExitCode = 1;
                Log.Fatal(ex, "MediaMatch runtime composition/preview and command smoke failed");
            }
            finally
            {
                await ExitSmokeAsync();
            }

            return;
        }

        var settingsRepo = _serviceProvider.GetRequiredService<ISettingsRepository>();
        if (!settingsRepo.SettingsFileExists())
            MainWindow.NavigateToHome(firstRun: true);
    }

    private static async Task ExitSmokeAsync()
    {
        MainWindow.Close();
        if (_serviceProvider is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync();
        }
        else if (_serviceProvider is IDisposable disposable)
        {
            disposable.Dispose();
        }

        Microsoft.UI.Xaml.Application.Current.Exit();
    }

    private static IServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();
        var paths = new MediaMatchPaths();
        services.AddSingleton(paths);

        // Logging via Serilog
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Console()
            .WriteTo.File(
                Path.Combine(paths.LogDirectory, "mediamatch-.log"),
                rollingInterval: RollingInterval.Day)
            .CreateLogger();

        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddSerilog(dispose: true);
        });

        // Unix-specific infrastructure (AES encryption, POSIX hard links)
        services.AddUnixInfrastructure();

        // Settings persistence (uses AesFileEncryption via DI)
        var encryption = services.BuildServiceProvider().GetRequiredService<ISettingsEncryption>();
        var credentialStore = new FileSecureCredentialStore(
            encryption,
            paths.SettingsDirectory,
            onRecoveryWarning: warning =>
                Log.Warning("{CredentialStoreRecovery}", warning));
        var settingsRepo = new SettingsRepository(
            encryption,
            paths.SettingsDirectory,
            credentialStore: credentialStore);
        services.AddSingleton<ISecureCredentialStore>(credentialStore);
        services.AddSingleton<ISettingsRepository>(settingsRepo);

        // Load persisted settings
        var savedSettings = settingsRepo.SettingsFileExists()
            ? settingsRepo.LoadAsync().GetAwaiter().GetResult()
            : new AppSettings();

        var apiConfig = new ApiConfiguration
        {
            TmdbApiKey = savedSettings.ApiKeys.TmdbApiKey,
            OmdbApiKey = savedSettings.ApiKeys.OmdbApiKey,
            TvdbApiKey = savedSettings.ApiKeys.TvdbApiKey,
            TvdbPin = savedSettings.ApiKeys.TvdbPin,
            CacheTtlMinutes = savedSettings.CacheDurationMinutes
        };

        // Register shared infrastructure services, then restore the Unix
        // implementations so platform services are not shadowed by the Windows defaults.
        services.AddMediaMatchInfrastructure(
            apiConfig,
            appSettings: savedSettings,
            persistentCacheDirectory: paths.CacheDirectory);
        services.AddMediaMatchSqliteCache(paths.CacheDirectory);
        services.AddMediaMatchLocalImdbIndex(paths.SettingsDirectory);
        services.AddUnixInfrastructure();

        // Application-layer services
        services.AddMediaMatchApplication();
        services.AddSingleton<IExpressionEngine, ScribanExpressionEngine>();
        services.AddSingleton<IMatchingPipeline, MatchingPipeline>();
        services.AddSingleton<IRenamePreviewService, RenamePreviewService>();
        services.AddSingleton<IFileSystem, PhysicalFileSystem>();
        services.AddSingleton<IFileOrganizationService, FileOrganizationService>();
        services.AddSingleton<IBatchOperationService, BatchOperationService>();
        services.AddSingleton<UndoService>();
        services.AddSingleton<IUndoService>(sp => sp.GetRequiredService<UndoService>());
        services.AddSingleton<IUndoJournalService>(sp => sp.GetRequiredService<UndoService>());
        services.AddSingleton<IRenameAuditLog>(new RenameAuditLog(paths.SettingsDirectory));
        services.AddSingleton<MetadataProviderChain>();
        services.AddSingleton<Application.Detection.MusicDetector>();
        services.AddSingleton<IChecksumService, ChecksumService>();
        services.AddSingleton<IMediaInfoService, MediaInfoService>();
        services.AddSingleton<IMediaAnalysisService, MediaAnalysisService>();
        services.AddSingleton<ISubtitleDownloadService, SubtitleDownloadService>();
        services.AddHttpClient("GitHubReleases", client => client.Timeout = TimeSpan.FromSeconds(15))
            .AddTypedClient<IReleaseFeed>(client => new GitHubReleaseFeed(client, userAgentProduct: "MediaMatch-GUI"));
        services.AddSingleton<IDataSourceCatalog, RegisteredDataSourceCatalog>();
        services.AddSingleton<LocalImdbIndexCommandService>();
        services.AddSingleton<ICommandExecutor, ApplicationCommandExecutor>();
        services.AddSingleton<MediaMatchCommandLine>();

        return services.BuildServiceProvider();
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        Log.Fatal(e.Exception, "Unhandled exception");
        var isSmoke = MediaMatch.Uno.PortableHomePageCoordinator.IsRuntimeSmokeEnabled;
#if DEBUG
        isSmoke |= MediaMatch.Uno.PortableHomePageCoordinator.IsNativePickerSmokeEnabled;
#endif
        if (isSmoke)
        {
            Environment.ExitCode = 1;
            e.Handled = false;
            return;
        }

        e.Handled = true;
    }
}
