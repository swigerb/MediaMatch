using MediaMatch.CLI.Infrastructure;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Spectre.Console;

var workingDirectory = Directory.GetCurrentDirectory();
var parsedCommand = MediaMatchCommandLine.ParseConfiguration(
    args,
    workingDirectory,
    Environment.GetEnvironmentVariable);
var jsonRequested = parsedCommand.Output.Format == CommandOutputFormat.Json;
var jsonInvocation = new CliJsonInvocation { Compact = parsedCommand.Output.Compact };
CliJsonOutput.Invocation = jsonInvocation;
if (parsedCommand.Errors.Count > 0)
{
    return await MediaMatchCommandLine
        .WriteConfigurationParseErrorsAsync(
            parsedCommand,
            new CliConsoleOutput(jsonRequested))
        .ConfigureAwait(false);
}

if (parsedCommand.Output.NoStyle)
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
        parsedCommand.Configuration.IgnoreConfiguration,
        configurationPath: parsedCommand.Configuration.ConfigurationPath,
        workingDirectory: workingDirectory,
        environment: Environment.GetEnvironmentVariable)
        .ConfigureAwait(false);
    services.AddSingleton(paths);
    services.AddSingleton(CliCommandExecutor.CreateHostInfo(paths));
    await using var provider = services.BuildServiceProvider();
    var configurationSnapshot = provider.GetRequiredService<CommandConfigurationSnapshot>();
    var effectiveOutput = CommandDefaultsMerger.ApplyOutput(
        parsedCommand.Output,
        configurationSnapshot
            .Settings
            .CommandDefaults,
        parsedCommand.ExplicitOptions);
    jsonRequested = effectiveOutput.Format == CommandOutputFormat.Json;
    jsonInvocation.Compact = jsonRequested && effectiveOutput.Compact;
    if (effectiveOutput.NoStyle)
        AnsiConsole.Profile.Capabilities.Ansi = false;
    var dataSources = new RegisteredDataSourceCatalog(
        provider.GetServices<IMovieProvider>(),
        provider.GetServices<IEpisodeProvider>(),
        provider.GetRequiredService<IMediaProviderRegistry>());
    var commandLine = new MediaMatchCommandLine(
        new CliCommandExecutor(
            provider,
            parsedCommand.Configuration,
            Environment.GetEnvironmentVariable),
        dataSources,
        provider.GetRequiredService<ILogger<MediaMatchCommandLine>>())
    {
        EnvironmentVariables = Environment.GetEnvironmentVariable,
        PresetNames = configurationSnapshot.Settings.Presets
            .Select(preset => preset.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl))
            .ToArray(),
        PrepareRequest = request =>
        {
            var mediaDirectory = configurationSnapshot.Settings.CommandDefaults.MediaDirectory;
            var prepared = CommandContextKeys.ApplyMediaDirectory(request, mediaDirectory, out var applied);
            if (applied)
            {
                jsonInvocation.MediaDirectory = mediaDirectory;
                if (effectiveOutput.Format == CommandOutputFormat.Table && !effectiveOutput.Quiet)
                    Console.Error.WriteLine($"No path given; using media_dir from context: {mediaDirectory}");
            }

            return prepared with { Output = effectiveOutput };
        }
    };
    return await commandLine.InvokeAsync(
        args,
        new CliConsoleOutput(jsonRequested),
        new CliCommandInteraction(),
        workingDirectory).ConfigureAwait(false);
}
catch (OperationCanceledException)
{
    const string message = "The command was cancelled.";
    Log.Warning(message);
    if (jsonRequested)
        CliJsonOutput.Write(
            parsedCommand.Command,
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
            parsedCommand.Command,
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
