using System.Globalization;
using MediaMatch.Application.Detection;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Expressions;

/// <summary>
/// Overlays only technical expression values that can be established from a real
/// container probe. Missing values remain unavailable rather than being invented.
/// </summary>
internal sealed class MediaInfoExpressionBindings(
    IMediaBindings inner,
    MediaInfoResult mediaInfo) : IMediaBindings
{
    private readonly IReadOnlyDictionary<string, object?> _technical =
        BuildTechnicalBindings(mediaInfo);

    public object? GetValue(string name) =>
        _technical.TryGetValue(name, out var value)
            ? value
            : inner.GetValue(name);

    public IReadOnlyDictionary<string, object?> GetAllBindings()
    {
        var values = new Dictionary<string, object?>(
            inner.GetAllBindings(),
            StringComparer.Ordinal);
        foreach (var pair in _technical)
            values[pair.Key] = pair.Value;
        return values;
    }

    public bool HasBinding(string name) =>
        _technical.ContainsKey(name) || inner.HasBinding(name);

    /// <summary>Wraps bindings with probed values when a media result is available.</summary>
    public static IMediaBindings Wrap(
        IMediaBindings bindings,
        MediaInfoResult? mediaInfo) =>
        mediaInfo is null ? bindings : new MediaInfoExpressionBindings(bindings, mediaInfo);

    private static IReadOnlyDictionary<string, object?> BuildTechnicalBindings(
        MediaInfoResult mediaInfo)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var video = mediaInfo.VideoStreams.FirstOrDefault();
        if (video is not null)
        {
            // The probe read this stream, so no HDR marker means SDR rather than unknown.
            values["hdr"] = null;
            values["dovi"] = null;
            if (TryGetInt(video, "Height", out var height))
            {
                values["resolution"] = MapResolution(height);
                values["vf"] = MapVideoFormat(
                    TryGetInt(video, "Width", out var width) ? width : 0,
                    height);
            }
            if (TryGetNonEmpty(video, "CodecName", out var videoCodec))
                values["vc"] = MediaInfoExtractor.MapVideoCodec(videoCodec);
            if (TryGetNonEmpty(video, "BitsPerRawSample", out var bits) &&
                int.TryParse(bits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var depth) &&
                depth > 0)
                values["bitdepth"] = $"{depth}bit";
            else if (TryGetNonEmpty(video, "PixFmt", out var pixelFormat))
                AddPixelFormatDepth(values, pixelFormat);

            var dovi = TryGetNonEmpty(video, "CodecTagString", out var codecTag) &&
                       (codecTag.Contains("dvh", StringComparison.OrdinalIgnoreCase) ||
                        codecTag.Contains("dvhe", StringComparison.OrdinalIgnoreCase)) ||
                       TryGetNonEmpty(video, "SideDataList", out var sideData) &&
                       sideData.Contains("Dolby Vision", StringComparison.OrdinalIgnoreCase);
            if (dovi)
                values["dovi"] = "DV";

            if (TryGetNonEmpty(video, "ColorTransfer", out var colorTransfer))
            {
                if (colorTransfer.Equals("smpte2084", StringComparison.OrdinalIgnoreCase))
                    values["hdr"] = "HDR10";
                else if (colorTransfer.Equals("arib-std-b67", StringComparison.OrdinalIgnoreCase))
                    values["hdr"] = "HLG";
            }

            if (TryGetNonEmpty(video, "SideDataList", out var streamSideData))
            {
                if (streamSideData.Contains("HDR10+", StringComparison.OrdinalIgnoreCase))
                    values["hdr"] = "HDR10+";
                else if (streamSideData.Contains("HDR10", StringComparison.OrdinalIgnoreCase))
                    values["hdr"] ??= "HDR10";
            }
        }

        var audio = mediaInfo.AudioStreams.FirstOrDefault();
        if (audio is not null)
        {
            if (TryGetNonEmpty(audio, "ChannelLayout", out var channelLayout))
                values["acf"] = MapChannelLayout(channelLayout);
            else if (TryGetInt(audio, "Channels", out var channels))
                values["acf"] = MapAudioChannels(channels);

            if (MapChannels(audio) is { } channelFormat)
                values["channels"] = channelFormat;
            if (TryGetNonEmpty(audio, "CodecName", out var audioCodec))
            {
                TryGetNonEmpty(audio, "Profile", out var profile);
                values["ac"] = MapAudioCodec(audioCodec, profile);
            }
        }

        return values;
    }

    private static void AddPixelFormatDepth(
        IDictionary<string, object?> values,
        string pixelFormat)
    {
        if (pixelFormat.Contains("p012", StringComparison.OrdinalIgnoreCase) ||
            pixelFormat.Contains("12le", StringComparison.OrdinalIgnoreCase))
            values["bitdepth"] = "12bit";
        else if (pixelFormat.Contains("p010", StringComparison.OrdinalIgnoreCase) ||
                 pixelFormat.Contains("10le", StringComparison.OrdinalIgnoreCase) ||
                 pixelFormat.Contains("10be", StringComparison.OrdinalIgnoreCase))
            values["bitdepth"] = "10bit";
        else if (pixelFormat.Contains("yuv420p", StringComparison.OrdinalIgnoreCase) ||
                 pixelFormat.Contains("yuv422p", StringComparison.OrdinalIgnoreCase) ||
                 pixelFormat.Contains("yuv444p", StringComparison.OrdinalIgnoreCase))
            values["bitdepth"] = "8bit";
    }

    private static bool TryGetInt(
        IReadOnlyDictionary<string, string> values,
        string key,
        out int result)
    {
        result = default;
        return TryGetNonEmpty(values, key, out var text) &&
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }

    private static bool TryGetNonEmpty(
        IReadOnlyDictionary<string, string> values,
        string key,
        out string value) =>
        values.TryGetValue(key, out value!) && !string.IsNullOrWhiteSpace(value);

    private static string MapResolution(int height) => height switch
    {
        >= 2160 => "UHD",
        >= 1440 => "QHD",
        >= 1080 => "1080p",
        >= 720 => "720p",
        _ => "SD"
    };

    // Widescreen films are cropped in height (1920x800), so the width decides as well.
    private static string MapVideoFormat(int width, int height) => (width, height) switch
    {
        ( >= 7000, _) or (_, >= 4320) => "4320p",
        ( >= 3800, _) or (_, >= 2160) => "2160p",
        ( >= 2500, _) or (_, >= 1440) => "1440p",
        ( >= 1900, _) or (_, >= 1080) => "1080p",
        ( >= 1200, _) or (_, >= 720) => "720p",
        (_, >= 576) => "576p",
        (_, >= 480) => "480p",
        _ => $"{height}p"
    };

    private static string MapAudioCodec(string codecName, string? profile)
    {
        var codec = MediaInfoExtractor.MapAudioCodec(codecName);
        if (string.IsNullOrWhiteSpace(profile))
            return codec;
        if (profile.Contains("Atmos", StringComparison.OrdinalIgnoreCase))
            return $"{codec} Atmos";
        if (!codec.Equals("DTS", StringComparison.Ordinal))
            return codec;
        return profile.Contains("DTS:X", StringComparison.OrdinalIgnoreCase) ? "DTS-X"
            : profile.Contains("HD MA", StringComparison.OrdinalIgnoreCase) ? "DTS-HD MA"
            : profile.Contains("HD", StringComparison.OrdinalIgnoreCase) ? "DTS-HD"
            : codec;
    }

    private static string? MapChannels(IReadOnlyDictionary<string, string> audio)
    {
        if (TryGetNonEmpty(audio, "ChannelLayout", out var layout))
        {
            var name = layout.Split('(')[0].Trim().ToLowerInvariant();
            if (name == "stereo")
                return "2.0";
            if (name == "mono")
                return "1.0";
            if (name.Length == 3 &&
                char.IsAsciiDigit(name[0]) && name[1] == '.' && char.IsAsciiDigit(name[2]))
                return name;
        }

        return TryGetInt(audio, "Channels", out var channels) && channels > 0
            ? channels switch
            {
                8 => "7.1",
                7 => "6.1",
                6 => "5.1",
                _ => $"{channels}.0"
            }
            : null;
    }

    private static string MapAudioChannels(int channels) => channels switch
    {
        >= 8 => "7.1",
        >= 6 => "5.1",
        >= 2 => "2.0 Stereo",
        1 => "1.0 Mono",
        _ => $"{channels} ch"
    };

    private static string MapChannelLayout(string layout) => layout.Trim().ToLowerInvariant() switch
    {
        "7.1" or "7.1(side)" => "7.1",
        "5.1" or "5.1(side)" => "5.1",
        "stereo" => "2.0 Stereo",
        "mono" => "1.0 Mono",
        _ => layout.Trim()
    };
}
