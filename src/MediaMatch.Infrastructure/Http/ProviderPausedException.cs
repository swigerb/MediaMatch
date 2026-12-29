namespace MediaMatch.Infrastructure.Http;

/// <summary>Reports that a request was not sent because its provider recently stopped answering.</summary>
public sealed class ProviderPausedException(string providerId)
    : HttpRequestException($"{providerId} is not responding and is skipped for now.");
