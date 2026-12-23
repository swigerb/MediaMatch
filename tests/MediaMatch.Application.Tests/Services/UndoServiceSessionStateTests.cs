using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Tests.Services;

public sealed class UndoServiceSessionStateTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MediaMatch-undo-state-").FullName;

    [Fact]
    public async Task IsSessionUndoneAsync_TracksCommittedThenUndoneSession()
    {
        using var sut = new UndoService(new PhysicalFileSystem(), journalPath: Path.Combine(_root, "undo.json"));
        var sessionId = Guid.NewGuid();
        var original = Path.Combine(_root, "a.mkv");
        var renamed = Path.Combine(_root, "b.mkv");
        await File.WriteAllTextAsync(original, "a");
        File.Move(original, renamed);
        await sut.RecordAsync(
            [new UndoEntry(original, renamed, DateTimeOffset.UtcNow, MediaType.Movie, SessionId: sessionId)],
            sessionId);

        (await sut.IsSessionUndoneAsync(sessionId)).Should().BeFalse();
        (await sut.UndoAsync(sessionId)).Should().Be(1);

        (await sut.IsSessionUndoneAsync(sessionId)).Should().BeTrue();
        (await sut.GetJournalAsync()).Should().BeEmpty("undone entries are hidden from the undoable journal");
        (await sut.IsSessionUndoneAsync(Guid.NewGuid())).Should().BeFalse("unknown sessions are not no-ops");
        (await sut.IsSessionUndoneAsync(Guid.Empty)).Should().BeFalse();
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
