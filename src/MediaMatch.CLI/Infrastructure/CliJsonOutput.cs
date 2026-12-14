using MediaMatch.Commands;

namespace MediaMatch.CLI.Infrastructure;

/// <summary>Writes stable JSON envelopes to standard output.</summary>
internal static class CliJsonOutput
{
    /// <summary>Returns whether the raw command line requests JSON output.</summary>
    public static bool IsRequested(IEnumerable<string> args) =>
        CommandJsonEnvelope.IsRequested(args);

    /// <summary>Writes a JSON command result.</summary>
    public static void Write(
        string command,
        string status,
        int exitCode,
        object? items = null,
        IReadOnlyList<string>? errors = null,
        string? message = null)
    {
        Console.Out.WriteLine(
            CommandJsonEnvelope.Serialize(
                command,
                status,
                exitCode,
                items,
                errors,
                message));
    }

    /// <summary>Writes a JSON command-line/configuration error.</summary>
    public static void WriteError(string command, string message)
        => Write(
            command,
            "error",
            CliExitCodes.UsageOrConfiguration,
            errors: [message]);
}
