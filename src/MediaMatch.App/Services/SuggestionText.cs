using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;

namespace MediaMatch.App.Services;

/// <summary>Describes AI service problems in the app's language, with what to do about them.</summary>
internal static class SuggestionText
{
    /// <summary>Returns a complete sentence for <paramref name="failure"/>.</summary>
    public static string Describe(LlmServiceException failure, LlmDestination service, LlmConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(configuration);
        var isOllama = configuration.Provider == LlmProviderType.Ollama;
        return failure.Problem switch
        {
            LlmProblem.Unreachable when isOllama => UiText.Format("SuggestOllamaUnreachable", service.Host),
            LlmProblem.Unreachable => UiText.Format("SuggestUnreachable", service.ServiceName, service.Host),
            LlmProblem.TimedOut => UiText.Format("SuggestTimedOut", service.ServiceName),
            LlmProblem.KeyRefused => UiText.Format("SuggestKeyRefused", service.ServiceName),
            LlmProblem.ModelNotFound when isOllama =>
                UiText.Format("SuggestOllamaModelMissing", configuration.OllamaModel),
            LlmProblem.ModelNotFound => UiText.Format("SuggestModelNotFound", service.ServiceName),
            LlmProblem.LimitReached => UiText.Format("SuggestLimitReached", service.ServiceName),
            LlmProblem.RequestRefused =>
                UiText.Format("SuggestRequestRefused", service.ServiceName, failure.StatusCode ?? 0),
            LlmProblem.ServerError =>
                UiText.Format("SuggestServerError", service.ServiceName, failure.StatusCode ?? 0),
            _ => UiText.Format("SuggestUnusableAnswer", service.ServiceName)
        };
    }
}
