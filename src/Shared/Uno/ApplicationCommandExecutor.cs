using System.Globalization;
using System.Text.Json;
using MediaMatch.Application.Commands;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.MissingEpisodes;
using MediaMatch.Application.Services;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Paths;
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
    private static readonly string[] ConfigCheckProviderIds =
    [
        "tmdb",
        "omdb",
        "tvdb",
        "tvmaze",
        "wikidata",
        "opensubtitles"
    ];

    private readonly IMediaAnalysisService _analysisService;
    private readonly IMatchingPipeline _matchingPipeline;
    private readonly ISettingsRepository _settingsRepository;
    private readonly ILiveSettingsService _liveSettings;
    private readonly MediaFileDiscovery _discovery;
    private readonly IRenameRequestPlanner _workflowSettings;
    private readonly MediaDetector _mediaDetector;
    private readonly IRenamePreviewService _previewService;
    private readonly IFileOrganizationService _organizationService;
    private readonly ReviewedPlanService _reviewedPlans;
    private readonly IReadOnlyList<IPostProcessAction> _postActions;
    private readonly MetadataCache _cache;
    private readonly IMetadataRequestContext _metadataRequestContext;
    private readonly IReadOnlyList<IMovieProvider> _movieProviders;
    private readonly IReadOnlyList<IEpisodeProvider> _episodeProviders;
    private readonly IReadOnlyList<ISubtitleProvider> _subtitleProviders;
    private readonly IProviderFailureDiagnostics? _providerFailureDiagnostics;
    private readonly IMediaProviderRegistry? _providerRegistry;
    private readonly IProviderKeyValidator? _providerKeyValidator;
    private readonly ISecureCredentialStore? _credentialStore;
    private readonly IProviderCacheStatistics? _providerCacheStatistics;
    private readonly LocalImdbIndexCommandService? _localImdbCommands;
    private readonly IUndoService? _undoService;
    private readonly IRenameAuditLog? _auditLog;
    private readonly IRenameHistoryService? _history;
    private readonly CommandHostInfo _hostInfo;
    private readonly IReleaseFeed? _releaseFeed;
    private readonly IExpressionEngine? _expressionEngine;
    private readonly ISubtitleDownloadService? _subtitleDownloads;
    private readonly IMissingEpisodesService? _missingEpisodes;
    private readonly IHelperToolRunner? _helperTools;

    public ApplicationCommandExecutor(
        IMediaAnalysisService analysisService,
        IMatchingPipeline matchingPipeline,
        ISettingsRepository settingsRepository,
        ILiveSettingsService liveSettings,
        MediaFileDiscovery discovery,
        IRenameRequestPlanner workflowSettings,
        MediaDetector mediaDetector,
        IRenamePreviewService previewService,
        IFileOrganizationService organizationService,
        ReviewedPlanService reviewedPlans,
        MetadataCache cache,
        IEnumerable<IMovieProvider> movieProviders,
        IEnumerable<IEpisodeProvider> episodeProviders,
        IEnumerable<ISubtitleProvider> subtitleProviders,
        IMetadataRequestContext metadataRequestContext,
        IEnumerable<IPostProcessAction>? postActions = null,
        IProviderFailureDiagnostics? providerFailureDiagnostics = null,
        IMediaProviderRegistry? providerRegistry = null,
        LocalImdbIndexCommandService? localImdbCommands = null,
        IProviderKeyValidator? providerKeyValidator = null,
        ISecureCredentialStore? credentialStore = null,
        IProviderCacheStatistics? providerCacheStatistics = null,
        IUndoService? undoService = null,
        IRenameAuditLog? auditLog = null,
        IRenameHistoryService? history = null,
        MediaMatchPaths? paths = null,
        IReleaseFeed? releaseFeed = null,
        IExpressionEngine? expressionEngine = null,
        ISubtitleDownloadService? subtitleDownloads = null,
        IMissingEpisodesService? missingEpisodes = null,
        IHelperToolRunner? helperTools = null)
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
        _cache = cache;
        _metadataRequestContext = metadataRequestContext;
        _movieProviders = movieProviders.ToArray();
        _episodeProviders = episodeProviders.ToArray();
        _subtitleProviders = subtitleProviders.ToArray();
        _providerFailureDiagnostics = providerFailureDiagnostics;
        _providerRegistry = providerRegistry;
        _providerKeyValidator = providerKeyValidator;
        _credentialStore = credentialStore;
        _providerCacheStatistics = providerCacheStatistics;
        _localImdbCommands = localImdbCommands;
        _undoService = undoService;
        _auditLog = auditLog;
        _history = history ?? (undoService is null ? null : new RenameHistoryService(undoService));
        _hostInfo = CommandHostInfo.Create(
            RenameAuditHosts.Console, typeof(ApplicationCommandExecutor).Assembly, paths ?? new MediaMatchPaths());
        _releaseFeed = releaseFeed;
        _expressionEngine = expressionEngine;
        _subtitleDownloads = subtitleDownloads;
        _missingEpisodes = missingEpisodes;
        _helperTools = helperTools;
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
            var dataSources = new RegisteredDataSourceCatalog(_movieProviders, _episodeProviders, _providerRegistry);
            var validationErrors = CommandRequestValidator.Validate(
                request,
                dataSources,
                context.WorkingDirectory,
                settings: invocationSettings);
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
                request is ScanRequest or MatchRequest or RenameRequest or LookupRequest or MissingEpisodesCommandRequest or
                    SubtitleRequest or SubtitleDownloadCommandRequest or CacheClearRequest or CacheStatusRequest or ConfigCheckRequest;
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
            using var failureScope = _providerFailureDiagnostics?.BeginScope();
            var indexResult = await ExecuteIndexAsync(
                    request,
                    context,
                    cancellationToken)
                .ConfigureAwait(false);
            if (indexResult is not null)
                return ApplyProviderFailures(indexResult, failureScope);
            var undoResult = await ExecuteUndoAsync(
                    request,
                    context,
                    cancellationToken)
                .ConfigureAwait(false);
            if (undoResult is not null)
                return undoResult;
            var result = request switch
            {
                HistoryListRequest or HistoryShowRequest or HistoryExportRequest or HistoryClearRequest =>
                    _history is null
                        ? CommandExecutionResult.Failure(request.Command, "Undo history is unavailable on this host.")
                        : await new HistoryCommandHandler(_history).ExecuteAsync(request, context, cancellationToken),
                ContextGetRequest or ContextSetRequest or ContextUnsetRequest or ContextKeyListRequest =>
                    await new ContextCommandHandler(
                        _settingsRepository, invocationSettings!, dataSources, afterSave: _liveSettings.ApplySavedAsync)
                    {
                        DiscoveredFileMutationWarning = configuration?.DiscoveredFileMutationWarning
                    }
                        .ExecuteAsync(request, context, cancellationToken),
                TemplateTestRequest template => await new TemplateCommandHandler(_expressionEngine)
                    .ExecuteAsync(template, context, cancellationToken),
                PresetListRequest or PresetShowRequest =>
                    await new PresetCommandHandler(invocationSettings!).ExecuteAsync(request, context, cancellationToken),
                LookupRequest lookup when _providerRegistry is not null =>
                    await new LookupCommandHandler(_providerRegistry, dataSources, invocationSettings!, _providerFailureDiagnostics)
                        .ExecuteAsync(lookup, context, cancellationToken),
                MissingEpisodesCommandRequest missing when _missingEpisodes is not null =>
                    await new MissingEpisodesCommandHandler(_missingEpisodes, _discovery, invocationSettings!)
                        .ExecuteAsync(missing, context, cancellationToken),
                InfoRequest info => await new InfoCommandHandler(_hostInfo).ExecuteAsync(info, context, cancellationToken),
                UpgradeRequest upgrade => await new UpgradeCommandHandler(_hostInfo, _releaseFeed)
                    .ExecuteAsync(upgrade, context, cancellationToken),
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
                SubtitleDownloadCommandRequest download when _subtitleDownloads is not null =>
                    await new SubtitleDownloadCommandHandler(_subtitleProviders, _subtitleDownloads)
                        .ExecuteAsync(download, context, cancellationToken),
                SubtitleRequest subtitle => await ExecuteSubtitleAsync(subtitle, context, writer, cancellationToken),
                CacheClearRequest cache => await ExecuteCacheClearAsync(cache, writer, cancellationToken),
                CacheStatusRequest cache => await ExecuteCacheStatusAsync(cache, writer, cancellationToken),
                ProvidersListRequest list when _providerRegistry is not null =>
                    await CreateProviderCommands()
                        .ListAsync(list.Output, writer, cancellationToken),
                ProvidersTestRequest test when _providerRegistry is not null =>
                    await CreateProviderCommands()
                        .TestAsync(
                            test.ProviderId,
                            test.Output,
                            writer,
                            cancellationToken),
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
            return ApplyProviderFailures(result, failureScope);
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

    private async Task<CommandExecutionResult?> ExecuteUndoAsync(
        CommandRequest request,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (request is not UndoRequest undo)
            return null;
        if (_undoService is null)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                "Undo history is unavailable on this host.",
                MediaMatchExitCodes.OperationalFailure);
        }

        return await new UndoCommandHandler(_undoService)
            {
                AuditLog = _auditLog,
                AuditHost = RenameAuditHosts.Console,
                HostVersion = _hostInfo.Version
            }
            .ExecuteAsync(undo, context, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<CommandExecutionResult?> ExecuteIndexAsync(
        CommandRequest request,
        CommandExecutionContext context,
        CancellationToken ct)
    {
        if (request is not (IndexStatusRequest or IndexUpdateRequest or IndexRemoveRequest))
            return null;
        if (_localImdbCommands is null)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                "The local IMDb index is unavailable on this host.",
                MediaMatchExitCodes.UsageOrConfiguration);
        }

        return request switch
        {
            IndexStatusRequest => await _localImdbCommands
                .StatusAsync(ct)
                .ConfigureAwait(false),
            IndexUpdateRequest update => await _localImdbCommands
                .UpdateAsync(update.IncludeTv, update.AcceptTerms, ct: ct)
                .ConfigureAwait(false),
            IndexRemoveRequest remove when remove.Confirmed => await _localImdbCommands
                .RemoveAsync(ct)
                .ConfigureAwait(false),
            IndexRemoveRequest => await context.Interaction.ConfirmAsync(
                    "Remove the local IMDb index? This disables offline IMDb matching.",
                    defaultValue: false,
                    ct)
                .ConfigureAwait(false)
                ? await _localImdbCommands.RemoveAsync(ct).ConfigureAwait(false)
                : CommandExecutionResult.Failure(
                    request.Command,
                    "Index removal cancelled.",
                    MediaMatchExitCodes.Cancelled),
            _ => null
        };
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
        var items = new List<CommandMatchItem>(files.Count);

        for (var index = 0; index < files.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            if (!request.Output.Quiet)
                await writer.WriteProgressAsync("Scan", index, files.Count, files[index], ct);
            var analysis = await _analysisService
                .AnalyzeAsync(files[index], ct)
                .ConfigureAwait(false);
            var detectedType = ResolveMediaType(request.MediaType, files[index]);
            analysis ??= new MediaAnalysisResult(
                files[index],
                detectedType,
                0,
                null,
                null,
                null,
                null,
                null,
                null,
                null);
            if (TryParseMediaType(request.MediaType, out var overrideType))
                analysis = analysis with { MediaType = overrideType };
            var mediaType = analysis.MediaType;
            await writer.WriteDiffAsync(
                files[index],
                null,
                CommandItemState.Succeeded,
                messages: new[] { mediaType.ToString() },
                cancellationToken: ct);
            items.Add(CommandMatchItem.Create(analysis, match: null, hits: 10));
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
        var items = new List<CommandMatchItem>(files.Count);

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
                var selectedCandidate = await CommandCandidatePresentation.SelectAsync(
                    context.Interaction,
                    files[index],
                    match.Candidates!,
                    ct);
                if (selectedCandidate is null)
                    return CommandExecutionResult.Failure(
                        request.Command,
                        "Match cancelled. No candidate was selected.",
                        MediaMatchExitCodes.Cancelled);

                match = await MatchAsync(
                        files[index],
                        request.MediaType,
                        selectedCandidate,
                        RequireExactPipeline(),
                        ct)
                    .ConfigureAwait(false);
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
            items.Add(CommandMatchItem.Create(analysis, match, request.Hits));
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
        if (request.PostActions is not null)
        {
            if (!RenamePostActionService.TrySelect(
                    request.PostActions,
                    actionIsDryRun,
                    _postActions,
                    out _,
                    out var postActionError))
            {
                return CommandExecutionResult.Failure(
                    request.Command,
                    SensitiveDataRedactor.RedactText(postActionError!),
                    MediaMatchExitCodes.UsageOrConfiguration);
            }

            return CommandExecutionResult.Failure(
                request.Command,
                "Native console post-actions are not supported. Post-actions require the MediaMatch terminal CLI or a future reviewed-plan post-action design; no files were changed.",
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
        var plan = await BuildPreviewPlanAsync(request, context, settings, files, ct);
        var items = plan?.Items ?? [];
        await WritePlanAsync(writer, items, ct);

        if (request.SavePlanPath is not null)
        {
            if (plan is null)
                return CommandExecutionResult.Failure(
                    request.Command,
                    "No media files found; no plan was saved.",
                    MediaMatchExitCodes.UsageOrConfiguration);

            var savePath = Resolve(context.WorkingDirectory, request.SavePlanPath);
            await _reviewedPlans.SaveAsync(plan, savePath, ct).ConfigureAwait(false);
            await AuditRenameAsync(writer, plan.Id, plan.Action, RenameAuditEvents.Plan, items, 0);
            return CommandExecutionResult.SuccessWithItems(
                request.Command,
                CreatePlanResult(
                    plan,
                    items,
                    dryRun: true,
                    applied: false,
                    savePath),
                $"Reviewed plan saved: {savePath}");
        }

        if (actionIsDryRun)
            return CommandExecutionResult.SuccessWithItems(
                request.Command,
                CreateRenameItems(items, dryRun: true),
                $"Dry run completed for {items.Count} item(s); no files changed.");

        return CommandExecutionResult.Failure(
            request.Command,
            "Unreviewed in-app mutations are disabled. Save with --save-plan, inspect the plan, then apply it with --plan and --yes.",
            MediaMatchExitCodes.UsageOrConfiguration);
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
                CreatePlanResult(plan, plan.Items, dryRun: true, applied: false),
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
                    ReviewedPlanConfirmation.Prompt(
                        planPath,
                        plan.Action,
                        plan.Items),
                    defaultValue: false,
                    ct)
                .ConfigureAwait(false);
            if (!approved)
                return CommandExecutionResult.Failure(
                    request.Command,
                    "Cancelled. The reviewed plan was not applied.",
                    MediaMatchExitCodes.Cancelled);
        }

        var results = await _reviewedPlans
            .ApplyAsync(plan, _organizationService, ct)
            .ConfigureAwait(false);
        var failed = results.Count(result => !result.Success);
        await AuditRenameAsync(writer, plan.Id, plan.Action, RenameAuditEvents.Apply, results,
            failed == 0 ? MediaMatchExitCodes.Success : MediaMatchExitCodes.OperationalFailure);
        await WritePlanAsync(writer, results, ct);
        return failed == 0
            ? CommandExecutionResult.SuccessWithItems(
                request.Command,
                CreatePlanResult(plan, results, dryRun: false, applied: true),
                $"Applied {results.Count} reviewed item(s).")
            : CommandExecutionResult.WithItems(
                request.Command,
                failed == results.Count ? "error" : "partial",
                MediaMatchExitCodes.OperationalFailure,
                CreatePlanResult(plan, results, dryRun: false, applied: true),
                $"{failed} reviewed item(s) failed.");
    }

    private async Task AuditRenameAsync(
        CommandEventWriter writer,
        Guid batchId,
        RenameAction action,
        string operation,
        IReadOnlyList<FileOrganizationResult> results,
        int exitCode)
    {
        if (_auditLog is null)
            return;

        var items = results.Select(result => new RenameAuditItem(
            result.OriginalPath, result.NewPath, action.ToString().ToLowerInvariant(),
            operation == RenameAuditEvents.Plan
                ? result.Success ? "planned" : "unmatched"
                : result.Success ? "applied" : "failed")).ToArray();
        try
        {
            await _auditLog.AppendAsync(new RenameAuditRecord(
                DateTimeOffset.UtcNow, batchId, operation, RenameAuditHosts.Console, _hostInfo.Version, items, exitCode),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            await writer.WriteMessageAsync(
                "Could not write the rename audit log. Check folder permissions.",
                CommandMessageSeverity.Warning);
        }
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
                _subtitleProviders.Count == 0
                    ? "No subtitle providers are registered."
                    : "No subtitle provider is configured. Set opensubtitles_api_key with the 'config set' command.",
                MediaMatchExitCodes.UsageOrConfiguration);

        var query = Path.GetFileNameWithoutExtension(path);
        var results = new List<SubtitleDescriptor>();
        var errors = new List<string>();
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
                    await SubtitleSearch.SearchAsync(provider, path, query, request.Language, ct)
                        .ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add(
                    $"{provider.Name}: {SensitiveDataRedactor.RedactText(ex.Message)}");
            }
        }

        var items = results
            .OrderByDescending(subtitle => subtitle.IsExactMatch)
            .ThenByDescending(subtitle => subtitle.Downloads ?? 0)
            .Select(CommandSubtitleItem.Create)
            .ToArray();
        var status = errors.Count == 0
            ? "success"
            : items.Length == 0 ? "error" : "partial";
        var exitCode = errors.Count == 0
            ? MediaMatchExitCodes.Success
            : MediaMatchExitCodes.OperationalFailure;
        return new CommandExecutionResult(
            request.Command,
            status,
            exitCode,
            JsonSerializer.SerializeToElement(items, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            errors,
            exitCode == MediaMatchExitCodes.Success
                ? $"Found {results.Count} subtitle(s)."
                : null);
    }

    private async Task<CommandExecutionResult> ExecuteCacheClearAsync(
        CacheClearRequest request,
        CommandEventWriter writer,
        CancellationToken ct)
    {
        var cleared = await _cache.ClearAsync(ct).ConfigureAwait(false);
        var message = cleared
            ? "Metadata cache cleared."
            : "Metadata cache could not be completely cleared. See diagnostics and retry when it is accessible.";
        if (!request.Output.Quiet || !cleared)
        {
            await writer.WriteMessageAsync(
                message,
                cleared ? CommandMessageSeverity.Success : CommandMessageSeverity.Error,
                ct);
        }
        return new CommandExecutionResult(
            "cache clear",
            cleared ? "success" : "error",
            cleared
                ? MediaMatchExitCodes.Success
                : MediaMatchExitCodes.OperationalFailure,
            JsonSerializer.SerializeToElement(
                new { cleared },
                new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            cleared ? Array.Empty<string>() : [message],
            message);
    }

    private async Task<CommandExecutionResult> ExecuteCacheStatusAsync(
        CacheStatusRequest request,
        CommandEventWriter writer,
        CancellationToken ct)
    {
        var statistics = await _cache.GetStatisticsAsync(ct).ConfigureAwait(false);
        if (!request.Output.Quiet)
        {
            await writer.WriteMessageAsync(
                $"{statistics.Store}: {statistics.EntryCount} entries, {statistics.TotalBytes} bytes.",
                cancellationToken: ct);
        }

        return new CommandExecutionResult(
            "cache status",
            "success",
            MediaMatchExitCodes.Success,
            JsonSerializer.SerializeToElement(
                statistics,
                new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    private ProviderCommandHandler CreateProviderCommands() =>
        new(
            _providerRegistry!,
            _providerCacheStatistics,
            _providerKeyValidator,
            _credentialStore);

    private async Task<CommandExecutionResult> ExecuteConfigSetAsync(
        ConfigSetRequest request,
        CommandEventWriter writer,
        CommandConfigurationSnapshot? configuration,
        CancellationToken ct)
    {
        var normalized = ConsoleConfigurationKeys.Normalize(request.Key);
        if (_helperTools is not null)
        {
            await CommandConfigurationKeys
                .CheckHelperToolAsync(normalized, request.Value, _helperTools, ct)
                .ConfigureAwait(false);
        }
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
            .OfType<IProviderIdentity>()
            .ToArray();
        var providers = providerInstances
            .Where(provider => IsConfigCheckProvider(provider.ProviderId))
            .GroupBy(provider => provider.ProviderId, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var instance = group.First();
                return new
                {
                    name = instance.ProviderId,
                    configured = instance is not IConfiguredMetadataProvider configured ||
                        configured.IsConfigured
                };
            })
            .OrderBy(provider => Array.IndexOf(ConfigCheckProviderIds, provider.name))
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

        static bool IsConfigCheckProvider(string providerId) =>
            Array.Exists(
                ConfigCheckProviderIds,
                candidate => candidate.Equals(providerId, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<CommandExecutionResult> ExecuteConfigDumpAsync(
        ConfigDumpRequest request,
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
                await writer.WriteMessageAsync(
                    $"{item.key} = {item.value}",
                    cancellationToken: ct);
        }
        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            items,
            $"Configuration dump includes {items.Length} key(s).");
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
            : mask.Split(
                [',', ';', '\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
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

    private async Task<FileOrganizationPlan?> BuildPreviewPlanAsync(
        RenameRequest request,
        CommandExecutionContext context,
        AppSettings settings,
        IReadOnlyList<string> files,
        CancellationToken ct)
    {
        if (files.Count == 0)
            return null;

        var requestPlan = _workflowSettings.Plan(settings, files, new(
            ProductionWorkflowSettings.FindPreset(settings, request.Preset),
            TryParseMediaType(request.MediaType, out var requested) ? requested : null,
            request.Pattern, request.MovieFormat, request.EpisodeFormat,
            request.OutputRoot, request.MovieOutputRoot, request.EpisodeOutputRoot,
            context.WorkingDirectory));
        var groups = files.GroupBy(file =>
        {
            var target = requestPlan.Targets[file];
            return (target.OutputRoot, target.Pattern);
        });
        RenameDestinations destinations;
        try
        {
            destinations = requestPlan.CreateDestinations();
        }
        catch (InvalidOperationException ex)
        {
            throw new ReviewedPlanValidationException(ex.Message, ex);
        }

        var results = new List<FileOrganizationResult>(files.Count);
        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var file in group)
            {
                var selection = ProviderSelectionConverter.Convert(
                    request.ProviderSelection,
                    request.MediaType,
                    requestPlan.Targets[file].MediaType);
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
                        !selected.Success &&
                        selected.Identity is null &&
                        selected.Candidates is { Count: >= 1 } &&
                        !request.Output.Batch)
                    {
                        var candidate = await CommandCandidatePresentation.SelectAsync(
                            context.Interaction,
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
                                    CreateMatchingOptions(request, candidate),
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

                        var selectedCandidate = await CommandCandidatePresentation.SelectAsync(
                            context.Interaction,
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
                                CreateMatchingOptions(request, selectedCandidate),
                                ct)
                            .ConfigureAwait(false));
                    }
                }
            }
        }

        var includeCompanions = request.IncludeCompanions ?? settings.RenameCompanionFiles;
        var plan = CompanionPlanBuilder.Expand(
            destinations.Resolve(new FileOrganizationPlan(
                Guid.NewGuid(), destinations.OutputRoot, request.Action, results)),
            includeCompanions,
            includeCompanions);
        var routed = destinations.Resolve(RenamePathTransformer.Apply(
            plan,
            new RenamePathTransformOptions(
                request.Lowercase,
                request.Scene,
                request.ReplacementsAfter)));
        return request.RemoveEmptyFolders ?? settings.RemoveEmptySourceFolders
            ? routed with
            {
                CleanupRoots = request.Paths
                    .Select(path => Resolve(context.WorkingDirectory, path))
                    .Where(Directory.Exists)
                    .ToArray()
            }
            : routed;
    }

    private static MatchingOptions CreateMatchingOptions(
        RenameRequest request,
        MatchSelection? selection = null)
    {
        TryParseMediaType(request.MediaType, out var requestedMediaType);
        return RenameRequestOptions.Matching(requestedMediaType, selection, request.ReplacementsBefore, request.Hits);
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

    private static object CreatePlanResult(
        FileOrganizationPlan plan,
        IReadOnlyList<FileOrganizationResult> items,
        bool dryRun,
        bool applied,
        string? savedPlanPath = null) =>
        new
        {
            planId = plan.Id,
            outputRoot = plan.OutputRoot,
            action = plan.Action.ToString(),
            savedPlanPath,
            applied,
            dryRun,
            items = CreateRenameItems(items, dryRun)
        };

    private static object CreatePlanResult(
        ReviewedPlanHandle plan,
        IReadOnlyList<FileOrganizationResult> items,
        bool dryRun,
        bool applied) =>
        new
        {
            planId = plan.Id,
            outputRoot = plan.OutputRoot,
            action = plan.Action.ToString(),
            savedPlanPath = (string?)null,
            applied,
            dryRun,
            items = CreateRenameItems(items, dryRun)
        };

    private static RenameExecutionItem[] CreateRenameItems(
        IReadOnlyList<FileOrganizationResult> items,
        bool dryRun) =>
        items
            .Select(item => RenamePostActionService.CreateItem(
                new RenameExecutionResult(item),
                dryRun))
            .ToArray();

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

    private MatchingPipeline RequireExactPipeline() =>
        _matchingPipeline as MatchingPipeline
            ?? throw new InvalidOperationException(
                "Exact provider selection is unavailable.");

    private static CommandExecutionResult ApplyProviderFailures(
        CommandExecutionResult result,
        IProviderFailureScope? failureScope)
    {
        if (ProviderSkipNotice.GetWarnings(failureScope) is { Count: > 0 } warnings)
            result = result with { Warnings = (result.Warnings ?? []).Concat(warnings).ToArray() };
        if (failureScope is null || failureScope.Failures.Count == 0)
            return result;

        var providerErrors = failureScope.Failures
            .Select(failure => failure.Message)
            .ToArray();
        var errors = result.EffectiveErrors
            .Concat(providerErrors)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var hasConfigurationFailure = failureScope.Failures.Any(
            failure => failure.IsConfigurationOrAvailabilityFailure);
        return result with
        {
            Status = "error",
            ExitCode = hasConfigurationFailure
                ? MediaMatchExitCodes.UsageOrConfiguration
                : MediaMatchExitCodes.OperationalFailure,
            Errors = errors,
            Message = providerErrors[0]
        };
    }

    private static CommandExecutionResult? ValidateNativeOptions(CommandRequest request)
    {
#if MEDIAMATCH_STORE
        if (request is UpgradeRequest)
            return CommandExecutionResult.Failure(
                request.Command, "Use Microsoft Store > Library to check for updates.", MediaMatchExitCodes.UsageOrConfiguration);
#endif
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
                "--local-only, --legacy, and --detect-only cannot be combined with provider selection.",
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
