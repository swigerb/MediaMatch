using System.ComponentModel;
using MediaMatch.Application.Services;
using MediaMatch.CLI.Infrastructure;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Spectre.Console;
using Spectre.Console.Cli;

namespace MediaMatch.CLI.Commands;

/// <summary>Command settings for the <c>rename</c> CLI command.</summary>
internal sealed class RenameSettings : CommandSettings
{
    /// <summary>Gets or sets one or more paths to rename.</summary>
    [CommandOption("--path <PATH>")]
    [Description("Directory or file to rename; repeat for multiple paths")]
    public string[] Paths { get; set; } = [];

    /// <summary>Gets or sets the rename template pattern.</summary>
    [CommandOption("--pattern <PATTERN>")]
    [Description("Rename template; defaults to the configured series pattern")]
    public string? Pattern { get; set; }

    /// <summary>Gets or sets the output root for organized files.</summary>
    [CommandOption("--output <PATH>")]
    [Description("Output root; destinations are contained within this directory")]
    public string? Output { get; set; }

    /// <summary>Gets or sets whether to preview without renaming.</summary>
    [CommandOption("--dry-run")]
    [Description("Preview only; no files or post-actions are executed")]
    public bool DryRun { get; set; }

    /// <summary>Gets or sets whether to scan subdirectories recursively.</summary>
    [CommandOption("--recursive")]
    [Description("Scan subdirectories recursively")]
    public bool Recursive { get; set; }

    /// <summary>Gets or sets the named preset whose input filter should be applied.</summary>
    [CommandOption("--preset <NAME>")]
    [Description("Use the named preset's input filter")]
    public string? Preset { get; set; }

    /// <summary>Gets or sets the output format.</summary>
    [CommandOption("--format <FORMAT>")]
    [Description("Output format: table or json")]
    [DefaultValue("table")]
    public string Format { get; set; } = "table";

    /// <summary>Gets or sets the file action type.</summary>
    [CommandOption("--action <ACTION>")]
    [Description("File action: move, copy, hardlink, clone, test")]
    [DefaultValue("move")]
    public string Action { get; set; } = "move";

    /// <summary>Gets or sets explicit comma-separated post-process actions.</summary>
    [CommandOption("--apply <ACTIONS>")]
    [Description("Comma-separated supported actions: plex-refresh, jellyfin-refresh, thumbnail")]
    public string? Apply { get; set; }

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

        if (Pattern is not null && string.IsNullOrWhiteSpace(Pattern))
            return ValidationResult.Error("--pattern cannot be empty");

        if (!TryParseAction(Action, out _))
            return ValidationResult.Error(
                $"Invalid action: {Action}. Valid options: move, copy, hardlink, clone, test");

        if (Output is not null)
        {
            var fullOutput = Path.GetFullPath(Output);
            if (File.Exists(fullOutput))
                return ValidationResult.Error($"Output path is a file: {fullOutput}");
        }

        if (Apply is not null && string.IsNullOrWhiteSpace(Apply))
            return ValidationResult.Error("--apply requires at least one action name");

        return ValidationResult.Success();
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
    bool DryRun);

internal sealed class RenameCommand : AsyncCommand<RenameSettings>
{
    private readonly IRenamePreviewService _previewService;
    private readonly IFileOrganizationService _organizationService;
    private readonly PostProcessPipeline _postProcessPipeline;
    private readonly IReadOnlyList<IPostProcessAction> _postActions;
    private readonly AppSettings _appSettings;

    /// <summary>Initializes the production rename command.</summary>
    public RenameCommand(
        IRenamePreviewService previewService,
        IFileOrganizationService organizationService,
        PostProcessPipeline postProcessPipeline,
        IEnumerable<IPostProcessAction> postActions,
        AppSettings appSettings)
    {
        _previewService = previewService;
        _organizationService = organizationService;
        _postProcessPipeline = postProcessPipeline;
        _postActions = postActions.ToList();
        _appSettings = appSettings;
    }

    public override async Task<int> ExecuteAsync(
        CommandContext context,
        RenameSettings settings,
        CancellationToken cancellationToken)
    {
        var isJson = settings.Format.Equals("json", StringComparison.OrdinalIgnoreCase);
        RenameSettings.TryParseAction(settings.Action, out var action);
        var isDryRun = settings.DryRun || action == RenameAction.Test;
        var preset = ProductionWorkflowSettings.FindPreset(_appSettings, settings.Preset);
        if (settings.Preset is not null && preset is null)
            return WritePresetError(isJson, settings.Preset);
        var files = MediaFileScanner.ScanMany(
            settings.Paths.Select(Path.GetFullPath),
            settings.Recursive,
            preset);
        var pattern = settings.Pattern ?? _appSettings.RenamePatterns.SeriesPattern;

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

        var outputRoot = settings.Output is null
            ? TryGetSharedRoot(files)
            : Path.GetFullPath(settings.Output);
        if (outputRoot is null)
        {
            return WriteUsageError(
                isJson,
                "Input files span unrelated roots. Specify --output to authorize one explicit destination root.");
        }

        var results = await ExecuteOperationAsync(
            files,
            pattern,
            outputRoot,
            action,
            isDryRun,
            isJson,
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

        if (!isJson)
        {
            var succeeded = executionResults.Length - failed;
            var status = failed > 0
                ? $"\n[green]{succeeded} succeeded[/], [red]{failed} failed[/]"
                : $"\n[green]All {succeeded} file(s) processed successfully.[/]";
            AnsiConsole.MarkupLine(status);
        }

        return exitCode;
    }

    private async Task<FileOrganizationResult[]> ExecuteOperationAsync(
        IReadOnlyList<string> files,
        string pattern,
        string outputRoot,
        RenameAction action,
        bool isDryRun,
        bool isJson,
        CancellationToken cancellationToken)
    {
        var plan = await _previewService
            .PreviewPlanAsync(files, pattern, outputRoot, action, cancellationToken)
            .ConfigureAwait(false);
        if (isDryRun || isJson && action == RenameAction.Test)
            return plan.Items.ToArray();

        if (isJson)
            return (await _organizationService.ApplyAsync(plan, cancellationToken).ConfigureAwait(false)).ToArray();

        return await AnsiConsole.Progress()
            .StartAsync(async progress =>
            {
                var task = progress.AddTask("Organizing files", maxValue: files.Count);
                var results = await _organizationService
                    .ApplyAsync(plan, cancellationToken)
                    .ConfigureAwait(false);
                task.Value = files.Count;
                return results.ToArray();
            }).ConfigureAwait(false);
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
            dryRun);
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
