using MediaMatch.Application.Detection;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MediaMatch.Uno;

internal sealed class PortableHomePageCoordinator
{
    private readonly IRenamePreviewService _previewService;
    private readonly ISettingsRepository _settingsRepository;
    private readonly MediaDetector _mediaDetector;
    private readonly ProductionWorkflowSettings _workflowSettings;

    public PortableHomePageCoordinator(
        IRenamePreviewService previewService,
        ISettingsRepository settingsRepository,
        ProductionWorkflowSettings? workflowSettings = null)
    {
        _previewService = previewService;
        _settingsRepository = settingsRepository;
        _mediaDetector = new MediaDetector();
        _workflowSettings = workflowSettings ?? new ProductionWorkflowSettings(_mediaDetector);
    }

    public async Task<IReadOnlyList<string>> PreviewAsync(
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken = default)
    {
        if (paths.Count == 0)
            return [];

        var settings = await _settingsRepository.LoadAsync(cancellationToken);
        var previews = new List<string>(paths.Count);
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pattern = _workflowSettings.SelectRenamePattern(settings, path);
            var outputRoot = GetOutputRoot(settings, path);
            var plan = await _previewService.PreviewPlanAsync(
                [path],
                pattern,
                outputRoot,
                RenameAction.Test,
                cancellationToken);
            var result = plan.Items.FirstOrDefault(
                item => string.Equals(
                    item.OriginalPath,
                    path,
                    OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal))
                ?? plan.Items.FirstOrDefault();

            previews.Add(
                result is { Success: true, NewPath: not null }
                    ? Path.GetFileName(result.NewPath)
                    : result?.Warnings.FirstOrDefault() ?? "No match.");
        }

        return previews;
    }

    private string GetOutputRoot(AppSettings settings, string path)
    {
        var configuredRoot = _mediaDetector.DetectMediaType(path) == MediaType.Movie
            ? settings.OutputFolders.MoviesRoot
            : settings.OutputFolders.SeriesRoot;
        var outputRoot = !string.IsNullOrWhiteSpace(configuredRoot)
            ? configuredRoot
            : Path.GetDirectoryName(Path.GetFullPath(path)) ?? Directory.GetCurrentDirectory();

        return Path.GetFullPath(outputRoot);
    }

    public static bool IsRuntimeSmokeEnabled =>
        string.Equals(
            Environment.GetEnvironmentVariable("MEDIAMATCH_RUNTIME_SMOKE"),
            "1",
            StringComparison.Ordinal);

    public static async Task RunRuntimeSmokeAsync(
        IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            "runtime-smoke",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(root);
        try
        {
            var filePath = Path.Combine(root, "Smoke.Sample.2026.mkv");
            await File.WriteAllTextAsync(filePath, string.Empty, cancellationToken);

            var coordinator = new PortableHomePageCoordinator(
                services.GetRequiredService<IRenamePreviewService>(),
                services.GetRequiredService<ISettingsRepository>());
            var results = await coordinator.PreviewAsync([filePath], cancellationToken);

            if (results.Count != 1 || string.IsNullOrWhiteSpace(results[0]))
                throw new InvalidOperationException("Runtime preview smoke test returned no usable result.");

            Console.WriteLine("MediaMatch runtime composition/preview smoke passed.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
