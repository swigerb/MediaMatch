using System.Text.Json.Nodes;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>Asks a model that runs in Ollama, normally on this computer. No key is needed.</summary>
public sealed class OllamaProvider(HttpClient httpClient) : ILlmProvider
{
    // Loading a model for the first time can take minutes on a computer without a fast graphics card.
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromMinutes(3);

    /// <inheritdoc />
    public LlmProviderType Type => LlmProviderType.Ollama;

    /// <inheritdoc />
    public async Task<string> AskAsync(
        LlmConfiguration configuration, LlmQuestion question, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(question);
        if (!LlmConfiguration.TryParseAddress(configuration.OllamaEndpoint, requireHttps: false, out var endpoint))
            throw new LlmServiceException(LlmProblem.Unreachable);

        var body = new JsonObject
        {
            ["model"] = configuration.OllamaModel.Trim(),
            ["messages"] = LlmHttp.CreateMessages(question),
            ["stream"] = false,
            ["think"] = false,
            ["format"] = JsonNode.Parse(question.AnswerSchema),
            ["options"] = new JsonObject
            {
                ["temperature"] = 0,
                ["num_predict"] = LlmHttp.MaxAnswerTokens
            }
        };
        var address = new Uri($"{endpoint.GetLeftPart(UriPartial.Path).TrimEnd('/')}/api/chat");
        var answer = await LlmHttp.PostAsync(httpClient, address, body, null, AnswerTimeout, ct)
            .ConfigureAwait(false);
        return LlmHttp.ReadText(() => answer?["message"]?["content"]);
    }
}
