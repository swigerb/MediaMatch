using MediaMatch.Application.Matching;
using MediaMatch.Application.Services;

namespace MediaMatch.Application.Detection;

/// <summary>Transforms parsed metadata without changing the physical source path.</summary>
public static class ParsedMetadataTransformer
{
    internal static string ApplyFileNameStem(
        string filePath,
        ParsedMetadataTransformOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(options);
        return Apply(Path.GetFileNameWithoutExtension(filePath), options, "filename stem");
    }

    /// <summary>Applies ordered replacement rules to all public string release metadata.</summary>
    public static ReleaseInfo Apply(
        ReleaseInfo releaseInfo,
        ParsedMetadataTransformOptions options)
    {
        ArgumentNullException.ThrowIfNull(releaseInfo);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.HasReplacements)
            return releaseInfo;

        return releaseInfo with
        {
            OriginalFileName = Apply(
                releaseInfo.OriginalFileName,
                options,
                nameof(releaseInfo.OriginalFileName)),
            CleanTitle = Apply(
                releaseInfo.CleanTitle,
                options,
                nameof(releaseInfo.CleanTitle)),
            VideoSource = ApplyNullable(
                releaseInfo.VideoSource,
                options,
                nameof(releaseInfo.VideoSource)),
            VideoCodec = ApplyNullable(
                releaseInfo.VideoCodec,
                options,
                nameof(releaseInfo.VideoCodec)),
            AudioCodec = ApplyNullable(
                releaseInfo.AudioCodec,
                options,
                nameof(releaseInfo.AudioCodec)),
            ReleaseGroup = ApplyNullable(
                releaseInfo.ReleaseGroup,
                options,
                nameof(releaseInfo.ReleaseGroup)),
            Language = ApplyNullable(
                releaseInfo.Language,
                options,
                nameof(releaseInfo.Language)),
            HdrFormat = ApplyNullable(
                releaseInfo.HdrFormat,
                options,
                nameof(releaseInfo.HdrFormat)),
            DolbyVision = ApplyNullable(
                releaseInfo.DolbyVision,
                options,
                nameof(releaseInfo.DolbyVision)),
            AudioChannels = ApplyNullable(
                releaseInfo.AudioChannels,
                options,
                nameof(releaseInfo.AudioChannels)),
            BitDepth = ApplyNullable(
                releaseInfo.BitDepth,
                options,
                nameof(releaseInfo.BitDepth))
        };
    }

    /// <summary>Applies replacements to detection metadata while preserving its file path.</summary>
    public static DetectionResult Apply(
        DetectionResult detection,
        ParsedMetadataTransformOptions options)
    {
        ArgumentNullException.ThrowIfNull(detection);
        return detection with
        {
            ReleaseInfo = Apply(detection.ReleaseInfo, options)
        };
    }

    /// <summary>Applies replacements to a derived episode title without changing its identity.</summary>
    public static EpisodeIdentityHint Apply(
        EpisodeIdentityHint hint,
        ParsedMetadataTransformOptions options)
    {
        ArgumentNullException.ThrowIfNull(hint);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.HasReplacements || hint.SeriesTitle is null)
            return hint;

        return hint with
        {
            SeriesTitle = Apply(
                hint.SeriesTitle,
                options,
                nameof(hint.SeriesTitle))
        };
    }

    private static string? ApplyNullable(
        string? value,
        ParsedMetadataTransformOptions options,
        string propertyName) =>
        value is null ? null : Apply(value, options, propertyName);

    private static string Apply(
        string value,
        ParsedMetadataTransformOptions options,
        string propertyName)
    {
        try
        {
            return RenamePathTransformer.ApplyReplacementRulePairs(
                value,
                options.ReplacementRulesBefore);
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException ex)
        {
            throw new InvalidOperationException(
                $"Replacement rule timed out while transforming parsed {propertyName}.",
                ex);
        }
    }
}
