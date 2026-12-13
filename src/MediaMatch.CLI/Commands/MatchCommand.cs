using System.ComponentModel;
using MediaMatch.CLI.Infrastructure;
using MediaMatch.Core.Services;
using Spectre.Console;
using Spectre.Console.Cli;

namespace MediaMatch.CLI.Commands;

/// <summary>Command settings for the <c>match</c> CLI command.</summary>
internal sealed class MatchSettings : CommandSettings
{
    /// <summary>Gets or sets one or more paths to scan.</summary>
    [CommandOption("--path <PATH>")]
    [Description("Directory or file to scan; repeat for multiple paths")]
    public string[] Paths { get; set; } = [];

    /// <summary>Gets or sets whether to scan subdirectories recursively.</summary>
    [CommandOption("--recursive")]
    [Description("Scan subdirectories recursively")]
    public bool Recursive { get; set; }

    /// <summary>Gets or sets the output format.</summary>
    [CommandOption("--format <FORMAT>")]
    [Description("Output format: table or json")]
    [DefaultValue("table")]
    public string Format { get; set; } = "table";

    public override ValidationResult Validate()
    {
        if (Paths.Length == 0)
            return ValidationResult.Error("--path is required");

        foreach (var path in Paths)
        {
            if (string.IsNullOrWhiteSpace(path))
                return ValidationResult.Error("--path cannot be empty");

            var fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
                return ValidationResult.Error($"Path not found: {fullPath}");
        }

        if (!Format.Equals("table", StringComparison.OrdinalIgnoreCase) &&
            !Format.Equals("json", StringComparison.OrdinalIgnoreCase))
            return ValidationResult.Error("--format must be either table or json");

        return ValidationResult.Success();
    }
}

/// <summary>Detects media type for files in one or more paths.</summary>
internal sealed class MatchCommand : AsyncCommand<MatchSettings>
{
    private readonly IMediaAnalysisService _analysisService;

    /// <summary>Initializes the command.</summary>
    public MatchCommand(IMediaAnalysisService analysisService)
    {
        _analysisService = analysisService;
    }

    protected override async Task<int> ExecuteAsync(
        CommandContext context,
        MatchSettings settings,
        CancellationToken cancellationToken)
    {
        var isJson = settings.Format.Equals("json", StringComparison.OrdinalIgnoreCase);
        var files = MediaFileScanner.ScanMany(
            settings.Paths.Select(Path.GetFullPath),
            settings.Recursive);

        if (files.Count == 0)
        {
            if (isJson)
            {
                CliJsonOutput.Write(
                    "match",
                    "success",
                    CliExitCodes.Success,
                    Array.Empty<object>(),
                    message: "No media files found.");
            }
            else
            {
                AnsiConsole.MarkupLine("[yellow]No media files found.[/]");
            }

            return CliExitCodes.Success;
        }

        var results = new List<MediaAnalysisResult>(files.Count);
        if (isJson)
        {
            foreach (var file in files)
                results.Add(await _analysisService.AnalyzeAsync(file, cancellationToken).ConfigureAwait(false));
        }
        else
        {
            await AnsiConsole.Status()
                .StartAsync("Analyzing media files", async status =>
                {
                    foreach (var file in files)
                    {
                        status.Status = $"Analyzing {Markup.Escape(Path.GetFileName(file))}";
                        results.Add(await _analysisService
                            .AnalyzeAsync(file, cancellationToken)
                            .ConfigureAwait(false));
                    }
                }).ConfigureAwait(false);
        }

        if (isJson)
            WriteJson(results);
        else
            RenderTable(results);

        return CliExitCodes.Success;
    }

    private static void RenderTable(List<MediaAnalysisResult> results)
    {
        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("[bold]Filename[/]")
            .AddColumn("[bold]Type[/]")
            .AddColumn("[bold]Confidence[/]")
            .AddColumn("[bold]Title[/]")
            .AddColumn("[bold]Season[/]")
            .AddColumn("[bold]Episode[/]")
            .AddColumn("[bold]Year[/]");

        foreach (var result in results)
        {
            var confidenceColor = result.Confidence >= 0.7f
                ? "green"
                : result.Confidence >= 0.4f ? "yellow" : "red";
            table.AddRow(
                Markup.Escape(Path.GetFileName(result.FilePath)),
                result.MediaType.ToString(),
                $"[{confidenceColor}]{result.Confidence:P0}[/]",
                Markup.Escape(result.CleanTitle ?? "-"),
                result.Season?.ToString() ?? "-",
                result.Episode?.ToString() ?? "-",
                result.Year?.ToString() ?? "-");
        }

        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine($"\n[grey]Analyzed {results.Count} file(s).[/]");
    }

    private static void WriteJson(List<MediaAnalysisResult> results)
    {
        var items = results.Select(result => new
        {
            file = result.FilePath,
            type = result.MediaType.ToString(),
            confidence = Math.Round(result.Confidence, 2),
            title = result.CleanTitle,
            season = result.Season,
            episode = result.Episode,
            year = result.Year
        }).ToArray();

        CliJsonOutput.Write(
            "match",
            "success",
            CliExitCodes.Success,
            items);
    }
}
