using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using MediaMatch.Core.Services;

namespace MediaMatch.Infrastructure.Actions;

/// <summary>
/// Sends one request to a media server and turns every outcome except success into a
/// <see cref="PostProcessActionException"/> that says what went wrong.
/// </summary>
internal static class MediaServerRequest
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>Creates a Plex request that carries the token.</summary>
    public static HttpRequestMessage CreatePlex(HttpMethod method, string baseUrl, string path, string token)
    {
        var request = new HttpRequestMessage(method, BuildUri("Plex", baseUrl, path));
        try
        {
            request.Headers.Add("X-Plex-Token", token.Trim());
            return request;
        }
        catch (FormatException)
        {
            request.Dispose();
            throw Failure("The Plex token is not valid.", new(MediaServerProblem.InvalidCredential));
        }
    }

    /// <summary>Creates a Jellyfin request that carries the API key.</summary>
    public static HttpRequestMessage CreateJellyfin(HttpMethod method, string baseUrl, string path, string apiKey)
    {
        var request = new HttpRequestMessage(method, BuildUri("Jellyfin", baseUrl, path));

        // Jellyfin 12 turns off X-Emby-Authorization and the other older sign-in headers by default.
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "MediaBrowser",
            $"Token=\"{Uri.EscapeDataString(apiKey.Trim())}\"");
        return request;
    }

    /// <summary>Combines a configured server address with an API path.</summary>
    private static Uri BuildUri(string serverName, string baseUrl, string path)
    {
        if (!Uri.TryCreate(baseUrl.Trim().TrimEnd('/') + path, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw Failure(
                $"The {serverName} address is not valid. It must start with http:// or https://.",
                new(MediaServerProblem.InvalidAddress));
        }

        return uri;
    }

    /// <summary>Sends the request and returns the status of an accepted request.</summary>
    /// <param name="isExpectedAnswer">Checks the JSON answer; omit it when the answer has no content.</param>
    /// <param name="timeLimit">How long the server may take, 30 seconds by default.</param>
    public static async Task<HttpStatusCode> SendAsync(
        HttpClient http,
        HttpRequestMessage request,
        string serverName,
        CancellationToken ct,
        Func<JsonElement, bool>? isExpectedAnswer = null,
        TimeSpan? timeLimit = null)
    {
        var requested = request.RequestUri!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeLimit ?? Timeout);

        try
        {
            using var response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw DescribeStatus(response, requested, serverName);
            if (isExpectedAnswer is not null)
            {
                var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var answer = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token)
                    .ConfigureAwait(false);
                if (!isExpectedAnswer(answer.RootElement))
                    throw new JsonException();
            }

            return response.StatusCode;
        }
        catch (JsonException ex)
        {
            throw Failure(
                $"The server at this address does not answer as {serverName}.",
                new(MediaServerProblem.UnexpectedAnswer),
                ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw Failure($"{serverName} did not answer in time.", new(MediaServerProblem.TimedOut), ex);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            throw Failure(
                $"{serverName} could not be reached securely. Check that its certificate is trusted.",
                new(MediaServerProblem.InsecureConnection),
                ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw Failure($"{serverName} could not be reached.", new(MediaServerProblem.Unreachable), ex);
        }
    }

    private static PostProcessActionException DescribeStatus(
        HttpResponseMessage response,
        Uri requested,
        string serverName)
    {
        // The HTTP client follows a redirect without the sign-in header and turns POST into GET,
        // so the final status alone would blame the token.
        if (response.RequestMessage?.RequestUri is { } final &&
            Uri.Compare(final, requested, UriComponents.SchemeAndServer, UriFormat.Unescaped,
                StringComparison.OrdinalIgnoreCase) != 0)
        {
            var address = final.GetLeftPart(UriPartial.Authority);
            return Failure(
                $"{serverName} redirects to {address}. Use that address instead.",
                new(MediaServerProblem.Redirected, Address: address));
        }

        var status = (int)response.StatusCode;
        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => Failure(
                $"{serverName} refused the sign-in (HTTP {status}). Check its token or API key.",
                new(MediaServerProblem.SignInRefused, status)),
            HttpStatusCode.NotFound => Failure(
                $"{serverName} did not find the library or address (HTTP {status}).",
                new(MediaServerProblem.NotFound, status)),
            _ => Failure(
                $"{serverName} answered with an error (HTTP {status}).",
                new(MediaServerProblem.ServerError, status))
        };
    }

    private static PostProcessActionException Failure(
        string message,
        MediaServerFailure failure,
        Exception? innerException = null) =>
        new(message, innerException, failure);
}
