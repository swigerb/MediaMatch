using MediaMatch.Core.Configuration;
using MediaMatch.Core.Models;

namespace MediaMatch.Core.Services;

/// <summary>Suggests matches for an unmatched file with the AI service chosen in the settings.</summary>
public interface IMatchSuggestionService
{
    /// <summary>
    /// Sends the file name, without its folder, to the AI service and looks every answer up in the
    /// metadata providers. Only titles that a provider confirms are returned as matches.
    /// </summary>
    /// <param name="filePath">The unmatched file.</param>
    /// <param name="approved">
    /// The destination the user just agreed to. A destination on another computer that is neither
    /// approved here nor allowed in the settings receives nothing.
    /// </param>
    /// <param name="ct">A cancellation token.</param>
    /// <exception cref="LlmServiceException">The AI service refused, failed or didn't answer.</exception>
    /// <exception cref="InvalidOperationException">No service is set up, or consent is missing.</exception>
    Task<MatchSuggestionResult> SuggestAsync(
        string filePath,
        LlmDestination? approved = null,
        CancellationToken ct = default);
}

/// <summary>The outcome of one question to an AI service.</summary>
/// <param name="ServiceName">The AI service that answered.</param>
/// <param name="SuggestedTitles">Every title it named, for messages only.</param>
/// <param name="Matches">The matches that a metadata provider confirmed, best first.</param>
/// <param name="CouldNotCheck">Whether the providers failed, so that a title stayed unchecked.</param>
public sealed record MatchSuggestionResult(
    string ServiceName,
    IReadOnlyList<string> SuggestedTitles,
    IReadOnlyList<MatchIdentity> Matches,
    bool CouldNotCheck);
