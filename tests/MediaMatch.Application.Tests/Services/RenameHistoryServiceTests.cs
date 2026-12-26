using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class RenameHistoryServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Group_StableSessions_GroupByIdentityNewestFirst()
    {
        var older = Guid.NewGuid();
        var newer = Guid.NewGuid();
        var entries = new[]
        {
            Entry(older, Now.AddHours(-2)),
            Entry(newer, Now),
            // Same session, far apart in time: identity wins over timestamps.
            Entry(older, Now.AddMinutes(-1))
        };

        var batches = RenameHistoryService.Group(entries);

        batches.Select(batch => batch.SessionId).Should().Equal(newer, older);
        batches[1].FileCount.Should().Be(2);
        batches[1].Timestamp.Should().Be(Now.AddHours(-2));
        batches[1].HasStableIdentities.Should().BeTrue();
    }

    [Fact]
    public void Group_LegacyEntries_SplitByTimestampGapWithoutIdentity()
    {
        var entries = new[]
        {
            Entry(Guid.Empty, Now),
            Entry(Guid.Empty, Now.AddSeconds(-30)),
            Entry(Guid.Empty, Now.AddMinutes(-10))
        };

        var batches = RenameHistoryService.Group(entries);

        batches.Should().HaveCount(2);
        batches.Should().OnlyContain(batch => batch.SessionId == Guid.Empty);
        batches.Select(batch => batch.FileCount).Should().Equal(2, 1);
        batches.Should().OnlyContain(batch => !batch.HasStableIdentities);
    }

    [Fact]
    public void UndoableCount_CountsOnlyCommittedOrRollbackFailedEntries()
    {
        var session = Guid.NewGuid();
        var batch = RenameHistoryService.Group(
        [
            Entry(session, Now) with { State = UndoEntryState.Committed },
            Entry(session, Now) with { State = UndoEntryState.RollbackFailed },
            Entry(session, Now) with { State = UndoEntryState.Pending }
        ]).Single();

        batch.UndoableCount.Should().Be(2);
    }

    [Fact]
    public async Task ExportAsync_Csv_EscapesFormulasAndQuotes()
    {
        var session = Guid.NewGuid();
        var entry = Entry(session, Now) with
        {
            OriginalPath = "=cmd|calc.mkv",
            NewPath = "C:\\Media\\A \"quoted\", name.mkv"
        };
        var sut = new RenameHistoryService(Journal(entry));

        var csv = await sut.ExportAsync(RenameHistoryExportFormat.Csv);

        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        lines[0].Should().Be("sessionId,entryId,timestamp,action,state,mediaType,originalPath,newPath");
        lines[1].Should().StartWith(session.ToString("D") + ",");
        lines[1].Should().Contain(",'=cmd|calc.mkv,");
        lines[1].Should().EndWith("\"C:\\Media\\A \"\"quoted\"\", name.mkv\"");
    }

    [Fact]
    public async Task ExportAsync_Json_RoundTripsJournalEntries()
    {
        var entry = Entry(Guid.NewGuid(), Now);
        var sut = new RenameHistoryService(Journal(entry));

        var json = await sut.ExportAsync(RenameHistoryExportFormat.Json);

        using var document = JsonDocument.Parse(json);
        var exported = document.RootElement.EnumerateArray().Single();
        exported.GetProperty("sessionId").GetGuid().Should().Be(entry.SessionId);
        exported.GetProperty("originalPath").GetString().Should().Be(entry.OriginalPath);
    }

    [Fact]
    public async Task FindAsync_EmptyIdentity_ReturnsNullEvenForLegacyBatches()
    {
        var sut = new RenameHistoryService(Journal(Entry(Guid.Empty, Now)));

        (await sut.FindAsync(Guid.Empty)).Should().BeNull();
    }

    [Fact]
    public async Task ClearAsync_DelegatesToUndoJournal()
    {
        var undo = new Mock<IUndoService>();
        var sut = new RenameHistoryService(undo.Object);

        await sut.ClearAsync();

        undo.Verify(service => service.ClearAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    private static IUndoService Journal(params UndoEntry[] entries)
    {
        var undo = new Mock<IUndoService>();
        undo.Setup(service => service.GetJournalAsync(includeUndone: true)).ReturnsAsync(entries);
        return undo.Object;
    }

    private static UndoEntry Entry(Guid sessionId, DateTimeOffset timestamp) =>
        new(
            $"C:\\in\\{Guid.NewGuid():N}.mkv",
            $"C:\\out\\{Guid.NewGuid():N}.mkv",
            timestamp,
            MediaType.Movie,
            EntryId: Guid.NewGuid(),
            SessionId: sessionId);
}
