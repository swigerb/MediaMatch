using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Commands;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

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
    public async Task ExecuteAsync_AnyPreflightFailure_LeavesWholeSessionUnchanged()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var valid = fixture.RecordMove(sessionId, "Valid.mkv");
        var changed = fixture.RecordMove(sessionId, "Changed.mkv");
        await fixture.Service.RecordAsync([valid, changed], sessionId);
        await File.AppendAllTextAsync(changed.NewPath, "changed");

        var result = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                SessionId: sessionId,
                Last: false,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        result.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
        result.Message.Should().Be("Undo preflight failed; no files were changed.");
        result.EffectiveErrors.Should().Equal(
            "Undo preflight failed; no files were changed.");
        var items = result.Items!.Value.EnumerateArray().ToArray();
        items.Should().HaveCount(2).And.OnlyContain(item =>
            !item.GetProperty("applied").GetBoolean() &&
            !item.GetProperty("succeeded").GetBoolean());
        items.Single(item =>
                item.GetProperty("entryId").GetGuid() ==
                valid.EntryId ||
                item.GetProperty("original").GetString() == valid.OriginalPath)
            .GetProperty("message").GetString().Should()
            .Be("Session preflight failed; this entry was not applied.");
        items.Single(item =>
                item.GetProperty("original").GetString() == changed.OriginalPath)
            .GetProperty("message").GetString().Should()
            .Be("Destination changed after it was created.");
        File.Exists(valid.OriginalPath).Should().BeFalse();
        File.Exists(valid.NewPath).Should().BeTrue();
        File.Exists(changed.OriginalPath).Should().BeFalse();
        File.ReadAllText(changed.NewPath).Should().Be("Changed.mkvchanged");
    }

    [Fact]
    public async Task ExecuteAsync_PartialServiceResult_ExitsOneAndReportsEveryOutcome()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var first = fixture.RecordMove(sessionId, "First.mkv");
        var second = fixture.RecordMove(sessionId, "Second.mkv");
        await fixture.Service.RecordAsync([first, second], sessionId);
        var journal = await fixture.Service.GetJournalAsync();
        var service = new Mock<IUndoService>();
        service.Setup(value => value.GetJournalAsync())
            .ReturnsAsync(journal);
        service.Setup(value => value.UndoSessionAsync(
                sessionId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UndoSessionResult(
            [
                new UndoEntryResult(
                    journal[0].EntryId,
                    journal[0].OriginalPath,
                    journal[0].NewPath,
                    true,
                    "Undo completed."),
                new UndoEntryResult(
                    journal[1].EntryId,
                    journal[1].OriginalPath,
                    journal[1].NewPath,
                    false,
                    "Simulated I/O failure.")
            ]));
        var handler = new UndoCommandHandler(service.Object, new PhysicalFileSystem());

        var result = await handler.ExecuteAsync(
            new UndoRequest(
                sessionId,
                Last: false,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        result.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
        result.Message.Should()
            .Be("Session undo partially applied: reverted 1 operation(s); 1 not undone. Review the per-entry results before retrying.");
        var items = result.Items!.Value.EnumerateArray().ToArray();
        items.Should().HaveCount(2).And.OnlyContain(item =>
            item.GetProperty("applied").GetBoolean());
        items.Should().ContainSingle(item =>
            item.GetProperty("succeeded").GetBoolean());
        var failed = items.Should().ContainSingle(item =>
                !item.GetProperty("succeeded").GetBoolean())
            .Subject;
        failed.GetProperty("message").GetString()
            .Should().Be("Simulated I/O failure.");
        service.Verify(value => value.UndoSessionAsync(
            sessionId,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_OriginalPathConflict_AbortsBeforeAnyMutation()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var valid = fixture.RecordMove(sessionId, "Valid.mkv");
        var conflicted = fixture.RecordMove(sessionId, "Conflicted.mkv");
        await fixture.Service.RecordAsync([valid, conflicted], sessionId);
        await File.WriteAllTextAsync(conflicted.OriginalPath, "replacement");

        var result = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                sessionId,
                Last: false,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        result.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
        result.Message.Should().Be("Undo preflight failed; no files were changed.");
        var conflictedItem = result.Items!.Value.EnumerateArray().Single(item =>
            item.GetProperty("original").GetString() == conflicted.OriginalPath);
        conflictedItem.GetProperty("succeeded").GetBoolean().Should().BeFalse();
        conflictedItem.GetProperty("message").GetString().Should()
            .Be("Original path is no longer free.");
        File.Exists(valid.OriginalPath).Should().BeFalse();
        File.Exists(valid.NewPath).Should().BeTrue();
        File.ReadAllText(conflicted.OriginalPath).Should().Be("replacement");
        File.Exists(conflicted.NewPath).Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_MissingCopySource_RefusesToDeleteDestination()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var entry = fixture.RecordCopy(sessionId, "Copied.mkv");
        await fixture.Service.RecordAsync([entry], sessionId);
        File.Delete(entry.OriginalPath);

        var result = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                sessionId,
                Last: false,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        result.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
        var item = result.Items!.Value.EnumerateArray().Single();
        item.GetProperty("message").GetString().Should()
            .Be("Original source is missing; unsafe to delete the destination.");
        File.Exists(entry.OriginalPath).Should().BeFalse();
        File.Exists(entry.NewPath).Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_DestinationTraversesReparsePoint_RefusesWholeSession()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var entry = fixture.RecordMove(sessionId, "Reparse.mkv");
        await fixture.Service.RecordAsync([entry], sessionId);
        var actual = Path.Combine(Path.GetDirectoryName(entry.NewPath)!, "actual");
        var link = entry.NewPath;
        File.Move(link, Path.Combine(
            Path.GetDirectoryName(actual)!,
            "temporary.mkv"));
        Directory.CreateDirectory(actual);
        try
        {
            Directory.CreateSymbolicLink(
                Path.Combine(Path.GetDirectoryName(entry.NewPath)!, "link"),
                actual);
        }
        catch (IOException)
        {
            return;
        }

        var linkedDestination = Path.Combine(
            Path.GetDirectoryName(entry.NewPath)!,
            "link",
            Path.GetFileName(entry.NewPath));
        Directory.CreateDirectory(Path.GetDirectoryName(linkedDestination)!);
        File.Move(
            Path.Combine(Path.GetDirectoryName(actual)!, "temporary.mkv"),
            linkedDestination);
        var journal = await fixture.Service.GetJournalAsync();
        var linkedEntry = journal.Single() with { NewPath = linkedDestination };
        var service = new Mock<IUndoService>();
        service.Setup(value => value.GetJournalAsync())
            .ReturnsAsync([linkedEntry]);

        var result = await new UndoCommandHandler(
                service.Object,
                new PhysicalFileSystem())
            .ExecuteAsync(
                new UndoRequest(
                    sessionId,
                    Last: false,
                    List: false,
                    Confirmed: true,
                    new CommandOutputOptions(CommandOutputFormat.Json)),
                fixture.CreateContext());

        result.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
        result.Message.Should().Be("Undo preflight failed; no files were changed.");
        var item = result.Items!.Value.EnumerateArray().Single();
        item.GetProperty("message").GetString().Should().Contain(
            "Destination path traverses a symbolic link or reparse point");
        File.Exists(entry.OriginalPath).Should().BeFalse();
        File.Exists(linkedDestination).Should().BeTrue();
        service.Verify(value => value.UndoSessionAsync(
            It.IsAny<Guid>(),
            It.IsAny<CancellationToken>()), Times.Never);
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

        public UndoEntry RecordCopy(Guid sessionId, string fileName)
        {
            var original = Path.Combine(_root, fileName);
            var destination = Path.Combine(
                _root,
                "renamed",
                fileName);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllText(original, fileName);
            File.Copy(original, destination);
            return new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                SessionId: sessionId,
                Action: RenameAction.Copy);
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
