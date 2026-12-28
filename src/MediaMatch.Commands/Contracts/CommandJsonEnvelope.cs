using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediaMatch.Commands;

/// <summary>Builds the stable JSON envelope emitted by command hosts.</summary>
public static class CommandJsonEnvelope
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    /// <summary>Returns whether raw arguments explicitly request any JSON output format.</summary>
    public static bool IsRequested(IEnumerable<string> arguments) => IsRequested(arguments, out _);

    public static bool IsRequested(IEnumerable<string> arguments, out bool compact)
    {
        compact = false;
        var values = arguments.ToArray();
        for (var index = 0; index < values.Length; index++)
        {
            var value = values[index];
            if (value == "--")
                break;
            if (value.Equals("--json", StringComparison.OrdinalIgnoreCase))
                return true;
            if (IsFormatOption(value))
                return index + 1 < values.Length && IsJsonFormat(values[index + 1], out compact);

            var separator = value.IndexOfAny(['=', ':']);
            if (separator > 0 && IsFormatOption(value[..separator]))
                return IsJsonFormat(value[(separator + 1)..], out compact);
        }

        return false;
    }

    private static bool IsFormatOption(string value) =>
        value.Equals("--format", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("--output-format", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("-o", StringComparison.Ordinal);

    private static bool IsJsonFormat(string value, out bool compact) =>
        CommandOutputOptions.TryParseFormat(value, out var format, out compact) &&
        format == CommandOutputFormat.Json;

    public static string Serialize(CommandExecutionResult result) =>
        Serialize(result, compact: false);

    public static string Serialize(CommandExecutionResult result, bool compact) =>
        Serialize(
            result.Command,
            result.Status,
            result.ExitCode,
            result.Items,
            result.EffectiveErrors,
            result.Message,
            compact,
            warnings: result.Warnings);

    public static string Serialize(
        string command,
        string status,
        int exitCode,
        object? items = null,
        IReadOnlyList<string>? errors = null,
        string? message = null,
        bool compact = false,
        object? context = null,
        IReadOnlyList<string>? warnings = null) =>
        JsonSerializer.Serialize(
            new Envelope(
                command,
                status,
                exitCode,
                items,
                errors ?? [],
                warnings is { Count: > 0 } ? warnings : null,
                message,
                context),
            compact ? CompactOptions : Options);

    private sealed record Envelope(
        string Command,
        string Status,
        int ExitCode,
        object? Items,
        IReadOnlyList<string> Errors,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Warnings,
        string? Message,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Context);
}
