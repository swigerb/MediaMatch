using MediaMatch.CLI.Commands;
using MediaMatch.CLI.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Events;
using Spectre.Console.Cli;

var jsonRequested = CliJsonOutput.IsRequested(args);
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
    var services = await CliComposition.BuildServicesAsync(paths).ConfigureAwait(false);
    services.AddSingleton(paths);

    var registrar = new TypeRegistrar(services);
    var app = new CommandApp(registrar);

    app.Configure(config =>
    {
        config.PropagateExceptions();
        config.UseStrictParsing();
        config.SetApplicationName("mediamatch");
        config.SetApplicationVersion("0.3.0");

        config.AddCommand<MatchCommand>("match")
            .WithDescription("Detect media type for files in a path")
            .WithExample("match", "--path", @"C:\TV Shows", "--recursive");

        config.AddCommand<RenameCommand>("rename")
            .WithDescription("Rename or organize media files using metadata lookup")
            .WithExample("rename", "--path", @"C:\TV Shows", "--dry-run")
            .WithExample("rename", "--path", ".", "--pattern", "{n} ({y})");

        config.AddBranch("config", cfg =>
        {
            cfg.SetDescription("Manage shared MediaMatch configuration");
            cfg.AddCommand<ConfigSetCommand>("set")
                .WithDescription("Set a typed configuration value");
            cfg.AddCommand<ConfigGetCommand>("get")
                .WithDescription("Read a configuration value, masking secrets");
            cfg.AddCommand<ConfigListCommand>("list")
                .WithDescription("List typed configuration values");
            cfg.AddCommand<ConfigCheckCommand>("check")
                .WithDescription("Check effective provider configuration without network calls");
            cfg.AddBranch("recovery", recovery =>
            {
                recovery.SetDescription("Inspect encrypted legacy configuration recovery files");
                recovery.AddCommand<ConfigRecoveryShowCommand>("show")
                    .WithDescription("Show retained legacy values without restoring them");
            });
        });

        config.AddCommand<SubtitleCommand>("subtitle")
            .WithDescription("Search configured providers for subtitles")
            .WithExample("subtitle", "--path", "movie.mkv", "--lang", "en");

        config.AddBranch("cache", cache =>
        {
            cache.SetDescription("Manage the shared metadata cache");
            cache.AddCommand<CacheClearCommand>("clear")
                .WithDescription("Clear memory and persistent metadata cache entries");
        });
    });

    return await app.RunAsync(args).ConfigureAwait(false);
}
catch (Exception ex)
{
    var message = SanitizeExceptionMessage(ex.Message, args);
    Log.Error("CLI failed: {Error}", message);
    if (jsonRequested)
        CliJsonOutput.WriteError(args.FirstOrDefault() ?? "mediamatch", message);
    else
        Console.Error.WriteLine($"Error: {message}");
    return CliExitCodes.UsageOrConfiguration;
}
finally
{
    await Log.CloseAndFlushAsync().ConfigureAwait(false);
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
