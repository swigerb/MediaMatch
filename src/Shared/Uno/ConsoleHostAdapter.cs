using System.Runtime.CompilerServices;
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
    private readonly MediaMatchCommandLine _commandLine;
    private readonly ICommandInteraction _interaction;
    private readonly string _workingDirectory;

    public ConsoleCommandExecutorAdapter(
        MediaMatchCommandLine commandLine,
        ICommandInteraction interaction,
        string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        ArgumentNullException.ThrowIfNull(interaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);

        _commandLine = commandLine;
        _interaction = interaction;
        _workingDirectory = Path.GetFullPath(workingDirectory);
    }

    public async IAsyncEnumerable<ConsoleEntry> ExecuteAsync(
        string commandLine,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = Channel.CreateUnbounded<CommandOutputEvent>(
            new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false
            });
        var output = new ChannelConsoleOutput(channel.Writer);
        var invocation = InvokeAsync(commandLine, output, channel.Writer, cancellationToken);

        await foreach (var outputEvent in channel.Reader
            .ReadAllAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            yield return Map(
                outputEvent,
                IsSensitiveInvocation(commandLine));
        }

        await invocation.ConfigureAwait(false);
    }

    private async Task InvokeAsync(
        string commandLine,
        IConsoleOutput output,
        ChannelWriter<CommandOutputEvent> writer,
        CancellationToken cancellationToken)
    {
        Exception? completionError = null;
        try
        {
            await _commandLine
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
    }

    private static ConsoleEntry Map(
        CommandOutputEvent outputEvent,
        bool isSensitive) =>
        outputEvent switch
        {
            CommandMessageEvent message => new ConsoleEntry(
                Map(message.Severity),
                message.Severity == CommandMessageSeverity.Diagnostic
                    ? SensitiveDataRedactor.RedactText(message.Message)
                    : message.Message,
                timestamp: message.TimestampUtc,
                isSensitive: isSensitive),
            CommandProgressEvent progress => new ConsoleEntry(
                ConsoleEntryKind.Progress,
                FormatProgress(progress),
                timestamp: progress.TimestampUtc),
            CommandDiffEvent diff => diff.State switch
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
            },
            CommandResultEvent result => new ConsoleEntry(
                result.Result.ExitCode == MediaMatchExitCodes.Success
                    ? ConsoleEntryKind.Success
                    : result.Result.ExitCode == MediaMatchExitCodes.Cancelled
                        ? ConsoleEntryKind.Warning
                        : ConsoleEntryKind.Error,
                FormatResult(result.Result),
                timestamp: result.TimestampUtc,
                isSensitive: isSensitive),
            _ => new ConsoleEntry(
                ConsoleEntryKind.Warning,
                $"Unsupported command output '{outputEvent.GetType().Name}'.",
                timestamp: outputEvent.TimestampUtc)
        };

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

    private sealed class ChannelConsoleOutput(ChannelWriter<CommandOutputEvent> writer) : IConsoleOutput
    {
        public async ValueTask WriteAsync(
            CommandOutputEvent outputEvent,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(outputEvent);
            await writer.WriteAsync(outputEvent, cancellationToken).ConfigureAwait(false);
        }
    }
}
