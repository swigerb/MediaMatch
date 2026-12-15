using System.ComponentModel;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.CLI.Infrastructure;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using Spectre.Console;

namespace MediaMatch.CLI.Commands;

/// <summary>Command settings for the <c>match</c> CLI command.</summary>
internal sealed class MatchSettings
{
    internal string CommandName { get; set; } = "match";

    internal bool LookupMetadata { get; set; } = true;

    /// <summary>Gets or sets one or more paths to scan.</summary>
    [Description("Directory or file to scan; repeat for multiple paths")]
    public string[] Paths { get; set; } = [];

    /// <summary>Gets or sets whether to scan subdirectories recursively.</summary>
    [Description("Scan subdirectories recursively")]
    public bool Recursive { get; set; }

    [Description("Bypass metadata cache reads and writes for this operation")]
    public bool NoCache { get; set; }

    internal string? Mask { get; set; }

    internal IReadOnlyList<string> IgnorePatterns { get; set; } = [];

    internal int Hits { get; set; } = 10;

    internal bool Quiet { get; set; }

    internal bool Batch { get; set; }

    internal ICommandInteraction? Interaction { get; set; }

    internal string? MediaTypeOverride { get; set; }

    internal MediaType? ProviderMediaType { get; set; }

    internal ProviderSelectionOptions? ProviderSelection { get; set; }

    /// <summary>Gets or sets the output format.</summary>
    [Description("Output format: table or json")]
    [DefaultValue("table")]
    public string Format { get; set; } = "table";

    /// <summary>Gets or sets the provider to use for an explicit match.</summary>
    [Description("Provider name for an exact candidate or provider ID")]
    public string? Provider { get; set; }

    /// <summary>Gets or sets a provider-specific ID that bypasses search.</summary>
    [Description("Provider-specific ID; bypasses metadata search")]
    public string? ProviderId { get; set; }

    /// <summary>Gets or sets the one-based search candidate index.</summary>
    [Description("One-based provider search candidate; requires --provider")]
    public int? CandidateIndex { get; set; }

    internal bool HasProviderSelection =>
        ProviderSelection is not null ||
        !string.IsNullOrWhiteSpace(Provider);

    internal MatchSelection? CreateSelection(MediaType? detectedMediaType = null)
    {
        if (ProviderSelection is not null)
        {
            return ProviderSelectionConverter.Convert(
                ProviderSelection,
                MediaTypeOverride,
                detectedMediaType);
        }

        if (string.IsNullOrWhiteSpace(Provider))
            return null;

        if (string.IsNullOrWhiteSpace(ProviderId) && !CandidateIndex.HasValue)
            return MatchSelection.ForProvider(Provider, ProviderMediaType);

        return new MatchSelection(
            Provider,
            ProviderId,
            CandidateIndex,
            mediaType: ProviderMediaType);
    }

    /// <summary>Gets or sets the named preset whose input filter should be applied.</summary>
    [Description("Use the named preset's input filter")]
    public string? Preset { get; set; }

    public CliCommandValidation Validate()
    {
        if (Paths.Length == 0)
            return CliCommandValidation.Error("--path is required");

        foreach (var path in Paths)
        {
            if (string.IsNullOrWhiteSpace(path))
                return CliCommandValidation.Error("--path cannot be empty");

            var fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
                return CliCommandValidation.Error($"Path not found: {fullPath}");
        }

        if (!Format.Equals("table", StringComparison.OrdinalIgnoreCase) &&
            !Format.Equals("json", StringComparison.OrdinalIgnoreCase))
            return CliCommandValidation.Error("--format must be either table or json");

        if ((ProviderId is not null || CandidateIndex.HasValue) &&
            string.IsNullOrWhiteSpace(Provider))
        {
            return CliCommandValidation.Error(
                "--provider is required with --provider-id or --candidate");
        }

        if (ProviderId is not null && CandidateIndex.HasValue)
        {
            return CliCommandValidation.Error(
                "--provider-id and --candidate cannot be used together");
        }

        if (CandidateIndex < 1)
            return CliCommandValidation.Error("--candidate must be at least 1");

        return CliCommandValidation.Success();
    }
}

/// <summary>Detects media type for files in one or more paths.</summary>
internal sealed class MatchCommand
{
    private readonly IMediaAnalysisService _analysisService;
    private readonly IMatchingPipeline _matchingPipeline;
    private readonly AppSettings _appSettings;
    private readonly MetadataCache? _cache;
    private readonly IProviderFailureDiagnostics? _failureDiagnostics;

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
        MetadataCache? cache = null,
        IProviderFailureDiagnostics? failureDiagnostics = null)
    {
        _analysisService = analysisService;
        _matchingPipeline = matchingPipeline;
        _appSettings = appSettings;
        _cache = cache;
        _failureDiagnostics = failureDiagnostics;
    }

    public async Task<int> ExecuteAsync(
        object? context,
        MatchSettings settings,
        CancellationToken cancellationToken)
    {
        using var failureScope = _failureDiagnostics?.BeginScope();
        using var cacheScope = settings.NoCache
            ? (_cache ?? throw new InvalidOperationException("Metadata cache service is unavailable.")).BeginBypassScope()
            : null;
        var isJson = settings.Format.Equals("json", StringComparison.OrdinalIgnoreCase);
        var preset = ProductionWorkflowSettings.FindPreset(_appSettings, settings.Preset);
        if (settings.Preset is not null && preset is null)
            return WritePresetError(isJson, settings.Preset, settings.CommandName);
        var files = MediaFileScanner.ScanMany(
            settings.Paths.Select(Path.GetFullPath),
            settings.Recursive,
            preset,
            settings.Mask,
            settings.IgnorePatterns);

        if (files.Count == 0)
        {
            if (isJson || settings.Quiet)
            {
                CliJsonOutput.Write(
                    settings.CommandName,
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

        var exactPipeline = !settings.HasProviderSelection
            ? null
            : _matchingPipeline as IExactMatchingPipeline;
        if (settings.HasProviderSelection &&
            exactPipeline is null &&
            _matchingPipeline is not IOptionsMatchingPipeline)
        {
            throw new InvalidOperationException(
                "Exact provider selection is unavailable.");
        }
        var results = new List<CommandMatchResult>(files.Count);
        if (isJson)
        {
            foreach (var file in files)
            {
                results.Add(await AnalyzeAsync(
                        file,
                        exactPipeline,
                        settings,
                        settings.LookupMetadata,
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
                                settings,
                                settings.LookupMetadata,
                                cancellationToken)
                            .ConfigureAwait(false));
                    }
                }).ConfigureAwait(false);
        }

        var providerFailures = failureScope?.Failures
            .Select(failure => failure.Message)
            .ToArray() ?? [];
        var resolutionErrors = results
            .Select(result => result.Match)
            .Where(match => match?.ResolutionStatus is
                MetadataResolutionStatus.NotConfigured or
                MetadataResolutionStatus.ProviderUnavailable)
            .Select(match =>
            {
                var provider = match!.ProviderKey ??
                    match.ResolutionProviderId ??
                    match.ProviderSource;
                return match.ResolutionStatus switch
                {
                    MetadataResolutionStatus.NotConfigured =>
                        $"Provider '{provider}' is not configured.",
                    _ => $"Provider '{provider}' is unavailable."
                };
            })
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var providerErrors = providerFailures
            .Concat(resolutionErrors)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (isJson)
            WriteJson(
                results,
                settings.CommandName,
                settings.Hits,
                providerErrors);
        else
        {
            RenderTable(results, settings.Quiet);
            WriteProviderErrors(providerErrors);
        }

        return providerErrors.Length > 0
            ? CliExitCodes.UsageOrConfiguration
            : CliExitCodes.Success;
    }

    private async Task<CommandMatchResult> AnalyzeAsync(
        string file,
        IExactMatchingPipeline? exactPipeline,
        MatchSettings settings,
        bool lookupMetadata,
        CancellationToken cancellationToken)
    {
        var analysis = await _analysisService
            .AnalyzeAsync(file, cancellationToken)
            .ConfigureAwait(false);
        if (TryParseMediaTypeOverride(settings.MediaTypeOverride, out var overrideType))
            analysis = analysis with { MediaType = overrideType };
        var selection = settings.CreateSelection(analysis.MediaType);
        MatchResult? match = null;
        if (lookupMetadata)
        {
            if (selection is null &&
                ProviderSelectionConverter.HasExactIdentity(
                    settings.ProviderSelection))
            {
                return new CommandMatchResult(
                    analysis,
                    MatchResult.NoMatch(analysis.MediaType));
            }

            TryParseMediaTypeOverride(
                settings.MediaTypeOverride,
                out var requestedMediaType);
            var matchingOptions = new MatchingOptions(
                requestedMediaType == MediaType.Unknown ? null : requestedMediaType,
                selection);
            if (_matchingPipeline is IOptionsMatchingPipeline operationPipeline)
            {
                match = await operationPipeline
                    .ProcessAsync(file, matchingOptions, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                match = exactPipeline is not null && selection is not null
                    ? await exactPipeline
                        .ProcessAsync(file, selection, cancellationToken)
                        .ConfigureAwait(false)
                    : await _matchingPipeline
                        .ProcessAsync(file, cancellationToken)
                        .ConfigureAwait(false);
            }

            if (match.IsAmbiguous &&
                !settings.Batch &&
                settings.Interaction is not null &&
                match.Candidates is { Count: > 0 })
            {
                var selectedIndex = await SelectCandidateAsync(
                    settings.Interaction,
                    file,
                    match.Candidates,
                    cancellationToken).ConfigureAwait(false);
                if (selectedIndex.HasValue)
                {
                    var candidate = match.Candidates[selectedIndex.Value];
                    var candidateSelection = string.IsNullOrWhiteSpace(candidate.ProviderId)
                        ? new MatchSelection(
                            candidate.ProviderSource,
                            candidateIndex: selectedIndex.Value + 1,
                            mediaType: match.MediaType)
                        : MatchSelection.FromIdentity(candidate);
                    var candidateOptions = new MatchingOptions(
                        matchingOptions.MediaType,
                        candidateSelection,
                        parsedMetadata: matchingOptions.ParsedMetadata,
                        maxCandidates: matchingOptions.MaxCandidates);
                    match = _matchingPipeline is IOptionsMatchingPipeline candidatePipeline
                        ? await candidatePipeline
                            .ProcessAsync(file, candidateOptions, cancellationToken)
                            .ConfigureAwait(false)
                        : _matchingPipeline is IExactMatchingPipeline exactCandidatePipeline
                            ? await exactCandidatePipeline
                                .ProcessAsync(file, candidateSelection, cancellationToken)
                                .ConfigureAwait(false)
                            : throw new InvalidOperationException(
                                "Exact provider selection is unavailable.");
                }
            }
        }
        return new CommandMatchResult(analysis, match);
    }

    private static async Task<int?> SelectCandidateAsync(
        ICommandInteraction interaction,
        string file,
        IReadOnlyList<MatchIdentity> candidates,
        CancellationToken cancellationToken)
    {
        var selected = await interaction
            .SelectAsync(
                $"Select the exact match for {Path.GetFileName(file)}.",
                candidates
                    .Select((candidate, index) =>
                        CommandCandidatePresentation.Create(index, candidate))
                    .ToArray(),
                cancellationToken)
            .ConfigureAwait(false);
        return int.TryParse(
            selected,
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out var index) &&
            index >= 0 &&
            index < candidates.Count
                ? index
                : null;
    }

    internal static bool TryParseMediaTypeOverride(
        string? value,
        out MediaType mediaType)
    {
        return ProviderSelectionConverter.TryParseMediaType(value, out mediaType);
    }

    private static int WritePresetError(
        bool isJson,
        string presetName,
        string commandName)
    {
        var message = $"Preset not found: {presetName}.";
        if (isJson)
            CliJsonOutput.WriteError(commandName, message);
        else
            Console.Error.WriteLine($"Error: {message}");
        return CliExitCodes.UsageOrConfiguration;
    }

    private static void RenderTable(
        List<CommandMatchResult> results,
        bool quiet)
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
        if (!quiet)
            AnsiConsole.MarkupLine($"\n[grey]Analyzed {results.Count} file(s).[/]");
    }

    private static void WriteJson(
        List<CommandMatchResult> results,
        string commandName,
        int hits,
        IReadOnlyList<string> errors)
    {
        var items = results
            .Select(item => CommandMatchItem.Create(item.Analysis, item.Match, hits))
            .ToArray();

        CliJsonOutput.Write(
            commandName,
            errors.Count == 0 ? "success" : "error",
            errors.Count == 0
                ? CliExitCodes.Success
                : CliExitCodes.UsageOrConfiguration,
            items,
            errors);
    }

    private static void WriteProviderErrors(IReadOnlyList<string> errors)
    {
        foreach (var error in errors)
            Console.Error.WriteLine($"Error: {error}");
    }

    private sealed record CommandMatchResult(
        MediaAnalysisResult Analysis,
        MatchResult? Match);
}
