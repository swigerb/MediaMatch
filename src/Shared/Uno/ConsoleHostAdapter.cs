using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using MediaMatch.Commands;
using MediaMatch.Infrastructure.Http;

#if MEDIAMATCH_UNO_LINUX
using MediaMatch.App.Linux.ViewModels;
namespace MediaMatch.App.Linux.Services;
#elif MEDIAMATCH_UNO_MACOS
using MediaMatch.App.macOS.ViewModels;
namespace MediaMatch.App.macOS.Services;
#else
using MediaMatch.App.ViewModels;
namespace MediaMatch.App.Services;
#endif

public sealed class ConsoleCommandExecutorAdapter : IConsoleCommandExecutor
{
    public const int DefaultPendingOutputCapacity = 256;

    private readonly MediaMatchCommandLine _commandLine;
    private readonly ICommandInteraction _interaction;
    private readonly string _workingDirectory;
    private readonly int _pendingOutputCapacity;

    public ConsoleCommandExecutorAdapter(
        MediaMatchCommandLine commandLine,
        ICommandInteraction interaction,
        string workingDirectory,
        int pendingOutputCapacity = DefaultPendingOutputCapacity)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        ArgumentNullException.ThrowIfNull(interaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        ArgumentOutOfRangeException.ThrowIfLessThan(pendingOutputCapacity, 1);

        _commandLine = commandLine;
        _interaction = interaction;
        _workingDirectory = Path.GetFullPath(workingDirectory);
        _pendingOutputCapacity = pendingOutputCapacity;
    }

    public async IAsyncEnumerable<ConsoleEntry> ExecuteAsync(
        string commandLine,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var arguments = MediaMatchCommandLine.Split(commandLine);
        var jsonRequested = CommandJsonEnvelope.IsRequested(arguments, out var compact);
        var consoleInvocation = ResolveInvocation(arguments);
        var sensitive = IsSensitiveInvocation(commandLine);
        var channel = Channel.CreateBounded<CommandOutputEvent>(
            new BoundedChannelOptions(_pendingOutputCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false,
                FullMode = BoundedChannelFullMode.Wait
            });
        using var invocationCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var output = new ChannelConsoleOutput(
            channel.Writer,
            invocationCancellation.Token);
        var invocationTask = InvokeAsync(
            commandLine,
            output,
            channel.Writer,
            invocationCancellation.Token);

        try
        {
            var sawResult = false;
            var parserMessages = new List<string>();
            var parserErrors = new List<string>();

            await foreach (var outputEvent in channel.Reader
                .ReadAllAsync(cancellationToken)
                .ConfigureAwait(false))
            {
                sawResult |= outputEvent is CommandResultEvent;
                if (outputEvent is CommandMessageEvent message)
                {
                    parserMessages.Add(message.Message);
                    if (message.Severity == CommandMessageSeverity.Error)
                        parserErrors.Add(message.Message);
                }
                foreach (var entry in Map(
                    outputEvent,
                    consoleInvocation,
                    jsonRequested,
                    compact,
                    sensitive))
                {
                    yield return entry;
                }
            }

            var exitCode = await invocationTask.ConfigureAwait(false);
            if (!sawResult)
            {
                var result = new CommandExecutionResult(
                    "mediamatch",
                    exitCode switch
                    {
                        MediaMatchExitCodes.Success => "success",
                        MediaMatchExitCodes.Cancelled => "cancelled",
                        _ => "error"
                    },
                    exitCode,
                    Errors: parserErrors,
                    Message: parserMessages.LastOrDefault(),
                    HostRendered: true);
                foreach (var entry in Map(
                    new CommandResultEvent(
                        Guid.NewGuid(),
                        1,
                        DateTimeOffset.UtcNow,
                        result),
                    consoleInvocation,
                    jsonRequested,
                    compact,
                    isSensitive: false))
                {
                    yield return entry;
                }
            }
        }
        finally
        {
            invocationCancellation.Cancel();
            channel.Writer.TryComplete();
            try
            {
                await invocationTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (
                invocationCancellation.IsCancellationRequested)
            {
            }
        }
    }

    private async Task<int> InvokeAsync(
        string commandLine,
        IConsoleOutput output,
        ChannelWriter<CommandOutputEvent> writer,
        CancellationToken cancellationToken)
    {
        Exception? completionError = null;
        try
        {
            return await _commandLine
                .InvokeAsync(
                    commandLine,
                    output,
                    _interaction,
                    _workingDirectory,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            completionError = ex;
        }
        finally
        {
            writer.TryComplete(completionError);
        }

        return MediaMatchExitCodes.OperationalFailure;
    }

    private static IEnumerable<ConsoleEntry> Map(
        CommandOutputEvent outputEvent,
        ConsoleInvocation invocation,
        bool jsonRequested,
        bool compact,
        bool isSensitive)
    {
        if (jsonRequested)
        {
            if (outputEvent is not CommandResultEvent result)
                yield break;

            var envelope = isSensitive
                ? CommandJsonEnvelope.Serialize(new CommandExecutionResult(
                    result.Result.Command,
                    result.Result.Status,
                    result.Result.ExitCode,
                    Items: null,
                    Errors: result.Result.EffectiveErrors
                        .Select(SensitiveDataRedactor.RedactText)
                        .ToArray(),
                    Message: "[redacted sensitive output]"), compact)
                : CommandJsonEnvelope.Serialize(result.Result, compact);
            yield return new ConsoleEntry(
                result.Result.ExitCode == MediaMatchExitCodes.Success
                    ? ConsoleEntryKind.Success
                    : ConsoleEntryKind.Error,
                envelope,
                timestamp: result.TimestampUtc,
                severityLabel: "JSON",
                copyAsRaw: true,
                exitCode: result.Result.ExitCode);
            yield return ExitEntry(result.Result.ExitCode, result.TimestampUtc);
            yield break;
        }

        switch (outputEvent)
        {
            case CommandMessageEvent message:
                yield return new ConsoleEntry(
                Map(message.Severity),
                message.Severity == CommandMessageSeverity.Diagnostic
                    ? SensitiveDataRedactor.RedactText(message.Message)
                    : message.Message,
                timestamp: message.TimestampUtc,
                isSensitive: isSensitive);
                break;
            case CommandProgressEvent progress:
                yield return new ConsoleEntry(
                ConsoleEntryKind.Progress,
                FormatProgress(progress),
                timestamp: progress.TimestampUtc,
                progressKey: progress.Operation);
                break;
            case CommandDiffEvent diff when invocation.Mode is ConsoleInvocationMode.Detection or ConsoleInvocationMode.Lookup:
                break;
            case CommandDiffEvent diff:
                yield return diff.State switch
                {
                    CommandItemState.Succeeded => new ConsoleEntry(
                        ConsoleEntryKind.Diff,
                        FormatDiffMessage(diff),
                        diff.OriginalPath,
                        diff.NewPath ?? string.Empty,
                        diff.TimestampUtc),
                    CommandItemState.Failed => new ConsoleEntry(
                        ConsoleEntryKind.Error,
                        FormatDiffMessage(diff),
                        timestamp: diff.TimestampUtc),
                    _ => new ConsoleEntry(
                        ConsoleEntryKind.Warning,
                        FormatDiffMessage(diff),
                        timestamp: diff.TimestampUtc)
                };
                break;
            case CommandResultEvent result:
                if (result.Result.HostRendered && !jsonRequested)
                {
                    yield return ExitEntry(result.Result.ExitCode, result.TimestampUtc);
                    break;
                }
                if (result.Result.Items is not null &&
                    invocation.Mode is ConsoleInvocationMode.Detection or ConsoleInvocationMode.Lookup)
                {
                    yield return new ConsoleEntry(
                        ConsoleEntryKind.Info,
                        invocation.Mode == ConsoleInvocationMode.Detection
                            ? "Detection only (no metadata lookup)"
                            : "Metadata lookup",
                        timestamp: result.TimestampUtc);
                    foreach (var item in ReadMatchItems(result.Result))
                    {
                        yield return invocation.Mode == ConsoleInvocationMode.Detection
                            ? FormatDetectedItem(item, result.TimestampUtc)
                            : FormatMatchedItem(item, result.TimestampUtc);
                    }
                }

                yield return new ConsoleEntry(
                    result.Result.ExitCode == MediaMatchExitCodes.Success
                        ? ConsoleEntryKind.Success
                        : result.Result.ExitCode == MediaMatchExitCodes.Cancelled
                            ? ConsoleEntryKind.Cancelled
                            : ConsoleEntryKind.Error,
                    FormatResult(result.Result),
                    timestamp: result.TimestampUtc,
                    isSensitive: isSensitive,
                    exitCode: result.Result.ExitCode);
                yield return ExitEntry(result.Result.ExitCode, result.TimestampUtc);
                break;
            default:
                yield return new ConsoleEntry(
                ConsoleEntryKind.Warning,
                $"Unsupported command output '{outputEvent.GetType().Name}'.",
                timestamp: outputEvent.TimestampUtc);
                break;
        }
    }

    private static ConsoleEntry ExitEntry(int exitCode, DateTimeOffset timestamp) =>
        new(
            exitCode == MediaMatchExitCodes.Success
                ? ConsoleEntryKind.Success
                : exitCode == MediaMatchExitCodes.Cancelled
                    ? ConsoleEntryKind.Cancelled
                    : ConsoleEntryKind.Error,
            $"Exit code: {exitCode}.",
            timestamp: timestamp,
            exitCode: exitCode);

    private static IReadOnlyList<CommandMatchItem> ReadMatchItems(
        CommandExecutionResult result)
    {
        if (result.Items is not { } items)
            return [];
        return items.Deserialize<CommandMatchItem[]>(
                new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
    }

    private static ConsoleEntry FormatDetectedItem(
        CommandMatchItem item,
        DateTimeOffset timestamp)
    {
        var description = item.MediaType.Equals("Movie", StringComparison.OrdinalIgnoreCase)
            ? $"Movie: {item.Title ?? Path.GetFileNameWithoutExtension(item.File)}" +
                (item.Year.HasValue ? $" ({item.Year})" : string.Empty)
            : item.Season.HasValue && item.Episode.HasValue
                ? $"Episode: {item.Title ?? Path.GetFileNameWithoutExtension(item.File)} " +
                    $"S{item.Season.Value:D2}E{item.Episode.Value:D2}"
                : $"{item.Type}: {item.Title ?? Path.GetFileNameWithoutExtension(item.File)}";
        return new ConsoleEntry(
            ConsoleEntryKind.Info,
            $"[DETECTED] {DisplayFile(item.File)} -> {description}",
            timestamp: timestamp,
            severityLabel: "DETECTED");
    }

    private static ConsoleEntry FormatMatchedItem(
        CommandMatchItem item,
        DateTimeOffset timestamp)
    {
        if (!item.IsMatch)
        {
            var reason = item.IsAmbiguous
                ? "Multiple metadata candidates require an explicit selection."
                : "No metadata match was found.";
            return new ConsoleEntry(
                ConsoleEntryKind.Warning,
                $"[NO MATCH] {DisplayFile(item.File)}: {reason}",
                timestamp: timestamp,
                severityLabel: "NO MATCH");
        }

        var identity = string.IsNullOrWhiteSpace(item.MatchIdentity)
            ? item.Title ?? Path.GetFileNameWithoutExtension(item.File)
            : item.MatchIdentity;
        var provider = string.IsNullOrWhiteSpace(item.Provider)
            ? "Unknown provider"
            : item.Provider;
        var providerId = string.IsNullOrWhiteSpace(item.ProviderId)
            ? string.Empty
            : $" #{item.ProviderId}";
        return new ConsoleEntry(
            ConsoleEntryKind.Success,
            $"[MATCHED] {DisplayFile(item.File)} -> {identity} ({provider}{providerId})",
            timestamp: timestamp,
            severityLabel: "MATCHED");
    }

    private static string DisplayFile(string path) =>
        Path.GetFileName(path) is { Length: > 0 } fileName
            ? fileName
            : path;

    private static ConsoleInvocation ResolveInvocation(
        IReadOnlyList<string> arguments)
    {
        if (arguments.Count == 0)
            return new ConsoleInvocation(ConsoleInvocationMode.Other);
        if (arguments[0].Equals("scan", StringComparison.OrdinalIgnoreCase))
            return new ConsoleInvocation(ConsoleInvocationMode.Detection);
        if (arguments[0].Equals("match", StringComparison.OrdinalIgnoreCase))
        {
            return new ConsoleInvocation(
                arguments.Any(argument =>
                    argument.Equals("--local-only", StringComparison.OrdinalIgnoreCase) ||
                    argument.Equals("--legacy", StringComparison.OrdinalIgnoreCase) ||
                    argument.Equals("--detect-only", StringComparison.OrdinalIgnoreCase))
                    ? ConsoleInvocationMode.Detection
                    : ConsoleInvocationMode.Lookup);
        }

        return new ConsoleInvocation(ConsoleInvocationMode.Other);
    }

    private enum ConsoleInvocationMode
    {
        Other,
        Detection,
        Lookup
    }

    private sealed record ConsoleInvocation(ConsoleInvocationMode Mode);

    private static bool IsSensitiveInvocation(string commandLine)
    {
        var trimmed = commandLine.TrimStart();
        return trimmed.StartsWith(
                "config set ",
                StringComparison.OrdinalIgnoreCase) ||
            (trimmed.StartsWith(
                    "config get ",
                    StringComparison.OrdinalIgnoreCase) &&
                trimmed.Contains("--reveal", StringComparison.OrdinalIgnoreCase)) ||
            (trimmed.StartsWith(
                    "config list",
                    StringComparison.OrdinalIgnoreCase) &&
                trimmed.Contains("--reveal", StringComparison.OrdinalIgnoreCase)) ||
            (trimmed.StartsWith(
                    "config dump",
                    StringComparison.OrdinalIgnoreCase) &&
                trimmed.Contains("--reveal", StringComparison.OrdinalIgnoreCase)) ||
            (trimmed.StartsWith(
                    "--config-dump",
                    StringComparison.OrdinalIgnoreCase) &&
                trimmed.Contains("--reveal", StringComparison.OrdinalIgnoreCase));
    }

    private static ConsoleEntryKind Map(CommandMessageSeverity severity) =>
        severity switch
        {
            CommandMessageSeverity.Success => ConsoleEntryKind.Success,
            CommandMessageSeverity.Warning => ConsoleEntryKind.Warning,
            CommandMessageSeverity.Error => ConsoleEntryKind.Error,
            _ => ConsoleEntryKind.Info
        };

    private static string FormatProgress(CommandProgressEvent progress)
    {
        var current = string.IsNullOrWhiteSpace(progress.CurrentItem)
            ? string.Empty
            : $" - {progress.CurrentItem}";
        return $"{progress.Operation}: {progress.Completed}/{progress.Total}{current}";
    }

    private static string FormatDiffMessage(CommandDiffEvent diff)
    {
        var state = diff.State.ToString();
        var path = string.IsNullOrWhiteSpace(diff.NewPath)
            ? diff.OriginalPath
            : $"{diff.OriginalPath} -> {diff.NewPath}";
        var detail = diff.Messages is { Count: > 0 }
            ? string.Join("; ", diff.Messages)
            : string.Empty;
        return string.IsNullOrEmpty(detail)
            ? $"{path} ({state})"
            : $"{path} ({state}): {detail}";
    }

    private static string FormatResult(CommandExecutionResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.Message))
            return result.Message;
        if (result.EffectiveErrors.Count > 0)
            return string.Join(Environment.NewLine, result.EffectiveErrors);
        return $"{result.Command}: {result.Status} (exit {result.ExitCode}).";
    }

    private sealed class ChannelConsoleOutput(
        ChannelWriter<CommandOutputEvent> writer,
        CancellationToken consumerStopped) : IConsoleOutput
    {
        public async ValueTask WriteAsync(
            CommandOutputEvent outputEvent,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(outputEvent);
            try
            {
                await writer
                    .WriteAsync(outputEvent, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ChannelClosedException) when (consumerStopped.IsCancellationRequested)
            {
                // The final command result may use CancellationToken.None. Once the
                // presentation consumer has stopped, allow that path to complete.
            }
        }
    }
}
