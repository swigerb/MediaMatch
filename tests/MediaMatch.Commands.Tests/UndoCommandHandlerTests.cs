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
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CaseOnlyMove_RestoresNameThroughCommand(bool last)
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var folder = fixture.CreateDirectory("case-only");
        var destination = Path.Combine(folder, "Movie.mkv");
        var expectedBytes = new byte[] { 0x4D, 0x65, 0x64, 0x69, 0x61, 0x4D, 0x61, 0x74, 0x63, 0x68 };
        await File.WriteAllBytesAsync(destination, expectedBytes);

        var original = Path.Combine(folder, "movie.mkv");
        if (!File.Exists(original))
        {
            return;
        }

        var entry = new UndoEntry(
            original,
            destination,
            DateTimeOffset.UtcNow,
            MediaType.Movie,
            SessionId: sessionId,
            Action: RenameAction.Move);
        await fixture.Service.RecordAsync([entry], sessionId);

        var result = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                last ? null : sessionId,
                last,
                false,
                true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        result.ExitCode.Should().Be(
            MediaMatchExitCodes.Success,
            result.Message + " " + result.Items);
        var actualPath = Directory.EnumerateFiles(folder)
            .Single(path => string.Equals(
                Path.GetFileName(path),
                "movie.mkv",
                StringComparison.Ordinal));
        (await File.ReadAllBytesAsync(actualPath)).Should().Equal(expectedBytes);
    }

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
    public async Task ExecuteAsync_AddedFileWhoseVideoMovedAway_RemovesIt()
    {
        using var fixture = new UndoFixture();
        var move = fixture.RecordMove(Guid.NewGuid(), "Original.mkv");
        var picture = Path.ChangeExtension(move.NewPath, ".jpg");
        await File.WriteAllTextAsync(picture, "generated");
        var added = new UndoEntry(
            move.NewPath + ".gone", picture, DateTimeOffset.UtcNow, move.MediaType,
            Action: RenameAction.Copy, IsAddedFile: true);
        await fixture.Service.RecordAsync([added], move.SessionId);

        var result = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                move.SessionId, Last: false, List: false, Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        result.Items!.Value.EnumerateArray().Single().GetProperty("action").GetString().Should().Be("Added");
        File.Exists(picture).Should().BeFalse();
        File.Exists(move.NewPath).Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_LastWithYes_TwoEntriesReversesOnlyNewest()
    {
        using var fixture = new UndoFixture();
        var oldest = fixture.RecordMove(Guid.NewGuid(), "Oldest.mkv");
        await fixture.Service.RecordAsync([oldest], oldest.SessionId);
        var newest = fixture.RecordMove(Guid.NewGuid(), "Newest.mkv");
        await fixture.Service.RecordAsync([newest], newest.SessionId);
        var recordedNewest = (await fixture.Service.GetJournalAsync())
            .Single(entry => entry.OriginalPath == newest.OriginalPath);

        var result = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                SessionId: null,
                Last: true,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        result.Items!.Value.EnumerateArray().Single()
            .GetProperty("entryId").GetGuid().Should().Be(recordedNewest.EntryId);
        File.Exists(oldest.OriginalPath).Should().BeFalse();
        File.Exists(oldest.NewPath).Should().BeTrue();
        File.Exists(newest.OriginalPath).Should().BeTrue();
        File.Exists(newest.NewPath).Should().BeFalse();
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
    public async Task ExecuteAsync_RepeatedLastUndo_OnlyTreatsAnUndoneJournalAsSuccess()
    {
        using var fixture = new UndoFixture();
        var request = new UndoRequest(null, Last: true, List: false, Confirmed: true,
            new CommandOutputOptions(CommandOutputFormat.Json));
        var empty = await fixture.Handler.ExecuteAsync(request, fixture.CreateContext());
        empty.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);

        var entry = fixture.RecordMove(Guid.NewGuid(), "Last.mkv");
        await fixture.Service.RecordAsync([entry], entry.SessionId);
        var first = await fixture.Handler.ExecuteAsync(request, fixture.CreateContext());
        var second = await fixture.Handler.ExecuteAsync(request, fixture.CreateContext());
        first.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        second.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        second.Items!.Value.GetArrayLength().Should().Be(0);
        File.Exists(entry.OriginalPath).Should().BeTrue();
        File.Exists(entry.NewPath).Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_RepeatedSessionUndo_IsSuccessfulNoOp()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var entry = fixture.RecordMove(sessionId, "Original.mkv");
        await fixture.Service.RecordAsync([entry], sessionId);
        var request = new UndoRequest(
            sessionId,
            Last: false,
            List: false,
            Confirmed: true,
            new CommandOutputOptions(CommandOutputFormat.Json));

        var first = await fixture.Handler.ExecuteAsync(request, fixture.CreateContext());
        var second = await fixture.Handler.ExecuteAsync(request, fixture.CreateContext());

        first.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        second.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        second.Message.Should().Contain("already undone");
        second.Items!.Value.GetArrayLength().Should().Be(0);
        File.Exists(entry.OriginalPath).Should().BeTrue();
    }

    [Theory]
    [InlineData(true, false, MediaMatchExitCodes.UsageOrConfiguration)]
    [InlineData(true, true, MediaMatchExitCodes.Success)]
    [InlineData(false, false, MediaMatchExitCodes.Success)]
    public async Task ExecuteAsync_RequireConfirmNonInteractive_RefusesOnlyWhenOptedInAndUnattended(
        bool requireConfirm,
        bool canPrompt,
        int expectedExitCode)
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var entry = fixture.RecordMove(sessionId, "Original.mkv");
        await fixture.Service.RecordAsync([entry], sessionId);
        var handler = new UndoCommandHandler(fixture.Service)
        {
            RequireConfirmNonInteractive = requireConfirm
        };

        var result = await handler.ExecuteAsync(
            new UndoRequest(
                sessionId,
                Last: false,
                List: false,
                Confirmed: false,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext(new ScriptedInteraction(canPrompt, confirm: false)));

        result.ExitCode.Should().Be(expectedExitCode);
        if (expectedExitCode != MediaMatchExitCodes.Success)
            result.Message.Should().Contain("--yes");
        File.Exists(entry.OriginalPath).Should().BeFalse("refusal and preview never mutate files");
        File.Exists(entry.NewPath).Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_PromptToApply_AppliesAndAuditsOnlyWhenConfirmed(bool confirm)
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var entry = fixture.RecordMove(sessionId, "Original.mkv");
        await fixture.Service.RecordAsync([entry], sessionId);
        var audit = new RenameAuditLog(fixture.CreateDirectory("audit"));
        var interaction = new ScriptedInteraction(canPrompt: true, confirm);
        var handler = new UndoCommandHandler(fixture.Service)
        {
            AuditLog = audit,
            HostVersion = "1.2.3",
            PromptToApply = true
        };

        var result = await handler.ExecuteAsync(
            new UndoRequest(
                sessionId,
                Last: false,
                List: false,
                Confirmed: false,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext(interaction));

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        interaction.Prompts.Should().Be(1);
        File.Exists(entry.OriginalPath).Should().Be(confirm);
        if (!confirm)
        {
            File.Exists(audit.FilePath).Should().BeFalse("a declined preview is not audited");
            return;
        }

        using var line = JsonDocument.Parse((await File.ReadAllLinesAsync(audit.FilePath)).Single());
        line.RootElement.GetProperty("event").GetString().Should().Be("undo");
        line.RootElement.GetProperty("host").GetString().Should().Be("cli");
        line.RootElement.GetProperty("cliVersion").GetString().Should().Be("1.2.3");
        line.RootElement.GetProperty("batchId").GetGuid().Should().Be(sessionId);
        var item = line.RootElement.GetProperty("items").EnumerateArray().Single();
        // Hosts may record full paths or file names only; both identify the same file.
        Path.GetFileName(item.GetProperty("from").GetString()).Should().Be(Path.GetFileName(entry.NewPath));
        Path.GetFileName(item.GetProperty("to").GetString()).Should().Be(Path.GetFileName(entry.OriginalPath));
        item.GetProperty("result").GetString().Should().Be("undone");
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
    public async Task ExecuteAsync_ChangedLength_LeavesWholeSessionUnchanged()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var valid = fixture.RecordMove(sessionId, "ValidLength.mkv");
        var changed = fixture.RecordMove(sessionId, "ChangedLength.mkv");
        await fixture.Service.RecordAsync([valid, changed], sessionId);
        var journal = await fixture.Service.GetJournalAsync();
        var recorded = journal.Single(
            entry => entry.OriginalPath == changed.OriginalPath);
        await File.AppendAllTextAsync(changed.NewPath, "x");
        File.SetLastWriteTimeUtc(
            changed.NewPath,
            recorded.DestinationLastWriteTimeUtc!.Value);

        var result = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                sessionId,
                Last: false,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        AssertAtomicPreflightFailure(
            result,
            changed,
            "Destination changed after it was created.");
        File.Exists(valid.OriginalPath).Should().BeFalse();
        File.Exists(valid.NewPath).Should().BeTrue();
        File.Exists(changed.OriginalPath).Should().BeFalse();
        File.ReadAllText(changed.NewPath).Should().Be("ChangedLength.mkvx");
    }

    [Fact]
    public async Task ExecuteAsync_ChangedWriteTime_LeavesWholeSessionUnchanged()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var valid = fixture.RecordMove(sessionId, "ValidWriteTime.mkv");
        var changed = fixture.RecordMove(sessionId, "ChangedWriteTime.mkv");
        await fixture.Service.RecordAsync([valid, changed], sessionId);
        var journal = await fixture.Service.GetJournalAsync();
        var recorded = journal.Single(
            entry => entry.OriginalPath == changed.OriginalPath);
        File.SetLastWriteTimeUtc(
            changed.NewPath,
            recorded.DestinationLastWriteTimeUtc!.Value.AddSeconds(2));

        var result = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                sessionId,
                Last: false,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        AssertAtomicPreflightFailure(
            result,
            changed,
            "Destination changed after it was created.");
        File.Exists(valid.OriginalPath).Should().BeFalse();
        File.Exists(valid.NewPath).Should().BeTrue();
        File.Exists(changed.OriginalPath).Should().BeFalse();
        File.Exists(changed.NewPath).Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_MissingDestination_LeavesWholeSessionUnchanged()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var valid = fixture.RecordMove(sessionId, "ValidMissing.mkv");
        var missing = fixture.RecordMove(sessionId, "Missing.mkv");
        await fixture.Service.RecordAsync([valid, missing], sessionId);
        File.Delete(missing.NewPath);

        var result = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                sessionId,
                Last: false,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        AssertAtomicPreflightFailure(result, missing, "Destination is missing.");
        File.Exists(valid.OriginalPath).Should().BeFalse();
        File.Exists(valid.NewPath).Should().BeTrue();
        File.Exists(missing.OriginalPath).Should().BeFalse();
        File.Exists(missing.NewPath).Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_UnrecordedDestinationIdentity_LeavesWholeSessionUnchanged()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var valid = fixture.RecordMove(sessionId, "ValidIdentity.mkv");
        var unrecorded = fixture.RecordMove(sessionId, "Unrecorded.mkv");
        await fixture.Service.RecordAsync([valid, unrecorded], sessionId);
        var journal = await fixture.Service.GetJournalAsync();
        var service = new Mock<IUndoService>();
        service.Setup(value => value.GetJournalAsync()).ReturnsAsync(
            journal.Select(entry => entry.OriginalPath == unrecorded.OriginalPath
                    ? entry with
                    {
                        DestinationLength = null,
                        DestinationLastWriteTimeUtc = null
                    }
                    : entry)
                .ToArray());
        var handler = new UndoCommandHandler(service.Object, new PhysicalFileSystem());

        var result = await handler.ExecuteAsync(
            new UndoRequest(
                sessionId,
                Last: false,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        AssertAtomicPreflightFailure(
            result,
            unrecorded,
            "Destination identity was not recorded; unsafe to undo.");
        File.Exists(valid.OriginalPath).Should().BeFalse();
        File.Exists(valid.NewPath).Should().BeTrue();
        File.Exists(unrecorded.OriginalPath).Should().BeFalse();
        File.Exists(unrecorded.NewPath).Should().BeTrue();
        service.Verify(value => value.UndoSessionAsync(
            It.IsAny<Guid>(),
            It.IsAny<CancellationToken>()), Times.Never);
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

    [SymlinkFact]
    public async Task ExecuteAsync_DestinationAncestorReparsePoint_IsRefusedBySessionAndLast()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var entry = fixture.RecordMove(sessionId, "Reparse.mkv");
        await fixture.Service.RecordAsync([entry], sessionId);
        var actualDirectory = fixture.CreateDirectory("actual-destination");
        var linkDirectory = fixture.CreateDirectoryLink(
            "destination-link",
            actualDirectory);
        var linkedDestination = Path.Combine(
            linkDirectory,
            Path.GetFileName(entry.NewPath));
        File.Move(entry.NewPath, linkedDestination);
        var journal = await fixture.Service.GetJournalAsync();
        var linkedEntry = journal.Single() with
        {
            NewPath = linkedDestination
        };
        var service = new Mock<IUndoService>();
        service.Setup(value => value.GetJournalAsync())
            .ReturnsAsync([linkedEntry]);
        var handler = new UndoCommandHandler(
            service.Object,
            new PhysicalFileSystem());

        foreach (var last in new[] { false, true })
        {
            var result = await handler.ExecuteAsync(
                new UndoRequest(
                    SessionId: last ? null : sessionId,
                    Last: last,
                    List: false,
                    Confirmed: true,
                    new CommandOutputOptions(CommandOutputFormat.Json)),
                fixture.CreateContext());

            result.ExitCode.Should().Be(
                MediaMatchExitCodes.OperationalFailure,
                $"last={last}");
            result.Message.Should().Be(
                "Undo preflight failed; no files were changed.");
            var item = result.Items!.Value.EnumerateArray().Single();
            item.GetProperty("message").GetString().Should().Contain(
                "Destination path traverses a symbolic link or reparse point");
        }

        File.Exists(entry.OriginalPath).Should().BeFalse();
        File.Exists(linkedDestination).Should().BeTrue();
        service.Verify(value => value.UndoSessionAsync(
            It.IsAny<Guid>(),
            It.IsAny<CancellationToken>()), Times.Never);
        service.Verify(value => value.UndoAsync(
            It.IsAny<int>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [SymlinkFact]
    public async Task ExecuteAsync_OriginalPathTraversesReparsePoint_LeavesWholeSessionUnchanged()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var valid = fixture.RecordMove(sessionId, "ValidOriginalReparse.mkv");
        var linked = fixture.RecordMove(sessionId, "LinkedOriginal.mkv");
        await fixture.Service.RecordAsync([valid, linked], sessionId);
        var actualDirectory = fixture.CreateDirectory("actual-original");
        var linkDirectory = fixture.CreateDirectoryLink("original-link", actualDirectory);
        var journal = await fixture.Service.GetJournalAsync();
        var linkedEntry = journal.Single(
            entry => entry.OriginalPath == linked.OriginalPath) with
        {
            OriginalPath = Path.Combine(
                linkDirectory,
                Path.GetFileName(linked.OriginalPath))
        };
        var service = new Mock<IUndoService>();
        service.Setup(value => value.GetJournalAsync()).ReturnsAsync(
            journal.Select(entry => entry.EntryId == linkedEntry.EntryId
                    ? linkedEntry
                    : entry)
                .ToArray());
        var handler = new UndoCommandHandler(service.Object, new PhysicalFileSystem());

        var result = await handler.ExecuteAsync(
            new UndoRequest(
                sessionId,
                Last: false,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        AssertAtomicPreflightFailure(
            result,
            linkedEntry,
            $"Original path traverses a symbolic link or reparse point: {linkDirectory}");
        File.Exists(valid.OriginalPath).Should().BeFalse();
        File.Exists(valid.NewPath).Should().BeTrue();
        File.Exists(linked.OriginalPath).Should().BeFalse();
        File.Exists(linked.NewPath).Should().BeTrue();
        service.Verify(value => value.UndoSessionAsync(
            It.IsAny<Guid>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [SymlinkFact]
    public async Task ExecuteAsync_SymlinkSessionAndLastAgreeAndRevert()
    {
        foreach (var last in new[] { false, true })
        {
            using var fixture = new UndoFixture();
            var sessionId = Guid.NewGuid();
            var entry = fixture.RecordSymlink(sessionId, $"Symlink-{last}.mkv");
            await fixture.Service.RecordAsync([entry], sessionId);

            var result = await fixture.Handler.ExecuteAsync(
                new UndoRequest(
                    SessionId: last ? null : sessionId,
                    Last: last,
                    List: false,
                    Confirmed: true,
                    new CommandOutputOptions(CommandOutputFormat.Json)),
                fixture.CreateContext());

            result.ExitCode.Should().Be(MediaMatchExitCodes.Success, $"last={last}");
            File.Exists(entry.OriginalPath).Should().BeTrue();
            File.Exists(entry.NewPath).Should().BeFalse();
        }
    }

    [SymlinkFact]
    public async Task ExecuteAsync_RetargetedSymlink_IsRefusedBySessionAndLast()
    {
        foreach (var last in new[] { false, true })
        {
            using var fixture = new UndoFixture();
            var sessionId = Guid.NewGuid();
            var entry = fixture.RecordSymlink(sessionId, $"Retargeted-{last}.mkv");
            await fixture.Service.RecordAsync([entry], sessionId);
            File.Delete(entry.NewPath);
            var other = fixture.CreateFile($"Other-{last}.mkv");
            File.CreateSymbolicLink(entry.NewPath, other);

            var result = await fixture.Handler.ExecuteAsync(
                new UndoRequest(
                    SessionId: last ? null : sessionId,
                    Last: last,
                    List: false,
                    Confirmed: true,
                    new CommandOutputOptions(CommandOutputFormat.Json)),
                fixture.CreateContext());

            result.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
            result.Items!.Value.EnumerateArray().Single()
                .GetProperty("message").GetString().Should()
                .Be("Destination symbolic link no longer targets the original path.");
            File.Exists(entry.OriginalPath).Should().BeTrue();
            File.Exists(entry.NewPath).Should().BeTrue();
        }
    }

    [Fact]
    public async Task ExecuteAsync_HardlinkSession_RevertsWithoutRejectingFinalPath()
    {
        using var fixture = new UndoFixture();
        var sessionId = Guid.NewGuid();
        var entry = fixture.RecordHardlink(sessionId, "Hardlink.mkv");
        await fixture.Service.RecordAsync([entry], sessionId);

        var result = await fixture.Handler.ExecuteAsync(
            new UndoRequest(
                sessionId,
                Last: false,
                List: false,
                Confirmed: true,
                new CommandOutputOptions(CommandOutputFormat.Json)),
            fixture.CreateContext());

        result.ExitCode.Should().Be(MediaMatchExitCodes.Success);
        File.Exists(entry.OriginalPath).Should().BeTrue();
        File.Exists(entry.NewPath).Should().BeFalse();
    }

    private static void AssertAtomicPreflightFailure(
        CommandExecutionResult result,
        UndoEntry failedEntry,
        string diagnosis)
    {
        result.ExitCode.Should().Be(MediaMatchExitCodes.OperationalFailure);
        result.Message.Should().Be("Undo preflight failed; no files were changed.");
        result.EffectiveErrors.Should().Equal(
            "Undo preflight failed; no files were changed.");
        var items = result.Items!.Value.EnumerateArray().ToArray();
        items.Should().HaveCountGreaterThanOrEqualTo(1)
            .And.OnlyContain(item =>
                !item.GetProperty("applied").GetBoolean() &&
                !item.GetProperty("succeeded").GetBoolean());
        items.Single(item =>
                item.GetProperty("original").GetString() == failedEntry.OriginalPath)
            .GetProperty("message").GetString().Should().Be(diagnosis);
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

        public UndoEntry RecordSymlink(Guid sessionId, string fileName)
        {
            var original = CreateFile(fileName);
            var destination = CreateDestinationPath(fileName);
            File.CreateSymbolicLink(destination, original);
            return new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                SessionId: sessionId,
                Action: RenameAction.Symlink);
        }

        public UndoEntry RecordHardlink(Guid sessionId, string fileName)
        {
            var original = CreateFile(fileName);
            var destination = CreateDestinationPath(fileName);
            File.CreateHardLink(destination, original);
            return new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                SessionId: sessionId,
                Action: RenameAction.Hardlink);
        }

        public string CreateFile(string fileName)
        {
            var path = Path.Combine(_root, fileName);
            File.WriteAllText(path, fileName);
            return path;
        }

        public string CreateDirectory(string name)
        {
            var path = Path.Combine(_root, name);
            Directory.CreateDirectory(path);
            return path;
        }

        public string CreateDirectoryLink(string name, string target)
        {
            var path = Path.Combine(_root, name);
            Directory.CreateSymbolicLink(path, target);
            return path;
        }

        private string CreateDestinationPath(string fileName)
        {
            var destination = Path.Combine(_root, "renamed", fileName);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            return destination;
        }

        public CommandExecutionContext CreateContext() => CreateContext(new RejectingInteraction());

        public CommandExecutionContext CreateContext(ICommandInteraction interaction)
        {
            var output = new CommandOutputOptions(CommandOutputFormat.Json);
            return new CommandExecutionContext(
                Guid.NewGuid(),
                _root,
                output,
                new NullOutput(),
                interaction);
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

    private sealed class ScriptedInteraction(bool canPrompt, bool confirm) : ICommandInteraction
    {
        public int Prompts { get; private set; }

        public bool CanPrompt => canPrompt;

        public Task<bool> ConfirmAsync(
            string prompt,
            bool defaultValue = false,
            CancellationToken cancellationToken = default)
        {
            Prompts++;
            return Task.FromResult(confirm);
        }

        public Task<string?> SelectAsync(
            string prompt,
            IReadOnlyList<CommandSelectionOption> options,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Undo commands must not select.");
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

[AttributeUsage(AttributeTargets.Method)]
internal sealed class SymlinkFactAttribute : FactAttribute
{
    public SymlinkFactAttribute()
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch-symlink-probe-");
        var target = Path.Combine(root.FullName, "target");
        var link = Path.Combine(root.FullName, "link");
        try
        {
            File.WriteAllText(target, "probe");
            File.CreateSymbolicLink(link, target);
        }
        catch (IOException exception)
        {
            Skip = $"The host does not permit symlink creation: {exception.Message}";
        }
        catch (UnauthorizedAccessException exception)
        {
            Skip = $"The host does not grant symlink privilege: {exception.Message}";
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
