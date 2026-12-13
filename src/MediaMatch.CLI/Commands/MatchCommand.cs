using System.ComponentModel;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.CLI.Infrastructure;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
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

    [CommandOption("--no-cache")]
    [Description("Bypass metadata cache reads and writes for this operation")]
    public bool NoCache { get; set; }

    /// <summary>Gets or sets the output format.</summary>
    [CommandOption("--format <FORMAT>")]
    [Description("Output format: table or json")]
    [DefaultValue("table")]
    public string Format { get; set; } = "table";

    /// <summary>Gets or sets the provider to use for an explicit match.</summary>
    [CommandOption("--provider <PROVIDER>")]
    [Description("Provider name for an exact candidate or provider ID")]
    public string? Provider { get; set; }

    /// <summary>Gets or sets a provider-specific ID that bypasses search.</summary>
    [CommandOption("--provider-id <ID>")]
    [Description("Provider-specific ID; bypasses metadata search")]
    public string? ProviderId { get; set; }

    /// <summary>Gets or sets the one-based search candidate index.</summary>
    [CommandOption("--candidate <INDEX>")]
    [Description("One-based provider search candidate; requires --provider")]
    public int? CandidateIndex { get; set; }

    internal MatchSelection? CreateSelection()
    {
        if (string.IsNullOrWhiteSpace(Provider))
            return null;

        return new MatchSelection(
            Provider,
            ProviderId,
            CandidateIndex);
    }

    /// <summary>Gets or sets the named preset whose input filter should be applied.</summary>
    [CommandOption("--preset <NAME>")]
    [Description("Use the named preset's input filter")]
    public string? Preset { get; set; }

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

        if (!string.IsNullOrWhiteSpace(Provider) &&
            string.IsNullOrWhiteSpace(ProviderId) &&
            !CandidateIndex.HasValue)
        {
            return ValidationResult.Error(
                "--provider requires --provider-id or --candidate");
        }

        if ((ProviderId is not null || CandidateIndex.HasValue) &&
            string.IsNullOrWhiteSpace(Provider))
        {
            return ValidationResult.Error(
                "--provider is required with --provider-id or --candidate");
        }

        if (ProviderId is not null && CandidateIndex.HasValue)
        {
            return ValidationResult.Error(
                "--provider-id and --candidate cannot be used together");
        }

        if (CandidateIndex < 1)
            return ValidationResult.Error("--candidate must be at least 1");

        return ValidationResult.Success();
    }
}

/// <summary>Detects media type for files in one or more paths.</summary>
internal sealed class MatchCommand : AsyncCommand<MatchSettings>
{
    private readonly IMediaAnalysisService _analysisService;
    private readonly IMatchingPipeline _matchingPipeline;
    private readonly AppSettings _appSettings;
    private readonly MetadataCache? _cache;

    /// <summary>Initializes the command with default production workflow settings.</summary>
    public MatchCommand(
        IMediaAnalysisService analysisService,
        IMatchingPipeline matchingPipeline)
        : this(analysisService, matchingPipeline, new AppSettings())
    {
    }

    /// <summary>Initializes the command.</summary>
    public MatchCommand(
        IMediaAnalysisService analysisService,
        IMatchingPipeline matchingPipeline,
        AppSettings appSettings,
        MetadataCache? cache = null)
    {
        _analysisService = analysisService;
        _matchingPipeline = matchingPipeline;
        _appSettings = appSettings;
        _cache = cache;
    }

    public override async Task<int> ExecuteAsync(
        CommandContext context,
        MatchSettings settings,
        CancellationToken cancellationToken)
    {
        using var cacheScope = settings.NoCache
            ? (_cache ?? throw new InvalidOperationException("Metadata cache service is unavailable.")).BeginBypassScope()
            : null;
        var isJson = settings.Format.Equals("json", StringComparison.OrdinalIgnoreCase);
        var preset = ProductionWorkflowSettings.FindPreset(_appSettings, settings.Preset);
        if (settings.Preset is not null && preset is null)
            return WritePresetError(isJson, settings.Preset);
        var files = MediaFileScanner.ScanMany(
            settings.Paths.Select(Path.GetFullPath),
            settings.Recursive,
            preset);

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

        var selection = settings.CreateSelection();
        var exactPipeline = selection is null
            ? null
            : _matchingPipeline as MatchingPipeline
                ?? throw new InvalidOperationException(
                    "Exact provider selection is unavailable.");
        var results = new List<CommandMatchResult>(files.Count);
        if (isJson)
        {
            foreach (var file in files)
            {
                results.Add(await AnalyzeAsync(
                        file,
                        exactPipeline,
                        selection,
                        cancellationToken)
                    .ConfigureAwait(false));
            }
        }
        else
        {
            await AnsiConsole.Status()
                .StartAsync("Analyzing media files", async status =>
                {
                    foreach (var file in files)
                    {
                        status.Status = $"Analyzing {Markup.Escape(Path.GetFileName(file))}";
                        results.Add(await AnalyzeAsync(
                                file,
                                exactPipeline,
                                selection,
                                cancellationToken)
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

    private async Task<CommandMatchResult> AnalyzeAsync(
        string file,
        MatchingPipeline? exactPipeline,
        MatchSelection? selection,
        CancellationToken cancellationToken)
    {
        var analysis = await _analysisService
            .AnalyzeAsync(file, cancellationToken)
            .ConfigureAwait(false);
        var match = exactPipeline is not null && selection is not null
            ? await exactPipeline
                .ProcessAsync(file, selection, cancellationToken)
                .ConfigureAwait(false)
            : null;
        return new CommandMatchResult(analysis, match);
    }

    private static int WritePresetError(bool isJson, string presetName)
    {
        var message = $"Preset not found: {presetName}.";
        if (isJson)
            CliJsonOutput.WriteError("match", message);
        else
            Console.Error.WriteLine($"Error: {message}");
        return CliExitCodes.UsageOrConfiguration;
    }

    private static void RenderTable(List<CommandMatchResult> results)
    {
        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("[bold]Filename[/]")
            .AddColumn("[bold]Type[/]")
            .AddColumn("[bold]Confidence[/]")
            .AddColumn("[bold]Title[/]")
            .AddColumn("[bold]Season[/]")
            .AddColumn("[bold]Episode[/]")
            .AddColumn("[bold]Year[/]")
            .AddColumn("[bold]Provider[/]")
            .AddColumn("[bold]Provider ID[/]");

        foreach (var item in results)
        {
            var result = item.Analysis;
            var identity = item.Match is { } match ? MatchIdentity.From(match) : null;
            var confidenceColor = result.Confidence >= 0.7f
                ? "green"
                : result.Confidence >= 0.4f ? "yellow" : "red";
            table.AddRow(
                Markup.Escape(Path.GetFileName(result.FilePath)),
                result.MediaType.ToString(),
                $"[{confidenceColor}]{result.Confidence:P0}[/]",
                Markup.Escape(identity?.Title ?? result.CleanTitle ?? "-"),
                (identity?.Season ?? result.Season)?.ToString() ?? "-",
                (identity?.EpisodeNumber ?? result.Episode)?.ToString() ?? "-",
                (identity?.Year ?? result.Year)?.ToString() ?? "-",
                Markup.Escape(identity?.ProviderSource ?? "-"),
                Markup.Escape(identity?.ProviderId ?? "-"));
        }

        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine($"\n[grey]Analyzed {results.Count} file(s).[/]");
    }

    private static void WriteJson(List<CommandMatchResult> results)
    {
        var items = results.Select(item =>
        {
            var result = item.Analysis;
            var identity = item.Match is { } match ? MatchIdentity.From(match) : null;
            return new
            {
                file = result.FilePath,
                type = result.MediaType.ToString(),
                confidence = Math.Round(result.Confidence, 2),
                title = result.CleanTitle,
                season = result.Season,
                episode = result.Episode,
                year = result.Year,
                provider = identity?.ProviderSource,
                providerId = identity?.ProviderId,
                matchIdentity = identity?.DisplayText,
                matched = item.Match?.IsMatch ?? false,
                applyReady = item.Match?.IsApplyReady ?? false,
                candidates = item.Match?.Candidates
            };
        }).ToArray();

        CliJsonOutput.Write(
            "match",
            "success",
            CliExitCodes.Success,
            items);
    }

    private sealed record CommandMatchResult(
        MediaAnalysisResult Analysis,
        MatchResult? Match);
}
