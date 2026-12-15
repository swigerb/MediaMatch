using System.CommandLine;
using System.CommandLine.Parsing;

namespace MediaMatch.Commands;

public sealed partial class MediaMatchCommandLine
{
    internal Command CreateProvidersCommand(
        CommonOptions common,
        Guid operationId,
        string workingDirectory,
        IConsoleOutput output,
        ICommandInteraction interaction)
    {
        var providers = new Command(
            "providers",
            "List registered metadata providers and test their readiness.");
        var list = new Command(
            "list",
            "List registered metadata providers and cache statistics.");
        list.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new ProvidersListRequest(
                        CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));

        var id = new Argument<string>("id")
        {
            Description = "Stable provider ID to test."
        };
        var test = new Command(
            "test",
            "Test a provider without displaying credential material.");
        test.Add(id);
        test.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new ProvidersTestRequest(
                        parseResult.GetValue(id) ?? string.Empty,
                        CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));

        providers.Add(list);
        providers.Add(test);
        return providers;
    }
}
