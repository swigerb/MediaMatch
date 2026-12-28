using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.App.ViewModels;

/// <summary>
/// ViewModel for the MediaInfo Inspector dialog.
/// Loads ffprobe data for a file and exposes per-stream property collections.
/// </summary>
public partial class MediaInfoInspectorViewModel : ViewModelBase
{
    private readonly IMediaInfoService _mediaInfoService;
    private readonly ILogger<MediaInfoInspectorViewModel> _logger;
    private MediaInfoResult? _result;

    /// <summary>Gets or sets the path of the file being inspected.</summary>
    [ObservableProperty]
    public partial string FilePath { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether media info is being loaded.</summary>
    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    /// <summary>Gets or sets a value indicating whether ffprobe is available on the system.</summary>
    [ObservableProperty]
    public partial bool IsFfprobeAvailable { get; set; } = true;

    /// <summary>Gets or sets the error message to display when loading fails.</summary>
    [ObservableProperty]
    public partial string ErrorMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CopyStatus { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether raw ffprobe keys and values are displayed.</summary>
    [ObservableProperty]
    public partial bool ShowRawValues { get; set; }

    /// <summary>Gets a compact summary of the file's primary media characteristics.</summary>
    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    /// <summary>Gets the general container properties for the loaded file.</summary>
    public ObservableCollection<PropertyItem> GeneralProperties { get; } = [];

    /// <summary>Gets the video stream groups for the loaded file.</summary>
    public ObservableCollection<StreamGroup> VideoStreams { get; } = [];

    /// <summary>Gets the audio stream groups for the loaded file.</summary>
    public ObservableCollection<StreamGroup> AudioStreams { get; } = [];

    /// <summary>Gets the text/subtitle stream groups for the loaded file.</summary>
    public ObservableCollection<StreamGroup> TextStreams { get; } = [];

    /// <summary>Gets a value indicating whether general properties are available.</summary>
    public bool HasGeneralProperties => GeneralProperties.Count > 0;

    /// <summary>Gets a value indicating whether video streams are available.</summary>
    public bool HasVideoStreams => VideoStreams.Count > 0;

    /// <summary>Gets a value indicating whether audio streams are available.</summary>
    public bool HasAudioStreams => AudioStreams.Count > 0;

    /// <summary>Gets a value indicating whether text streams are available.</summary>
    public bool HasTextStreams => TextStreams.Count > 0;

    /// <summary>Gets a value indicating whether a media info result has been loaded.</summary>
    public bool HasResult => _result is not null;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediaInfoInspectorViewModel"/> class for design-time use.
    /// </summary>
    public MediaInfoInspectorViewModel() : this(null!, null) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="MediaInfoInspectorViewModel"/> class.
    /// </summary>
    /// <param name="mediaInfoService">The media info extraction service.</param>
    /// <param name="logger">The logger instance.</param>
    public MediaInfoInspectorViewModel(IMediaInfoService mediaInfoService, ILogger<MediaInfoInspectorViewModel>? logger)
    {
        _mediaInfoService = mediaInfoService;
        _logger = logger ?? NullLogger<MediaInfoInspectorViewModel>.Instance;
    }

    [RelayCommand]
    private async Task LoadFileAsync(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;

        FilePath = filePath;
        IsLoading = true;
        ErrorMessage = string.Empty;
        CopyStatus = string.Empty;
        _result = null;
        OnPropertyChanged(nameof(HasResult));
        ClearCollections();
        SummaryText = string.Empty;

        try
        {
            var available = await _mediaInfoService.IsAvailableAsync();
            IsFfprobeAvailable = available;

            if (!available)
            {
                ErrorMessage = UiText.Get("PanelFfprobeMissing");
                return;
            }

            var result = await _mediaInfoService.GetMediaInfoAsync(filePath);
            if (result is null)
            {
                ErrorMessage = UiText.Get("PanelMediaReadError");
                return;
            }

            _result = result;
            PopulateCollections(result);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load media info for {File}", filePath);
            ErrorMessage = UiText.Format("PanelErrorDetail", FailureText.Describe(ex));
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(HasGeneralProperties));
            OnPropertyChanged(nameof(HasVideoStreams));
            OnPropertyChanged(nameof(HasAudioStreams));
            OnPropertyChanged(nameof(HasTextStreams));
            OnPropertyChanged(nameof(HasResult));
        }
    }

    [RelayCommand]
    private void CopyToClipboard()
    {
        if (_result is null) return;

        try
        {
            CopyTextToClipboard(_result.ExportAsText());
            CopyStatus = UiText.Get("PanelCopied");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException
            or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Could not copy media information");
            CopyStatus = UiText.Get("PanelCopyError");
        }
    }

    /// <summary>
    /// Virtual so tests can override clipboard access (which requires a UI thread).
    /// </summary>
    internal virtual void CopyTextToClipboard(string text)
    {
#if !MEDIAMATH_TESTS
        var dataPackage = new Windows.ApplicationModel.DataTransfer.DataPackage();
        dataPackage.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dataPackage);
#endif
    }

    /// <summary>
    /// Gets the export text for the current result. Used by the dialog to access clipboard text.
    /// </summary>
    internal string? GetExportText() => _result?.ExportAsText();

    private void ClearCollections()
    {
        GeneralProperties.Clear();
        VideoStreams.Clear();
        AudioStreams.Clear();
        TextStreams.Clear();
    }

    partial void OnShowRawValuesChanged(bool value)
    {
        if (_result is not null)
            PopulateCollections(_result);
    }

    private void PopulateCollections(MediaInfoResult result)
    {
        ClearCollections();

        foreach (var kv in result.General)
            GeneralProperties.Add(CreateProperty(kv.Key, kv.Value));

        for (var i = 0; i < result.VideoStreams.Count; i++)
        {
            var items = result.VideoStreams[i].Select(kv => CreateProperty(kv.Key, kv.Value)).ToList();
            VideoStreams.Add(new StreamGroup(UiText.Format("PanelVideoStream", i + 1), items));
        }

        for (var i = 0; i < result.AudioStreams.Count; i++)
        {
            var items = result.AudioStreams[i].Select(kv => CreateProperty(kv.Key, kv.Value)).ToList();
            AudioStreams.Add(new StreamGroup(UiText.Format("PanelAudioStream", i + 1), items));
        }

        for (var i = 0; i < result.TextStreams.Count; i++)
        {
            var items = result.TextStreams[i].Select(kv => CreateProperty(kv.Key, kv.Value)).ToList();
            TextStreams.Add(new StreamGroup(UiText.Format("PanelTextStream", i + 1), items));
        }

        SummaryText = CreateSummary(result);
    }

    private PropertyItem CreateProperty(string key, string rawValue) =>
        ShowRawValues
            ? new PropertyItem(key, rawValue)
            : new PropertyItem(FormatPropertyName(key), FormatPropertyValue(key, rawValue)) { RawKey = key };

    private static string FormatPropertyName(string key) => key switch
    {
        "Filename" => UiText.Get("PanelFilename"),
        "Size" => UiText.Get("PanelFileSize"),
        "FileSize" => UiText.Get("PanelFileSizeTag"),
        "Duration" => UiText.Get("PanelDuration"),
        "BitRate" => UiText.Get("PanelBitRate"),
        "MaxBitRate" => UiText.Get("PanelMaxBitRate"),
        "FormatName" or "Format" => UiText.Get("PanelFormat"),
        "FormatLongName" => UiText.Get("PanelFormatDetail"),
        "NbStreams" => UiText.Get("PanelStreamCount"),
        "NbPrograms" => UiText.Get("PanelProgramCount"),
        "Index" => UiText.Get("PanelIndex"),
        "Profile" => UiText.Get("PanelProfile"),
        "Level" => UiText.Get("PanelLevel"),
        "StartTime" => UiText.Get("PanelStartTime"),
        "TimeBase" => UiText.Get("PanelTimeBase"),
        "Width" => UiText.Get("PanelWidth"),
        "Height" => UiText.Get("PanelHeight"),
        "CodedWidth" => UiText.Get("PanelCodedWidth"),
        "CodedHeight" => UiText.Get("PanelCodedHeight"),
        "Resolution" => UiText.Get("PanelResolution"),
        "BitDepth" => UiText.Get("PanelBitDepth"),
        "PixFmt" => UiText.Get("PanelPixelFormat"),
        "CodecName" or "Codec" => UiText.Get("PanelCodec"),
        "CodecLongName" => UiText.Get("PanelCodecDetail"),
        "CodecType" => UiText.Get("PanelCodecType"),
        "CodecTag" => UiText.Get("PanelCodecTag"),
        "CodecTagString" => UiText.Get("PanelCodecTagString"),
        "SampleRate" => UiText.Get("PanelSampleRate"),
        "SampleFmt" => UiText.Get("PanelSampleFormat"),
        "BitsPerSample" => UiText.Get("PanelBitsPerSample"),
        "BitsPerRawSample" => UiText.Get("PanelBitsPerRawSample"),
        "Channels" => UiText.Get("PanelChannels"),
        "ChannelLayout" => UiText.Get("PanelChannelLayout"),
        "DisplayAspectRatio" => UiText.Get("PanelDisplayAspectRatio"),
        "SampleAspectRatio" => UiText.Get("PanelSampleAspectRatio"),
        "ColorRange" => UiText.Get("PanelColorRange"),
        "ColorSpace" => UiText.Get("PanelColorSpace"),
        "FieldOrder" => UiText.Get("PanelFieldOrder"),
        "NbFrames" => UiText.Get("PanelFrameCount"),
        "RFrameRate" => UiText.Get("PanelRealFrameRate"),
        "AvgFrameRate" => UiText.Get("PanelAverageFrameRate"),
        "Tags.Title" or "Title" => UiText.Get("PanelTitle"),
        "Tags.Language" or "Language" => UiText.Get("PanelLanguage"),
        _ => AddWordBoundaries(key)
    };

    private static string FormatPropertyValue(string key, string rawValue) => key switch
    {
        "Size" => FormatFileSize(rawValue),
        "Duration" => FormatDuration(rawValue),
        "BitRate" or "MaxBitRate" => FormatBitRate(rawValue),
        "SampleRate" => FormatSampleRate(rawValue),
        "RFrameRate" or "AvgFrameRate" => FormatFrameRate(rawValue),
        "CodecName" => FormatCodecName(rawValue),
        _ => rawValue
    };

    private static string CreateSummary(MediaInfoResult result)
    {
        var parts = new List<string>();
        if (result.VideoStreams.FirstOrDefault() is { } video)
        {
            var resolution = TryGetDisplayResolution(video);
            if (!string.IsNullOrWhiteSpace(resolution))
                parts.Add(resolution);

            if (TryGetValue(video, "CodecName", out var codec) &&
                !string.IsNullOrWhiteSpace(codec))
                parts.Add(FormatCodecName(codec));
        }

        if (result.AudioStreams.FirstOrDefault() is { } audio &&
            TryGetValue(audio, "CodecName", out var audioCodec) &&
            !string.IsNullOrWhiteSpace(audioCodec))
        {
            var audioParts = new List<string> { FormatCodecName(audioCodec) };
            if (TryGetValue(audio, "ChannelLayout", out var layout) &&
                !string.IsNullOrWhiteSpace(layout))
                audioParts.Add(layout);
            else if (TryGetValue(audio, "Channels", out var channels) &&
                     !string.IsNullOrWhiteSpace(channels))
                audioParts.Add(UiText.Format("PanelChannelCount", channels));

            parts.Add(string.Join(" ", audioParts));
        }

        if (TryGetValue(result.General, "Size", out var size) &&
            TryParseInt64(size, out var sizeBytes))
            parts.Add(FormatFileSize(sizeBytes));

        return string.Join(" · ", parts);
    }

    private static string TryGetDisplayResolution(IReadOnlyDictionary<string, string> values)
    {
        if (!TryGetValue(values, "Width", out var width) ||
            !TryGetValue(values, "Height", out var height) ||
            string.IsNullOrWhiteSpace(width) ||
            string.IsNullOrWhiteSpace(height))
        {
            return string.Empty;
        }

        return $"{width}×{height}";
    }

    private static bool TryGetValue(
        IReadOnlyDictionary<string, string> values,
        string key,
        out string value) =>
        values.TryGetValue(key, out value!) && !string.IsNullOrWhiteSpace(value);

    private static string FormatFileSize(string value) =>
        TryParseInt64(value, out var bytes) ? FormatFileSize(bytes) : value;

    private static string FormatFileSize(long bytes) => bytes switch
    {
        < 0 => UiText.Get("PanelInvalidSize"),
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => FormattableString.Invariant($"{bytes / 1024.0:F1} KB"),
        < 1024 * 1024 * 1024 => FormattableString.Invariant(
            $"{bytes / (1024.0 * 1024):F1} MB"),
        _ => FormattableString.Invariant(
            $"{bytes / (1024.0 * 1024 * 1024):F2} GB")
    };

    private static string FormatDuration(string value)
    {
        if (!TryParseDouble(value, out var seconds) ||
            seconds < 0 ||
            seconds > TimeSpan.MaxValue.TotalSeconds)
            return value;

        var duration = TimeSpan.FromSeconds(seconds);
        var hours = (int)duration.TotalHours;
        return $"{hours:D2}:{duration.Minutes:D2}:{duration.Seconds:D2}";
    }

    private static string FormatBitRate(string value) =>
        TryParseInt64(value, out var bitsPerSecond) && bitsPerSecond >= 0
            ? bitsPerSecond >= 1_000_000
                ? FormattableString.Invariant($"{bitsPerSecond / 1_000_000.0:F2} Mbps")
                : bitsPerSecond >= 1_000
                    ? FormattableString.Invariant($"{bitsPerSecond / 1_000.0:F1} kbps")
                    : $"{bitsPerSecond} bps"
            : value;

    private static string FormatSampleRate(string value) =>
        TryParseInt64(value, out var hertz) && hertz >= 0
            ? hertz >= 1_000
                ? FormattableString.Invariant($"{hertz / 1_000.0:F1} kHz")
                : $"{hertz} Hz"
            : value;

    private static string FormatFrameRate(string value)
    {
        var separator = value.IndexOf('/');
        if (separator <= 0 ||
            !TryParseInt64(value[..separator], out var numerator) ||
            !TryParseInt64(value[(separator + 1)..], out var denominator) ||
            numerator < 0 ||
            denominator <= 0)
        {
            return value;
        }

        return FormattableString.Invariant($"{numerator / (double)denominator:0.###} fps");
    }

    private static string FormatCodecName(string value) => value.ToLowerInvariant() switch
    {
        "h264" => "H.264",
        "hevc" => "HEVC",
        "av1" => "AV1",
        _ => value.ToUpperInvariant()
    };

    private static bool TryParseInt64(string value, out long result) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);

    private static bool TryParseDouble(string value, out double result) =>
        double.TryParse(
            value,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out result) && double.IsFinite(result);

    private static string AddWordBoundaries(string value)
    {
        if (value.Length == 0)
            return value;

        var characters = new List<char>(value.Length * 2);
        for (var index = 0; index < value.Length; index++)
        {
            var current = value[index];
            if (index > 0 &&
                char.IsUpper(current) &&
                (char.IsLower(value[index - 1]) ||
                 (index + 1 < value.Length && char.IsLower(value[index + 1]))))
            {
                characters.Add(' ');
            }
            else if (current == '.')
            {
                characters.Add(' ');
                continue;
            }

            characters.Add(current);
        }

        return new string(characters.ToArray());
    }
}

/// <summary>
/// A single key-value property for display in the property grid.
/// </summary>
/// <param name="key">The property name.</param>
/// <param name="value">The property value.</param>
public sealed class PropertyItem(string key, string value)
{
    internal string RawKey { get; init; } = key;

    /// <summary>Gets the property name.</summary>
    public string Key { get; } = key;

    /// <summary>Gets the property value.</summary>
    public string Value { get; } = value;

    public override string ToString() => $"{Key}: {Value}";
}

/// <summary>
/// A named group of properties representing one stream.
/// </summary>
/// <param name="name">The stream display name.</param>
/// <param name="properties">The stream properties.</param>
public sealed class StreamGroup(string name, IReadOnlyList<PropertyItem> properties)
{
    /// <summary>Gets the stream display name.</summary>
    public string Name { get; } = name;

    /// <summary>Gets the stream properties.</summary>
    public IReadOnlyList<PropertyItem> Properties { get; } = properties;

    public override string ToString() => string.Join(", ", Properties
        .Where(item => item.RawKey is "Codec" or "CodecName" or "Language" or "Tags.Language"
            or "Sample rate" or "SampleRate" or "Channel layout" or "ChannelLayout")
        .Select(item => item.Value)
        .Prepend(Name));
}
