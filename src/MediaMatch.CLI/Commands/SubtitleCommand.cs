using System.ComponentModel;
using MediaMatch.Application.Services;
using MediaMatch.CLI.Infrastructure;
using MediaMatch.Commands;
using MediaMatch.Core.Providers;
using Spectre.Console;

namespace MediaMatch.CLI.Commands;

/// <summary>Command settings for the <c>subtitle</c> CLI command.</summary>
internal sealed class SubtitleSettings
{
    /// <summary>Gets or sets the media file to search subtitles for.</summary>
    [Description("Media file to search subtitles for")]
    public required string Path { get; set; }

    /// <summary>Gets or sets the subtitle language code.</summary>
    [Description("Subtitle language code")]
    [DefaultValue("en")]
    public string Language { get; set; } = "en";

    /// <summary>Gets or sets the output format.</summary>
    [Description("Output format: table or json")]
    [DefaultValue("table")]
    public string Format { get; set; } = "table";

    internal bool Quiet { get; set; }

    public CliCommandValidation Validate()
    {
        if (string.IsNullOrWhiteSpace(Path))
            return CliCommandValidation.Error("--path is required");

        var fullPath = System.IO.Path.GetFullPath(Path);
        if (!File.Exists(fullPath))
            return CliCommandValidation.Error($"File not found: {fullPath}");

        if (!Format.Equals("table", StringComparison.OrdinalIgnoreCase) &&
            !Format.Equals("json", StringComparison.OrdinalIgnoreCase))
            return CliCommandValidation.Error("--format must be either table or json");

        if (string.IsNullOrWhiteSpace(Language))
            return CliCommandValidation.Error("--lang cannot be empty");

        return CliCommandValidation.Success();
    }
}

/// <summary>Searches configured providers for subtitles.</summary>
internal sealed class SubtitleCommand
{
    private readonly IReadOnlyList<ISubtitleProvider> _providers;
    private readonly IProviderFailureDiagnostics? _failureDiagnostics;

    /// <summary>Initializes the command with registered subtitle providers.</summary>
    public SubtitleCommand(
        IEnumerable<ISubtitleProvider> providers,
        IProviderFailureDiagnostics? failureDiagnostics = null)
    {
        _providers = providers.ToList();
        _failureDiagnostics = failureDiagnostics;
    }

    public async Task<int> ExecuteAsync(
        object? context,
        SubtitleSettings settings,
        CancellationToken cancellationToken)
    {
        using var failureScope = _failureDiagnostics?.BeginScope();
        var isJson = settings.Format.Equals("json", StringComparison.OrdinalIgnoreCase);
        var configuredProviders = _providers
            .Where(IsAvailable)
            .ToArray();
        if (configuredProviders.Length == 0)
        {
            var message = _providers.Count == 0
                ? "No subtitle providers are registered."
                : "No subtitle provider is configured. Set opensubtitles_api_key with the 'config set' command.";
            return WriteError(isJson, message);
        }

        var allResults = new List<Core.Models.SubtitleDescriptor>();
        var errors = new List<string>();
        var videoPath = Path.GetFullPath(settings.Path);
        var query = Path.GetFileNameWithoutExtension(settings.Path);

        if (isJson || settings.Quiet)
        {
            await SearchAsync(
                configuredProviders,
                videoPath,
                query,
                settings.Language,
                allResults,
                errors,
                cancellationToken,
                status: null).ConfigureAwait(false);
        }
        else
        {
            await AnsiConsole.Status()
                .StartAsync("Searching subtitle providers", async status =>
                    await SearchAsync(
                        configuredProviders,
                        videoPath,
                        query,
                        settings.Language,
                        allResults,
                        errors,
                        cancellationToken,
                        status).ConfigureAwait(false))
                .ConfigureAwait(false);
        }

        var providerErrors = failureScope?.Failures
            .Select(failure => failure.Message)
            .ToArray() ?? [];
        var hasConfigurationFailure = failureScope?.Failures.Any(
            failure => failure.IsConfigurationOrAvailabilityFailure) == true;
        foreach (var providerError in providerErrors)
        {
            if (!errors.Contains(providerError, StringComparer.Ordinal))
                errors.Add(providerError);
        }

        var warnings = ProviderSkipNotice.GetWarnings(failureScope);
        if (isJson)
        {
            var items = allResults
                .OrderByDescending(subtitle => subtitle.IsExactMatch)
                .ThenByDescending(subtitle => subtitle.Downloads ?? 0)
                .Select(CommandSubtitleItem.Create)
                .ToArray();
            var status = errors.Count == 0
                ? "success"
                : items.Length == 0 ? "error" : "partial";
            CliJsonOutput.Write(
                "subtitle",
                status,
                hasConfigurationFailure
                    ? CliExitCodes.UsageOrConfiguration
                    : errors.Count == 0
                        ? CliExitCodes.Success
                        : CliExitCodes.Failure,
                items,
                errors,
                warnings: warnings);
        }
        else
        {
            if (allResults.Count == 0 && errors.Count == 0 && !settings.Quiet)
            {
                AnsiConsole.MarkupLine("[yellow]No subtitles found.[/]");
            }
            else if (allResults.Count > 0)
            {
                RenderTable(allResults);
                if (!settings.Quiet)
                    AnsiConsole.MarkupLine($"\n[green]{allResults.Count} subtitle(s) found.[/]");
            }

            CliConsoleOutput.WriteWarnings(warnings);
            foreach (var error in errors)
                Console.Error.WriteLine($"Error: {error}");
        }

        return hasConfigurationFailure
            ? CliExitCodes.UsageOrConfiguration
            : errors.Count == 0
                ? CliExitCodes.Success
                : CliExitCodes.Failure;
    }

    internal static bool IsAvailable(ISubtitleProvider provider) => provider.IsAvailable;

    private static async Task SearchAsync(
        IEnumerable<ISubtitleProvider> providers,
        string videoPath,
        string query,
        string language,
        ICollection<Core.Models.SubtitleDescriptor> results,
        ICollection<string> errors,
        CancellationToken cancellationToken,
        StatusContext? status)
    {
        foreach (var provider in providers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (status is not null)
                status.Status = $"Searching {Markup.Escape(provider.Name)}";

            try
            {
                var found = await SubtitleSearch
                    .SearchAsync(provider, videoPath, query, language, cancellationToken)
                    .ConfigureAwait(false);
                foreach (var subtitle in found)
                    results.Add(subtitle);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add(
                    $"{provider.Name}: {MediaMatch.Infrastructure.Http.SensitiveDataRedactor.RedactText(ex.Message)}");
            }
        }
    }

    private static int WriteError(bool json, string message)
    {
        if (json)
            CliJsonOutput.WriteError("subtitle", message);
        else
            Console.Error.WriteLine($"Error: {message}");
        return CliExitCodes.UsageOrConfiguration;
    }

    private static void RenderTable(
        IEnumerable<Core.Models.SubtitleDescriptor> subtitles)
    {
        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("[bold]Name[/]")
            .AddColumn("[bold]Match[/]")
            .AddColumn("[bold]Language[/]")
            .AddColumn("[bold]Format[/]")
            .AddColumn("[bold]Provider[/]")
            .AddColumn("[bold]File ID[/]")
            .AddColumn("[bold]Downloads[/]");

        foreach (var subtitle in subtitles
                     .OrderByDescending(item => item.IsExactMatch)
                     .ThenByDescending(item => item.Downloads ?? 0))
        {
            table.AddRow(
                Markup.Escape(subtitle.Name),
                subtitle.IsExactMatch ? "Exact" : "Name",
                Markup.Escape(subtitle.Language),
                subtitle.Format.ToString(),
                Markup.Escape(subtitle.ProviderName ?? "-"),
                CommandSubtitleItem.Create(subtitle).FileId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-",
                subtitle.Downloads?.ToString("N0") ?? "-");
        }

        AnsiConsole.Write(table);
    }
}
