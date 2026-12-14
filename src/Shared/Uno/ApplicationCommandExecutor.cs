using System.Globalization;
using MediaMatch.Application.Commands;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;
using MediaMatch.Infrastructure.Http;

#if MEDIAMATCH_UNO_LINUX
namespace MediaMatch.App.Linux.Services;
#elif MEDIAMATCH_UNO_MACOS
namespace MediaMatch.App.macOS.Services;
#else
namespace MediaMatch.App.Services;
#endif

public sealed class ApplicationCommandExecutor : ICommandExecutor
{
    private readonly IMediaAnalysisService _analysisService;
    private readonly IMatchingPipeline _matchingPipeline;
    private readonly ISettingsRepository _settingsRepository;
    private readonly ILiveSettingsService _liveSettings;
    private readonly MediaFileDiscovery _discovery;
    private readonly ProductionWorkflowSettings _workflowSettings;
    private readonly MediaDetector _mediaDetector;
    private readonly IRenamePreviewService _previewService;
    private readonly IFileOrganizationService _organizationService;
    private readonly ReviewedPlanService _reviewedPlans;
    private readonly PostProcessPipeline _postProcessPipeline;
    private readonly IReadOnlyList<IPostProcessAction> _postActions;
    private readonly MetadataCache _cache;
    private readonly IMetadataRequestContext _metadataRequestContext;
    private readonly IReadOnlyList<IMovieProvider> _movieProviders;
    private readonly IReadOnlyList<IEpisodeProvider> _episodeProviders;
    private readonly IReadOnlyList<ISubtitleProvider> _subtitleProviders;

    public ApplicationCommandExecutor(
        IMediaAnalysisService analysisService,
        IMatchingPipeline matchingPipeline,
        ISettingsRepository settingsRepository,
        ILiveSettingsService liveSettings,
        MediaFileDiscovery discovery,
        ProductionWorkflowSettings workflowSettings,
        MediaDetector mediaDetector,
        IRenamePreviewService previewService,
        IFileOrganizationService organizationService,
        ReviewedPlanService reviewedPlans,
        MetadataCache cache,
        IEnumerable<IMovieProvider> movieProviders,
        IEnumerable<IEpisodeProvider> episodeProviders,
        IEnumerable<ISubtitleProvider> subtitleProviders,
        IMetadataRequestContext metadataRequestContext,
        PostProcessPipeline? postProcessPipeline = null,
        IEnumerable<IPostProcessAction>? postActions = null)
    {
        _analysisService = analysisService;
        _matchingPipeline = matchingPipeline;
        _settingsRepository = settingsRepository;
        _liveSettings = liveSettings;
        _discovery = discovery;
        _workflowSettings = workflowSettings;
        _mediaDetector = mediaDetector;
        _previewService = previewService;
        _organizationService = organizationService;
        _reviewedPlans = reviewedPlans;
        _postActions = postActions?.ToArray() ?? [];
        _postProcessPipeline = postProcessPipeline ??
            new PostProcessPipeline(_postActions);
        _cache = cache;
        _metadataRequestContext = metadataRequestContext;
        _movieProviders = movieProviders.ToArray();
        _episodeProviders = episodeProviders.ToArray();
        _subtitleProviders = subtitleProviders.ToArray();
    }

    public async Task<CommandExecutionResult> ExecuteAsync(
        CommandRequest request,
        CommandExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var writer = new CommandEventWriter(context);
        var preflightFailure = ValidateNativeOptions(request);
        if (preflightFailure is not null)
            return preflightFailure;

        try
        {
            CommandConfigurationSnapshot? configuration = request is
                ConfigRecoveryShowRequest
                ? null
                : await CommandConfigurationResolver
                    .ResolveAsync(
                        request.Output.ConfigurationPath,
                        request.Output.IgnoreConfiguration,
                        context.WorkingDirectory,
                        request is RenameRequest { PlanPath: not null }
                            ? _ => Task.FromResult(new AppSettings())
                            : _settingsRepository.LoadAsync,
                        cancellationToken)
                    .ConfigureAwait(false);
            var invocationSettings = configuration?.Settings;
            request = CommandDefaultsMerger.Apply(
                request,
                invocationSettings ?? new AppSettings());
            var validationErrors = CommandRequestValidator.Validate(
                request,
                new RegisteredDataSourceCatalog(
                    _movieProviders,
                    _episodeProviders),
                context.WorkingDirectory);
            if (validationErrors.Count > 0)
            {
                return new CommandExecutionResult(
                    request.Command,
                    "error",
                    MediaMatchExitCodes.UsageOrConfiguration,
                    Errors: validationErrors,
                    Message: validationErrors[0]);
            }
            var mergedPreflightFailure = ValidateNativeOptions(request);
            if (mergedPreflightFailure is not null)
                return mergedPreflightFailure;
            var invocationContext =
                _metadataRequestContext as IInvocationSettingsContext;
            var requiresInvocationScope = configuration?.RequiresInvocationScope == true &&
                request is ScanRequest or MatchRequest or RenameRequest or
                    SubtitleRequest or CacheClearRequest or ConfigCheckRequest;
            if (requiresInvocationScope &&
                invocationContext is null &&
                invocationSettings is not null)
            {
                return CommandExecutionResult.Failure(
                    request.Command,
                    "Invocation-local configuration isolation is unavailable on this host.",
                    MediaMatchExitCodes.UsageOrConfiguration);
            }
            if (configuration is not null && request.Output.Verbose)
            {
                await writer
                    .WriteDiagnosticAsync(
                        configuration.Diagnostic,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            using var settingsScope = requiresInvocationScope
                ? invocationContext!.BeginSettings(invocationSettings!)
                : null;
            var language = request switch
            {
                MatchRequest match => match.Language,
                RenameRequest rename => rename.Language,
                _ => null
            };
            using var languageScope = language is null
                ? null
                : _metadataRequestContext.BeginLanguage(language);
            return request switch
            {
                ScanRequest scan => await ExecuteScanAsync(
                    scan,
                    context,
                    writer,
                    invocationSettings,
                    cancellationToken),
                MatchRequest match => await ExecuteMatchAsync(
                    match,
                    context,
                    writer,
                    invocationSettings,
                    cancellationToken),
                RenameRequest rename => await ExecuteRenameAsync(
                    rename,
                    context,
                    writer,
                    invocationSettings,
                    cancellationToken),
                SubtitleRequest subtitle => await ExecuteSubtitleAsync(subtitle, context, writer, cancellationToken),
                CacheClearRequest cache => await ExecuteCacheClearAsync(cache, writer, cancellationToken),
                ConfigSetRequest set => await ExecuteConfigSetAsync(
                    set,
                    writer,
                    configuration,
                    cancellationToken),
                ConfigGetRequest get => await ExecuteConfigGetAsync(
                    get,
                    writer,
                    invocationSettings!,
                    cancellationToken),
                ConfigListRequest list => await ExecuteConfigListAsync(
                    list,
                    writer,
                    invocationSettings!,
                    cancellationToken),
                ConfigCheckRequest check => await ExecuteConfigCheckAsync(check, writer, cancellationToken),
                ConfigDumpRequest dump => await ExecuteConfigDumpAsync(
                    dump,
                    writer,
                    invocationSettings!,
                    cancellationToken),
                ConfigRecoveryShowRequest => CommandExecutionResult.Failure(
                    request.Command,
                    "Legacy recovery inspection is not available through the native console. Use the terminal companion for recovery evidence.",
                    MediaMatchExitCodes.UsageOrConfiguration),
                _ => CommandExecutionResult.Failure(
                    request.Command,
                    $"Unsupported command request '{request.GetType().Name}'.",
                    MediaMatchExitCodes.UsageOrConfiguration)
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is
            SettingsPersistenceException or
            ReviewedPlanValidationException or
            ArgumentException)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                SensitiveDataRedactor.RedactText(ex.Message),
                MediaMatchExitCodes.UsageOrConfiguration);
        }
        catch (Exception ex) when (ex is
            InvalidOperationException or
            IOException or
            NotSupportedException)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                SensitiveDataRedactor.RedactText(ex.Message));
        }
    }

    private async Task<CommandExecutionResult> ExecuteScanAsync(
        ScanRequest request,
        CommandExecutionContext context,
        CommandEventWriter writer,
        AppSettings? invocationSettings,
        CancellationToken ct)
    {
        using var bypass = request.NoCache ? _cache.BeginBypassScope() : null;
        var files = await DiscoverAsync(
            request.Paths,
            request.Recursive,
            request.Preset,
            request.Mask,
            request.IgnorePatterns,
            context.WorkingDirectory,
            ct,
            invocationSettings);
        var items = new List<object>(files.Count);

        for (var index = 0; index < files.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            if (!request.Output.Quiet)
                await writer.WriteProgressAsync("Scan", index, files.Count, files[index], ct);
            var mediaType = ResolveMediaType(request.MediaType, files[index]);
            await writer.WriteDiffAsync(
                files[index],
                null,
                CommandItemState.Succeeded,
                messages: new[] { mediaType.ToString() },
                cancellationToken: ct);
            items.Add(new
            {
                path = files[index],
                mediaType = mediaType.ToString()
            });
        }

        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            items,
            files.Count == 0 ? "No media files found." : $"Scanned {files.Count} file(s).");
    }

    private async Task<CommandExecutionResult> ExecuteMatchAsync(
        MatchRequest request,
        CommandExecutionContext context,
        CommandEventWriter writer,
        AppSettings? invocationSettings,
        CancellationToken ct)
    {
        using var bypass = request.NoCache ? _cache.BeginBypassScope() : null;
        var files = await DiscoverAsync(
            request.Paths,
            request.Recursive,
            request.Preset,
            request.Mask,
            request.IgnorePatterns,
            context.WorkingDirectory,
            ct,
            invocationSettings);
        var exactPipeline = request.ProviderSelection is null
            ? null
            : _matchingPipeline as MatchingPipeline;
        var items = new List<object>(files.Count);

        for (var index = 0; index < files.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            if (!request.Output.Quiet)
                await writer.WriteProgressAsync("Match", index, files.Count, files[index], ct);
            var analysis = await _analysisService
                .AnalyzeAsync(files[index], ct)
                .ConfigureAwait(false);
            if (TryParseMediaType(request.MediaType, out var overrideType))
                analysis = analysis with { MediaType = overrideType };
            var selection = ProviderSelectionConverter.Convert(
                request.ProviderSelection,
                request.MediaType,
                analysis.MediaType);
            MatchResult? match = request.DetectOnly
                ? null
                : selection is null &&
                    ProviderSelectionConverter.HasExactIdentity(
                        request.ProviderSelection)
                    ? MatchResult.NoMatch(analysis.MediaType)
                    : await MatchAsync(
                            files[index],
                            request.MediaType,
                            selection,
                            exactPipeline,
                            ct)
                        .ConfigureAwait(false);
            if (match is not null &&
                (selection is null || selection.IsProviderOnly) &&
                match.IsAmbiguous &&
                !request.Output.Batch)
            {
                var selectedCandidate = await SelectCandidateAsync(
                    context,
                    files[index],
                    match.Candidates!,
                    ct);
                if (selectedCandidate is not null)
                {
                    var candidateSelection = selectedCandidate.ToSelection();
                    match = await MatchAsync(
                            files[index],
                            request.MediaType,
                            candidateSelection,
                            RequireExactPipeline(),
                            ct)
                        .ConfigureAwait(false);
                }
            }
            var state = request.DetectOnly
                ? CommandItemState.Succeeded
                : match!.IsApplyReady
                ? CommandItemState.Succeeded
                : match.IsMatch
                    ? CommandItemState.Skipped
                    : CommandItemState.Failed;
            await writer.WriteDiffAsync(
                files[index],
                null,
                state,
                match?.Confidence,
                match?.IsAmbiguous == true
                    ? new[] { "Multiple candidates require an explicit selection." }
                    : Array.Empty<string>(),
                ct);
            items.Add(new
            {
                path = files[index],
                type = analysis.MediaType.ToString(),
                title = analysis.CleanTitle,
                mediaType = (match?.MediaType ?? analysis.MediaType).ToString(),
                match?.Confidence,
                provider = match?.ProviderSource,
                IsMatch = match?.IsMatch ?? false,
                IsAmbiguous = match?.IsAmbiguous ?? false,
                IsApplyReady = match?.IsApplyReady ?? false,
                candidates = match?.Candidates?.Take(request.Hits).ToArray()
            });
        }

        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            items,
            files.Count == 0 ? "No media files found." : $"Matched {files.Count} file(s).");
    }

    private async Task<CommandExecutionResult> ExecuteRenameAsync(
        RenameRequest request,
        CommandExecutionContext context,
        CommandEventWriter writer,
        AppSettings? invocationSettings,
        CancellationToken ct)
    {
        var actionIsDryRun = request.DryRun || request.Action == RenameAction.Test;
        if (!RenamePostActionService.TrySelect(
                request.PostActions,
                actionIsDryRun,
                _postActions,
                out var postActions,
                out var postActionError))
        {
            return CommandExecutionResult.Failure(
                request.Command,
                SensitiveDataRedactor.RedactText(postActionError!),
                MediaMatchExitCodes.UsageOrConfiguration);
        }

        if (request.PlanPath is not null)
            return await ExecuteReviewedPlanAsync(request, context, writer, ct);

        using var bypass = request.NoCache ? _cache.BeginBypassScope() : null;
        var settings = invocationSettings ??
            await _settingsRepository.LoadAsync(ct).ConfigureAwait(false);
        var files = await DiscoverAsync(
            request.Paths,
            request.Recursive,
            request.Preset,
            request.Mask,
            request.IgnorePatterns,
            context.WorkingDirectory,
            ct,
            settings);
        var plans = await BuildPreviewPlansAsync(request, context, settings, files, ct);
        var items = plans.SelectMany(plan => plan.Items).ToArray();
        if (request.SavePlanPath is not null)
        {
            foreach (var plan in plans)
                await WritePlanAsync(writer, plan.Items, ct);

            if (plans.Count != 1)
                return CommandExecutionResult.Failure(
                    request.Command,
                    "Saving one reviewed plan requires one output root; split per-media output roots into separate commands.",
                    MediaMatchExitCodes.UsageOrConfiguration);

            var savePath = Resolve(context.WorkingDirectory, request.SavePlanPath);
            await _reviewedPlans.SaveAsync(plans[0], savePath, ct).ConfigureAwait(false);
            return CommandExecutionResult.SuccessWithItems(
                request.Command,
                new { plan = savePath, items },
                $"Reviewed plan saved: {savePath}");
        }

        if (actionIsDryRun)
        {
            foreach (var plan in plans)
                await WritePlanAsync(writer, plan.Items, ct);

            return CommandExecutionResult.SuccessWithItems(
                request.Command,
                items,
                $"Dry run completed for {items.Length} item(s); no files changed.");
        }

        if (!IsNativeApplyEnabled)
            return CommandExecutionResult.Failure(
                request.Command,
                "File mutation is explicitly unavailable on this native host. No files were changed.",
                MediaMatchExitCodes.UsageOrConfiguration);

        if (plans.Count == 0)
            return CommandExecutionResult.SuccessWithItems(
                request.Command,
                Array.Empty<RenameExecutionItem>(),
                "No media files found.");

        var executionResults = new List<RenameExecutionResult>();
        foreach (var plan in plans)
        {
            var applied = await _organizationService
                .ApplyAsync(plan, ct)
                .ConfigureAwait(false);
            var completed = await RenamePostActionService
                .ExecuteAfterApplyAsync(
                    applied,
                    postActions,
                    _postProcessPipeline,
                    ct)
                .ConfigureAwait(false);
            executionResults.AddRange(completed);
        }

        await WriteExecutionAsync(writer, executionResults, ct)
            .ConfigureAwait(false);
        var failed = executionResults.Count(result => !result.OverallSuccess);
        var status = failed == 0
            ? "success"
            : failed == executionResults.Count
                ? "error"
                : "partial";
        var exitCode = failed == 0
            ? MediaMatchExitCodes.Success
            : MediaMatchExitCodes.OperationalFailure;
        return CommandExecutionResult.WithItems(
            request.Command,
            status,
            exitCode,
            executionResults
                .Select(result =>
                    RenamePostActionService.CreateItem(result, dryRun: false))
                .ToArray(),
            failed == 0
                ? $"Applied {executionResults.Count} item(s)."
                : $"{failed} item(s) failed after rename or post-actions.");
    }

    private async Task<CommandExecutionResult> ExecuteReviewedPlanAsync(
        RenameRequest request,
        CommandExecutionContext context,
        CommandEventWriter writer,
        CancellationToken ct)
    {
        var planPath = Resolve(context.WorkingDirectory, request.PlanPath!);
        var plan = await _reviewedPlans
            .LoadHandleAsync(planPath, ct)
            .ConfigureAwait(false);
        await WritePlanAsync(writer, plan.Items, ct);

        if (request.DryRun || plan.Action == RenameAction.Test)
            return CommandExecutionResult.SuccessWithItems(
                request.Command,
                plan.Items,
                $"Reviewed plan {plan.Id:N} is valid; no files changed.");

        if (!IsNativeApplyEnabled)
            return CommandExecutionResult.Failure(
                request.Command,
                "File mutation is explicitly unavailable on this native host. The plan remains valid and was not applied.",
                MediaMatchExitCodes.UsageOrConfiguration);

        if (!request.Confirmed)
        {
            if (request.Output.Batch)
                return CommandExecutionResult.Failure(
                    request.Command,
                    "Batch apply requires --yes for an exact reviewed plan.",
                    MediaMatchExitCodes.UsageOrConfiguration);

            var approved = await context.Interaction
                .ConfirmAsync(
                    $"Apply reviewed plan {plan.Id:N} to {plan.Items.Count} item(s)?",
                    defaultValue: false,
                    ct)
                .ConfigureAwait(false);
            if (!approved)
                return CommandExecutionResult.Failure(
                    request.Command,
                    "Reviewed plan was not applied.");
        }

        var results = await _reviewedPlans
            .ApplyAsync(plan, _organizationService, ct)
            .ConfigureAwait(false);
        await WritePlanAsync(writer, results, ct);
        var failed = results.Count(result => !result.Success);
        return failed == 0
            ? CommandExecutionResult.SuccessWithItems(
                request.Command,
                results,
                $"Applied {results.Count} reviewed item(s).")
            : CommandExecutionResult.Failure(
                request.Command,
                $"{failed} reviewed item(s) failed.");
    }

    private async Task<CommandExecutionResult> ExecuteSubtitleAsync(
        SubtitleRequest request,
        CommandExecutionContext context,
        CommandEventWriter writer,
        CancellationToken ct)
    {
        var path = Resolve(context.WorkingDirectory, request.Path);
        var providers = _subtitleProviders.Where(provider => provider.IsAvailable).ToArray();
        if (providers.Length == 0)
            return CommandExecutionResult.Failure(
                request.Command,
                "No subtitle provider is configured.",
                MediaMatchExitCodes.UsageOrConfiguration);

        var query = Path.GetFileNameWithoutExtension(path);
        var results = new List<SubtitleDescriptor>();
        foreach (var provider in providers)
        {
            ct.ThrowIfCancellationRequested();
            if (!request.Output.Quiet)
                await writer.WriteMessageAsync(
                    $"Searching {provider.Name}.",
                    cancellationToken: ct);
            try
            {
                results.AddRange(
                    await provider.SearchAsync(query, request.Language, ct).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return CommandExecutionResult.Failure(
                    request.Command,
                    $"{provider.Name}: {SensitiveDataRedactor.RedactText(ex.Message)}");
            }
        }

        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            results,
            $"Found {results.Count} subtitle(s).");
    }

    private async Task<CommandExecutionResult> ExecuteCacheClearAsync(
        CacheClearRequest request,
        CommandEventWriter writer,
        CancellationToken ct)
    {
        var cleared = await _cache.ClearAsync(ct).ConfigureAwait(false);
        var message = cleared
            ? "Metadata cache cleared."
            : "Metadata cache could not be completely cleared.";
        if (!request.Output.Quiet || !cleared)
        {
            await writer.WriteMessageAsync(
                message,
                cleared ? CommandMessageSeverity.Success : CommandMessageSeverity.Error,
                ct);
        }
        return cleared
            ? CommandExecutionResult.SuccessWithItems("cache clear", new { cleared }, message)
            : CommandExecutionResult.Failure("cache clear", message);
    }

    private async Task<CommandExecutionResult> ExecuteConfigSetAsync(
        ConfigSetRequest request,
        CommandEventWriter writer,
        CommandConfigurationSnapshot? configuration,
        CancellationToken ct)
    {
        var normalized = ConsoleConfigurationKeys.Normalize(request.Key);
        await _settingsRepository
            .UpdateAsync(
                settings => ConsoleConfigurationKeys.Set(settings, normalized, request.Value),
                ct)
            .ConfigureAwait(false);
        await _liveSettings.ApplySavedAsync(ct).ConfigureAwait(false);
        if (!request.Output.Quiet)
        {
            await writer.WriteMessageAsync(
                $"Saved {normalized}.",
                CommandMessageSeverity.Success,
                ct);
        }
        var warning = configuration?.DiscoveredFileMutationWarning;
        if (warning is not null)
        {
            await writer.WriteMessageAsync(
                warning,
                CommandMessageSeverity.Warning,
                ct);
        }
        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            new { key = normalized, updated = true },
            warning is null ? "Setting saved." : $"Setting saved. {warning}");
    }

    private async Task<CommandExecutionResult> ExecuteConfigGetAsync(
        ConfigGetRequest request,
        CommandEventWriter writer,
        AppSettings settings,
        CancellationToken ct)
    {
        var normalized = ConsoleConfigurationKeys.Normalize(request.Key);
        var value = ConsoleConfigurationKeys.Get(settings, normalized);
        var display = ConsoleConfigurationKeys.Display(
            normalized,
            value,
            request.Reveal);
        if (!request.Output.Quiet)
        {
            await writer.WriteMessageAsync(
                $"{normalized} = {display}",
                CommandMessageSeverity.Information,
                ct);
        }
        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            new
            {
                key = normalized,
                value = display,
                secret = ConsoleConfigurationKeys.IsSecret(normalized)
            });
    }

    private async Task<CommandExecutionResult> ExecuteConfigListAsync(
        ConfigListRequest request,
        CommandEventWriter writer,
        AppSettings settings,
        CancellationToken ct)
    {
        var items = ConsoleConfigurationKeys.All
            .Select(key => new
            {
                key,
                value = ConsoleConfigurationKeys.Display(
                    key,
                    ConsoleConfigurationKeys.Get(settings, key),
                    request.Reveal),
                secret = ConsoleConfigurationKeys.IsSecret(key)
            })
            .ToArray();
        if (!request.Output.Quiet)
        {
            foreach (var item in items)
                await writer.WriteMessageAsync($"{item.key} = {item.value}", cancellationToken: ct);
        }
        return CommandExecutionResult.SuccessWithItems(request.Command, items);
    }

    private async Task<CommandExecutionResult> ExecuteConfigCheckAsync(
        ConfigCheckRequest request,
        CommandEventWriter writer,
        CancellationToken ct)
    {
        var providerInstances = _movieProviders.Cast<object>()
            .Concat(_episodeProviders)
            .Concat(_subtitleProviders)
            .ToArray();
        var providers = providerInstances
            .Select(ProviderName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name =>
            {
                var instance = providerInstances.First(candidate =>
                    ProviderName(candidate).Equals(name, StringComparison.OrdinalIgnoreCase));
                return new
                {
                    name,
                    configured = instance is not IConfiguredMetadataProvider configured ||
                        configured.IsConfigured
                };
            })
            .ToArray();
        if (!request.Output.Quiet)
        {
            foreach (var provider in providers)
                await writer.WriteMessageAsync(
                    $"{provider.name}: {(provider.configured ? "configured" : "not configured")}",
                    provider.configured
                        ? CommandMessageSeverity.Success
                        : CommandMessageSeverity.Warning,
                    ct);
        }
        return CommandExecutionResult.SuccessWithItems("config check", providers);

        static string ProviderName(object provider) =>
            provider switch
            {
                IMovieProvider movie => movie.Name,
                IEpisodeProvider episode => episode.Name,
                ISubtitleProvider subtitle => subtitle.Name,
                _ => string.Empty
            };
    }

    private async Task<CommandExecutionResult> ExecuteConfigDumpAsync(
        ConfigDumpRequest request,
        CommandEventWriter writer,
        AppSettings settings,
        CancellationToken ct)
    {
        var items = ConsoleConfigurationKeys.All.ToDictionary(
            key => key,
            key => ConsoleConfigurationKeys.Display(
                key,
                ConsoleConfigurationKeys.Get(settings, key),
                request.Reveal),
            StringComparer.OrdinalIgnoreCase);
        if (!request.Output.Quiet)
        {
            foreach (var item in items)
                await writer.WriteMessageAsync(
                    $"{item.Key} = {item.Value}",
                    cancellationToken: ct);
        }
        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            items,
            $"Configuration dump includes {items.Count} key(s).");
    }

    private async Task<IReadOnlyList<string>> DiscoverAsync(
        IReadOnlyList<string> paths,
        bool recursive,
        string? presetName,
        string? mask,
        IReadOnlyList<string> ignore,
        string workingDirectory,
        CancellationToken ct,
        AppSettings? suppliedSettings = null)
    {
        ct.ThrowIfCancellationRequested();
        var settings = suppliedSettings ??
            await _settingsRepository.LoadAsync(ct).ConfigureAwait(false);
        var preset = ProductionWorkflowSettings.FindPreset(settings, presetName);
        if (presetName is not null && preset is null)
            throw new ArgumentException($"Preset not found: {presetName}.");

        var includePatterns = string.IsNullOrWhiteSpace(mask)
            ? null
            : mask.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return _discovery.ScanMany(
            paths.Select(path => Resolve(workingDirectory, path)),
            recursive,
            root =>
            {
                var options = ProductionWorkflowSettings.CreateFilterOptions(
                    root,
                    preset,
                    ignore);
                return includePatterns is null
                    ? options
                    : options with { IncludePatterns = includePatterns };
            });
    }

    private async Task<IReadOnlyList<FileOrganizationPlan>> BuildPreviewPlansAsync(
        RenameRequest request,
        CommandExecutionContext context,
        AppSettings settings,
        IReadOnlyList<string> files,
        CancellationToken ct)
    {
        var groups = files
            .GroupBy(
                file => new PreviewGroup(
                    GetOutputRoot(request, settings, file, context.WorkingDirectory),
                    SelectPattern(request, settings, file)))
            .ToArray();
        var plans = new List<FileOrganizationPlan>(groups.Length);
        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            var results = new List<FileOrganizationResult>();
            foreach (var file in group)
            {
                var selection = ProviderSelectionConverter.Convert(
                    request.ProviderSelection,
                    request.MediaType,
                    ResolveMediaType(request.MediaType, file));
                if (selection is not null)
                {
                    if (_previewService is not IMatchSelectionPreviewService &&
                        _previewService is not IOptionsRenamePreviewService)
                        throw new InvalidOperationException(
                            "Exact provider selection is unavailable.");
                    var selected = await ParsedMetadataRenamePreviewInvoker
                        .PreviewSelectedAsync(
                            _previewService,
                            file,
                            group.Key.Pattern,
                            group.Key.OutputRoot,
                            CreateMatchingOptions(request, selection),
                            ct)
                        .ConfigureAwait(false);
                    if (selection.IsProviderOnly &&
                        selected.Candidates is { Count: > 1 } &&
                        !request.Output.Batch)
                    {
                        var candidate = await SelectCandidateAsync(
                            context,
                            file,
                            selected.Candidates,
                            ct);
                        if (candidate is not null)
                        {
                            selected = await ParsedMetadataRenamePreviewInvoker
                                .PreviewSelectedAsync(
                                    _previewService,
                                    file,
                                    group.Key.Pattern,
                                    group.Key.OutputRoot,
                                    CreateMatchingOptions(
                                        request,
                                        candidate.ToSelection()),
                                    ct)
                                .ConfigureAwait(false);
                        }
                    }
                    results.Add(selected);
                }
                else if (ProviderSelectionConverter.HasExactIdentity(
                             request.ProviderSelection))
                {
                    results.Add(FileOrganizationResult.Failed(
                        file,
                        "The exact provider selection does not have a route for this media type."));
                }
                else
                {
                    var previewPlan = await ParsedMetadataRenamePreviewInvoker
                        .PreviewPlanAsync(
                            _previewService,
                            new[] { file },
                            group.Key.Pattern,
                            group.Key.OutputRoot,
                            request.Action,
                            CreateMatchingOptions(request),
                            ct)
                        .ConfigureAwait(false);
                    foreach (var item in previewPlan.Items)
                    {
                        if (item.Candidates is not { Count: > 1 } ||
                            request.Output.Batch)
                        {
                            results.Add(item);
                            continue;
                        }

                        var selectedCandidate = await SelectCandidateAsync(
                            context,
                            item.OriginalPath,
                            item.Candidates,
                            ct);
                        if (selectedCandidate is null)
                        {
                            results.Add(item);
                            continue;
                        }

                        if (_previewService is not IMatchSelectionPreviewService &&
                            _previewService is not IOptionsRenamePreviewService)
                            throw new InvalidOperationException(
                                "Exact provider selection is unavailable.");
                        results.Add(await ParsedMetadataRenamePreviewInvoker
                            .PreviewSelectedAsync(
                                _previewService,
                                item.OriginalPath,
                                group.Key.Pattern,
                                group.Key.OutputRoot,
                                CreateMatchingOptions(
                                    request,
                                    selectedCandidate.ToSelection()),
                                ct)
                            .ConfigureAwait(false));
                    }
                }
            }

            var plan = new FileOrganizationPlan(
                Guid.NewGuid(),
                group.Key.OutputRoot,
                request.Action,
                CompanionPlanBuilder.Expand(
                    results,
                    includeSubtitles: true,
                    includeSidecars: true));
            plans.Add(RenamePathTransformer.Apply(
                plan,
                new RenamePathTransformOptions(
                    request.Lowercase,
                    request.Scene,
                    request.ReplacementsAfter)));
        }

        return plans;
    }

    private string SelectPattern(
        RenameRequest request,
        AppSettings settings,
        string file)
    {
        var mediaType = TryParseMediaType(request.MediaType, out var overrideType)
            ? overrideType
            : _mediaDetector.DetectMediaType(file);
        var pattern = request.Pattern ??
            (mediaType == MediaType.Movie
                ? request.MovieFormat
                : request.EpisodeFormat);
        return _workflowSettings.SelectRenamePattern(
            settings,
            file,
            pattern,
            ProductionWorkflowSettings.FindPreset(settings, request.Preset),
            mediaType);
    }

    private static MatchingOptions CreateMatchingOptions(
        RenameRequest request,
        MatchSelection? selection = null)
    {
        TryParseMediaType(request.MediaType, out var requestedMediaType);
        return new MatchingOptions(
            requestedMediaType == MediaType.Unknown ? null : requestedMediaType,
            selection,
            parsedMetadata: new ParsedMetadataTransformOptions(
                request.ReplacementsBefore));
    }

    private string GetOutputRoot(
        RenameRequest request,
        AppSettings settings,
        string file,
        string workingDirectory)
    {
        var mediaType = TryParseMediaType(request.MediaType, out var overrideType)
            ? overrideType
            : _mediaDetector.DetectMediaType(file);
        var configured = mediaType == MediaType.Movie
            ? request.MovieOutputRoot
            : request.EpisodeOutputRoot;
        var root = request.OutputRoot ??
            configured ??
            (mediaType == MediaType.Movie
                ? settings.OutputFolders.MoviesRoot
                : settings.OutputFolders.SeriesRoot);
        if (string.IsNullOrWhiteSpace(root))
            root = Path.GetDirectoryName(file) ?? workingDirectory;
        return Resolve(workingDirectory, root);
    }

    private async Task WritePlanAsync(
        CommandEventWriter writer,
        IReadOnlyList<FileOrganizationResult> items,
        CancellationToken ct)
    {
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            await writer.WriteDiffAsync(
                item.OriginalPath,
                item.NewPath,
                item.Success
                    ? CommandItemState.Succeeded
                    : CommandItemState.Failed,
                item.MatchConfidence,
                item.Warnings,
                ct);
        }
    }

    private async Task WriteExecutionAsync(
        CommandEventWriter writer,
        IReadOnlyList<RenameExecutionResult> results,
        CancellationToken ct)
    {
        foreach (var result in results)
        {
            ct.ThrowIfCancellationRequested();
            await writer.WriteDiffAsync(
                result.Organization.OriginalPath,
                result.Organization.NewPath,
                result.OverallSuccess
                    ? CommandItemState.Succeeded
                    : CommandItemState.Failed,
                result.Organization.MatchConfidence,
                result.Organization.Warnings
                    .Concat(result.EffectivePostActionWarnings)
                    .ToArray(),
                ct);
        }
    }

    private MediaType ResolveMediaType(string? requested, string filePath) =>
        ProviderSelectionConverter.TryParseMediaType(requested, out var mediaType)
            ? mediaType
            : _mediaDetector.DetectMediaType(filePath);

    private static bool TryParseMediaType(string? requested, out MediaType mediaType)
    {
        return ProviderSelectionConverter.TryParseMediaType(requested, out mediaType);
    }

    private async Task<MatchResult> MatchAsync(
        string filePath,
        string? requestedMediaType,
        MatchSelection? selection,
        MatchingPipeline? exactPipeline,
        CancellationToken ct)
    {
        if (_matchingPipeline is IOptionsMatchingPipeline operationPipeline)
        {
            TryParseMediaType(requestedMediaType, out var requestedType);
            return await operationPipeline
                .ProcessAsync(
                    filePath,
                    new MatchingOptions(
                        requestedType == MediaType.Unknown ? null : requestedType,
                        selection),
                    ct)
                .ConfigureAwait(false);
        }

        if (selection is null)
            return await _matchingPipeline
                .ProcessAsync(filePath, ct)
                .ConfigureAwait(false);

        if (exactPipeline is null)
            throw new InvalidOperationException(
                "Exact provider selection is unavailable.");

        return await exactPipeline
                .ProcessAsync(filePath, selection, ct)
                .ConfigureAwait(false);
    }

    private static string Resolve(string workingDirectory, string path) =>
        Path.GetFullPath(
            Path.IsPathRooted(path)
                ? path
                : Path.Combine(workingDirectory, path));

    private async Task<SelectedCandidate?> SelectCandidateAsync(
        CommandExecutionContext context,
        string filePath,
        IReadOnlyList<MatchIdentity> candidates,
        CancellationToken ct)
    {
        if (candidates.Count < 2)
            return null;

        var selected = await context.Interaction
            .SelectAsync(
                $"Select the exact match for {Path.GetFileName(filePath)}.",
                candidates
                    .Select((candidate, index) => new CommandSelectionOption(
                        index.ToString(CultureInfo.InvariantCulture),
                        candidate.DisplayText,
                        candidate.ProviderSource))
                    .ToArray(),
                ct)
            .ConfigureAwait(false);
        return selected is not null &&
            int.TryParse(
                selected,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var index) &&
            index >= 0 &&
            index < candidates.Count
                ? new SelectedCandidate(candidates[index], index + 1)
                : null;
    }

    private MatchingPipeline RequireExactPipeline() =>
        _matchingPipeline as MatchingPipeline
            ?? throw new InvalidOperationException(
                "Exact provider selection is unavailable.");

    private static CommandExecutionResult? ValidateNativeOptions(CommandRequest request)
    {
        var configurationError = CommandConfigurationResolver.Validate(
            request.Output.ConfigurationPath,
            request.Output.IgnoreConfiguration,
            request.Command);
        if (configurationError is not null)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                configurationError,
                MediaMatchExitCodes.UsageOrConfiguration);
        }

        if (request is MatchRequest
            {
                DetectOnly: true,
                ProviderSelection: not null
            })
        {
            return CommandExecutionResult.Failure(
                request.Command,
                "--detect-only cannot be combined with provider selection.",
                MediaMatchExitCodes.UsageOrConfiguration);
        }

        if (request is MatchRequest { Language: not null } languageMatch &&
            string.IsNullOrWhiteSpace(languageMatch.Language))
        {
            return CommandExecutionResult.Failure(
                request.Command,
                "--language cannot be empty.",
                MediaMatchExitCodes.UsageOrConfiguration);
        }

        if (request is RenameRequest rename)
        {
            if (rename.HitsSpecified)
            {
                return CommandExecutionResult.Failure(
                    request.Command,
                    "--hits is not supported for native rename; use --candidate for an exact search candidate.",
                    MediaMatchExitCodes.UsageOrConfiguration);
            }

            if (rename.NoGuess &&
                !rename.DryRun &&
                rename.Action != RenameAction.Test &&
                rename.SavePlanPath is null &&
                (rename.ProviderSelection is null ||
                    ProviderSelectionConverter.IsProviderOnly(rename.ProviderSelection)))
            {
                return CommandExecutionResult.Failure(
                    request.Command,
                    "--no-guess requires an exact provider selection; provider-only search is review-only.",
                    MediaMatchExitCodes.UsageOrConfiguration);
            }
        }

        return null;
    }

#if MEDIAMATCH_UNO_LINUX || MEDIAMATCH_UNO_MACOS
    private static bool IsNativeApplyEnabled => false;
#else
    private static bool IsNativeApplyEnabled => true;
#endif

    private sealed record PreviewGroup(string OutputRoot, string Pattern);

    private sealed record SelectedCandidate(MatchIdentity Identity, int CandidateIndex)
    {
        public MatchSelection ToSelection() =>
            string.IsNullOrWhiteSpace(Identity.ProviderId)
                ? new MatchSelection(
                    Identity.ProviderSource,
                    candidateIndex: CandidateIndex)
                : MatchSelection.FromIdentity(Identity);
    }
}

internal static class ConsoleConfigurationKeys
{
    public static IReadOnlyList<string> All => CommandConfigurationKeys.All;

    public static bool IsSecret(string key) => CommandConfigurationKeys.IsSecret(key);

    public static string Display(string key, string value, bool reveal) =>
        CommandConfigurationKeys.Display(key, value, reveal);

    public static string Normalize(string key) => CommandConfigurationKeys.Normalize(key);

    public static string Get(AppSettings settings, string key) =>
        CommandConfigurationKeys.Get(settings, key);

    public static void Set(AppSettings settings, string key, string value) =>
        CommandConfigurationKeys.Set(settings, key, value);
}
