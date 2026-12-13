using System.Diagnostics;
using System.Reflection;
using MediaMatch.Infrastructure.Http;
using Serilog;
using Serilog.Events;

namespace MediaMatch.Infrastructure.Observability;

/// <summary>
/// Configures Serilog logging for MediaMatch.
/// File sink uses structured JSON with daily rolling and 14-day retention.
/// Console sink uses colored human-readable output for CLI usage.
/// </summary>
public static class SerilogConfig
{
    private const string ConsoleTemplate =
        "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    /// <summary>
    /// Creates a fully configured Serilog <see cref="LoggerConfiguration"/>.
    /// </summary>
    /// <param name="enableConsole">Whether to enable the console sink (for CLI/debug).</param>
    /// <param name="minimumLevel">Minimum log level. Defaults to <see cref="LogEventLevel.Information"/>.</param>
    /// <param name="logDirectory">Optional isolated log destination; defaults to the user's app data.</param>
    /// <returns>A configured <see cref="LoggerConfiguration"/> ready to build.</returns>
    public static LoggerConfiguration CreateConfiguration(
        bool enableConsole = true,
        LogEventLevel minimumLevel = LogEventLevel.Information,
        string? logDirectory = null)
    {
        logDirectory ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MediaMatch",
            "logs");

        var config = new LoggerConfiguration()
            .MinimumLevel.Is(minimumLevel)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("System", LogEventLevel.Warning)
            .Enrich.WithMachineName()
            .Enrich.WithThreadId()
            .Enrich.WithProperty("Application", "MediaMatch")
            .Enrich.WithProperty("ProcessId", Environment.ProcessId)
            .Enrich.WithProperty("RunId", Guid.NewGuid().ToString("N"))
            .Enrich.WithProperty("Version", Assembly.GetEntryAssembly()?
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown")
            .WriteTo.File(
                path: Path.Combine(logDirectory, "mediamatch-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                formatter: new Serilog.Formatting.Json.JsonFormatter(),
                shared: true);

        if (enableConsole)
        {
            config.WriteTo.Console(outputTemplate: ConsoleTemplate);
        }

        // Always wire the in-memory sink for UI log viewer
        config.WriteTo.Sink(InMemoryLogSink.Instance);

        return config;
    }

    /// <summary>
    /// Initializes the global Serilog logger. Call early in app startup.
    /// </summary>
    /// <param name="enableConsole">Whether to enable the console sink.</param>
    /// <param name="debugMode">Whether to lower the minimum level to <see cref="LogEventLevel.Debug"/>.</param>
    public static void Initialize(bool enableConsole = true, bool debugMode = false)
    {
        Serilog.Debugging.SelfLog.Enable(WriteLoggingFailure);
        var level = debugMode ? LogEventLevel.Debug : LogEventLevel.Information;
        Log.Logger = CreateConfiguration(enableConsole, level).CreateLogger();
    }

    /// <summary>Records full exception chains without copying credential assignments into diagnostics.</summary>
    public static void LogUnhandledException(Exception exception, string source, bool terminating = true)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Log.Write(
            terminating ? LogEventLevel.Fatal : LogEventLevel.Error,
            "Unhandled exception in {FailureSource}; terminating={IsTerminating}: {ExceptionDetail}",
            source,
            terminating,
            SensitiveDataRedactor.RedactText(exception.ToString()));
    }

    /// <summary>Retains sink/bootstrap failures even when the primary file logger cannot write.</summary>
    public static void WriteLoggingFailure(string message)
    {
        var safeMessage = $"{DateTimeOffset.UtcNow:O} {SensitiveDataRedactor.RedactText(message)}";
        Trace.TraceError(safeMessage);
        Console.Error.WriteLine(safeMessage);
        try
        {
            var directory = Path.Combine(Path.GetTempPath(), "MediaMatch");
            Directory.CreateDirectory(directory);
            File.AppendAllText(
                Path.Combine(directory, $"logging-failures-{Environment.ProcessId}.log"),
                safeMessage + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not persist fallback diagnostics: {SensitiveDataRedactor.RedactText(ex.Message)}");
        }
    }
}
