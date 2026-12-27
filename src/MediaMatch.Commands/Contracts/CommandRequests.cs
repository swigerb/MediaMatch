using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;

namespace MediaMatch.Commands;

public abstract record CommandRequest(
    string Command,
    CommandOutputOptions Output)
{
    public CommandOptionPresence ExplicitOptions { get; init; } =
        CommandOptionPresence.AllOptions;
}

public sealed record ScanRequest(
    IReadOnlyList<string> Paths,
    bool Recursive,
    bool NoCache,
    string? Preset,
    string? Mask,
    IReadOnlyList<string> IgnorePatterns,
    string? MediaType,
    ProviderSelectionOptions? ProviderSelection,
    CommandOutputOptions Output)
    : CommandRequest("scan", Output);

public sealed record MatchRequest(
    IReadOnlyList<string> Paths,
    bool Recursive,
    bool NoCache,
    string? Preset,
    string? Mask,
    IReadOnlyList<string> IgnorePatterns,
    string? MediaType,
    ProviderSelectionOptions? ProviderSelection,
    int Hits,
    bool DetectOnly,
    string? Language,
    CommandOutputOptions Output)
    : CommandRequest("match", Output);

public sealed record RenameRequest(
    IReadOnlyList<string> Paths,
    string? Pattern,
    string? MovieFormat,
    string? EpisodeFormat,
    string? OutputRoot,
    string? MovieOutputRoot,
    string? EpisodeOutputRoot,
    bool DryRun,
    bool Recursive,
    bool NoCache,
    string? Preset,
    string? Mask,
    IReadOnlyList<string> IgnorePatterns,
    string? MediaType,
    RenameAction Action,
    string? PostActions,
    string? SavePlanPath,
    string? PlanPath,
    bool Confirmed,
    bool NoGuess,
    bool NoOverwrite,
    bool Lowercase,
    bool Scene,
    string? Language,
    IReadOnlyList<ReplacementRule> ReplacementsBefore,
    IReadOnlyList<ReplacementRule> ReplacementsAfter,
    ProviderSelectionOptions? ProviderSelection,
    int Hits,
    bool HitsSpecified,
    CommandOutputOptions Output)
    : CommandRequest("rename", Output)
{
    /// <summary>Whether adjacent companion files are added, or <c>null</c> to use the shared setting.</summary>
    public bool? IncludeCompanions { get; init; }

    /// <summary>Whether a Move removes folders it empties, or <c>null</c> to use the shared setting.</summary>
    public bool? RemoveEmptyFolders { get; init; }
}

public sealed record SubtitleRequest(
    string Path,
    string Language,
    CommandOutputOptions Output)
    : CommandRequest("subtitle", Output);

public sealed record SubtitleDownloadCommandRequest(
    string Path,
    string Language,
    int FileId,
    string Destination,
    bool DryRun,
    bool Confirmed,
    CommandOutputOptions Output)
    : CommandRequest("subtitle download", Output);

public sealed record UndoRequest(
    Guid? SessionId,
    bool Last,
    bool List,
    bool Confirmed,
    CommandOutputOptions Output)
    : CommandRequest("undo", Output);

public sealed record CacheClearRequest(
    CommandOutputOptions Output)
    : CommandRequest("cache clear", Output);

public sealed record CacheStatusRequest(
    CommandOutputOptions Output)
    : CommandRequest("cache status", Output);

public sealed record IndexStatusRequest(
    CommandOutputOptions Output)
    : CommandRequest("index status", Output);

public sealed record IndexUpdateRequest(
    bool IncludeTv,
    bool AcceptTerms,
    CommandOutputOptions Output)
    : CommandRequest("index update", Output);

public sealed record IndexRemoveRequest(
    bool Confirmed,
    CommandOutputOptions Output)
    : CommandRequest("index remove", Output);

public sealed record ConfigSetRequest(
    string Key,
    string Value,
    CommandOutputOptions Output)
    : CommandRequest("config set", Output);

public sealed record ConfigGetRequest(
    string Key,
    bool Reveal,
    CommandOutputOptions Output)
    : CommandRequest("config get", Output);

public sealed record ConfigListRequest(
    bool Reveal,
    CommandOutputOptions Output)
    : CommandRequest("config list", Output);

public sealed record ConfigCheckRequest(
    CommandOutputOptions Output)
    : CommandRequest("config check", Output);

public sealed record ConfigDumpRequest(
    bool Reveal,
    CommandOutputOptions Output)
    : CommandRequest("config dump", Output);

public sealed record ConfigRecoveryShowRequest(
    bool Reveal,
    CommandOutputOptions Output)
    : CommandRequest("config recovery show", Output);

public sealed record ProviderSelectionOptions(
    string? Provider,
    string? MovieProvider,
    string? EpisodeProvider,
    string? ProviderId,
    string? ImdbId,
    int? TmdbId,
    int? TvdbId,
    int? TvmazeId,
    int? CandidateIndex,
    string? AnimeProvider = null);
