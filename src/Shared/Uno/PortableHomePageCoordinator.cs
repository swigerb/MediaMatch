using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MediaMatch.Uno;

internal sealed class PortableHomePageCoordinator
{
    private readonly IRenamePreviewService _previewService;
    private readonly ISettingsRepository _settingsRepository;

    public PortableHomePageCoordinator(
        IRenamePreviewService previewService,
        ISettingsRepository settingsRepository)
    {
        _previewService = previewService;
        _settingsRepository = settingsRepository;
    }

    public async Task<IReadOnlyList<string>> PreviewAsync(
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken = default)
    {
        if (paths.Count == 0)
            return [];

        var settings = await _settingsRepository.LoadAsync(cancellationToken);
        var pattern = settings.RenamePatterns.MoviePattern;
        var results = await _previewService.PreviewAsync(paths, pattern, cancellationToken);

        return results
            .Select(result =>
                result.Success && !string.IsNullOrWhiteSpace(result.NewPath)
                    ? Path.GetFileName(result.NewPath)
                    : result.Warnings.FirstOrDefault() ?? "No match.")
            .ToList();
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
