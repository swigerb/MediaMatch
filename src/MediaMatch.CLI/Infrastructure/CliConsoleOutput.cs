using MediaMatch.Commands;
using MediaMatch.Infrastructure.Http;
using Spectre.Console;

namespace MediaMatch.CLI.Infrastructure;

internal sealed class CliConsoleOutput(bool json) : IConsoleOutput
{
    public ValueTask WriteAsync(
        CommandOutputEvent outputEvent,
        CancellationToken cancellationToken = default)
    {
        switch (outputEvent)
        {
            case CommandResultEvent { Result.HostRendered: true }:
                break;
            case CommandResultEvent result:
                WriteResult(result.Result);
                break;
            case CommandMessageEvent message:
                WriteMessage(message);
                break;
            case CommandProgressEvent progress:
                if (!json && progress.Total > 0)
                {
                    Console.Error.WriteLine(
                        $"{progress.Operation}: {progress.Completed}/{progress.Total}");
                }
                break;
            case CommandDiffEvent diff:
                if (!json)
                    RenderDiff(diff);
                break;
        }

        return ValueTask.CompletedTask;
    }

    private void WriteResult(CommandExecutionResult result)
    {
        if (json)
        {
            CliJsonOutput.Write(
                result.Command,
                result.Status,
                result.ExitCode,
                result.Items,
                result.EffectiveErrors,
                result.Message,
                result.Warnings);
            return;
        }

        WriteWarnings(result.Warnings ?? []);
        foreach (var error in result.EffectiveErrors)
            Console.Error.WriteLine($"Error: {error}");
        if (result.EffectiveErrors.Count == 0 &&
            !string.IsNullOrWhiteSpace(result.Message))
        {
            AnsiConsole.MarkupLine(Markup.Escape(result.Message));
        }
    }

    /// <summary>Writes warnings to standard error, which never holds tables or JSON.</summary>
    internal static void WriteWarnings(IReadOnlyList<string> warnings)
    {
        foreach (var warning in warnings)
            Console.Error.WriteLine($"Warning: {warning}");
    }

    private void WriteMessage(CommandMessageEvent message)
    {
        if (message.Severity == CommandMessageSeverity.Diagnostic)
        {
            Console.Error.WriteLine(
                SensitiveDataRedactor.RedactText(message.Message));
            return;
        }

        if (message.Severity == CommandMessageSeverity.Warning)
        {
            // Warnings never share stdout with tables or the single JSON document.
            Console.Error.WriteLine(SensitiveDataRedactor.RedactText(message.Message));
            return;
        }

        if (json)
        {
            CliJsonOutput.Write(
                "mediamatch",
                message.Severity == CommandMessageSeverity.Error ? "error" : "success",
                message.Severity == CommandMessageSeverity.Error
                    ? MediaMatchExitCodes.UsageOrConfiguration
                    : MediaMatchExitCodes.Success,
                errors: message.Severity == CommandMessageSeverity.Error
                    ? [message.Message]
                    : null,
                message: message.Message);
            return;
        }

        var destination = message.Severity == CommandMessageSeverity.Error
            ? Console.Error
            : Console.Out;
        destination.WriteLine(message.Message);
    }

    private static void RenderDiff(CommandDiffEvent diff)
    {
        var color = diff.State == CommandItemState.Succeeded ? "green" : "yellow";
        AnsiConsole.MarkupLine(
            $"[{color}]{Markup.Escape(diff.OriginalPath)}[/] -> " +
            $"[{color}]{Markup.Escape(diff.NewPath ?? "-")}[/]");
    }
}
