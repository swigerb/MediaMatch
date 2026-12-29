using MediaMatch.Commands;

namespace MediaMatch.CLI.Infrastructure;

/// <summary>Per-invocation JSON settings shared by every CLI output path.</summary>
internal sealed class CliJsonInvocation
{
    /// <summary>Gets or sets whether JSON is written on one line (<c>-o json-compact</c>).</summary>
    public bool Compact { get; set; }

    /// <summary>Gets or sets the context default that supplied the command path, if any.</summary>
    public string? MediaDirectory { get; set; }
}

/// <summary>Writes stable JSON envelopes to standard output.</summary>
internal static class CliJsonOutput
{
    private static readonly AsyncLocal<CliJsonInvocation?> CurrentInvocation = new();

    /// <summary>Gets or sets the ambient invocation settings for this execution flow.</summary>
    public static CliJsonInvocation? Invocation
    {
        get => CurrentInvocation.Value;
        set => CurrentInvocation.Value = value;
    }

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
        string? message = null,
        IReadOnlyList<string>? warnings = null)
    {
        var invocation = Invocation;
        Console.Out.WriteLine(
            CommandJsonEnvelope.Serialize(
                command,
                status,
                exitCode,
                items,
                errors,
                message,
                invocation?.Compact == true,
                invocation?.MediaDirectory is { } mediaDirectory
                    ? new { mediaDir = mediaDirectory, source = "context" }
                    : null,
                warnings));
    }

    /// <summary>Writes a JSON command-line/configuration error.</summary>
    public static void WriteError(string command, string message)
        => Write(
            command,
            "error",
            CliExitCodes.UsageOrConfiguration,
            errors: [message]);
}
