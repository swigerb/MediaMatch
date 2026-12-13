using MediaMatch.CLI.Infrastructure;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Providers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Spectre.Console;

var jsonRequested = CliJsonOutput.IsRequested(args);
if (args.Contains("--no-style", StringComparer.OrdinalIgnoreCase))
    AnsiConsole.Profile.Capabilities.Ansi = false;
var paths = new CliPaths();
Directory.CreateDirectory(paths.LogDirectory);

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .WriteTo.Console(
        outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}",
        theme: Serilog.Sinks.SystemConsole.Themes.AnsiConsoleTheme.Code,
        standardErrorFromLevel: LogEventLevel.Verbose)
    .WriteTo.File(
        Path.Combine(paths.LogDirectory, "mediamatch-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14)
    .CreateLogger();

try
{
    var services = await CliComposition.BuildServicesAsync(
        paths,
        args.Contains("--config-ignore", StringComparer.OrdinalIgnoreCase)).ConfigureAwait(false);
    services.AddSingleton(paths);
    await using var provider = services.BuildServiceProvider();
    var dataSources = new RegisteredDataSourceCatalog(
        provider.GetServices<IMovieProvider>(),
        provider.GetServices<IEpisodeProvider>());
    var commandLine = new MediaMatchCommandLine(
        new CliCommandExecutor(provider),
        dataSources,
        provider.GetRequiredService<ILogger<MediaMatchCommandLine>>());
    return await commandLine.InvokeAsync(
        args,
        new CliConsoleOutput(jsonRequested),
        new CliCommandInteraction(),
        Directory.GetCurrentDirectory()).ConfigureAwait(false);
}
catch (OperationCanceledException)
{
    const string message = "The command was cancelled.";
    Log.Warning(message);
    if (jsonRequested)
        CliJsonOutput.Write(
            args.FirstOrDefault() ?? "mediamatch",
            "cancelled",
            MediaMatchExitCodes.Cancelled,
            errors: [message]);
    else
        Console.Error.WriteLine($"Error: {message}");
    return MediaMatchExitCodes.Cancelled;
}
catch (SettingsPersistenceException ex)
{
    return WriteFailure(
        ex,
        MediaMatchExitCodes.UsageOrConfiguration);
}
catch (Exception ex)
{
    return WriteFailure(
        ex,
        MediaMatchExitCodes.OperationalFailure);
}
finally
{
    await Log.CloseAndFlushAsync().ConfigureAwait(false);
}

int WriteFailure(Exception ex, int exitCode)
{
    var message = SanitizeExceptionMessage(ex.Message, args);
    Log.Error("CLI failed: {Error}", message);
    if (jsonRequested)
        CliJsonOutput.Write(
            args.FirstOrDefault() ?? "mediamatch",
            "error",
            exitCode,
            errors: [message]);
    else
        Console.Error.WriteLine($"Error: {message}");
    return exitCode;
}

static string SanitizeExceptionMessage(string message, string[] commandLine)
{
    if (commandLine.Length >= 4 &&
        commandLine[0].Equals("config", StringComparison.OrdinalIgnoreCase) &&
        commandLine[1].Equals("set", StringComparison.OrdinalIgnoreCase) &&
        CliConfigurationKeys.IsSecret(commandLine[2]) &&
        !string.IsNullOrEmpty(commandLine[3]))
    {
        message = message.Replace(commandLine[3], "****", StringComparison.Ordinal);
    }

    return MediaMatch.Infrastructure.Http.SensitiveDataRedactor.RedactText(message);
}
