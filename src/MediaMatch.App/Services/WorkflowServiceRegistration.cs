using MediaMatch.App.ViewModels;
using MediaMatch.Application;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Expressions;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Paths;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Commands;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MediaMatch.App.Services;

internal static class WorkflowServiceRegistration
{
    internal static IServiceCollection AddDesktopWorkflows(this IServiceCollection services)
    {
        services.TryAddSingleton<SettingsPersistenceCoordinator>();
        services.AddMediaMatchApplication();
        services.AddSingleton<IExpressionEngine, ScribanExpressionEngine>();
        services.AddSingleton<IMatchingPipeline, MatchingPipeline>();
        services.AddSingleton<IRenamePreviewService, RenamePreviewService>();
        services.AddSingleton<IMatchSuggestionService>(sp => new MatchSuggestionService(
            sp.GetServices<ILlmProvider>(),
            sp.GetRequiredService<ISettingsRepository>(),
            (ISuggestedTitleSearchPipeline)sp.GetRequiredService<IMatchingPipeline>(),
            sp.GetService<ILogger<MatchSuggestionService>>()));
        services.AddSingleton<IFileSystem, PhysicalFileSystem>();
        services.AddSingleton<IFileOrganizationService, FileOrganizationService>();
        services.AddSingleton<IBatchOperationService, BatchOperationService>();
        services.AddSingleton<UndoService>();
        services.AddSingleton<IUndoService>(sp => sp.GetRequiredService<UndoService>());
        services.AddSingleton<IUndoJournalService>(sp => sp.GetRequiredService<UndoService>());
        services.TryAddSingleton<MediaMatchPaths>();
        services.TryAddSingleton<IRenameHistoryService, RenameHistoryService>();
        services.TryAddSingleton<IRenameAuditLog>(sp =>
            new RenameAuditLog(sp.GetRequiredService<MediaMatchPaths>().SettingsDirectory));
        services.AddSingleton<MetadataProviderChain>();
        services.AddSingleton<MusicDetector>();
        services.AddSingleton<IMediaServerRefresher>(sp => new MediaServerRefresher(
            sp.GetRequiredService<ISettingsRepository>(),
            (IInvocationSettingsContext)sp.GetRequiredService<IMetadataRequestContext>(),
            sp.GetServices<IPostProcessAction>(),
            sp.GetRequiredService<ILogger<PostProcessPipeline>>()));
        services.AddSingleton<ISubtitleDownloadService, SubtitleDownloadService>();
        services.AddSingleton<IMediaInfoService, MediaInfoService>();
        services.AddSingleton<IMediaAnalysisService, MediaAnalysisService>();
        services.AddSingleton<IDataSourceCatalog, RegisteredDataSourceCatalog>();
        services.AddSingleton<ICommandExecutor, ApplicationCommandExecutor>();
        services.AddSingleton<MediaMatchCommandLine>();
        if (services.Any(descriptor =>
                descriptor.ServiceType == typeof(ILocalImdbIndexService)))
        {
            services.AddSingleton<LocalImdbIndexCommandService>();
        }

        services.AddSingleton<HomeViewModel>(sp => new HomeViewModel(
            sp.GetRequiredService<IBatchOperationService>(),
            sp.GetRequiredService<IUndoService>(),
            sp.GetRequiredService<IMatchingPipeline>(),
            sp.GetRequiredService<ILogger<HomeViewModel>>(),
            sp.GetRequiredService<ISettingsRepository>(),
            sp.GetRequiredService<IRenamePreviewService>(),
            sp.GetRequiredService<MediaFileDiscovery>(),
            sp.GetRequiredService<IRenameRequestPlanner>(),
            providerRegistry: sp.GetRequiredService<IMediaProviderRegistry>(),
            navigationService: sp.GetService<INavigationService>(),
            checksumService: sp.GetRequiredService<IChecksumService>(),
            mediaInfoService: sp.GetRequiredService<IMediaInfoService>(),
            auditLog: sp.GetRequiredService<IRenameAuditLog>(),
            mediaServerRefresher: sp.GetRequiredService<IMediaServerRefresher>(),
            failureDiagnostics: sp.GetService<IProviderFailureDiagnostics>(),
            postProcessPipeline: sp.GetRequiredService<PostProcessPipeline>(),
            matchSuggestionService: sp.GetRequiredService<IMatchSuggestionService>()
#if !MEDIAMATH_TESTS
            , dialogService: sp.GetRequiredService<IDialogService>()
#endif
            ));
        services.AddSingleton<IWatchedFileProcessor>(sp => new WatchedFileProcessor(
            (IOptionsRenamePreviewService)sp.GetRequiredService<IRenamePreviewService>(),
            sp.GetRequiredService<IRenameRequestPlanner>(),
            sp.GetRequiredService<IBatchOperationService>(),
            sp.GetRequiredService<PostProcessPipeline>(),
            sp.GetRequiredService<IMediaServerRefresher>(),
            sp.GetRequiredService<IRenameAuditLog>(),
            sp.GetRequiredService<ILogger<WatchedFileProcessor>>(),
            sp.GetService<IProviderFailureDiagnostics>()));
        services.AddSingleton<FolderWatchService>(sp => new FolderWatchService(
            sp.GetRequiredService<ISettingsRepository>(),
            sp.GetRequiredService<IUndoService>(),
            sp.GetRequiredService<IWatchedFileProcessor>(),
            sp.GetRequiredService<MediaMatchPaths>(),
            sp.GetRequiredService<ILogger<FolderWatchService>>()));
        services.AddSingleton<WatchedFilesViewModel>(sp => new WatchedFilesViewModel(
            sp.GetRequiredService<FolderWatchService>(),
            sp.GetRequiredService<HomeViewModel>(),
            sp.GetService<INavigationService>()));
        services.AddTransient<SettingsViewModel>();
        if (services.Any(descriptor =>
                descriptor.ServiceType == typeof(ILocalImdbIndexService)))
        {
            services.AddTransient<LocalImdbIndexViewModel>();
        }
#if !MEDIAMATH_TESTS
        services.AddTransient<HistoryViewModel>(sp => new HistoryViewModel(
            sp.GetRequiredService<IUndoService>(),
            logger: sp.GetRequiredService<ILogger<HistoryViewModel>>(),
            history: sp.GetRequiredService<IRenameHistoryService>(),
            auditLog: sp.GetRequiredService<IRenameAuditLog>(),
            dialogService: sp.GetRequiredService<IDialogService>()));
#else
        services.AddTransient<HistoryViewModel>();
#endif
        services.AddTransient<ExpressionEditorViewModel>();
        services.AddTransient<PresetEditorViewModel>(sp =>
            new PresetEditorViewModel(
                sp.GetRequiredService<IExpressionEngine>(),
                sp.GetRequiredService<IMediaProviderRegistry>()));
        services.AddTransient<EpisodesPanelViewModel>(EpisodesPanelViewModel.Create);
        services.AddTransient<SubtitlePanelViewModel>(sp => new SubtitlePanelViewModel(
            sp.GetService<ISubtitleProvider>(),
            sp.GetRequiredService<ISubtitleDownloadService>(),
            sp.GetRequiredService<IFolderPickerService>(),
            sp.GetService<INavigationService>(),
            sp.GetRequiredService<ILogger<SubtitlePanelViewModel>>(),
            sp.GetService<IProviderFailureDiagnostics>()));
        services.AddTransient<SfvPanelViewModel>(sp => new SfvPanelViewModel(
            sp.GetRequiredService<IChecksumService>(),
            sp.GetRequiredService<ILogger<SfvPanelViewModel>>()));
        services.AddTransient<FilterPanelViewModel>(sp => new FilterPanelViewModel(
            sp.GetRequiredService<IMediaAnalysisService>(),
            sp.GetRequiredService<ILogger<FilterPanelViewModel>>()));
        services.AddTransient<ListPanelViewModel>(sp => new ListPanelViewModel(
            sp.GetRequiredService<IExpressionEngine>(),
            sp.GetRequiredService<ILogger<ListPanelViewModel>>()));
        services.AddTransient<MediaInfoInspectorViewModel>(sp => new MediaInfoInspectorViewModel(
            sp.GetRequiredService<IMediaInfoService>(),
            sp.GetRequiredService<ILogger<MediaInfoInspectorViewModel>>()));
        return services;
    }
}
