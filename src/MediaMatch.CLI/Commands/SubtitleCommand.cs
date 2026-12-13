using System.ComponentModel;
using MediaMatch.CLI.Infrastructure;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Providers;
using Spectre.Console;
using Spectre.Console.Cli;

namespace MediaMatch.CLI.Commands;

/// <summary>Command settings for the <c>subtitle</c> CLI command.</summary>
internal sealed class SubtitleSettings : CommandSettings
{
    /// <summary>Gets or sets the media file to search subtitles for.</summary>
    [CommandOption("--path <PATH>")]
    [Description("Media file to search subtitles for")]
    public required string Path { get; set; }

    /// <summary>Gets or sets the subtitle language code.</summary>
    [CommandOption("--lang <LANG>")]
    [Description("Subtitle language code")]
    [DefaultValue("en")]
    public string Language { get; set; } = "en";

    /// <summary>Gets or sets the output format.</summary>
    [CommandOption("--format <FORMAT>")]
    [Description("Output format: table or json")]
    [DefaultValue("table")]
    public string Format { get; set; } = "table";

    public override ValidationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(Path))
            return ValidationResult.Error("--path is required");

        var fullPath = System.IO.Path.GetFullPath(Path);
        if (!File.Exists(fullPath))
            return ValidationResult.Error($"File not found: {fullPath}");

        if (!Format.Equals("table", StringComparison.OrdinalIgnoreCase) &&
            !Format.Equals("json", StringComparison.OrdinalIgnoreCase))
            return ValidationResult.Error("--format must be either table or json");

        if (string.IsNullOrWhiteSpace(Language))
            return ValidationResult.Error("--lang cannot be empty");

        return ValidationResult.Success();
    }
}

/// <summary>Searches configured providers for subtitles.</summary>
internal sealed class SubtitleCommand : AsyncCommand<SubtitleSettings>
{
    private readonly IReadOnlyList<ISubtitleProvider> _providers;

    /// <summary>Initializes the command with registered subtitle providers.</summary>
    public SubtitleCommand(IEnumerable<ISubtitleProvider> providers)
    {
        _providers = providers.ToList();
    }

    protected override async Task<int> ExecuteAsync(
        CommandContext context,
        SubtitleSettings settings,
        CancellationToken cancellationToken)
    {
        var isJson = settings.Format.Equals("json", StringComparison.OrdinalIgnoreCase);
        var configuredProviders = _providers
            .Where(IsConfigured)
            .ToArray();
        if (configuredProviders.Length == 0)
        {
            var message = _providers.Count == 0
                ? "No subtitle providers are registered."
                : "No subtitle provider is configured. Set opensubtitles_api_key with 'mediamatch config set'.";
            return WriteError(isJson, message);
        }

        var allResults = new List<Core.Models.SubtitleDescriptor>();
        var errors = new List<string>();
        var query = Path.GetFileNameWithoutExtension(settings.Path);

        if (isJson)
        {
            await SearchAsync(
                configuredProviders,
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
                        query,
                        settings.Language,
                        allResults,
                        errors,
                        cancellationToken,
                        status).ConfigureAwait(false))
                .ConfigureAwait(false);
        }

        if (isJson)
        {
            var items = allResults
                .OrderByDescending(subtitle => subtitle.Downloads ?? 0)
                .Select(subtitle => new
                {
                    subtitle.Name,
                    subtitle.Language,
                    format = subtitle.Format.ToString(),
                    provider = subtitle.ProviderName,
                    subtitle.Downloads
                })
                .ToArray();
            var status = errors.Count == 0
                ? "success"
                : items.Length == 0 ? "error" : "partial";
            CliJsonOutput.Write(
                "subtitle",
                status,
                errors.Count == 0 ? CliExitCodes.Success : CliExitCodes.Failure,
                items,
                errors);
        }
        else
        {
            if (allResults.Count == 0)
            {
                AnsiConsole.MarkupLine("[yellow]No subtitles found.[/]");
            }
            else
            {
                RenderTable(allResults);
                AnsiConsole.MarkupLine($"\n[green]{allResults.Count} subtitle(s) found.[/]");
            }

            foreach (var error in errors)
                Console.Error.WriteLine($"Error: {error}");
        }

        return errors.Count == 0 ? CliExitCodes.Success : CliExitCodes.Failure;
    }

    private static bool IsConfigured(ISubtitleProvider provider) =>
        provider is not OpenSubtitlesProvider openSubtitles || openSubtitles.IsConfigured;

    private static async Task SearchAsync(
        IEnumerable<ISubtitleProvider> providers,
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
                var found = await provider
                    .SearchAsync(query, language, cancellationToken)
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
            .AddColumn("[bold]Language[/]")
            .AddColumn("[bold]Format[/]")
            .AddColumn("[bold]Provider[/]")
            .AddColumn("[bold]Downloads[/]");

        foreach (var subtitle in subtitles.OrderByDescending(item => item.Downloads ?? 0))
        {
            table.AddRow(
                Markup.Escape(subtitle.Name),
                Markup.Escape(subtitle.Language),
                subtitle.Format.ToString(),
                Markup.Escape(subtitle.ProviderName ?? "-"),
                subtitle.Downloads?.ToString("N0") ?? "-");
        }

        AnsiConsole.Write(table);
    }
}
