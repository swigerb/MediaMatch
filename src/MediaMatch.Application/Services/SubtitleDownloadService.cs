using System.Text;
using System.Text.RegularExpressions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;

namespace MediaMatch.Application.Services;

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
        var outputPath = GetAvailablePath(root, fileName);
        if (!DestinationPathSafety.TryValidateDestination(root, outputPath, out var pathError))
            throw new IOException(pathError);

        var stream = await provider.DownloadAsync(subtitle, ct).ConfigureAwait(false);
        await using var _ = stream.ConfigureAwait(false);

        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
        var content = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        var detectedEncoding = reader.CurrentEncoding;

        await using var output = new FileStream(
            outputPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            4096,
            useAsync: true);
        await using var writer = new StreamWriter(
            output,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
            leaveOpen: false);
        await writer.WriteAsync(content.AsMemory(), ct).ConfigureAwait(false);

        _logger.LogInformation(
            "Saved subtitle to {OutputPath} (detected encoding: {Encoding})",
            outputPath, detectedEncoding.EncodingName);

        return outputPath;
    }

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
        if (!ValidLanguageCode.IsMatch(language))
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

    private static string GetAvailablePath(string directory, string fileName)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var candidate = Path.Combine(directory, fileName);

        for (var index = 2; File.Exists(candidate); index++)
            candidate = Path.Combine(directory, $"{baseName} ({index}){extension}");

        return candidate;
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
