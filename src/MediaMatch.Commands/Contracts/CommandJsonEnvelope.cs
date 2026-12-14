using System.Text.Json;

namespace MediaMatch.Commands;

/// <summary>Builds the stable JSON envelope emitted by command hosts.</summary>
public static class CommandJsonEnvelope
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static bool IsRequested(IEnumerable<string> arguments)
    {
        var values = arguments.ToArray();
        for (var index = 0; index < values.Length; index++)
        {
            if (values[index].Equals("--format", StringComparison.OrdinalIgnoreCase))
                return index + 1 < values.Length &&
                    values[index + 1].Equals("json", StringComparison.OrdinalIgnoreCase);

            if (values[index].Equals("--format=json", StringComparison.OrdinalIgnoreCase) ||
                values[index].Equals("--json", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static string Serialize(CommandExecutionResult result) =>
        Serialize(
            result.Command,
            result.Status,
            result.ExitCode,
            result.Items,
            result.EffectiveErrors,
            result.Message);

    public static string Serialize(
        string command,
        string status,
        int exitCode,
        object? items = null,
        IReadOnlyList<string>? errors = null,
        string? message = null) =>
        JsonSerializer.Serialize(
            new
            {
                command,
                status,
                exitCode,
                items,
                errors = errors ?? [],
                message
            },
            Options);
}
