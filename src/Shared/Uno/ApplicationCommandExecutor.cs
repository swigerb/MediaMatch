using System.Globalization;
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
        IMetadataRequestContext metadataRequestContext)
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
            var invocationSettings = request.Output.IgnoreConfiguration
                ? new AppSettings()
                : null;
            var invocationContext =
                _metadataRequestContext as IInvocationSettingsContext;
            if (invocationSettings is not null &&
                invocationContext is null &&
                request is ScanRequest or MatchRequest or RenameRequest or SubtitleRequest or CacheClearRequest)
            {
                return CommandExecutionResult.Failure(
                    request.Command,
                    "Invocation-local configuration isolation is unavailable on this host.",
                    MediaMatchExitCodes.UsageOrConfiguration);
            }
            using var settingsScope = invocationSettings is null
                ? null
                : invocationContext?.BeginSettings(invocationSettings);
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
                ConfigSetRequest set => await ExecuteConfigSetAsync(set, writer, cancellationToken),
                ConfigGetRequest get => await ExecuteConfigGetAsync(get, writer, cancellationToken),
                ConfigListRequest list => await ExecuteConfigListAsync(list, writer, cancellationToken),
                ConfigCheckRequest check => await ExecuteConfigCheckAsync(check, writer, cancellationToken),
                ConfigDumpRequest dump => await ExecuteConfigDumpAsync(dump, writer, cancellationToken),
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
            if (!context.OutputOptions.Quiet)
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
        var selection = ProviderSelectionConverter.Convert(request.ProviderSelection);
        var exactPipeline = selection is null
            ? null
            : _matchingPipeline as MatchingPipeline
                ?? throw new InvalidOperationException(
                    "Exact provider selection is unavailable.");
        var items = new List<object>(files.Count);

        for (var index = 0; index < files.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            if (!context.OutputOptions.Quiet)
                await writer.WriteProgressAsync("Match", index, files.Count, files[index], ct);
            var analysis = await _analysisService
                .AnalyzeAsync(files[index], ct)
                .ConfigureAwait(false);
            if (TryParseMediaType(request.MediaType, out var overrideType))
                analysis = analysis with { MediaType = overrideType };
            MatchResult? match = request.DetectOnly
                ? null
                : exactPipeline is not null
                    ? await exactPipeline
                        .ProcessAsync(files[index], selection!, ct)
                        .ConfigureAwait(false)
                    : await _matchingPipeline
                        .ProcessAsync(files[index], ct)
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
                    match = await RequireExactPipeline()
                        .ProcessAsync(
                            files[index],
                            selectedCandidate.ToSelection(),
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
        if (request.PostActions is not null)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                "This host does not support post-actions yet; no files were changed.",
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
        foreach (var plan in plans)
            await WritePlanAsync(writer, plan.Items, ct);

        var actionIsDryRun = request.DryRun || request.Action == RenameAction.Test;
        var items = plans.SelectMany(plan => plan.Items).ToArray();
        if (request.SavePlanPath is not null)
        {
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
            return CommandExecutionResult.SuccessWithItems(
                request.Command,
                items,
                $"Dry run completed for {items.Length} item(s); no files changed.");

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
        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            new { key = normalized, updated = true },
            "Setting saved.");
    }

    private async Task<CommandExecutionResult> ExecuteConfigGetAsync(
        ConfigGetRequest request,
        CommandEventWriter writer,
        CancellationToken ct)
    {
        var normalized = ConsoleConfigurationKeys.Normalize(request.Key);
        var settings = request.Output.IgnoreConfiguration
            ? new AppSettings()
            : await _settingsRepository.LoadAsync(ct).ConfigureAwait(false);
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
        CancellationToken ct)
    {
        var settings = request.Output.IgnoreConfiguration
            ? new AppSettings()
            : await _settingsRepository.LoadAsync(ct).ConfigureAwait(false);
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
        CancellationToken ct)
    {
        var settings = request.Output.IgnoreConfiguration
            ? new AppSettings()
            : await _settingsRepository.LoadAsync(ct).ConfigureAwait(false);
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
            var selection = ProviderSelectionConverter.Convert(request.ProviderSelection);
            foreach (var file in group)
            {
                if (selection is not null)
                {
                    if (_previewService is not IMatchSelectionPreviewService exact)
                        throw new InvalidOperationException(
                            "Exact provider selection is unavailable.");
                    var selected = await ParsedMetadataRenamePreviewInvoker
                        .PreviewSelectedAsync(
                            exact,
                            file,
                            selection,
                            group.Key.Pattern,
                            group.Key.OutputRoot,
                            new ParsedMetadataTransformOptions(
                                request.ReplacementsBefore),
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
                                    exact,
                                    file,
                                    candidate.ToSelection(),
                                    group.Key.Pattern,
                                    group.Key.OutputRoot,
                                    new ParsedMetadataTransformOptions(
                                        request.ReplacementsBefore),
                                    ct)
                                .ConfigureAwait(false);
                        }
                    }
                    results.Add(selected);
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
                            new ParsedMetadataTransformOptions(
                                request.ReplacementsBefore),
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

                        if (_previewService is not IMatchSelectionPreviewService exact)
                            throw new InvalidOperationException(
                                "Exact provider selection is unavailable.");
                        results.Add(await ParsedMetadataRenamePreviewInvoker
                            .PreviewSelectedAsync(
                                exact,
                                item.OriginalPath,
                                selectedCandidate.ToSelection(),
                                group.Key.Pattern,
                                group.Key.OutputRoot,
                                new ParsedMetadataTransformOptions(
                                    request.ReplacementsBefore),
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

    private MediaType ResolveMediaType(string? requested, string filePath) =>
        requested?.ToLowerInvariant() switch
        {
            "movie" => MediaType.Movie,
            "episode" or "series" or "tv" => MediaType.TvSeries,
            "music" => MediaType.Music,
            _ => _mediaDetector.DetectMediaType(filePath)
        };

    private static bool TryParseMediaType(string? requested, out MediaType mediaType)
    {
        mediaType = requested?.ToLowerInvariant() switch
        {
            "movie" => MediaType.Movie,
            "episode" or "series" or "tv" => MediaType.TvSeries,
            "music" => MediaType.Music,
            _ => MediaType.Unknown
        };
        return mediaType != MediaType.Unknown;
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
        if (request.Output.IgnoreConfiguration &&
            request is ConfigSetRequest or
                ConfigCheckRequest or
                ConfigRecoveryShowRequest)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                "--config-ignore cannot be combined with this configuration command.",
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
    private static readonly string[] Keys =
    [
        "tmdb_api_key",
        "omdb_api_key",
        "tvdb_api_key",
        "tvdb_pin",
        "opensubtitles_api_key",
        "acoustid_api_key",
        "movie_pattern",
        "series_pattern",
        "anime_pattern",
        "music_pattern",
        "movies_root",
        "series_root",
        "cache_duration_minutes",
        "plex_url",
        "plex_token",
        "plex_sections",
        "jellyfin_url",
        "jellyfin_api_key",
        "openai_api_key",
        "azure_openai_api_key"
    ];

    public static IReadOnlyList<string> All => Keys;

    public static bool IsSecret(string key) => Normalize(key) is
        "tmdb_api_key" or
        "omdb_api_key" or
        "tvdb_api_key" or
        "tvdb_pin" or
        "opensubtitles_api_key" or
        "acoustid_api_key" or
        "plex_token" or
        "jellyfin_api_key" or
        "openai_api_key" or
        "azure_openai_api_key";

    public static string Display(string key, string value, bool reveal) =>
        string.IsNullOrEmpty(value)
            ? "<not set>"
            : IsSecret(key) && !reveal
                ? "****"
                : value;

    public static string Normalize(string key) => key.Trim().Replace('-', '_').ToLowerInvariant() switch
    {
        "rename_pattern" => "series_pattern",
        "open_subtitles_api_key" => "opensubtitles_api_key",
        var normalized => normalized
    };

    public static string Get(AppSettings settings, string key) => Normalize(key) switch
    {
        "tmdb_api_key" => settings.ApiKeys.TmdbApiKey,
        "omdb_api_key" => settings.ApiKeys.OmdbApiKey,
        "tvdb_api_key" => settings.ApiKeys.TvdbApiKey,
        "tvdb_pin" => settings.ApiKeys.TvdbPin,
        "opensubtitles_api_key" => settings.ApiKeys.OpenSubtitlesApiKey,
        "acoustid_api_key" => settings.ApiKeys.AcoustIdApiKey,
        "movie_pattern" => settings.RenamePatterns.MoviePattern,
        "series_pattern" => settings.RenamePatterns.SeriesPattern,
        "anime_pattern" => settings.RenamePatterns.AnimePattern,
        "music_pattern" => settings.MusicRenamePattern,
        "movies_root" => settings.OutputFolders.MoviesRoot,
        "series_root" => settings.OutputFolders.SeriesRoot,
        "cache_duration_minutes" => settings.CacheDurationMinutes.ToString(CultureInfo.InvariantCulture),
        "plex_url" => settings.Plex.Url,
        "plex_token" => settings.Plex.Token,
        "plex_sections" => string.Join(',', settings.Plex.LibrarySectionIds),
        "jellyfin_url" => settings.Jellyfin.Url,
        "jellyfin_api_key" => settings.Jellyfin.ApiKey,
        "openai_api_key" => settings.LlmSettings.OpenAiApiKey,
        "azure_openai_api_key" => settings.LlmSettings.AzureOpenAiApiKey,
        _ => throw Unsupported(key)
    };

    public static void Set(AppSettings settings, string key, string value)
    {
        switch (Normalize(key))
        {
            case "tmdb_api_key": settings.ApiKeys.TmdbApiKey = value; break;
            case "omdb_api_key": settings.ApiKeys.OmdbApiKey = value; break;
            case "tvdb_api_key": settings.ApiKeys.TvdbApiKey = value; break;
            case "tvdb_pin": settings.ApiKeys.TvdbPin = value; break;
            case "opensubtitles_api_key": settings.ApiKeys.OpenSubtitlesApiKey = value; break;
            case "acoustid_api_key": settings.ApiKeys.AcoustIdApiKey = value; break;
            case "movie_pattern": settings.RenamePatterns.MoviePattern = value; break;
            case "series_pattern": settings.RenamePatterns.SeriesPattern = value; break;
            case "anime_pattern": settings.RenamePatterns.AnimePattern = value; break;
            case "music_pattern": settings.MusicRenamePattern = value; break;
            case "movies_root": settings.OutputFolders.MoviesRoot = value; break;
            case "series_root": settings.OutputFolders.SeriesRoot = value; break;
            case "cache_duration_minutes":
                if (!int.TryParse(
                    value,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var minutes) ||
                    minutes < 1)
                {
                    throw new ArgumentException($"'{key}' must be a positive integer.");
                }
                settings.CacheDurationMinutes = minutes;
                break;
            case "plex_url": settings.Plex.Url = value; break;
            case "plex_token": settings.Plex.Token = value; break;
            case "plex_sections":
                settings.Plex.LibrarySectionIds = value
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();
                break;
            case "jellyfin_url": settings.Jellyfin.Url = value; break;
            case "jellyfin_api_key": settings.Jellyfin.ApiKey = value; break;
            case "openai_api_key": settings.LlmSettings.OpenAiApiKey = value; break;
            case "azure_openai_api_key": settings.LlmSettings.AzureOpenAiApiKey = value; break;
            default: throw Unsupported(key);
        }
    }

    private static ArgumentException Unsupported(string key) =>
        new($"Unsupported configuration key '{key}'. Supported keys: {string.Join(", ", Keys)}.");
}
