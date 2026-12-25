using System.Net;
using System.Text;
using System.Text.Json;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Providers;
using MediaMatch.Infrastructure.Http;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>Validates typed, unsaved provider credentials with lightweight requests.</summary>
public sealed class ProviderKeyValidator : IProviderKeyValidator
{
    private static readonly TimeSpan DefaultValidationTimeout = TimeSpan.FromSeconds(10);
    private const string OpenSubtitlesBaseUrl =
        "https://api.opensubtitles.com/api/v1";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ApiConfiguration _configuration;
    private readonly TimeSpan _validationTimeout;

    public ProviderKeyValidator(
        IHttpClientFactory httpClientFactory,
        ApiConfiguration configuration,
        TimeSpan? validationTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(configuration);
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _validationTimeout = validationTimeout ?? DefaultValidationTimeout;
    }

    public async Task<ProviderKeyValidationResult> ValidateAsync(
        string providerId,
        string credential,
        string? secondaryCredential = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(credential))
            return new(ProviderKeyValidationStatus.InvalidKey, "Enter a key to test.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_validationTimeout);

        try
        {
            return providerId.Trim().ToLowerInvariant() switch
            {
                "tmdb" => await ValidateTmdbAsync(credential.Trim(), timeout.Token)
                    .ConfigureAwait(false),
                "omdb" => await ValidateOmdbAsync(credential.Trim(), timeout.Token)
                    .ConfigureAwait(false),
                "tvdb" => await ValidateTvdbAsync(
                        credential.Trim(),
                        secondaryCredential?.Trim(),
                        timeout.Token)
                    .ConfigureAwait(false),
                "opensubtitles" => await ValidateOpenSubtitlesAsync(
                        credential.Trim(),
                        timeout.Token)
                    .ConfigureAwait(false),
                _ => new(ProviderKeyValidationStatus.Unavailable, "Provider is not supported.")
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(
                ProviderKeyValidationStatus.Unavailable,
                "Couldn't reach provider");
        }
        catch (HttpRequestException)
        {
            return new(
                ProviderKeyValidationStatus.Unavailable,
                "Couldn't reach provider");
        }
        catch (Exception ex) when (ex is
            TimeoutException or
            Polly.Timeout.TimeoutRejectedException)
        {
            return new(
                ProviderKeyValidationStatus.Unavailable,
                "Couldn't reach provider");
        }
        catch (JsonException)
        {
            return new(
                ProviderKeyValidationStatus.Unavailable,
                "Couldn't reach provider");
        }
    }

    private async Task<ProviderKeyValidationResult> ValidateTmdbAsync(
        string key,
        CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient(ProviderHttpClientNames.Tmdb);
        var url =
            $"{_configuration.TmdbBaseUrl.TrimEnd('/')}/configuration" +
            $"?api_key={Uri.EscapeDataString(key)}";
        using var response = await client.GetAsync(url, ct).ConfigureAwait(false);
        return BasicResult(response.StatusCode);
    }

    private async Task<ProviderKeyValidationResult> ValidateOmdbAsync(
        string key,
        CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient(ProviderHttpClientNames.Omdb);
        var url =
            $"{_configuration.OmdbBaseUrl.TrimEnd('/')}/?apikey={Uri.EscapeDataString(key)}" +
            "&i=tt0133093";
        using var response = await client.GetAsync(url, ct).ConfigureAwait(false);
        if (IsInvalidStatus(response.StatusCode))
            return Invalid();

        if (!response.IsSuccessStatusCode)
            return Unavailable();

        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.TryGetProperty("Response", out var successful) &&
            successful.GetString()?.Equals("False", StringComparison.OrdinalIgnoreCase) == true)
        {
            var error = document.RootElement.TryGetProperty("Error", out var errorValue)
                ? errorValue.GetString()
                : null;
            return error?.Contains("Invalid API key", StringComparison.OrdinalIgnoreCase) == true
                ? Invalid()
                : Unavailable();
        }

        return Valid();
    }

    private async Task<ProviderKeyValidationResult> ValidateTvdbAsync(
        string key,
        string? pin,
        CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient(ProviderHttpClientNames.Tvdb);
        var requestBody = JsonSerializer.Serialize(new
        {
            apikey = key,
            pin = string.IsNullOrWhiteSpace(pin) ? null : pin
        });
        using var content = new StringContent(
            requestBody,
            Encoding.UTF8,
            "application/json");
        using var response = await client
            .PostAsync(
                $"{_configuration.TvdbBaseUrl.TrimEnd('/')}/login",
                content,
                ct)
            .ConfigureAwait(false);
        return BasicResult(response.StatusCode);
    }

    private async Task<ProviderKeyValidationResult> ValidateOpenSubtitlesAsync(
        string key,
        CancellationToken ct)
    {
        // Search and format endpoints answer any Api-Key. The download endpoint checks the key
        // first and then rejects the impossible file_id with 406, so no download quota is used.
        var client = _httpClientFactory.CreateClient(ProviderHttpClientNames.OpenSubtitles);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"{OpenSubtitlesBaseUrl}/download")
        {
            Content = new StringContent(
                """{"file_id":0}""",
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.TryAddWithoutValidation("Api-Key", key);
        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        return response.StatusCode == HttpStatusCode.NotAcceptable
            ? Valid()
            : BasicResult(response.StatusCode);
    }

    private static ProviderKeyValidationResult BasicResult(HttpStatusCode statusCode) =>
        statusCode is >= HttpStatusCode.OK and < HttpStatusCode.MultipleChoices
            ? Valid()
            : IsInvalidStatus(statusCode)
                ? Invalid()
                : Unavailable();

    private static bool IsInvalidStatus(HttpStatusCode statusCode) =>
        statusCode is
            HttpStatusCode.BadRequest or
            HttpStatusCode.Unauthorized or
            HttpStatusCode.Forbidden;

    private static ProviderKeyValidationResult Valid() =>
        new(ProviderKeyValidationStatus.Valid, "Valid");

    private static ProviderKeyValidationResult Invalid() =>
        new(ProviderKeyValidationStatus.InvalidKey, "Invalid key");

    private static ProviderKeyValidationResult Unavailable() =>
        new(ProviderKeyValidationStatus.Unavailable, "Couldn't reach provider");
}
