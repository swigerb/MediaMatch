namespace MediaMatch.Core.Configuration;

/// <summary>Stores application credentials separately from readable settings.</summary>
public interface ISecureCredentialStore
{
    Task<IReadOnlyDictionary<string, string>> LoadAsync(
        CancellationToken ct = default);

    Task SaveAsync(
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken ct = default);
}

/// <summary>Reports recovery performed after an unreadable credential store.</summary>
public interface ICredentialRecoveryState
{
    string? CredentialRecoveryArchivePath { get; }

    void ClearCredentialRecovery();
}

/// <summary>Stable keys used by the shared credential store.</summary>
public static class SecureCredentialKeys
{
    public const string TmdbApiKey = "providers.tmdb.api_key";
    public const string OmdbApiKey = "providers.omdb.api_key";
    public const string TvdbApiKey = "providers.tvdb.api_key";
    public const string TvdbPin = "providers.tvdb.pin";
    public const string OpenSubtitlesApiKey = "providers.opensubtitles.api_key";
    public const string AcoustIdApiKey = "providers.acoustid.api_key";
    public const string AcoustIdUserKey = "providers.acoustid.user_key";
    public const string PlexToken = "integrations.plex.token";
    public const string JellyfinApiKey = "integrations.jellyfin.api_key";
    public const string OpenAiApiKey = "llm.openai.api_key";
    public const string AzureOpenAiApiKey = "llm.azure_openai.api_key";
}

/// <summary>Signals that protected credentials could not be read or written safely.</summary>
public sealed class CredentialStorageException : Exception
{
    public CredentialStorageException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
