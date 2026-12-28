using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>Asks a deployment in the user's own Azure OpenAI resource through its v1 API.</summary>
public sealed class AzureOpenAiProvider(HttpClient httpClient) : ILlmProvider
{
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(60);

    /// <inheritdoc />
    public LlmProviderType Type => LlmProviderType.AzureOpenAI;

    /// <inheritdoc />
    public Task<string> AskAsync(
        LlmConfiguration configuration, LlmQuestion question, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(question);
        if (!LlmConfiguration.TryParseAddress(configuration.AzureOpenAiEndpoint, requireHttps: true, out var endpoint))
            throw new LlmServiceException(LlmProblem.Unreachable);

        // The portal shows addresses with different paths; the v1 API is always at the root.
        return LlmHttp.AskChatCompletionsAsync(
            httpClient,
            new Uri(endpoint, "/openai/v1/chat/completions"),
            configuration.AzureOpenAiDeployment.Trim(),
            question,
            headers => headers.Add("api-key", configuration.AzureOpenAiApiKey.Trim()),
            AnswerTimeout,
            ct);
    }
}
