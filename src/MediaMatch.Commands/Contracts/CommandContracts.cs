using System.Runtime.CompilerServices;
using System.Text.Json;
using MediaMatch.Core.Providers;

namespace MediaMatch.Commands;

public static class MediaMatchExitCodes
{
    public const int Success = 0;
    public const int OperationalFailure = 1;
    public const int UsageOrConfiguration = 2;
    public const int Cancelled = 130;
}

public enum CommandOutputFormat
{
    Table,
    Json
}

public enum CommandMessageSeverity
{
    Information,
    Success,
    Warning,
    Error,
    Diagnostic
}

public enum CommandItemState
{
    Pending,
    Succeeded,
    Failed,
    Skipped
}

/// <summary>Tracks whether command options were explicitly supplied by the caller.</summary>
public sealed class CommandOptionPresence
{
    private readonly HashSet<string> _names;

    private CommandOptionPresence(bool all, IEnumerable<string> names)
    {
        All = all;
        _names = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
    }

    public static CommandOptionPresence AllOptions { get; } =
        new(all: true, []);

    public static CommandOptionPresence Exact(IEnumerable<string> names) =>
        new(all: false, names);

    public bool All { get; }

    public bool Contains(string name) =>
        All || _names.Contains(name);
}

public sealed record CommandOutputOptions(
    CommandOutputFormat Format = CommandOutputFormat.Table,
    bool Quiet = false,
    bool Verbose = false,
    bool NoStyle = false,
    bool Batch = false,
    bool IgnoreConfiguration = false,
    string? ConfigurationPath = null,
    bool Compact = false)
{
    /// <summary>Environment variable that selects the default output format.</summary>
    public const string EnvironmentVariable = "MEDIAMATCH_OUTPUT";

    /// <summary>The accepted output format names.</summary>
    public static IReadOnlyList<string> FormatNames { get; } = ["table", "json", "json-compact"];

    /// <summary>Parses an output format name; returns false for unsupported values.</summary>
    public static bool TryParseFormat(
        string? value,
        out CommandOutputFormat format,
        out bool compact)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "table":
                (format, compact) = (CommandOutputFormat.Table, false);
                return true;
            case "json":
                (format, compact) = (CommandOutputFormat.Json, false);
                return true;
            case "json-compact" or "json_compact":
                (format, compact) = (CommandOutputFormat.Json, true);
                return true;
            default:
                (format, compact) = (CommandOutputFormat.Table, false);
                return false;
        }
    }
}

public interface IConsoleOutput
{
    ValueTask WriteAsync(CommandOutputEvent outputEvent, CancellationToken cancellationToken = default);
}

public interface ICommandInteraction
{
    /// <summary>Gets whether this host can ask the user a question (false for batch, JSON, or redirected I/O).</summary>
    bool CanPrompt => true;

    Task<bool> ConfirmAsync(
        string prompt,
        bool defaultValue = false,
        CancellationToken cancellationToken = default);

    Task<string?> SelectAsync(
        string prompt,
        IReadOnlyList<CommandSelectionOption> options,
        CancellationToken cancellationToken = default);
}

public sealed record CommandSelectionOption(
    string Value,
    string Label,
    string? Detail = null,
    string? PosterUrl = null,
    string? AccessibleName = null);

public abstract record CommandOutputEvent(
    Guid OperationId,
    long Sequence,
    DateTimeOffset TimestampUtc)
{
    public static CommandMessageEvent CreateMessage(
        Guid operationId,
        long sequence,
        string message,
        CommandMessageSeverity severity = CommandMessageSeverity.Information) =>
        new(operationId, sequence, DateTimeOffset.UtcNow, message, severity);
}

public sealed record CommandMessageEvent(
    Guid OperationId,
    long Sequence,
    DateTimeOffset TimestampUtc,
    string Message,
    CommandMessageSeverity Severity)
    : CommandOutputEvent(OperationId, Sequence, TimestampUtc);

public sealed record CommandProgressEvent(
    Guid OperationId,
    long Sequence,
    DateTimeOffset TimestampUtc,
    string Operation,
    int Completed,
    int Total,
    string? CurrentItem = null)
    : CommandOutputEvent(OperationId, Sequence, TimestampUtc);

public sealed record CommandDiffEvent(
    Guid OperationId,
    long Sequence,
    DateTimeOffset TimestampUtc,
    string OriginalPath,
    string? NewPath,
    CommandItemState State,
    double? Confidence = null,
    IReadOnlyList<string>? Messages = null)
    : CommandOutputEvent(OperationId, Sequence, TimestampUtc);

public sealed record CommandResultEvent(
    Guid OperationId,
    long Sequence,
    DateTimeOffset TimestampUtc,
    CommandExecutionResult Result)
    : CommandOutputEvent(OperationId, Sequence, TimestampUtc);

public sealed record CommandExecutionResult(
    string Command,
    string Status,
    int ExitCode,
    JsonElement? Items = null,
    IReadOnlyList<string>? Errors = null,
    string? Message = null,
    bool HostRendered = false,
    IReadOnlyList<string>? Warnings = null)
{
    private static readonly JsonSerializerOptions ItemSerializerOptions =
        new(JsonSerializerDefaults.Web);

    public IReadOnlyList<string> EffectiveErrors => Errors ?? [];

    public CommandExecutionResult WithProviderFailures(IReadOnlyList<ProviderFailure> failures)
    {
        if (failures.Count == 0)
            return this;

        var providerErrors = failures.Select(failure => failure.Message).ToArray();
        return this with
        {
            Status = "error",
            ExitCode = failures.Any(failure => failure.IsConfigurationOrAvailabilityFailure)
                ? MediaMatchExitCodes.UsageOrConfiguration
                : MediaMatchExitCodes.OperationalFailure,
            Errors = EffectiveErrors.Concat(providerErrors).Distinct(StringComparer.Ordinal).ToArray(),
            Message = providerErrors[0]
        };
    }

    public static CommandExecutionResult Success(
        string command,
        string? message = null) =>
        new(
            command,
            "success",
            MediaMatchExitCodes.Success,
            Errors: [],
            Message: message);

    public static CommandExecutionResult SuccessWithItems<T>(
        string command,
        T items,
        string? message = null) =>
        new(
            command,
            "success",
            MediaMatchExitCodes.Success,
            JsonSerializer.SerializeToElement(items, ItemSerializerOptions),
            [],
            message);

    public static CommandExecutionResult WithItems<T>(
        string command,
        string status,
        int exitCode,
        T items,
        string? message = null) =>
        new(
            command,
            status,
            exitCode,
            JsonSerializer.SerializeToElement(items, ItemSerializerOptions),
            [],
            message);

    public static CommandExecutionResult Failure(
        string command,
        string message,
        int exitCode = MediaMatchExitCodes.OperationalFailure) =>
        new(
            command,
            exitCode == MediaMatchExitCodes.Cancelled ? "cancelled" : "error",
            exitCode,
            Errors: [message],
            Message: message);
}

public sealed record CommandExecutionContext(
    Guid OperationId,
    string WorkingDirectory,
    CommandOutputOptions OutputOptions,
    IConsoleOutput Output,
    ICommandInteraction Interaction)
{
    private readonly StrongBox<long> _sequence = new();

    internal long NextSequence() => Interlocked.Increment(ref _sequence.Value);
}

public interface ICommandExecutor
{
    Task<CommandExecutionResult> ExecuteAsync(
        CommandRequest request,
        CommandExecutionContext context,
        CancellationToken cancellationToken = default);
}

public sealed class CommandEventWriter
{
    private readonly CommandExecutionContext _context;

    public CommandEventWriter(CommandExecutionContext context)
    {
        _context = context;
    }

    public ValueTask WriteMessageAsync(
        string message,
        CommandMessageSeverity severity = CommandMessageSeverity.Information,
        CancellationToken cancellationToken = default) =>
        _context.Output.WriteAsync(
            CommandOutputEvent.CreateMessage(
                _context.OperationId,
                Next(),
                message,
                severity),
            cancellationToken);

    public ValueTask WriteDiagnosticAsync(
        string message,
        CancellationToken cancellationToken = default) =>
        WriteMessageAsync(
            message,
            CommandMessageSeverity.Diagnostic,
            cancellationToken);

    public ValueTask WriteProgressAsync(
        string operation,
        int completed,
        int total,
        string? currentItem = null,
        CancellationToken cancellationToken = default) =>
        _context.Output.WriteAsync(
            new CommandProgressEvent(
                _context.OperationId,
                Next(),
                DateTimeOffset.UtcNow,
                operation,
                completed,
                total,
                currentItem),
            cancellationToken);

    public ValueTask WriteDiffAsync(
        string originalPath,
        string? newPath,
        CommandItemState state,
        double? confidence = null,
        IReadOnlyList<string>? messages = null,
        CancellationToken cancellationToken = default) =>
        _context.Output.WriteAsync(
            new CommandDiffEvent(
                _context.OperationId,
                Next(),
                DateTimeOffset.UtcNow,
                originalPath,
                newPath,
                state,
                confidence,
                messages),
            cancellationToken);

    public ValueTask CompleteAsync(
        CommandExecutionResult result,
        CancellationToken cancellationToken = default) =>
        _context.Output.WriteAsync(
            new CommandResultEvent(
                _context.OperationId,
                Next(),
                DateTimeOffset.UtcNow,
                result),
            cancellationToken);

    private long Next() => _context.NextSequence();
}
