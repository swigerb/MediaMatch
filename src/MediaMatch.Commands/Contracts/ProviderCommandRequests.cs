using MediaMatch.Core.Configuration;

namespace MediaMatch.Commands;

public sealed record ProvidersListRequest(CommandOutputOptions Output)
    : CommandRequest("providers list", Output);

public sealed record ProvidersTestRequest(
    string ProviderId,
    CommandOutputOptions Output)
    : CommandRequest("providers test", Output);
