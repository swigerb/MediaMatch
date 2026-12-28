using System.Net;
using MediaMatch.Core.Services;

namespace MediaMatch.Infrastructure.Actions;

/// <summary>
/// Sends one request to a media server and turns every outcome except success into a
/// <see cref="PostProcessActionException"/> that says what went wrong.
/// </summary>
internal static class MediaServerRequest
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>Combines a configured server address with an API path.</summary>
    public static Uri BuildUri(string serverName, string baseUrl, string path)
    {
        if (!Uri.TryCreate(baseUrl.Trim().TrimEnd('/') + path, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new PostProcessActionException(
                $"The {serverName} address is not valid. It must start with http:// or https://.");
        }

        return uri;
    }

    /// <summary>Sends the request and returns the status of an accepted request.</summary>
    public static async Task<HttpStatusCode> SendAsync(
        HttpClient http,
        HttpRequestMessage request,
        string serverName,
        CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);

        HttpResponseMessage response;
        try
        {
            response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new PostProcessActionException($"{serverName} did not answer in time.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new PostProcessActionException($"{serverName} could not be reached.", ex);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
                return response.StatusCode;

            var status = (int)response.StatusCode;
            throw new PostProcessActionException(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    $"{serverName} refused the sign-in (HTTP {status}). Check its token or API key.",
                HttpStatusCode.NotFound =>
                    $"{serverName} did not find the library or address (HTTP {status}).",
                _ => $"{serverName} answered with an error (HTTP {status})."
            });
        }
    }
}
