namespace MediaMatch.Commands;

public sealed record HistoryListRequest(
    int? Limit,
    CommandOutputOptions Output)
    : CommandRequest("history list", Output);

public sealed record HistoryShowRequest(
    Guid SessionId,
    CommandOutputOptions Output)
    : CommandRequest("history show", Output);

public sealed record HistoryExportRequest(
    string? Destination,
    string ExportFormat,
    CommandOutputOptions Output)
    : CommandRequest("history export", Output);

public sealed record HistoryClearRequest(
    bool Confirmed,
    CommandOutputOptions Output)
    : CommandRequest("history clear", Output);

public sealed record ContextGetRequest(
    string? Key,
    CommandOutputOptions Output)
    : CommandRequest("context get", Output);

public sealed record ContextSetRequest(
    string Key,
    string Value,
    CommandOutputOptions Output)
    : CommandRequest("context set", Output);

public sealed record ContextUnsetRequest(
    IReadOnlyList<string> Keys,
    bool All,
    CommandOutputOptions Output)
    : CommandRequest("context unset", Output);

public sealed record ContextKeyListRequest(
    CommandOutputOptions Output)
    : CommandRequest("context key list", Output);

public sealed record TemplateTestRequest(
    string Expression,
    string Sample,
    CommandOutputOptions Output)
    : CommandRequest("template test", Output);

public sealed record PresetListRequest(
    CommandOutputOptions Output)
    : CommandRequest("preset list", Output);

public sealed record PresetShowRequest(
    string Name,
    CommandOutputOptions Output)
    : CommandRequest("preset show", Output);

public enum LookupKind
{
    Movie,
    Series,
    Episodes
}

public sealed record LookupRequest(
    LookupKind Kind,
    string Query,
    string? Provider,
    int? Year,
    int? Season,
    int Hits,
    CommandOutputOptions Output)
    : CommandRequest(
        Kind switch
        {
            LookupKind.Movie => "lookup movie",
            LookupKind.Series => "lookup series",
            _ => "lookup episodes"
        },
        Output);

/// <summary>Lists the episodes that a library lacks. Read-only.</summary>
public sealed record MissingEpisodesCommandRequest(
    IReadOnlyList<string> Paths,
    string? Provider,
    string? SeriesId,
    string Order,
    bool IncludeSpecials,
    string? Destination,
    string ExportFormat,
    CommandOutputOptions Output)
    : CommandRequest("missing", Output);

public sealed record InfoRequest(
    CommandOutputOptions Output)
    : CommandRequest("info", Output);

public sealed record UpgradeRequest(
    bool CheckOnly,
    CommandOutputOptions Output)
    : CommandRequest("upgrade", Output);
