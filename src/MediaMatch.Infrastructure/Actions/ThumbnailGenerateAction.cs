using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Actions;

/// <summary>
/// Post-process action that extracts a thumbnail from a video file using ffmpeg.
/// Saves a .jpg alongside the video file.
/// </summary>
public sealed class ThumbnailGenerateAction : IPostProcessAction
{
    private static readonly TimeSpan ThumbnailTimeout = TimeSpan.FromMinutes(5);

    private readonly IHelperToolLocator _tools;
    private readonly IHelperToolRunner _runner;
    private readonly ILogger<ThumbnailGenerateAction> _logger;

    /// <inheritdoc />
    public string Name => "thumbnail";

    /// <inheritdoc />
    public bool IsAvailable => _tools.Find(HelperTool.Ffmpeg) is not null;

    /// <summary>
    /// Initializes a new instance of the <see cref="ThumbnailGenerateAction"/> class.
    /// </summary>
    /// <param name="tools">Finds ffmpeg.</param>
    /// <param name="runner">Starts ffmpeg.</param>
    /// <param name="logger">Optional logger for diagnostics.</param>
    public ThumbnailGenerateAction(
        IHelperToolLocator tools,
        IHelperToolRunner runner,
        ILogger<ThumbnailGenerateAction>? logger = null)
    {
        _tools = tools;
        _runner = runner;
        _logger = logger ?? NullLogger<ThumbnailGenerateAction>.Instance;
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(FileOrganizationResult result, CancellationToken ct = default)
    {
        if (_tools.Find(HelperTool.Ffmpeg) is not { } ffmpeg)
        {
            _logger.LogWarning("Thumbnail generation skipped — ffmpeg not found");
            return;
        }

        var videoPath = Path.GetFullPath(result.NewPath ?? result.OriginalPath);
        if (!File.Exists(videoPath))
        {
            _logger.LogWarning("Thumbnail skipped — file not found: {Path}", videoPath);
            return;
        }

        var outputPath = Path.ChangeExtension(videoPath, ".jpg");

        // -update 1 keeps a % in the file name from being read as an image sequence number.
        var run = await _runner.RunAsync(
            new HelperToolRequest(
                ffmpeg,
                [
                    "-nostdin",
                    "-y",
                    "-i", videoPath,
                    "-vf", "thumbnail=300",
                    "-frames:v", "1",
                    "-update", "1",
                    outputPath
                ],
                ThumbnailTimeout),
            ct).ConfigureAwait(false);

        if (run.Outcome is HelperToolOutcome.Exited && run.ExitCode == 0)
        {
            _logger.LogInformation("Thumbnail generated: {Path}", outputPath);
        }
        else
        {
            _logger.LogWarning(
                "ffmpeg gave no thumbnail for {Path} ({Outcome}, exit code {Code}): {Error}",
                videoPath,
                run.Outcome,
                run.ExitCode,
                run.Error.Trim());
        }
    }
}
