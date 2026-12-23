using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;

namespace MediaMatch.Commands;

public sealed class SubtitleDownloadCommandHandler(
    IEnumerable<ISubtitleProvider> providers,
    ISubtitleDownloadService downloads)
{
    public async Task<CommandExecutionResult> ExecuteAsync(
        SubtitleDownloadCommandRequest request, CommandExecutionContext context, CancellationToken ct)
    {
        var destination = Path.GetFullPath(request.Destination, context.WorkingDirectory);
        if (request.DryRun)
            return CommandExecutionResult.SuccessWithItems(request.Command,
                new { request.FileId, request.Language, destination, dryRun = true },
                $"Would look up file {request.FileId} and save it in {destination}. No provider was contacted.");
        if (!request.Confirmed)
            return CommandExecutionResult.Failure(request.Command, "Download requires --yes.",
                MediaMatchExitCodes.UsageOrConfiguration);

        var provider = providers.FirstOrDefault(item =>
            item.Name.Equals("OpenSubtitles", StringComparison.OrdinalIgnoreCase) && item.IsAvailable);
        if (provider is null)
            return CommandExecutionResult.Failure(request.Command, "Configure OpenSubtitles before downloading.",
                MediaMatchExitCodes.UsageOrConfiguration);

        try
        {
            var results = await provider.SearchAsync(
                Path.GetFileNameWithoutExtension(request.Path), request.Language, ct).ConfigureAwait(false);
            var selected = results.FirstOrDefault(item =>
                CommandSubtitleItem.OpenSubtitlesFileId(item) == request.FileId &&
                string.Equals(item.Language, request.Language, StringComparison.OrdinalIgnoreCase));
            if (selected is null)
                return CommandExecutionResult.Failure(request.Command,
                    "The selected file ID was not returned for this media and language. Run subtitle search again.");

            var path = await downloads.DownloadAndSaveAsync(selected, destination, ct).ConfigureAwait(false);
            return CommandExecutionResult.SuccessWithItems(request.Command,
                new { request.FileId, request.Language, path, dryRun = false }, $"Saved subtitle to {path}.");
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException
                                    or InvalidOperationException or InvalidDataException)
        {
            return CommandExecutionResult.Failure(request.Command,
                $"Could not download the subtitle ({ex.GetType().Name}). Check the provider and destination folder.");
        }
    }
}
