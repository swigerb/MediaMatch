namespace MediaMatch.Infrastructure.Http;

/// <summary>Sets how much of an online reply is read, by the kind of content.</summary>
public static class HttpResponseLimits
{
    private const long Megabyte = 1024 * 1024;

    /// <summary>The limit for JSON, XML and other metadata replies.</summary>
    public const long Metadata = 32 * Megabyte;

    /// <summary>The limit for one subtitle file.</summary>
    public const long Subtitle = 10 * Megabyte;

    /// <summary>The limit for one poster or background.</summary>
    public const long Picture = 25 * Megabyte;

    /// <summary>The limit for the compressed IMDb data file, which is about 200 MB.</summary>
    public const long ImdbDownload = 1024 * Megabyte;

    /// <summary>The limit for the IMDb data file after decompression, which is about 1 GB.</summary>
    public const long ImdbContent = 5 * 1024 * Megabyte;

    /// <summary>The limit for one title in the IMDb data file.</summary>
    public const int ImdbLine = (int)Megabyte;

    /// <summary>Creates the failure for a reply that is larger than its limit.</summary>
    public static HttpRequestException CreateException(string source, long maxBytes) =>
        new(
            HttpRequestError.ConfigurationLimitExceeded,
            maxBytes >= Megabyte
                ? $"{source} sent more than the limit of {maxBytes / Megabyte} MB."
                : $"{source} sent more than the limit of {maxBytes} bytes.");

    internal static bool IsExceeded(Exception? exception) =>
        exception is HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded };
}
