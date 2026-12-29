using System.Text.Json;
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
    public async Task ExecuteAsync_EveryHelpPage_UsesProductNameWithoutDispatch()
    {
        var executor = new RecordingCommandExecutor();
        var host = new ConsoleCommandExecutorAdapter(
            CreateCommandLine(executor), new RejectingInteraction(), Path.GetTempPath());

        foreach (var path in MediaMatchCommandLine.GetCommandPaths())
        {
            var entries = await ReadAsync(host.ExecuteAsync($"{path} --help"));

            entries.Last().ExitCode.Should().Be(MediaMatchExitCodes.Success, path);
            var help = string.Join('\n', entries.Select(entry => entry.Text));
            help.Should().MatchRegex($@"Usage:\s+mediamatch {System.Text.RegularExpressions.Regex.Escape(path)}\s");
            help.Should().NotContainAny(["MediaMatch.CLI", "MediaMatch.App"]);
            executor.Request.Should().BeNull(path);
        }
    }

    [Theory]
    [InlineData("help", "--help")]
    [InlineData("help rename", "rename --help")]
    public async Task ExecuteAsync_HelpAlias_MatchesFlagHelpWithoutDispatch(
        string alias,
        string flagHelp)
    {
        var aliasExecutor = new RecordingCommandExecutor();
        var flagExecutor = new RecordingCommandExecutor();
        var aliasHost = new ConsoleCommandExecutorAdapter(
            CreateCommandLine(aliasExecutor),
            new RejectingInteraction(),
            Path.GetTempPath());
        var flagHost = new ConsoleCommandExecutorAdapter(
            CreateCommandLine(flagExecutor),
            new RejectingInteraction(),
            Path.GetTempPath());

        var aliasEntries = await ReadAsync(aliasHost.ExecuteAsync(alias));
        var flagEntries = await ReadAsync(flagHost.ExecuteAsync(flagHelp));

        aliasEntries.Last().ExitCode.Should().Be(MediaMatchExitCodes.Success);
        aliasEntries.Select(entry => entry.Text)
            .Should().Equal(flagEntries.Select(entry => entry.Text));
        aliasExecutor.Request.Should().BeNull();
        flagExecutor.Request.Should().BeNull();
    }

    [Fact]
    public async Task ExecuteAsync_UnknownHelpTarget_IsUsageErrorWithoutDispatch()
    {
        var commandExecutor = new RecordingCommandExecutor();
        var sut = new ConsoleCommandExecutorAdapter(
            CreateCommandLine(commandExecutor),
            new RejectingInteraction(),
            Path.GetTempPath());

        var entries = await ReadAsync(sut.ExecuteAsync("help nosuch"));

        entries.Last().ExitCode.Should().Be(MediaMatchExitCodes.UsageOrConfiguration);
        entries.Select(entry => entry.Text).Should().Contain(text =>
            text.Contains("Unknown help target 'nosuch'.", StringComparison.Ordinal) &&
            text.Contains("Valid commands:", StringComparison.Ordinal));
        commandExecutor.Request.Should().BeNull();
    }

    [Fact]
    public async Task ExecuteAsync_ScanPathNamedHelp_DispatchesAsPath()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_console_help_path_");
        Directory.CreateDirectory(Path.Combine(root.FullName, "help"));
        var commandExecutor = new RecordingCommandExecutor();
        var sut = new ConsoleCommandExecutorAdapter(
            CreateCommandLine(commandExecutor),
            new RejectingInteraction(),
            root.FullName);

        try
        {
            var entries = await ReadAsync(sut.ExecuteAsync("scan help"));

            entries.Last().ExitCode.Should().Be(MediaMatchExitCodes.Success);
            commandExecutor.Request.Should().BeOfType<ScanRequest>()
                .Which.Paths.Should().Equal("help");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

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
                ConsoleEntryKind.Success,
                ConsoleEntryKind.Success);
            entries[^2].Text.Should().Be("Dispatch complete.");
            entries[^1].Text.Should().Be("Exit code: 0.");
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
            await commandExecutor.Started.Task.WaitAsync(TimeSpan.FromSeconds(60));
            cancellation.Cancel();

            var canceled = async () => await readTask;
            await canceled.Should().ThrowAsync<OperationCanceledException>();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ProducerQueue_IsBounded()
    {
        const int capacity = 4;
        var file = Path.GetTempFileName();
        var commandExecutor = new BoundedProbeCommandExecutor(capacity);
        var sut = new ConsoleCommandExecutorAdapter(
            CreateCommandLine(commandExecutor),
            new RejectingInteraction(),
            Path.GetTempPath(),
            capacity);
        using var cancellation = new CancellationTokenSource();
        var enumerator = sut.ExecuteAsync($"scan \"{file}\"", cancellation.Token)
            .GetAsyncEnumerator(cancellation.Token);

        try
        {
            (await enumerator.MoveNextAsync()).Should().BeTrue();
            await commandExecutor.QueuePressureObserved.Task.WaitAsync(TimeSpan.FromSeconds(60));
            await Task.Delay(100);

            commandExecutor.CompletedWrites.Should().BeLessThanOrEqualTo(capacity + 1,
                "the queue can hold only its capacity after one event has been consumed");
            commandExecutor.CompletedWrites.Should().BeGreaterThan(0);
            commandExecutor.AttemptedWrites.Should().BeGreaterThan(commandExecutor.CompletedWrites);
        }
        finally
        {
            cancellation.Cancel();
            await enumerator.DisposeAsync();
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData(true, "Esc cancellation")]
    [InlineData(false, "consumer disposal")]
    public async Task ExecuteAsync_FullQueueAndStoppedConsumer_CompletesProducer(
        bool cancelBeforeDispose,
        string stopReason)
    {
        const int capacity = 4;
        var file = Path.GetTempFileName();
        var commandExecutor = new BoundedProbeCommandExecutor(capacity);
        var sut = new ConsoleCommandExecutorAdapter(
            CreateCommandLine(commandExecutor),
            new RejectingInteraction(),
            Path.GetTempPath(),
            capacity);
        using var cancellation = new CancellationTokenSource();
        var enumerator = sut.ExecuteAsync($"scan \"{file}\"", cancellation.Token)
            .GetAsyncEnumerator(cancellation.Token);

        try
        {
            (await enumerator.MoveNextAsync()).Should().BeTrue();
            await commandExecutor.QueuePressureObserved.Task.WaitAsync(TimeSpan.FromSeconds(60));
            commandExecutor.CompletedWrites.Should().Be(capacity + 1);

            if (cancelBeforeDispose)
                cancellation.Cancel();

            await enumerator.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(60));
            await commandExecutor.ProducerStopped.Task.WaitAsync(TimeSpan.FromSeconds(60));
            commandExecutor.FinalResultAttempted.Task.IsCompletedSuccessfully
                .Should().BeTrue($"{stopReason} must release the final-result write");
        }
        finally
        {
            cancellation.Cancel();
            commandExecutor.ReleaseProducer.TrySetResult();
            await enumerator.DisposeAsync();
            File.Delete(file);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ConsumerFaultWithFullQueue_CompletesProducer()
    {
        const int capacity = 4;
        var file = Path.GetTempFileName();
        var commandExecutor = new BoundedProbeCommandExecutor(capacity);
        var sut = new ConsoleCommandExecutorAdapter(
            CreateCommandLine(commandExecutor),
            new RejectingInteraction(),
            Path.GetTempPath(),
            capacity);

        try
        {
            var consume = async () =>
            {
                await foreach (var unused in sut.ExecuteAsync($"scan \"{file}\""))
                {
                    await commandExecutor.QueuePressureObserved.Task
                        .WaitAsync(TimeSpan.FromSeconds(60));
                    throw new InvalidOperationException("consumer failed");
                }
            };

            await consume.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("consumer failed");
            await commandExecutor.ProducerStopped.Task.WaitAsync(TimeSpan.FromSeconds(60));
            commandExecutor.FinalResultAttempted.Task.IsCompletedSuccessfully.Should().BeTrue();
        }
        finally
        {
            commandExecutor.ReleaseProducer.TrySetResult();
            File.Delete(file);
        }
    }

    [Fact]
    public async Task ExecuteAsync_BoundedQueue_NeverDropsErrorsOrChangesTheirOrder()
    {
        const int errorCount = 32;
        var commandExecutor = new ErrorFloodCommandExecutor(errorCount);
        var sut = new ConsoleCommandExecutorAdapter(
            CreateCommandLine(commandExecutor),
            new RejectingInteraction(),
            Path.GetTempPath(),
            pendingOutputCapacity: 2);

        var file = Path.GetTempFileName();
        try
        {
            var entries = await ReadAsync(
                sut.ExecuteAsync($"scan \"{file}\""));

            entries.Where(entry => entry.Kind == ConsoleEntryKind.Error)
                .Select(entry => entry.Text)
                .Should().Equal(Enumerable.Range(0, errorCount).Select(index => $"error {index}"));
            entries.Take(errorCount).Should().OnlyContain(entry => entry.Kind == ConsoleEntryKind.Error);
            entries[^2].ExitCode.Should().Be(MediaMatchExitCodes.Success);
            entries[^1].Text.Should().Be("Exit code: 0.");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("config get tmdb_api_key --reveal")]
    [InlineData("config  set   tmdb_api_key synthetic-value")]
    [InlineData("config set tmdb_api_key synthetic-value --help")]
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

        var messages = entries.SkipLast(1).ToArray();
        messages.Should().NotBeEmpty();
        messages.Should().OnlyContain(entry => entry.IsSensitive);
        messages.Should().OnlyContain(entry => entry.Text == "[redacted sensitive output]");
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

    [Theory]
    [InlineData("scan")]
    [InlineData("match --local-only")]
    [InlineData("match --legacy")]
    [InlineData("match --detect-only")]
    public async Task ExecuteAsync_DetectionCommand_RendersIdentityWithoutRenameDiff(
        string command)
    {
        var file = Path.GetTempFileName();
        var commandLine = CreateCommandLine(new MatchIdentityCommandExecutor());
        var sut = new ConsoleCommandExecutorAdapter(
            commandLine,
            new RejectingInteraction(),
            Path.GetTempPath());

        try
        {
            var entries = await ReadAsync(
                sut.ExecuteAsync($"{command} \"{file}\""));

            entries.Select(entry => entry.Text).Should().ContainInOrder(
                "Detection only (no metadata lookup)",
                "[DETECTED] sample.mkv -> Episode: Breaking Bad S01E04");
            entries.Should().NotContain(entry =>
                entry.Kind == ConsoleEntryKind.Diff &&
                entry.NewName == string.Empty);
            entries.Last().Text.Should().Be("Exit code: 0.");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task ExecuteAsync_MetadataMiss_RendersReasonWithoutEmptyDestination()
    {
        var file = Path.GetTempFileName();
        var commandLine = CreateCommandLine(
            new MatchIdentityCommandExecutor(hasMatch: false));
        var sut = new ConsoleCommandExecutorAdapter(
            commandLine,
            new RejectingInteraction(),
            Path.GetTempPath());

        try
        {
            var entries = await ReadAsync(
                sut.ExecuteAsync($"match \"{file}\""));

            entries.Select(entry => entry.Text).Should().Contain(
                "[NO MATCH] sample.mkv: No metadata match was found.");
            entries.Should().NotContain(entry =>
                entry.Text.EndsWith(" -> ", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task ExecuteAsync_MetadataMatch_RendersProviderAndMatchIdentity()
    {
        var file = Path.GetTempFileName();
        var commandLine = CreateCommandLine(new MatchIdentityCommandExecutor());
        var sut = new ConsoleCommandExecutorAdapter(
            commandLine,
            new RejectingInteraction(),
            Path.GetTempPath());

        try
        {
            var entries = await ReadAsync(
                sut.ExecuteAsync($"match \"{file}\""));

            entries.Select(entry => entry.Text).Should().ContainInOrder(
                "Metadata lookup",
                "[MATCHED] sample.mkv -> Breaking Bad S01E04 - Cancer Man (TVMaze #82)");
            entries.Last().Text.Should().Be("Exit code: 0.");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("--json")]
    [InlineData("--format json")]
    public async Task ExecuteAsync_JsonRequested_WritesOnlyEnvelopeAndExitResult(
        string format)
    {
        var file = Path.GetTempFileName();
        var commandLine = CreateCommandLine(new RecordingCommandExecutor());
        var sut = new ConsoleCommandExecutorAdapter(
            commandLine,
            new RejectingInteraction(),
            Path.GetTempPath());

        try
        {
            var entries = await ReadAsync(
                sut.ExecuteAsync($"scan \"{file}\" {format}"));

            entries.Should().HaveCount(2);
            entries[0].CopyAsRaw.Should().BeTrue();
            entries[0].SeverityLabel.Should().Be("JSON");
            entries[0].Text.Should().Be(CommandJsonEnvelope.Serialize(
                "scan",
                "success",
                MediaMatchExitCodes.Success,
                message: "Dispatch complete."));
            entries[1].Text.Should().Be("Exit code: 0.");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task ExecuteAsync_CompactSensitiveJson_RedactsAndPreservesSingleLine()
    {
        var sut = new ConsoleCommandExecutorAdapter(
            CreateCommandLine(new SensitiveCommandExecutor()), new RejectingInteraction(), Path.GetTempPath());
        var entries = await ReadAsync(sut.ExecuteAsync("config get tmdb_api_key --reveal -o json-compact"));
        entries.Should().HaveCount(2);
        entries[0].Text.Should().NotContainAny("\n", "\r", "raw-value");
        using var document = JsonDocument.Parse(entries[0].Text);
        document.RootElement.GetProperty("items").ValueKind.Should().Be(JsonValueKind.Null);
        document.RootElement.GetProperty("message").GetString().Should().Be("[redacted sensitive output]");
    }

    [Fact]
    public async Task ExecuteAsync_JsonSensitiveResult_RedactsSecretWithoutBreakingEnvelope()
    {
        var commandLine = CreateCommandLine(new SensitiveCommandExecutor());
        var sut = new ConsoleCommandExecutorAdapter(
            commandLine,
            new RejectingInteraction(),
            Path.GetTempPath());

        var entries = await ReadAsync(
            sut.ExecuteAsync("config get tmdb_api_key --reveal --json"));

        entries.Should().HaveCount(2);
        entries[0].Text.Should().Contain("\"message\": \"[redacted sensitive output]\"");
        entries[0].Text.Should().Contain("\"items\": null");
        entries[0].Text.Should().NotContain("raw-value");
        using var document = JsonDocument.Parse(entries[0].Text);
        document.RootElement.GetProperty("exitCode").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_HelpWithoutResultEvent_StillReportsExitAndJson()
    {
        var commandLine = CreateCommandLine(new RecordingCommandExecutor());
        var sut = new ConsoleCommandExecutorAdapter(
            commandLine,
            new RejectingInteraction(),
            Path.GetTempPath());

        var entries = await ReadAsync(
            sut.ExecuteAsync("--help --json"));

        entries.Should().HaveCount(2);
        entries[0].CopyAsRaw.Should().BeTrue();
        using var document = JsonDocument.Parse(entries[0].Text);
        document.RootElement.GetProperty("status").GetString().Should().Be("success");
        document.RootElement.GetProperty("exitCode").GetInt32().Should().Be(0);
        document.RootElement.GetProperty("message").GetString()
            .Should().Contain("Usage:");
        entries[1].Text.Should().Be("Exit code: 0.");
    }

    private static MediaMatchCommandLine CreateCommandLine(
        ICommandExecutor executor) =>
        new(
            executor,
            new RegisteredDataSourceCatalog(
                Array.Empty<IMovieProvider>(),
                Array.Empty<IEpisodeProvider>()));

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

    private sealed class BoundedProbeCommandExecutor(int capacity) : ICommandExecutor
    {
        public TaskCompletionSource QueuePressureObserved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ProducerStopped { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseProducer { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource FinalResultAttempted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int AttemptedWrites { get; private set; }

        public int CompletedWrites { get; private set; }

        public async Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            var writer = new CommandEventWriter(context);
            try
            {
                while (true)
                {
                    AttemptedWrites++;
                    if (AttemptedWrites == capacity + 2)
                        QueuePressureObserved.TrySetResult();
                    if (AttemptedWrites >= capacity + 3)
                        await ReleaseProducer.Task.WaitAsync(cancellationToken);

                    await writer.WriteProgressAsync(
                        "Scan",
                        AttemptedWrites,
                        int.MaxValue,
                        cancellationToken: cancellationToken);
                    CompletedWrites++;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                FinalResultAttempted.TrySetResult();
                throw;
            }
            finally
            {
                ProducerStopped.TrySetResult();
            }
        }
    }

    private sealed class ErrorFloodCommandExecutor(int count) : ICommandExecutor
    {
        public async Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            var writer = new CommandEventWriter(context);
            for (var index = 0; index < count; index++)
            {
                await writer.WriteMessageAsync(
                    $"error {index}",
                    CommandMessageSeverity.Error,
                    cancellationToken);
            }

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

    private sealed class MatchIdentityCommandExecutor(bool hasMatch = true) : ICommandExecutor
    {
        public Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            var matched = request is MatchRequest { DetectOnly: false } && hasMatch;
            var item = new CommandMatchItem(
                "sample.mkv",
                "sample.mkv",
                "Episode",
                request is ScanRequest or MatchRequest { DetectOnly: true }
                    ? "Episode"
                    : "TvSeries",
                1,
                "Breaking Bad",
                1,
                4,
                2008,
                matched ? "TVMaze" : null,
                matched ? "82" : null,
                matched
                    ? "Breaking Bad S01E04 - Cancer Man"
                    : null,
                matched,
                matched,
                false,
                matched,
                matched,
                []);
            return Task.FromResult(
                CommandExecutionResult.SuccessWithItems(
                    request.Command,
                    new[] { item },
                    request is ScanRequest
                        ? "Scanned 1 file(s)."
                        : "Matched 1 file(s)."));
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
