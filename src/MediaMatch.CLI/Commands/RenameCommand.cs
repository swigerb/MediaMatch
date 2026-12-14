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
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using Spectre.Console;

namespace MediaMatch.CLI.Commands;

/// <summary>Command settings for the <c>rename</c> CLI command.</summary>
internal sealed class RenameSettings
{
    /// <summary>Gets or sets one or more paths to rename.</summary>
    [Description("Directory or file to rename; repeat for multiple paths")]
    public string[] Paths { get; set; } = [];

    /// <summary>Gets or sets the rename template pattern.</summary>
    [Description("Rename template; defaults to the configured series pattern")]
    public string? Pattern { get; set; }

    /// <summary>Gets or sets the output root for organized files.</summary>
    [Description("Output root; destinations are contained within this directory")]
    public string? Output { get; set; }

    /// <summary>Gets or sets whether to preview without renaming.</summary>
    [Description("Preview only; no files or post-actions are executed")]
    public bool DryRun { get; set; }

    /// <summary>Gets or sets whether to scan subdirectories recursively.</summary>
    [Description("Scan subdirectories recursively")]
    public bool Recursive { get; set; }

    [Description("Bypass metadata cache reads and writes for this operation")]
    public bool NoCache { get; set; }

    internal string? Mask { get; set; }

    internal IReadOnlyList<string> IgnorePatterns { get; set; } = [];

    internal string? MovieFormat { get; set; }

    internal string? EpisodeFormat { get; set; }

    internal string? MovieOutput { get; set; }

    internal string? EpisodeOutput { get; set; }

    internal bool Lowercase { get; set; }

    internal bool Scene { get; set; }

    internal IReadOnlyList<string> ReplacementsBefore { get; set; } = [];

    internal IReadOnlyList<string> ReplacementsAfter { get; set; } = [];

    internal bool Quiet { get; set; }

    internal bool NoGuess { get; set; }

    internal int Hits { get; set; } = 10;

    internal string? MediaTypeOverride { get; set; }

    internal MediaType? ProviderMediaType { get; set; }

    internal ProviderSelectionOptions? ProviderSelection { get; set; }

    internal ICommandInteraction? Interaction { get; set; }

    /// <summary>Gets or sets the named preset whose input filter should be applied.</summary>
    [Description("Use the named preset's input filter")]
    public string? Preset { get; set; }

    /// <summary>Gets or sets the provider for an explicit reviewed match.</summary>
    [Description("Provider name for an exact candidate or provider ID")]
    public string? Provider { get; set; }

    /// <summary>Gets or sets a provider-specific ID that bypasses search.</summary>
    [Description("Provider-specific ID; bypasses metadata search")]
    public string? ProviderId { get; set; }

    /// <summary>Gets or sets the one-based provider candidate index.</summary>
    [Description("One-based provider search candidate; requires --provider")]
    public int? CandidateIndex { get; set; }

    /// <summary>Gets or sets the output format.</summary>
    [Description("Output format: table or json")]
    [DefaultValue("table")]
    public string Format { get; set; } = "table";

    /// <summary>Gets or sets the file action type.</summary>
    [Description("File action: move, copy, hardlink, clone, test")]
    public string? Action { get; set; }

    /// <summary>Gets or sets explicit comma-separated post-process actions.</summary>
    [Description("Comma-separated supported actions: plex-refresh, jellyfin-refresh, thumbnail")]
    public string? Apply { get; set; }

    /// <summary>Gets or sets the path for a reviewed preview plan to save.</summary>
    [Description("Save a reviewed plan after preview; never mutates files")]
    public string? SavePlan { get; set; }

    /// <summary>Gets or sets a reviewed plan to validate and optionally apply.</summary>
    [Description("Load and validate an exact reviewed plan")]
    public string? Plan { get; set; }

    /// <summary>Gets or sets whether a reviewed plan may be applied noninteractively.</summary>
    [Description("Explicitly authorize applying a validated reviewed plan without prompting")]
    public bool Yes { get; set; }

    public CliCommandValidation Validate()
    {
        if (Plan is not null)
        {
            if (SavePlan is not null ||
                Paths.Length > 0 ||
                Pattern is not null ||
                Output is not null ||
                Action is not null ||
                Recursive ||
                NoCache ||
                Apply is not null ||
                Provider is not null ||
                ProviderSelection is not null ||
                ProviderId is not null ||
                CandidateIndex.HasValue)
            {
                return CliCommandValidation.Error(
                    "--plan cannot be combined with --save-plan, --path, --pattern, --output, " +
                    "--action, --recursive, --no-cache, --apply, or provider selection options.");
            }

            if (string.IsNullOrWhiteSpace(Plan))
                return CliCommandValidation.Error("--plan requires a non-empty file path.");
        }
        else if (Paths.Length == 0)
            return CliCommandValidation.Error("--path is required");
        else if (Yes)
            return CliCommandValidation.Error("--yes is valid only with --plan.");

        if (SavePlan is not null)
        {
            if (Plan is not null)
                return CliCommandValidation.Error("--save-plan cannot be combined with --plan.");
            if (string.IsNullOrWhiteSpace(SavePlan))
                return CliCommandValidation.Error("--save-plan requires a non-empty file path.");
            if (Apply is not null)
                return CliCommandValidation.Error("--save-plan cannot be combined with --apply.");
            if (Yes)
                return CliCommandValidation.Error("--yes is not valid with --save-plan.");
        }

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

        if (Pattern is not null && string.IsNullOrWhiteSpace(Pattern))
            return CliCommandValidation.Error("--pattern cannot be empty");

        if (Action is not null && !TryParseAction(Action, out _))
            return CliCommandValidation.Error(
                $"Invalid action: {Action}. Valid options: move, copy, hardlink, clone, test");

        if (Output is not null)
        {
            var fullOutput = Path.GetFullPath(Output);
            if (File.Exists(fullOutput))
                return CliCommandValidation.Error($"Output path is a file: {fullOutput}");
        }

        if (Apply is not null && string.IsNullOrWhiteSpace(Apply))
            return CliCommandValidation.Error("--apply requires at least one action name");

        if ((ProviderId is not null || CandidateIndex.HasValue) &&
            string.IsNullOrWhiteSpace(Provider))
        {
            return CliCommandValidation.Error("--provider is required with --provider-id or --candidate");
        }

        if (ProviderId is not null && CandidateIndex.HasValue)
            return CliCommandValidation.Error("--provider-id and --candidate cannot be used together");

        if (CandidateIndex < 1)
            return CliCommandValidation.Error("--candidate must be at least 1");

        if (!DryRun &&
            !string.Equals(Action, "test", StringComparison.OrdinalIgnoreCase) &&
            HasProviderSelection &&
            IsProviderOnlySelection &&
            SavePlan is null &&
            Plan is null)
        {
            return CliCommandValidation.Error(
                "Provider-only rename is restricted to --dry-run or --save-plan review; specify an exact ID/candidate to apply directly.");
        }

        return CliCommandValidation.Success();
    }

    internal bool HasProviderSelection =>
        ProviderSelection is not null ||
        !string.IsNullOrWhiteSpace(Provider);

    internal bool IsProviderOnlySelection =>
        ProviderSelection is not null
            ? ProviderSelectionConverter.IsProviderOnly(ProviderSelection)
            : !string.IsNullOrWhiteSpace(Provider) &&
                string.IsNullOrWhiteSpace(ProviderId) &&
                !CandidateIndex.HasValue;

    internal MatchSelection? CreateSelection(MediaType? detectedMediaType = null)
    {
        if (ProviderSelection is not null)
        {
            return ProviderSelectionConverter.Convert(
                ProviderSelection,
                MediaTypeOverride,
                detectedMediaType);
        }

        return string.IsNullOrWhiteSpace(Provider)
            ? null
            : string.IsNullOrWhiteSpace(ProviderId) && !CandidateIndex.HasValue
                ? MatchSelection.ForProvider(Provider, ProviderMediaType)
                : new MatchSelection(
                    Provider,
                    ProviderId,
                    CandidateIndex,
                    mediaType: ProviderMediaType);
    }

    internal static bool TryParseAction(string value, out RenameAction action)
    {
        var supported = new[] { "move", "copy", "hardlink", "clone", "test" };
        if (!supported.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            action = default;
            return false;
        }

        return Enum.TryParse(value, ignoreCase: true, out action);
    }
}

/// <summary>Renames or organizes media files using metadata lookup.</summary>
internal sealed record RenameExecutionResult(
    FileOrganizationResult Organization,
    bool? PostActionsSucceeded = null,
    IReadOnlyList<string>? PostActionWarnings = null)
{
    public IReadOnlyList<string> EffectivePostActionWarnings =>
        PostActionWarnings ?? [];

    public bool OverallSuccess =>
        Organization.Success &&
        (PostActionsSucceeded ?? true);
}

internal sealed record RenameJsonItem(
    string Original,
    string? NewPath,
    float Confidence,
    bool Success,
    bool RenameSucceeded,
    bool? PostActionsSucceeded,
    IReadOnlyList<string> Warnings,
    bool DryRun,
    IReadOnlyList<MatchIdentity>? Candidates);

internal sealed class RenameCommand
{
    private readonly IRenamePreviewService _previewService;
    private readonly IFileOrganizationService _organizationService;
    private readonly PostProcessPipeline _postProcessPipeline;
    private readonly ReviewedPlanService _reviewedPlanService;
    private readonly MediaDetector _mediaDetector;
    private readonly IReadOnlyList<IPostProcessAction> _postActions;
    private readonly AppSettings _appSettings;
    private readonly MetadataCache? _cache;

    /// <summary>Initializes the production rename command.</summary>
    public RenameCommand(
        IRenamePreviewService previewService,
        IFileOrganizationService organizationService,
        PostProcessPipeline postProcessPipeline,
        ReviewedPlanService reviewedPlanService,
        MediaDetector mediaDetector,
        IEnumerable<IPostProcessAction> postActions,
        AppSettings appSettings,
        MetadataCache? cache = null)
    {
        _previewService = previewService;
        _organizationService = organizationService;
        _postProcessPipeline = postProcessPipeline;
        _reviewedPlanService = reviewedPlanService;
        _mediaDetector = mediaDetector;
        _postActions = postActions.ToList();
        _appSettings = appSettings;
        _cache = cache;
    }

    public async Task<int> ExecuteAsync(
        object? context,
        RenameSettings settings,
        CancellationToken cancellationToken)
    {
        var isJson = settings.Format.Equals("json", StringComparison.OrdinalIgnoreCase);
        if (settings.Plan is not null)
            return await ExecutePlanAsync(settings, isJson, cancellationToken).ConfigureAwait(false);

        using var cacheScope = settings.NoCache
            ? (_cache ?? throw new InvalidOperationException("Metadata cache service is unavailable.")).BeginBypassScope()
            : null;
        var action = settings.Action is null
            ? RenameAction.Move
            : RenameSettings.TryParseAction(settings.Action, out var parsed)
                ? parsed
                : throw new ArgumentException("The action was validated by Spectre.");
        var isDryRun = settings.DryRun || action == RenameAction.Test;
        if (settings.NoGuess &&
            !isDryRun &&
            (!settings.HasProviderSelection ||
                settings.IsProviderOnlySelection) &&
            settings.SavePlan is null)
        {
            return WriteUsageError(
                isJson,
                "--no-guess direct apply requires an exact provider identity or reviewed plan.");
        }
        var preset = ProductionWorkflowSettings.FindPreset(_appSettings, settings.Preset);
        if (settings.Preset is not null && preset is null)
            return WritePresetError(isJson, settings.Preset);
        var files = MediaFileScanner.ScanMany(
            settings.Paths.Select(Path.GetFullPath),
            settings.Recursive,
            preset,
            settings.Mask,
            settings.IgnorePatterns);

        if (!TryParsePostActions(settings.Apply, isDryRun, out var postActions, out var actionError))
            return WriteUsageError(isJson, actionError!);

        if (files.Count == 0)
        {
            if (isJson)
            {
                CliJsonOutput.Write(
                    "rename",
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

        if (!TryResolveOutputRoot(settings, preset, files, out var outputRoot, out var outputError))
            return WriteUsageError(
                isJson,
                outputError!);

        FileOrganizationPlan plan;
        try
        {
            plan = await BuildPreviewPlanAsync(
                files,
                settings,
                preset,
                outputRoot,
                action,
                cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            return WriteUsageError(isJson, ex.Message);
        }
        plan = RenamePathTransformer.Apply(
            plan,
            new RenamePathTransformOptions(
                settings.Lowercase,
                settings.Scene,
                settings.ReplacementsAfter));
        if (settings.SavePlan is not null)
        {
            await _reviewedPlanService
                .SaveAsync(plan, settings.SavePlan, cancellationToken)
                .ConfigureAwait(false);
            var savedExecutionResults = plan.Items
                .Select(result => new RenameExecutionResult(result))
                .ToArray();
            if (isJson)
                WritePlanJson(plan, savedExecutionResults, dryRun: true, applied: false, settings.SavePlan);
            else
                RenderPlan(plan, savedExecutionResults, applied: false);

            return CliExitCodes.Success;
        }

        var results = await ExecuteOperationAsync(
            plan,
            isDryRun,
            isJson,
            settings.Quiet,
            cancellationToken).ConfigureAwait(false);
        var executionResults = results
            .Select(result => new RenameExecutionResult(result))
            .ToArray();

        if (!isDryRun && postActions.Count > 0)
        {
            for (var index = 0; index < executionResults.Length; index++)
            {
                if (!executionResults[index].Organization.Success)
                    continue;

                var outcomes = await _postProcessPipeline
                    .ExecuteAsync(executionResults[index].Organization, postActions, cancellationToken)
                    .ConfigureAwait(false);
                executionResults[index] = ApplyPostActionOutcomes(
                    executionResults[index].Organization,
                    outcomes);
            }
        }

        if (isJson)
            WriteJson(executionResults, isDryRun);
        else
            RenderTable(executionResults, isDryRun);

        var failed = executionResults.Count(result => !result.OverallSuccess);
        var exitCode = failed > 0 ? CliExitCodes.Failure : CliExitCodes.Success;

        if (!isJson && !settings.Quiet)
        {
            var succeeded = executionResults.Length - failed;
            var status = failed > 0
                ? $"\n[green]{succeeded} succeeded[/], [red]{failed} failed[/]"
                : $"\n[green]All {succeeded} file(s) processed successfully.[/]";
            AnsiConsole.MarkupLine(status);
        }

        return exitCode;
    }

    private async Task<FileOrganizationPlan> BuildPreviewPlanAsync(
        IReadOnlyList<string> files,
        RenameSettings settings,
        PresetDefinitionSettings? preset,
        string outputRoot,
        RenameAction action,
        CancellationToken cancellationToken)
    {
        if (settings.HasProviderSelection)
        {
            if (_previewService is not IMatchSelectionPreviewService &&
                _previewService is not IOptionsRenamePreviewService)
                throw new InvalidOperationException("Exact provider selection is unavailable.");

            var selectedResults = new List<FileOrganizationResult>(files.Count);
            foreach (var file in files)
            {
                var selection = settings.CreateSelection(
                    DetectMediaType(file, settings.MediaTypeOverride));
                var pattern = SelectRenamePattern(
                    file,
                    settings.Pattern,
                    settings.MovieFormat,
                    settings.EpisodeFormat,
                    settings.MediaTypeOverride,
                    preset);
                if (selection is not null)
                {
                    selectedResults.Add(await ParsedMetadataRenamePreviewInvoker
                        .PreviewSelectedAsync(
                            _previewService,
                            file,
                            pattern,
                            outputRoot,
                            CreateMatchingOptions(settings, selection),
                            cancellationToken)
                        .ConfigureAwait(false));
                    continue;
                }

                if (ProviderSelectionConverter.HasExactIdentity(
                        settings.ProviderSelection))
                {
                    selectedResults.Add(FileOrganizationResult.Failed(
                        file,
                        "The exact provider selection does not have a route for this media type."));
                    continue;
                }

                var previewPlan = await ParsedMetadataRenamePreviewInvoker
                    .PreviewPlanAsync(
                        _previewService,
                        new[] { file },
                        pattern,
                        outputRoot,
                        action,
                        CreateMatchingOptions(settings),
                        cancellationToken)
                    .ConfigureAwait(false);
                selectedResults.AddRange(previewPlan.Items);
            }

            return CompanionPlanBuilder.Expand(
                new FileOrganizationPlan(
                    Guid.NewGuid(),
                    outputRoot,
                    action,
                    selectedResults),
                includeSubtitles: true,
                includeSidecars: true);
        }

        var plans = new List<FileOrganizationPlan>();
        foreach (var group in files.GroupBy(
                     file => SelectRenamePattern(
                         file,
                         settings.Pattern,
                         settings.MovieFormat,
                         settings.EpisodeFormat,
                         settings.MediaTypeOverride,
                         preset),
                     StringComparer.Ordinal))
        {
            plans.Add(await ParsedMetadataRenamePreviewInvoker.PreviewPlanAsync(
                _previewService,
                group.ToList(),
                group.Key,
                outputRoot,
                action,
                CreateMatchingOptions(settings),
                cancellationToken).ConfigureAwait(false));
        }

        return plans.Count == 1
            ? plans[0]
            : new FileOrganizationPlan(
                Guid.NewGuid(),
                outputRoot,
                action,
                plans.SelectMany(item => item.Items).ToArray());
    }

    private async Task<FileOrganizationResult[]> ExecuteOperationAsync(
        FileOrganizationPlan plan,
        bool isDryRun,
        bool isJson,
        bool quiet,
        CancellationToken cancellationToken)
    {
        if (isDryRun || isJson && plan.Action == RenameAction.Test)
            return plan.Items.ToArray();

        if (isJson || quiet)
            return (await _organizationService.ApplyAsync(plan, cancellationToken).ConfigureAwait(false)).ToArray();

        return await AnsiConsole.Progress()
            .StartAsync(async progress =>
            {
                var task = progress.AddTask("Organizing files", maxValue: plan.Items.Count);
                var results = await _organizationService
                    .ApplyAsync(plan, cancellationToken)
                    .ConfigureAwait(false);
                task.Value = plan.Items.Count;
                return results.ToArray();
            }).ConfigureAwait(false);
    }

    private async Task<int> ExecutePlanAsync(
        RenameSettings settings,
        bool isJson,
        CancellationToken cancellationToken)
    {
        if (!settings.DryRun &&
            !settings.Yes &&
            (isJson || Console.IsInputRedirected))
        {
            return WriteUsageError(
                isJson,
                "Applying a reviewed plan noninteractively requires --yes.");
        }

        ReviewedPlanHandle plan;
        try
        {
            plan = await _reviewedPlanService
                .LoadHandleAsync(settings.Plan!, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ReviewedPlanValidationException or IOException)
        {
            return WriteUsageError(isJson, ex.Message);
        }

        var previewResults = plan.Items
            .Select(result => new RenameExecutionResult(result))
            .ToArray();
        if (settings.DryRun)
        {
            if (isJson)
                WritePlanJson(plan, previewResults, dryRun: true, applied: false);
            else
                RenderPlan(plan, previewResults, applied: false);
            return CliExitCodes.Success;
        }

        if (!isJson)
            RenderPlan(plan, previewResults, applied: false);

        if (!settings.Yes)
        {
            bool confirmed;
            if (settings.Interaction is not null)
            {
                confirmed = await settings.Interaction
                    .ConfirmAsync(
                        "Apply this reviewed plan?",
                        defaultValue: false,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                Console.Write("Apply this reviewed plan? [y/N] ");
                var answer = Console.ReadLine();
                confirmed =
                    string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase);
            }
            if (!confirmed)
            {
                Console.Error.WriteLine("Reviewed plan was not applied.");
                return CliExitCodes.Failure;
            }
        }

        IReadOnlyList<FileOrganizationResult> applied;
        try
        {
            applied = await _reviewedPlanService
                .ApplyAsync(plan, _organizationService, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ReviewedPlanValidationException ex)
        {
            return WriteUsageError(isJson, ex.Message);
        }

        var executionResults = applied
            .Select(result => new RenameExecutionResult(result))
            .ToArray();
        if (isJson)
            WritePlanJson(plan, executionResults, dryRun: false, applied: true);
        else
            RenderTable(executionResults, dryRun: false);

        return executionResults.All(result => result.OverallSuccess)
            ? CliExitCodes.Success
            : CliExitCodes.Failure;
    }

    private static void RenderPlan(
        ReviewedPlanHandle plan,
        RenameExecutionResult[] results,
        bool applied) =>
        RenderPlan(plan.Id, plan.OutputRoot, plan.Action, results, applied);

    private static void RenderPlan(
        FileOrganizationPlan plan,
        RenameExecutionResult[] results,
        bool applied) =>
        RenderPlan(plan.Id, plan.OutputRoot, plan.Action, results, applied);

    private static void RenderPlan(
        Guid planId,
        string outputRoot,
        RenameAction action,
        RenameExecutionResult[] results,
        bool applied)
    {
        AnsiConsole.MarkupLine(
            $"[bold]Reviewed plan[/] [blue]{Markup.Escape(planId.ToString())}[/]");
        AnsiConsole.MarkupLine(
            $"Action: [yellow]{Markup.Escape(action.ToString())}[/] " +
            $"Output: [yellow]{Markup.Escape(outputRoot)}[/] " +
            $"State: [yellow]{(applied ? "applied" : "preview")}[/]");
        RenderTable(results, dryRun: !applied);
    }

    private static void WritePlanJson(
        ReviewedPlanHandle plan,
        RenameExecutionResult[] results,
        bool dryRun,
        bool applied,
        string? savedPlanPath = null) =>
        WritePlanJson(
            plan.Id,
            plan.OutputRoot,
            plan.Action,
            results,
            dryRun,
            applied,
            savedPlanPath);

    private static void WritePlanJson(
        FileOrganizationPlan plan,
        RenameExecutionResult[] results,
        bool dryRun,
        bool applied,
        string? savedPlanPath = null) =>
        WritePlanJson(
            plan.Id,
            plan.OutputRoot,
            plan.Action,
            results,
            dryRun,
            applied,
            savedPlanPath);

    private static void WritePlanJson(
        Guid planId,
        string outputRoot,
        RenameAction action,
        RenameExecutionResult[] results,
        bool dryRun,
        bool applied,
        string? savedPlanPath = null)
    {
        var failed = results.Count(result => !result.OverallSuccess);
        CliJsonOutput.Write(
            "rename",
            GetJsonStatus(results),
            failed == 0 ? CliExitCodes.Success : CliExitCodes.Failure,
            new
            {
                planId,
                outputRoot,
                action = action.ToString(),
                savedPlanPath,
                applied,
                dryRun,
                items = results.Select(result => CreateJsonItem(result, dryRun)).ToArray()
            });
    }

    private static string? TryGetSharedRoot(IReadOnlyList<string> files)
    {
        var directories = files
            .Select(file => Path.GetDirectoryName(Path.GetFullPath(file)))
            .Where(directory => !string.IsNullOrEmpty(directory))
            .Select(directory => directory!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .ToArray();
        if (directories.Length == 0)
            return null;

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var candidate = directories[0];
        while (!directories.All(directory =>
                   directory.Equals(candidate, comparison) ||
                   directory.StartsWith(candidate + Path.DirectorySeparatorChar, comparison)))
        {
            var parent = Path.GetDirectoryName(candidate);
            if (string.IsNullOrEmpty(parent) || parent.Equals(candidate, comparison))
                return null;
            candidate = parent;
        }

        var root = Path.GetPathRoot(candidate);
        if (string.Equals(candidate, root, comparison))
            return null;
        return candidate;
    }

    private string SelectRenamePattern(
        string filePath,
        string? explicitPattern,
        string? movieFormat,
        string? episodeFormat,
        string? mediaTypeOverride,
        PresetDefinitionSettings? preset)
    {
        var mediaType = MatchCommand.TryParseMediaTypeOverride(
            mediaTypeOverride,
            out var overrideType)
            ? overrideType
            : _mediaDetector.DetectMediaType(filePath);
        var mediaSpecificFormat = mediaType == MediaType.Movie
            ? movieFormat
            : episodeFormat;
        var overrideValue = explicitPattern
            ?? mediaSpecificFormat
            ?? preset?.RenamePattern;
        var overrides = overrideValue is null
            ? null
            : new RenamePatternOverrides(
                overrideValue,
                overrideValue,
                overrideValue,
                overrideValue);
        if (mediaType is not MediaType.Movie
            and not MediaType.TvSeries
            and not MediaType.Anime
            and not MediaType.Music)
        {
            mediaType = MediaType.TvSeries;
        }

        var selected = RenamePatternSelector.Select(_appSettings, mediaType, overrides);
        return selected;
    }

    private static MatchingOptions CreateMatchingOptions(
        RenameSettings settings,
        MatchSelection? selection = null)
    {
        MatchCommand.TryParseMediaTypeOverride(
            settings.MediaTypeOverride,
            out var requestedMediaType);
        return new MatchingOptions(
            requestedMediaType == MediaType.Unknown ? null : requestedMediaType,
            selection,
            parsedMetadata: new ParsedMetadataTransformOptions(
                settings.ReplacementsBefore),
            maxCandidates: settings.Hits);
    }

    private bool TryResolveOutputRoot(
        RenameSettings settings,
        PresetDefinitionSettings? preset,
        IReadOnlyList<string> files,
        out string outputRoot,
        out string? error)
    {
        if (settings.Output is not null)
            return TryNormalizeOutputRoot(settings.Output, out outputRoot, out error);

        if (!string.IsNullOrWhiteSpace(preset?.OutputFolder))
            return TryNormalizeOutputRoot(preset.OutputFolder, out outputRoot, out error);

        var configuredRoots = files
            .Select(file => DetectMediaType(file, settings.MediaTypeOverride) == MediaType.Movie
                ? settings.MovieOutput ?? _appSettings.OutputFolders.MoviesRoot
                : settings.EpisodeOutput ?? _appSettings.OutputFolders.SeriesRoot)
            .Distinct(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal)
            .ToArray();
        if (configuredRoots.All(string.IsNullOrWhiteSpace))
        {
            var sharedRoot = TryGetSharedRoot(files);
            outputRoot = sharedRoot ?? string.Empty;
            if (!string.IsNullOrEmpty(sharedRoot))
            {
                error = null;
                return true;
            }

            error =
                "Input files span unrelated roots. Specify --output to authorize one explicit destination root.";
            return false;
        }

        if (configuredRoots.Any(string.IsNullOrWhiteSpace) || configuredRoots.Length > 1)
        {
            outputRoot = string.Empty;
            error =
                "Movies and TV files require different output roots. Specify --output or process each media type separately.";
            return false;
        }

        return TryNormalizeOutputRoot(configuredRoots[0], out outputRoot, out error);
    }

    private MediaType DetectMediaType(
        string filePath,
        string? mediaTypeOverride) =>
        MatchCommand.TryParseMediaTypeOverride(mediaTypeOverride, out var overrideType)
            ? overrideType
            : _mediaDetector.DetectMediaType(filePath);

    private static bool TryNormalizeOutputRoot(
        string path,
        out string outputRoot,
        out string? error)
    {
        try
        {
            outputRoot = Path.GetFullPath(path);
            if (File.Exists(outputRoot))
            {
                error = $"Output path is a file: {outputRoot}";
                return false;
            }

            error = null;
            return true;
        }
        catch (Exception ex) when (
            ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            outputRoot = string.Empty;
            error = $"Output root is invalid: {ex.Message}";
            return false;
        }
    }

    private bool TryParsePostActions(
        string? value,
        bool isDryRun,
        out HashSet<string> selected,
        out string? error)
    {
        selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        error = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;

        if (isDryRun)
        {
            error = "--apply cannot be used with --dry-run or --action test.";
            return false;
        }

        var names = value.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var known = _postActions.ToDictionary(action => action.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (!known.TryGetValue(name, out var action))
            {
                error = $"Unsupported post-action '{name}'. Supported: {string.Join(", ", known.Keys.Order())}.";
                return false;
            }

            if (!action.IsAvailable)
            {
                error = $"Post-action '{name}' is unavailable. Check its required configuration or tools.";
                return false;
            }

            selected.Add(action.Name);
        }

        if (selected.Count == 0)
        {
            error = "--apply requires at least one action name.";
            return false;
        }

        return true;
    }

    private static int WritePresetError(bool isJson, string presetName)
    {
        var message = $"Preset not found: {presetName}.";
        if (isJson)
            CliJsonOutput.WriteError("rename", message);
        else
            Console.Error.WriteLine($"Error: {message}");
        return CliExitCodes.UsageOrConfiguration;
    }

    private static int WriteUsageError(bool json, string message)
    {
        if (json)
            CliJsonOutput.WriteError("rename", message);
        else
            Console.Error.WriteLine($"Error: {message}");
        return CliExitCodes.UsageOrConfiguration;
    }

    private static void RenderTable(
        RenameExecutionResult[] results,
        bool dryRun)
    {
        var table = new Table()
            .Border(TableBorder.Rounded)
            .Title($"[bold]{(dryRun ? "Preview" : "Result")}[/]")
            .AddColumn("[bold]Original[/]")
            .AddColumn("[bold]New Name[/]")
            .AddColumn("[bold]Confidence[/]")
            .AddColumn("[bold]Status[/]");

        foreach (var result in results)
        {
            var organization = result.Organization;
            var warnings = organization.Warnings
                .Concat(result.EffectivePostActionWarnings)
                .ToArray();
            var status = result.OverallSuccess
                ? "[green]success[/]"
                : organization.Success
                    ? $"[yellow]rename succeeded; post-actions failed: " +
                      $"{Markup.Escape(string.Join("; ", result.EffectivePostActionWarnings))}[/]"
                    : $"[red]{Markup.Escape(string.Join("; ", warnings))}[/]";
            table.AddRow(
                Markup.Escape(Path.GetFileName(organization.OriginalPath)),
                Markup.Escape(organization.NewPath is null ? "-" : Path.GetFileName(organization.NewPath)),
                $"{organization.MatchConfidence:P0}",
                status);
        }

        AnsiConsole.Write(table);
    }

    private static void WriteJson(
        RenameExecutionResult[] results,
        bool dryRun)
    {
        var items = results.Select(result => CreateJsonItem(result, dryRun)).ToArray();
        var failed = results.Count(result => !result.OverallSuccess);
        CliJsonOutput.Write(
            "rename",
            GetJsonStatus(results),
            failed == 0 ? CliExitCodes.Success : CliExitCodes.Failure,
            items);
    }

    internal static RenameJsonItem CreateJsonItem(
        RenameExecutionResult result,
        bool dryRun)
    {
        var organization = result.Organization;
        var warnings = organization.Warnings
            .Concat(result.EffectivePostActionWarnings)
            .ToArray();
        return new RenameJsonItem(
            organization.OriginalPath,
            organization.NewPath,
            (float)Math.Round(organization.MatchConfidence, 2),
            result.OverallSuccess,
            organization.Success,
            result.PostActionsSucceeded,
            warnings,
            dryRun,
            organization.Candidates);
    }

    internal static string GetJsonStatus(IReadOnlyList<FileOrganizationResult> results)
    {
        var failed = results.Count(result => !result.Success);
        return failed == 0
            ? "success"
            : failed == results.Count ? "error" : "partial";
    }

    internal static string GetJsonStatus(IReadOnlyList<RenameExecutionResult> results)
    {
        var failed = results.Count(result => !result.OverallSuccess);
        return failed == 0
            ? "success"
            : failed == results.Count ? "error" : "partial";
    }

    internal static RenameExecutionResult ApplyPostActionOutcomes(
        FileOrganizationResult result,
        IReadOnlyList<PostProcessActionOutcome> outcomes)
    {
        var failures = outcomes
            .Where(outcome => !outcome.Success)
            .Select(outcome => $"Post-action '{outcome.ActionName}' failed or was unavailable.")
            .ToList();
        if (outcomes.Count == 0)
            failures.Add("No requested post-action completed.");

        return new RenameExecutionResult(
            result,
            failures.Count == 0,
            failures);
    }
}
