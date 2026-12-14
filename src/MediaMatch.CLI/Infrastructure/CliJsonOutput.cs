using System.Text.Json;

namespace MediaMatch.CLI.Infrastructure;

/// <summary>Writes stable JSON envelopes to standard output.</summary>
internal static class CliJsonOutput
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    /// <summary>Returns whether the raw command line requests JSON output.</summary>
    public static bool IsRequested(IEnumerable<string> args)
    {
        var values = args.ToArray();
        for (var index = 0; index < values.Length; index++)
        {
            if (values[index].Equals("--format", StringComparison.OrdinalIgnoreCase))
                return index + 1 < values.Length &&
                    values[index + 1].Equals("json", StringComparison.OrdinalIgnoreCase);

            if (values[index].Equals("--format=json", StringComparison.OrdinalIgnoreCase))
                return true;

            if (values[index].Equals("--json", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>Writes a JSON command result.</summary>
    public static void Write(
        string command,
        string status,
        int exitCode,
        object? items = null,
        IReadOnlyList<string>? errors = null,
        string? message = null)
    {
        Console.Out.WriteLine(JsonSerializer.Serialize(new
        {
            command,
            status,
            exitCode,
            items,
            errors = errors ?? [],
            message
        }, Options));
    }

    /// <summary>Writes a JSON command-line/configuration error.</summary>
    public static void WriteError(string command, string message)
        => Write(
            command,
            "error",
            CliExitCodes.UsageOrConfiguration,
            errors: [message]);
}
