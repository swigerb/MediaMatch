using System.Runtime.InteropServices;
#if !MEDIAMATCH_STORE
using MediaMatch.App.Services;
#endif
using MediaMatch.Infrastructure.Observability;
using Microsoft.UI.Dispatching;
using Serilog;
#if !MEDIAMATCH_STORE
using Velopack;
#endif

namespace MediaMatch.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
#if MEDIAMATCH_UX_CAPTURE
        if (!UxCaptureProfile.Confirm())
            return 1;
#endif
#if !MEDIAMATCH_STORE
        VelopackApp.Build()
            .OnAfterInstallFastCallback(_ => TryUpdateExplorerMenu(menu => menu.OnInstalledOrUpdated()))
            .OnAfterUpdateFastCallback(_ => TryUpdateExplorerMenu(menu => menu.OnUpdated(VelopackStartup.IsPortable)))
            .OnBeforeUninstallFastCallback(_ =>
            {
                TryUpdateExplorerMenu(menu => menu.OnUninstalling());
                TryRemoveStartup();
            })
            // A second window could otherwise install a downloaded update and end the first one.
            .SetAutoApplyOnStartup(false)
            .Run();
        return VelopackStartup.ContinueAfterDispatch(args, RunApplication);
#else
        return RunApplication();
#endif
    }

#if !MEDIAMATCH_STORE
    private static void TryUpdateExplorerMenu(Action<ExplorerMenu> update)
    {
        try
        {
            update(ExplorerMenu.ForCurrentApp());
        }
        catch (Exception)
        {
            // The menu is optional: never fail an install or uninstall over it. Settings shows its real state.
        }
    }
#endif

#if !MEDIAMATCH_STORE
    private static void TryRemoveStartup()
    {
        try
        {
            RunKeyStartup.ForCurrentApp().Remove();
        }
        catch (Exception)
        {
            // Windows ignores an entry whose program is gone, so an uninstall must not fail over it.
        }
    }
#endif

    private static int RunApplication()
    {
        var startupPhase = "Logging";
        var exitCode = 0;
        try
        {
            var debugMode = string.Equals(
                Environment.GetEnvironmentVariable("MEDIAMATCH_DEBUG"), "1", StringComparison.Ordinal);
            SerilogConfig.Initialize(enableConsole: false, debugMode: debugMode);
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.ExceptionObject is Exception exception)
                    SerilogConfig.LogUnhandledException(exception, "AppDomain", args.IsTerminating);
                if (args.IsTerminating)
                    Log.CloseAndFlush();
            };
            TaskScheduler.UnobservedTaskException += (_, args) =>
                SerilogConfig.LogUnhandledException(args.Exception, "UnobservedTask", terminating: false);
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                Log.Information("Process exiting with code {ExitCode}", Environment.ExitCode);
                Log.CloseAndFlush();
            };

            Log.Information(
                "Media Match process starting; OS={OperatingSystem}; runtime={Runtime}; architecture={Architecture}; debug={DebugMode}",
                RuntimeInformation.OSDescription,
                RuntimeInformation.FrameworkDescription,
                RuntimeInformation.ProcessArchitecture,
                debugMode);

            startupPhase = "WinRT";
            Log.Information("Startup phase {StartupPhase}", startupPhase);
            WinRT.ComWrappersSupport.InitializeComWrappers();
            startupPhase = "XAML application";
            Log.Information("Startup phase {StartupPhase}", startupPhase);
            Microsoft.UI.Xaml.Application.Start(callbackParams =>
            {
                try
                {
                    var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                    SynchronizationContext.SetSynchronizationContext(context);
                    _ = new App();
                }
                catch (Exception ex)
                {
                    // Persist before WinRT can turn a callback failure into a native fail-fast.
                    SerilogConfig.LogUnhandledException(ex, "XAML initialization callback");
                    Log.CloseAndFlush();
                    throw;
                }
            });
            Log.Information("Application message loop exited normally");
            return 0;
        }
        catch (Exception ex)
        {
            SerilogConfig.LogUnhandledException(ex, startupPhase);
            SerilogConfig.WriteLoggingFailure($"Startup failed during {startupPhase}: {ex}");
            exitCode = 1;
            return exitCode;
        }
        finally
        {
            Log.Information("Process stopping with code {ExitCode}", exitCode);
            Log.CloseAndFlush();
        }
    }
}
