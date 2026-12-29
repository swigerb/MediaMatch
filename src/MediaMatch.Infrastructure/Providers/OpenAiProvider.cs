using System.Net.Http.Headers;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;

namespace MediaMatch.Infrastructure.Providers;

/// <summary>Asks OpenAI through the chat completions API, with the user's own key.</summary>
public sealed class OpenAiProvider(HttpClient httpClient) : ILlmProvider
{
    private static readonly Uri Address = new("https://api.openai.com/v1/chat/completions");
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(60);

    /// <inheritdoc />
    public LlmProviderType Type => LlmProviderType.OpenAI;

    /// <inheritdoc />
    public Task<string> AskAsync(
        LlmConfiguration configuration, LlmQuestion question, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(question);
        return LlmHttp.AskChatCompletionsAsync(
            httpClient,
            Address,
            configuration.OpenAiModel.Trim(),
            question,
            headers => headers.Authorization =
                new AuthenticationHeaderValue("Bearer", configuration.OpenAiApiKey.Trim()),
            AnswerTimeout,
            ct);
    }
}
