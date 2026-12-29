using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaMatch.Core.Services;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>Sends requests to AI services and turns failures into <see cref="LlmServiceException"/>.</summary>
internal static class LlmHttp
{
    /// <summary>The most an AI service may answer. A suggestion needs a few hundred bytes.</summary>
    internal const int MaxResponseBytes = 1024 * 1024;

    /// <summary>
    /// The upper limit for one answer. Reasoning models count their thinking too, so a lower limit
    /// could leave no room for the answer itself.
    /// </summary>
    internal const int MaxAnswerTokens = 4000;

    /// <summary>
    /// Creates the handler for AI services. A redirect isn't followed, because it could take the file
    /// name and the key to a host the user didn't agree to.
    /// </summary>
    internal static HttpMessageHandler CreateHandler(bool useProxy) =>
        new HttpClientHandler { AllowAutoRedirect = false, UseProxy = useProxy };

    /// <summary>Asks an OpenAI-compatible chat completions endpoint.</summary>
    internal static async Task<string> AskChatCompletionsAsync(
        HttpClient client,
        Uri address,
        string model,
        LlmQuestion question,
        Action<HttpRequestHeaders> authorize,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = CreateMessages(question),
            ["max_completion_tokens"] = MaxAnswerTokens,
            ["store"] = false,
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject
                {
                    ["name"] = "answer",
                    ["strict"] = true,
                    ["schema"] = JsonNode.Parse(question.AnswerSchema)
                }
            }
        };
        var answer = await PostAsync(client, address, body, authorize, timeout, ct).ConfigureAwait(false);
        return ReadText(() => answer?["choices"]?[0]?["message"]?["content"]);
    }

    internal static JsonArray CreateMessages(LlmQuestion question) =>
    [
        new JsonObject { ["role"] = "system", ["content"] = question.Instructions },
        new JsonObject { ["role"] = "user", ["content"] = question.Text }
    ];

    /// <summary>Reads the answer text, which a refusal or an unexpected reply leaves out.</summary>
    internal static string ReadText(Func<JsonNode?> read)
    {
        try
        {
            if (read()?.GetValue<string>() is { } text && !string.IsNullOrWhiteSpace(text))
                return text;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentOutOfRangeException)
        {
            throw new LlmServiceException(LlmProblem.UnusableAnswer, innerException: ex);
        }

        throw new LlmServiceException(LlmProblem.UnusableAnswer);
    }

    internal static async Task<JsonNode?> PostAsync(
        HttpClient client,
        Uri address,
        JsonObject body,
        Action<HttpRequestHeaders>? authorize,
        TimeSpan timeout,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, address)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        try
        {
            authorize?.Invoke(request.Headers);
            using var response = await client.SendAsync(request, deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new LlmServiceException(Classify(response.StatusCode), (int)response.StatusCode);

            var json = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
            return JsonNode.Parse(json);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new LlmServiceException(LlmProblem.TimedOut, innerException: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new LlmServiceException(
                ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded
                    ? LlmProblem.UnusableAnswer
                    : LlmProblem.Unreachable,
                innerException: ex);
        }
        catch (JsonException ex)
        {
            throw new LlmServiceException(LlmProblem.UnusableAnswer, innerException: ex);
        }
        catch (FormatException ex)
        {
            // A key with a line break or another character that a header can't hold.
            throw new LlmServiceException(LlmProblem.KeyRefused, innerException: ex);
        }
    }

    private static LlmProblem Classify(HttpStatusCode status) => (int)status switch
    {
        401 or 403 => LlmProblem.KeyRefused,
        402 or 429 => LlmProblem.LimitReached,
        404 => LlmProblem.ModelNotFound,
        408 or 504 => LlmProblem.TimedOut,
        >= 500 => LlmProblem.ServerError,
        _ => LlmProblem.RequestRefused
    };
}
