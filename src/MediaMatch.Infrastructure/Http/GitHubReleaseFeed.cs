using System.Net.Http.Headers;
using System.Text.Json;
using MediaMatch.Core.Services;

namespace MediaMatch.Infrastructure.Http;

/// <summary>Reads the latest stable MediaMatch release from the public GitHub Releases API.</summary>
public sealed class GitHubReleaseFeed : IReleaseFeed
{
    public const string LatestReleaseUri = "https://api.github.com/repos/swigerb/MediaMatch/releases/latest";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly Uri _latestUri;
    private readonly string _userAgentProduct;

    /// <param name="httpClient">The client used for the single GET request.</param>
    /// <param name="latestUri">Overrides <see cref="LatestReleaseUri"/> (tests and mirrors).</param>
    /// <param name="userAgentProduct">The User-Agent product token, for example <c>MediaMatch-GUI</c>.</param>
    public GitHubReleaseFeed(
        HttpClient httpClient,
        Uri? latestUri = null,
        string userAgentProduct = "MediaMatch-CLI")
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(userAgentProduct);
        _httpClient = httpClient;
        _latestUri = latestUri ?? new Uri(LatestReleaseUri);
        _userAgentProduct = userAgentProduct;
    }

    public async Task<PublishedRelease?> GetLatestAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _latestUri);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue(_userAgentProduct, "1.0"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await _httpClient
            .SendAsync(request, ct)
            .ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var release = await JsonSerializer
            .DeserializeAsync<GitHubRelease>(stream, Options, ct)
            .ConfigureAwait(false);
        if (release?.TagName is not { Length: > 0 } tag || release.Draft || release.Prerelease)
            return null;
        var version = tag.StartsWith('v') || tag.StartsWith('V') ? tag[1..] : tag;
        if (!Version.TryParse(version, out var parsed) || parsed.Build < 0 || parsed.Revision >= 0)
            return null;
        return new PublishedRelease(
            version,
            tag,
            release.HtmlUrl,
            release.PublishedAt);
    }

    private sealed class GitHubRelease
    {
        [System.Text.Json.Serialization.JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("published_at")]
        public DateTimeOffset? PublishedAt { get; set; }

        public bool Draft { get; set; }

        public bool Prerelease { get; set; }
    }
}
