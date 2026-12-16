using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Commands;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Commands.Tests;

public sealed class UndoCommandHandlerTests
{
    [Fact]
    public async Task ExecuteAsync_ListAndPreview_ExposeJournalWithoutMutatingFiles()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var entry = fixture.RecordMove(sessionId, "Original.mkv");

        await fixture.Service.RecordAsync([entry], sessionId);
        var context = fixture.CreateContext();

        var list = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                SessionId: null,
                Last: false,
                List: true,
                Confirmed: false,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            context);
        var preview = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                SessionId: sessionId,
                Last: false,
                List: false,
                Confirmed: false,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            context);

        list.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        list.Message.Should().Be("1 undo journal entry found.");
        preview.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        preview.Message.Should().Contain("Re-run with --yes");
        var item = preview.Items!.Value.EnumerateArray().Single();
        item.GetProperty("entryId").GetGuid().Should().NotBeEmpty();
        item.GetProperty("sessionId").GetGuid().Should().Be(sessionId);
        item.GetProperty("original").GetString().Should().Be(entry.OriginalPath);
        item.GetProperty("newPath").GetString().Should().Be(entry.NewPath);
        item.GetProperty("action").GetString().Should().Be("Move");
        item.GetProperty("state").GetString().Should().Be("Committed");
        item.GetProperty("preview").GetBoolean().Should().BeTrue();
        item.GetProperty("applied").GetBoolean().Should().BeFalse();
        item.GetProperty("succeeded").ValueKind.Should().Be(JsonValueKind.Null);
        File.Exists(entry.OriginalPath).Should().BeFalse();
        File.Exists(entry.NewPath).Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_LastWithYes_ReversesNewestOperationAndReportsArtifact()
    {
        using var fixture = new UndoFixture();
        var entry = fixture.RecordMove(Guid.NewGuid(), "Original.mkv");
        await fixture.Service.RecordAsync([entry], entry.SessionId);

        var result = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                SessionId: null,
                Last: true,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        result.Message.Should().Be("Reverted 1 operation.");
        var item = result.Items!.Value.EnumerateArray().Single();
        item.GetProperty("preview").GetBoolean().Should().BeFalse();
        item.GetProperty("applied").GetBoolean().Should().BeTrue();
        item.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        item.GetProperty("message").GetString().Should().Be("Undo completed.");
        File.Exists(entry.OriginalPath).Should().BeTrue();
        File.Exists(entry.NewPath).Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_SessionWithYes_ReversesWholeSessionAndReportsEachEntry()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var first = fixture.RecordMove(sessionId, "First.mkv");
        var second = fixture.RecordMove(sessionId, "Second.mkv");
        await fixture.Service.RecordAsync([first, second], sessionId);

        var result = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                SessionId: sessionId,
                Last: false,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        result.Message.Should().Be("Reverted 2 operation(s).");
        var items = result.Items!.Value.EnumerateArray().ToArray();
        items.Should().HaveCount(2).And.OnlyContain(item =>
            item.GetProperty("applied").GetBoolean() &&
            item.GetProperty("succeeded").GetBoolean());
        File.Exists(first.OriginalPath).Should().BeTrue();
        File.Exists(second.OriginalPath).Should().BeTrue();
        File.Exists(first.NewPath).Should().BeFalse();
        File.Exists(second.NewPath).Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_UnknownSession_ReturnsOperationalFailureWithSpecificError()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();

        var result = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                SessionId: sessionId,
                Last: false,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        result.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
        result.EffectiveErrors.Should().Equal(
            $"No undoable entries found for session '{sessionId}'.");
    }

    [Fact]
    public async Task ExecuteAsync_ChangedDestination_ReturnsOperationalFailureArtifact()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var entry = fixture.RecordMove(sessionId, "Changed.mkv");
        await fixture.Service.RecordAsync([entry], sessionId);
        await File.AppendAllTextAsync(entry.NewPath, "changed");

        var result = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                SessionId: sessionId,
                Last: false,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        result.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
        result.EffectiveErrors.Should().Equal(
            "Reverted 0 operation(s); 1 not undone.");
        var item = result.Items!.Value.EnumerateArray().Single();
        item.GetProperty("succeeded").GetBoolean().Should().BeFalse();
        item.GetProperty("message").GetString().Should()
            .Be("Destination changed after it was created.");
        File.Exists(entry.OriginalPath).Should().BeFalse();
        File.ReadAllText(entry.NewPath).Should().Be("Changed.mkvchanged");
    }

    private sealed class UndoFixture : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory(
            "MediaMatch_undo_command_").FullName;

        public UndoFixture()
        {
            Service = new UndoService(
                new PhysicalFileSystem(),
                journalPath: Path.Combine(_root, "undo.json"));
            Handler = new UndoCommandHandler(Service);
        }

        public UndoService Service { get; }

        public UndoCommandHandler Handler { get; }

        public UndoEntry RecordMove(Guid sessionId, string fileName)
        {
            var original = Path.Combine(_root, fileName);
            var destination = Path.Combine(
                _root,
                "renamed",
                fileName);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllText(original, fileName);
            File.Move(original, destination);
            return new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                SessionId: sessionId);
        }

        public CommandExecutionContext CreateContext()
        {
            var output = new CommandOutputOptions(CommandOutputFormat.Json);
            return new CommandExecutionContext(
                Guid.NewGuid(),
                _root,
                output,
                new NullOutput(),
                new RejectingInteraction());
        }

        public void Dispose()
        {
            Service.Dispose();
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class NullOutput : IConsoleOutput
    {
        public ValueTask WriteAsync(
            CommandOutputEvent outputEvent,
            CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    private sealed class RejectingInteraction : ICommandInteraction
    {
        public Task<bool> ConfirmAsync(
            string prompt,
            bool defaultValue = false,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Undo commands must not prompt.");

        public Task<string?> SelectAsync(
            string prompt,
            IReadOnlyList<CommandSelectionOption> options,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Undo commands must not prompt.");
    }
}
