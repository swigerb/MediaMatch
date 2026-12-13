using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Commands;
using MediaMatch.Core.Providers;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.App.Tests.Services;

public sealed class ConsoleCommandExecutorAdapterTests
{
    [Fact]
    public async Task ExecuteAsync_QuotedRelativePath_DispatchesTypedRequestAndStreamsEvents()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_adapter_");
        var file = "A File.mkv";
        await File.WriteAllTextAsync(Path.Combine(root.FullName, file), "media");
        var commandExecutor = new RecordingCommandExecutor();
        var commandLine = new MediaMatchCommandLine(
            commandExecutor,
            new RegisteredDataSourceCatalog(
                Array.Empty<IMovieProvider>(),
                Array.Empty<IEpisodeProvider>()));
        var sut = new ConsoleCommandExecutorAdapter(
            commandLine,
            new RejectingInteraction(),
            root.FullName);

        try
        {
            var entries = await ReadAsync(sut.ExecuteAsync($"scan \"{file}\""));

            commandExecutor.Request.Should().BeOfType<ScanRequest>();
            commandExecutor.Context.Should().NotBeNull();
            commandExecutor.Context!.WorkingDirectory.Should().Be(root.FullName);
            entries.Select(entry => entry.Kind).Should().Equal(
                ConsoleEntryKind.Info,
                ConsoleEntryKind.Progress,
                ConsoleEntryKind.Diff,
                ConsoleEntryKind.Success);
            entries[^1].Text.Should().Be("Dispatch complete.");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_CancelledExecutor_PropagatesCancellation()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_cancel_");
        var file = Path.Combine(root.FullName, "cancel.mkv");
        await File.WriteAllTextAsync(file, "media");
        var commandExecutor = new WaitingCommandExecutor();
        var commandLine = new MediaMatchCommandLine(
            commandExecutor,
            new RegisteredDataSourceCatalog(
                Array.Empty<IMovieProvider>(),
                Array.Empty<IEpisodeProvider>()));
        var sut = new ConsoleCommandExecutorAdapter(
            commandLine,
            new RejectingInteraction(),
            root.FullName);
        using var cancellation = new CancellationTokenSource();

        try
        {
            var readTask = ReadAsync(
                sut.ExecuteAsync("scan cancel.mkv", cancellation.Token));
            await commandExecutor.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();

            var canceled = async () => await readTask;
            await canceled.Should().ThrowAsync<OperationCanceledException>();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("config get tmdb_api_key --reveal")]
    [InlineData("--config-dump --reveal")]
    public async Task ExecuteAsync_RevealedConfigOutput_MarksEntriesSensitive(
        string invocation)
    {
        var commandExecutor = new SensitiveCommandExecutor();
        var commandLine = new MediaMatchCommandLine(
            commandExecutor,
            new RegisteredDataSourceCatalog(
                Array.Empty<IMovieProvider>(),
                Array.Empty<IEpisodeProvider>()));
        var sut = new ConsoleCommandExecutorAdapter(
            commandLine,
            new RejectingInteraction(),
            Path.GetTempPath());

        var entries = await ReadAsync(
            sut.ExecuteAsync(invocation));

        entries.Should().OnlyContain(entry => entry.IsSensitive);
    }

    [Fact]
    public async Task ExecuteAsync_VerboseDiagnostic_RedactsBeforePresentation()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_verbose_");
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "sample.mkv"), "media");
        var commandLine = new MediaMatchCommandLine(
            new DiagnosticCommandExecutor(),
            new RegisteredDataSourceCatalog(
                Array.Empty<IMovieProvider>(),
                Array.Empty<IEpisodeProvider>()));
        var sut = new ConsoleCommandExecutorAdapter(
            commandLine,
            new RejectingInteraction(),
            root.FullName);

        try
        {
            var entries = await ReadAsync(
                sut.ExecuteAsync("scan sample.mkv --verbose"));

            entries.Should().Contain(entry =>
                entry.Kind == ConsoleEntryKind.Info &&
                entry.Text.Contains("redacted", StringComparison.OrdinalIgnoreCase));
            entries.Select(entry => entry.Text)
                .Should().NotContain(text => text.Contains("super-secret", StringComparison.Ordinal));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static async Task<IReadOnlyList<ConsoleEntry>> ReadAsync(
        IAsyncEnumerable<ConsoleEntry> entries)
    {
        var results = new List<ConsoleEntry>();
        await foreach (var entry in entries)
            results.Add(entry);
        return results;
    }

    private sealed class RecordingCommandExecutor : ICommandExecutor
    {
        public CommandRequest? Request { get; private set; }

        public CommandExecutionContext? Context { get; private set; }

        public async Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            Context = context;
            var writer = new CommandEventWriter(context);
            await writer.WriteMessageAsync(
                "Scanning.",
                CommandMessageSeverity.Information,
                cancellationToken);
            await writer.WriteProgressAsync(
                "Scan",
                1,
                1,
                "A File.mkv",
                cancellationToken);
            await writer.WriteDiffAsync(
                "A File.mkv",
                "A File (2026).mkv",
                CommandItemState.Succeeded,
                1,
                cancellationToken: cancellationToken);
            return CommandExecutionResult.Success(
                request.Command,
                message: "Dispatch complete.");
        }
    }

    private sealed class WaitingCommandExecutor : ICommandExecutor
    {
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return CommandExecutionResult.Success(request.Command);
        }

    }

    private sealed class SensitiveCommandExecutor : ICommandExecutor
    {
        public async Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            var writer = new CommandEventWriter(context);
            await writer.WriteMessageAsync(
                "tmdb_api_key = raw-value",
                cancellationToken: cancellationToken);
            return CommandExecutionResult.Success(request.Command);
        }
    }

    private sealed class DiagnosticCommandExecutor : ICommandExecutor
    {
        public async Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            await new CommandEventWriter(context).WriteDiagnosticAsync(
                "token=super-secret",
                cancellationToken);
            return CommandExecutionResult.Success(request.Command);
        }
    }

    private sealed class RejectingInteraction : ICommandInteraction
    {
        public Task<bool> ConfirmAsync(
            string prompt,
            bool defaultValue = false,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(
                "The test interaction must not receive a confirmation request.");

        public Task<string?> SelectAsync(
            string prompt,
            IReadOnlyList<CommandSelectionOption> options,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(
                "The test interaction must not receive a selection request.");
    }
}
