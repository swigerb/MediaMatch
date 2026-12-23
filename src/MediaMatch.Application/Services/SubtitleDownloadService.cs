using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Application.Services;

public sealed record SubtitleDownloadRequest(SubtitleDescriptor Descriptor, string DestinationFolder);

public sealed record SubtitleDownloadResult(int Index, string? OutputPath, Exception? Error);

public static class SubtitleDownloadBatch
{
    public static async IAsyncEnumerable<SubtitleDownloadResult> DownloadAsync(
        ISubtitleDownloadService service,
        IReadOnlyList<SubtitleDownloadRequest> batch,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        for (var index = 0; index < batch.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var item = batch[index];
            SubtitleDownloadResult result;
            try
            {
                var path = await service.DownloadAndSaveAsync(
                    item.Descriptor, item.DestinationFolder, ct).ConfigureAwait(false);
                result = new(index, path, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                result = new(index, null, ex);
            }
            yield return result;
        }
    }
}

/// <summary>
/// Downloads subtitle files into a user-selected directory.
/// Handles encoding detection and format-based file extension.
/// </summary>
public sealed class SubtitleDownloadService : ISubtitleDownloadService
{
    private static readonly Regex ValidLanguageCode = new(
        @"^[a-z]{2,3}(?:-[a-z0-9]{2,8})?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly IEnumerable<ISubtitleProvider> _providers;
    private readonly ILogger<SubtitleDownloadService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtitleDownloadService"/> class.
    /// </summary>
    /// <param name="providers">The subtitle providers available for downloading.</param>
    /// <param name="logger">The logger instance.</param>
    public SubtitleDownloadService(
        IEnumerable<ISubtitleProvider> providers,
        ILogger<SubtitleDownloadService> logger)
    {
        _providers = providers;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<string> DownloadAndSaveAsync(
        SubtitleDescriptor subtitle,
        string destinationDirectory,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subtitle);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        var provider = _providers.FirstOrDefault(p =>
            string.Equals(p.Name, subtitle.ProviderName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(
                $"No subtitle provider found for '{subtitle.ProviderName}'.");

        _logger.LogInformation(
            "Downloading subtitle '{SubName}' from {Provider}",
            subtitle.Name, provider.Name);

        var root = Path.GetFullPath(destinationDirectory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Subtitle destination directory not found: {root}");

        var fileName = GetSafeFileName(subtitle);
        var outputPath = Path.Combine(root, fileName);
        if (!DestinationPathSafety.TryValidateDestination(root, outputPath, out var pathError))
            throw new IOException(pathError);

        var temporaryPath = Path.Combine(
            root,
            $".mediamatch-subtitle-{Guid.NewGuid():N}.tmp");
        var temporaryFileCreated = false;

        string detectedEncodingName;
        try
        {
            var stream = await provider.DownloadAsync(subtitle, ct).ConfigureAwait(false);
            await using var _ = stream.ConfigureAwait(false);

            using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
            var content = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            detectedEncodingName = reader.CurrentEncoding.EncodingName;

            await using (var temporaryOutput = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                useAsync: true))
            {
                temporaryFileCreated = true;
                await using (var writer = new StreamWriter(
                    temporaryOutput,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
                    leaveOpen: true))
                {
                    await writer.WriteAsync(content.AsMemory(), ct).ConfigureAwait(false);
                    await writer.FlushAsync(ct).ConfigureAwait(false);
                }

                temporaryOutput.Flush(flushToDisk: true);
            }

            outputPath = MoveToAvailablePath(temporaryPath, root, fileName);
            temporaryFileCreated = false;
        }
        finally
        {
            if (temporaryFileCreated && File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (IOException ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Could not remove temporary subtitle file {TemporaryPath}",
                        temporaryPath);
                }
                catch (UnauthorizedAccessException ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Could not remove temporary subtitle file {TemporaryPath}",
                        temporaryPath);
                }
            }
        }

        _logger.LogInformation(
            "Saved subtitle to {OutputPath} (detected encoding: {Encoding})",
            outputPath, detectedEncodingName);

        return outputPath;
    }

    public static bool IsValidLanguage(string language) => ValidLanguageCode.IsMatch(language);

    private static string GetSafeFileName(SubtitleDescriptor subtitle)
    {
        var candidate = string.IsNullOrWhiteSpace(subtitle.FileName)
            ? subtitle.Name
            : subtitle.FileName!;

        if (candidate.IndexOfAny(['/', '\\']) >= 0)
            throw new IOException("Subtitle file name contains a path separator.");

        var sanitized = DestinationPathSafety.SanitizeMetadataSegment(candidate);
        if (string.IsNullOrWhiteSpace(sanitized) || sanitized is "." or "..")
            throw new IOException("Subtitle file name is empty or invalid.");

        var extension = GetExtension(subtitle.Format, sanitized);
        var baseName = Path.GetFileNameWithoutExtension(sanitized);
        var language = subtitle.Language.Trim();
        if (!IsValidLanguage(language))
            throw new InvalidDataException("Subtitle language is not a valid language code.");

        var isForced = baseName.EndsWith(".forced", StringComparison.OrdinalIgnoreCase);
        if (isForced)
            baseName = baseName[..^".forced".Length];

        if (!baseName.EndsWith(
                $".{language}",
                StringComparison.OrdinalIgnoreCase) &&
            !baseName.Contains(
                $".{language}.",
                StringComparison.OrdinalIgnoreCase))
        {
            baseName = $"{baseName}.{language.ToLowerInvariant()}";
        }

        if (isForced)
            baseName += ".forced";

        return $"{baseName}{extension}";
    }

    private static string MoveToAvailablePath(
        string temporaryPath,
        string directory,
        string fileName)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var index = 1; ; index++)
        {
            var candidateName = index == 1
                ? fileName
                : $"{baseName} ({index}){extension}";
            var candidate = Path.Combine(directory, candidateName);
            try
            {
                File.Move(temporaryPath, candidate, overwrite: false);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate))
            {
            }
        }
    }

    private static string GetExtension(SubtitleFormat format, string fileName)
    {
        var metadataExtension = Path.GetExtension(fileName).ToLowerInvariant();
        if (IsSupportedExtension(metadataExtension))
            return metadataExtension;

        return format switch
        {
            SubtitleFormat.SubRip => ".srt",
            SubtitleFormat.SubStationAlpha => ".ass",
            SubtitleFormat.MicroDVD or SubtitleFormat.SubViewer => ".sub",
            SubtitleFormat.Sami => ".smi",
            _ => throw new InvalidDataException(
                "Subtitle format is unknown and the provider file name has no supported extension.")
        };
    }

    private static bool IsSupportedExtension(string extension) =>
        extension is ".srt" or ".ass" or ".ssa" or ".sub" or ".smi";
}
