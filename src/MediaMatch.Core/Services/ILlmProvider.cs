using MediaMatch.Core.Configuration;

namespace MediaMatch.Core.Services;

/// <summary>Sends one question to an AI service and returns its JSON answer.</summary>
public interface ILlmProvider
{
    /// <summary>Gets the service this provider talks to.</summary>
    LlmProviderType Type { get; }

    /// <summary>Asks the configured model. The caller checks consent first.</summary>
    /// <param name="configuration">The current service settings.</param>
    /// <param name="question">The question and the shape of the answer.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>The model's answer, which should be JSON but isn't guaranteed to be.</returns>
    /// <exception cref="LlmServiceException">The service refused, failed or didn't answer.</exception>
    Task<string> AskAsync(LlmConfiguration configuration, LlmQuestion question, CancellationToken ct = default);
}

/// <summary>A question with a JSON answer.</summary>
/// <param name="Instructions">What the model should do.</param>
/// <param name="Text">The text to work on. This is the only user data that is sent.</param>
/// <param name="AnswerSchema">The JSON schema of the answer.</param>
public sealed record LlmQuestion(string Instructions, string Text, string AnswerSchema);

/// <summary>What went wrong while asking an AI service.</summary>
public enum LlmProblem
{
    /// <summary>The service couldn't be reached.</summary>
    Unreachable,

    /// <summary>The service didn't answer in time.</summary>
    TimedOut,

    /// <summary>The service refused the key.</summary>
    KeyRefused,

    /// <summary>The model or deployment doesn't exist there.</summary>
    ModelNotFound,

    /// <summary>A rate limit or the account's credit is used up.</summary>
    LimitReached,

    /// <summary>The service refused the request, for example because the model can't return JSON.</summary>
    RequestRefused,

    /// <summary>The service failed.</summary>
    ServerError,

    /// <summary>The answer couldn't be used.</summary>
    UnusableAnswer
}

/// <summary>Reports a failed question without quoting the file name or the service's answer.</summary>
public sealed class LlmServiceException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="LlmServiceException"/> class.</summary>
    public LlmServiceException(LlmProblem problem, int? statusCode = null, Exception? innerException = null)
        : base(statusCode is null
            ? $"The AI service failed: {problem}."
            : $"The AI service failed: {problem} (HTTP {statusCode}).", innerException)
    {
        Problem = problem;
        StatusCode = statusCode;
    }

    /// <summary>Gets what went wrong.</summary>
    public LlmProblem Problem { get; }

    /// <summary>Gets the HTTP status, when the service answered.</summary>
    public int? StatusCode { get; }
}
