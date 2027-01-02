using MediaMatch.Application.MissingEpisodes;
using MediaMatch.Application.Services;
using MediaMatch.CLI.Commands;
using MediaMatch.Commands;
using ISecureCredentialStore = MediaMatch.Core.Configuration.ISecureCredentialStore;
using ISettingsRepository = MediaMatch.Core.Configuration.ISettingsRepository;
using ILiveSettingsService = MediaMatch.Core.Configuration.ILiveSettingsService;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MediaMatch.CLI.Infrastructure;

internal sealed class CliCommandExecutor(
    IServiceProvider services,
    CommandConfigurationArguments? parsedConfiguration = null,
    Func<string, string?>? environment = null) : ICommandExecutor
{
    public async Task<CommandExecutionResult> ExecuteAsync(
        CommandRequest request,
        CommandExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var configuration = services.GetRequiredService<CommandConfigurationSnapshot>();
        if (!ConfigurationMatches(configuration, request.Output) ||
            parsedConfiguration is not null &&
            (parsedConfiguration.ConfigurationPath != request.Output.ConfigurationPath ||
             parsedConfiguration.IgnoreConfiguration != request.Output.IgnoreConfiguration))
        {
            return CommandExecutionResult.Failure(
                request.Command,
                "Parsed configuration options do not match the services composed for this invocation.",
                MediaMatchExitCodes.UsageOrConfiguration);
        }

        request = CommandDefaultsMerger.Apply(request, configuration.Settings);
        context = context with
        {
            OutputOptions = request.Output,
            Interaction = CliCommandInteraction.ForRequest(
                request.Output,
                context.Interaction)
        };
        var validationErrors = CommandRequestValidator.Validate(
            request,
            new RegisteredDataSourceCatalog(
                services.GetServices<IMovieProvider>(),
                services.GetServices<IEpisodeProvider>(),
                services.GetService<IMediaProviderRegistry>()),
            context.WorkingDirectory,
            settings: configuration.Settings);
        if (validationErrors.Count > 0)
        {
            return new CommandExecutionResult(
                request.Command,
                "error",
                MediaMatchExitCodes.UsageOrConfiguration,
                Errors: validationErrors,
                Message: validationErrors[0]);
        }

        var requestedLanguage = request switch
        {
            RenameRequest rename => rename.Language,
            MatchRequest match => match.Language,
            _ => null
        };
        var requestContext =
            services.GetService<MediaMatch.Core.Configuration.IMetadataRequestContext>();
        if (requestedLanguage is not null && requestContext is null)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                "Invocation-local metadata language is unavailable on this host.",
                MediaMatchExitCodes.UsageOrConfiguration);
        }

        var invocationSettingsContext =
            requestContext as Core.Configuration.IInvocationSettingsContext;
        if (configuration.RequiresInvocationScope && invocationSettingsContext is null)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                "Invocation-local configuration isolation is unavailable on this host.",
                MediaMatchExitCodes.UsageOrConfiguration);
        }
        if (request.Output.Verbose)
        {
            await new CommandEventWriter(context)
                .WriteDiagnosticAsync(configuration.Diagnostic, cancellationToken)
                .ConfigureAwait(false);
        }

        using var languageScope = requestedLanguage is null
            ? null
            : requestContext!.BeginLanguage(requestedLanguage);
        using var settingsScope = configuration.RequiresInvocationScope
            ? invocationSettingsContext!.BeginSettings(configuration.Settings)
            : null;
        var parityResult = await ExecuteParityAsync(
                request,
                context,
                configuration,
                cancellationToken)
            .ConfigureAwait(false);
        if (parityResult is not null)
            return parityResult;
        var indexResult = await ExecuteIndexAsync(
                request,
                context,
                cancellationToken)
            .ConfigureAwait(false);
        if (indexResult is not null)
            return indexResult;
        var providerResult = await ExecuteProviderCommandAsync(
                request,
                context,
                cancellationToken)
            .ConfigureAwait(false);
        if (providerResult is not null)
            return providerResult;
        var undoResult = await ExecuteUndoAsync(
                request,
                context,
                cancellationToken)
            .ConfigureAwait(false);
        if (undoResult is not null)
            return undoResult;
        var exitCode = request switch
        {
            ScanRequest scan => await ExecuteMatchAsync(
                    scan,
                    "scan",
                    context,
                    cancellationToken)
                .ConfigureAwait(false),
            MatchRequest match => await ExecuteMatchAsync(
                    match,
                    "match",
                    context,
                    cancellationToken)
                .ConfigureAwait(false),
            RenameRequest rename => await ExecuteRenameAsync(
                    rename,
                    context,
                    cancellationToken)
                .ConfigureAwait(false),
            SubtitleRequest subtitle => await ExecuteSubtitleAsync(
                    subtitle,
                    context,
                    cancellationToken)
                .ConfigureAwait(false),
            CacheClearRequest => await Create<CacheClearCommand>()
                .ExecuteAsync(
                    null!,
                    new CacheClearSettings
                    {
                        Format = Format(request.Output)
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            CacheStatusRequest => await Create<CacheStatusCommand>()
                .ExecuteAsync(
                    new CacheClearSettings
                    {
                        Format = Format(request.Output)
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            ConfigSetRequest set => await Create<ConfigSetCommand>()
                .ExecuteAsync(
                    null!,
                    new ConfigSetSettings
                    {
                        Key = set.Key,
                        Value = set.Value,
                        Format = Format(request.Output)
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            ConfigGetRequest get => await Create<ConfigGetCommand>()
                .ExecuteAsync(
                    null!,
                    new ConfigGetSettings
                    {
                        Key = get.Key,
                        Reveal = get.Reveal,
                        IgnoreConfiguration = request.Output.IgnoreConfiguration,
                        Format = Format(request.Output)
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            ConfigListRequest list => await Create<ConfigListCommand>()
                .ExecuteAsync(
                    null!,
                    new ConfigListSettings
                    {
                        Reveal = list.Reveal,
                        IgnoreConfiguration = request.Output.IgnoreConfiguration,
                        Format = Format(request.Output)
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            ConfigDumpRequest dump => await Create<ConfigListCommand>()
                .ExecuteAsync(
                    null!,
                    new ConfigListSettings
                    {
                        Reveal = dump.Reveal,
                        IgnoreConfiguration = request.Output.IgnoreConfiguration,
                        Format = Format(request.Output),
                        IsDump = true
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            ConfigCheckRequest => Create<ConfigCheckCommand>()
                .Execute(
                    null!,
                    new ConfigCheckSettings
                    {
                        Format = Format(request.Output)
                    },
                    cancellationToken),
            ConfigRecoveryShowRequest recovery => await Create<ConfigRecoveryShowCommand>()
                .ExecuteAsync(
                    null!,
                    new ConfigRecoveryShowSettings
                    {
                        Reveal = recovery.Reveal,
                        Format = Format(request.Output)
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            _ => throw new InvalidOperationException(
                $"No CLI adapter is registered for {request.GetType().Name}.")
        };

        return new CommandExecutionResult(
            request.Command,
            exitCode switch
            {
                MediaMatchExitCodes.Success => "success",
                MediaMatchExitCodes.UsageOrConfiguration => "error",
                MediaMatchExitCodes.Cancelled => "cancelled",
                _ => "error"
            },
            exitCode,
            HostRendered: true);
    }

    private async Task<CommandExecutionResult?> ExecuteProviderCommandAsync(
        CommandRequest request,
        CommandExecutionContext context,
        CancellationToken ct)
    {
        var writer = new CommandEventWriter(context);
        if (request is ProvidersListRequest list)
        {
            return await CreateProviderCommands()
                .ListAsync(list.Output, writer, ct)
                .ConfigureAwait(false);
        }
        if (request is ProvidersTestRequest test)
        {
            return await CreateProviderCommands()
                .TestAsync(test.ProviderId, test.Output, writer, ct)
                .ConfigureAwait(false);
        }

        return null;
    }

    private async Task<CommandExecutionResult?> ExecuteUndoAsync(
        CommandRequest request,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (request is not UndoRequest undo)
            return null;
        var service = services.GetService<IUndoService>();
        if (service is null)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                "Undo history is unavailable on this host.",
                MediaMatchExitCodes.OperationalFailure);
        }

        return await new UndoCommandHandler(service)
            {
                AuditLog = services.GetService<IRenameAuditLog>(),
                AuditHost = RenameAuditHosts.Cli,
                HostVersion = HostInfo().Version,
                RequireConfirmNonInteractive = services
                    .GetRequiredService<CommandConfigurationSnapshot>()
                    .Settings
                    .CommandDefaults
                    .RequireConfirmNonInteractive,
                PromptToApply = true
            }
            .ExecuteAsync(undo, context, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<CommandExecutionResult?> ExecuteParityAsync(
        CommandRequest request,
        CommandExecutionContext context,
        CommandConfigurationSnapshot configuration,
        CancellationToken cancellationToken)
    {
        switch (request)
        {
            case HistoryListRequest or HistoryShowRequest or HistoryExportRequest or HistoryClearRequest:
                return await new HistoryCommandHandler(
                        services.GetRequiredService<IRenameHistoryService>())
                    .ExecuteAsync(request, context, cancellationToken)
                    .ConfigureAwait(false);
            case ContextGetRequest or ContextSetRequest or ContextUnsetRequest or ContextKeyListRequest:
                return await new ContextCommandHandler(
                        services.GetRequiredService<ISettingsRepository>(),
                        configuration.Settings,
                        DataSources(),
                        environment,
                        services.GetService<ILiveSettingsService>() is { } live
                            ? live.ApplySavedAsync
                            : null)
                    {
                        DiscoveredFileMutationWarning = configuration.DiscoveredFileMutationWarning
                    }
                    .ExecuteAsync(request, context, cancellationToken)
                    .ConfigureAwait(false);
            case SubtitleDownloadCommandRequest download:
                return await new SubtitleDownloadCommandHandler(
                        services.GetServices<ISubtitleProvider>(),
                        services.GetRequiredService<ISubtitleDownloadService>())
                    .ExecuteAsync(download, context, cancellationToken).ConfigureAwait(false);
            case TemplateTestRequest template:
                return await new TemplateCommandHandler(services.GetService<IExpressionEngine>())
                    .ExecuteAsync(template, context, cancellationToken)
                    .ConfigureAwait(false);
            case PresetListRequest or PresetShowRequest:
                return await new PresetCommandHandler(configuration.Settings)
                    .ExecuteAsync(request, context, cancellationToken)
                    .ConfigureAwait(false);
            case LookupRequest lookup:
                return await new LookupCommandHandler(
                        services.GetRequiredService<IMediaProviderRegistry>(),
                        DataSources(),
                        configuration.Settings,
                        services.GetService<IProviderFailureDiagnostics>())
                    .ExecuteAsync(lookup, context, cancellationToken)
                    .ConfigureAwait(false);
            case MissingEpisodesCommandRequest missing:
                return await new MissingEpisodesCommandHandler(
                        services.GetRequiredService<IMissingEpisodesService>(),
                        services.GetRequiredService<MediaFileDiscovery>(),
                        configuration.Settings)
                    .ExecuteAsync(missing, context, cancellationToken)
                    .ConfigureAwait(false);
            case InfoRequest info:
                return await new InfoCommandHandler(HostInfo())
                    .ExecuteAsync(info, context, cancellationToken)
                    .ConfigureAwait(false);
            case UpgradeRequest upgrade:
                return await new UpgradeCommandHandler(HostInfo(), services.GetService<IReleaseFeed>())
                    .ExecuteAsync(upgrade, context, cancellationToken)
                    .ConfigureAwait(false);
            default:
                return null;
        }
    }

    private RegisteredDataSourceCatalog DataSources() =>
        new(
            services.GetServices<IMovieProvider>(),
            services.GetServices<IEpisodeProvider>(),
            services.GetService<IMediaProviderRegistry>());

    private CommandHostInfo HostInfo() =>
        services.GetService<CommandHostInfo>() ?? CreateHostInfo(services.GetService<CliPaths>() ?? new CliPaths());

    internal static CommandHostInfo CreateHostInfo(CliPaths paths) =>
        CommandHostInfo.Create(RenameAuditHosts.Cli, typeof(CliCommandExecutor).Assembly, paths);

    private async Task<CommandExecutionResult?> ExecuteIndexAsync(
        CommandRequest request,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
        var commands = services.GetService<LocalImdbIndexCommandService>();
        if (request is not (IndexStatusRequest or IndexUpdateRequest or IndexRemoveRequest))
            return null;
        if (commands is null)
        {
            return CommandExecutionResult.Failure(
                request.Command,
                "The local IMDb index is unavailable on this host.",
                MediaMatchExitCodes.UsageOrConfiguration);
        }

        return request switch
        {
            IndexStatusRequest => await commands
                .StatusAsync(cancellationToken)
                .ConfigureAwait(false),
            IndexUpdateRequest update => await commands
                .UpdateAsync(
                    update.IncludeTv,
                    update.AcceptTerms,
                    ct: cancellationToken)
                .ConfigureAwait(false),
            IndexRemoveRequest remove when remove.Confirmed => await commands
                .RemoveAsync(cancellationToken)
                .ConfigureAwait(false),
            IndexRemoveRequest => await context.Interaction.ConfirmAsync(
                    "Remove the local IMDb index? This disables offline IMDb matching.",
                    defaultValue: false,
                    cancellationToken)
                .ConfigureAwait(false)
                ? await commands.RemoveAsync(cancellationToken).ConfigureAwait(false)
                : CommandExecutionResult.Failure(
                    request.Command,
                    "Index removal cancelled.",
                    MediaMatchExitCodes.Cancelled),
            _ => null
        };
    }

    private async Task<int> ExecuteMatchAsync(
        ScanRequest request,
        string command,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
        var settings = new MatchSettings
        {
            Paths = ResolvePaths(request.Paths, context.WorkingDirectory),
            Recursive = request.Recursive,
            NoCache = request.NoCache,
            Mask = request.Mask,
            IgnorePatterns = request.IgnorePatterns,
            Preset = request.Preset,
            ProviderSelection = request.ProviderSelection,
            Format = Format(request.Output),
            CommandName = command,
            LookupMetadata = false,
            Hits = 10,
            Quiet = request.Output.Quiet,
            Batch = request.Output.Batch,
            Interaction = context.Interaction,
            MediaTypeOverride = request.MediaType
        };
        return await Create<MatchCommand>()
            .ExecuteAsync(null!, settings, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<int> ExecuteMatchAsync(
        MatchRequest request,
        string command,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
        var settings = new MatchSettings
        {
            Paths = ResolvePaths(request.Paths, context.WorkingDirectory),
            Recursive = request.Recursive,
            NoCache = request.NoCache,
            Mask = request.Mask,
            IgnorePatterns = request.IgnorePatterns,
            Preset = request.Preset,
            ProviderSelection = request.ProviderSelection,
            Format = Format(request.Output),
            CommandName = command,
            LookupMetadata = !request.DetectOnly,
            Hits = request.Hits,
            Quiet = request.Output.Quiet,
            Batch = request.Output.Batch,
            Interaction = context.Interaction,
            MediaTypeOverride = request.MediaType
        };
        return await Create<MatchCommand>()
            .ExecuteAsync(null!, settings, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<int> ExecuteRenameAsync(
        RenameRequest request,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
        var settings = new RenameSettings
        {
            Paths = ResolvePaths(request.Paths, context.WorkingDirectory),
            Pattern = request.Pattern,
            MovieFormat = request.MovieFormat,
            EpisodeFormat = request.EpisodeFormat,
            MovieOutput = ResolveOptional(request.MovieOutputRoot, context.WorkingDirectory),
            EpisodeOutput = ResolveOptional(request.EpisodeOutputRoot, context.WorkingDirectory),
            Output = ResolveOptional(request.OutputRoot, context.WorkingDirectory),
            DryRun = request.DryRun,
            Recursive = request.Recursive,
            NoCache = request.NoCache,
            Mask = request.Mask,
            IgnorePatterns = request.IgnorePatterns,
            Lowercase = request.Lowercase,
            Scene = request.Scene,
            IncludeCompanions = request.IncludeCompanions,
            RemoveEmptyFolders = request.RemoveEmptyFolders,
            Quiet = request.Output.Quiet,
            Batch = request.Output.Batch,
            NoGuess = request.NoGuess,
            MediaTypeOverride = request.MediaType,
            ReplacementsBefore = request.ReplacementsBefore,
            ReplacementsAfter = request.ReplacementsAfter,
            Preset = request.Preset,
            ProviderSelection = request.ProviderSelection,
            Hits = request.Hits,
            Format = Format(request.Output),
            Action = request.Action == Core.Enums.RenameAction.Move
                ? null
                : request.Action.ToString(),
            Apply = request.PostActions,
            SavePlan = ResolveOptional(request.SavePlanPath, context.WorkingDirectory),
            Plan = ResolveOptional(request.PlanPath, context.WorkingDirectory),
            Yes = request.Confirmed,
            Interaction = context.Interaction
        };
        return await Create<RenameCommand>()
            .ExecuteAsync(null!, settings, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<int> ExecuteSubtitleAsync(
        SubtitleRequest request,
        CommandExecutionContext context,
        CancellationToken cancellationToken)
    {
        var settings = new SubtitleSettings
        {
            Path = Resolve(request.Path, context.WorkingDirectory),
            Language = request.Language,
            Format = Format(request.Output),
            Quiet = request.Output.Quiet
        };
        return await Create<SubtitleCommand>()
            .ExecuteAsync(null!, settings, cancellationToken)
            .ConfigureAwait(false);
    }

    private T Create<T>() where T : class =>
        ActivatorUtilities.CreateInstance<T>(services);

    private ProviderCommandHandler CreateProviderCommands() =>
        new(
            services.GetRequiredService<IMediaProviderRegistry>(),
            services.GetService<IProviderCacheStatistics>(),
            services.GetService<IProviderKeyValidator>(),
            services.GetService<ISecureCredentialStore>());

    private static string[] ResolvePaths(
        IReadOnlyList<string> paths,
        string workingDirectory) =>
        paths.Select(path => Resolve(path, workingDirectory)).ToArray();

    private static string? ResolveOptional(
        string? path,
        string workingDirectory) =>
        path is null ? null : Resolve(path, workingDirectory);

    private static string Resolve(string path, string workingDirectory) =>
        Path.GetFullPath(
            Path.IsPathRooted(path)
                ? path
                : Path.Combine(workingDirectory, path));

    private static string Format(CommandOutputOptions output) =>
        output.Format == CommandOutputFormat.Json ? "json" : "table";

    private static bool ConfigurationMatches(
        CommandConfigurationSnapshot snapshot,
        CommandOutputOptions output) =>
        string.Equals(
            snapshot.RequestedPath,
            output.ConfigurationPath,
            StringComparison.Ordinal) &&
        snapshot.RequestedIgnore == output.IgnoreConfiguration;
}
