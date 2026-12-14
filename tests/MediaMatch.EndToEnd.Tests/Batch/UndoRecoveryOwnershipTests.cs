using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.EndToEnd.Tests.Fixtures;

namespace MediaMatch.EndToEnd.Tests.Batch;

public sealed class UndoRecoveryOwnershipTests
{
    [Theory]
    [InlineData(UndoEntryState.Pending)]
    [InlineData(UndoEntryState.Undoing)]
    [InlineData(UndoEntryState.RollbackPending)]
    public async Task CaseOnlyInterruptedStateWithTempFile_RestoresOriginalCasing(
        UndoEntryState activeState)
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var tempDirectory = new TempDirectoryFixture();
        if (!string.Equals(
                new DriveInfo(tempDirectory.RootPath).DriveFormat,
                "NTFS",
                StringComparison.OrdinalIgnoreCase))
            return;

        var original = Path.Combine(tempDirectory.RootPath, "movie.mkv");
        var destination = Path.Combine(tempDirectory.RootPath, "Movie.mkv");
        var journalPath = Path.Combine(tempDirectory.RootPath, "undo.json");
        var payload = new byte[] { 11, 12, 13, 14 };
        await File.WriteAllBytesAsync(original, payload);
        var sessionId = Guid.NewGuid();
        using var owner = new UndoService(
            new PhysicalFileSystem(),
            journalPath: journalPath);
        var entryId = await ((IUndoJournalService)owner).RecordPendingAsync(
            new UndoEntry(
                original,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Move),
            sessionId);

        if (activeState == UndoEntryState.Undoing)
        {
            await ((IUndoJournalService)owner).MarkUndoingAsync(entryId);
        }
        else if (activeState == UndoEntryState.RollbackPending)
        {
            await ((IUndoJournalService)owner).MarkRollbackPendingAsync(entryId);
        }

        File.Delete(original);
        var temporaryPath = Path.Combine(
            tempDirectory.RootPath,
            $".mediamatch-case-rename-{entryId:N}.tmp");
        await File.WriteAllBytesAsync(temporaryPath, payload);
        owner.Dispose();

        using var recovered = new UndoService(
            new PhysicalFileSystem(),
            journalPath: journalPath);
        await recovered.GetJournalAsync();
        using var journalDocument = JsonDocument.Parse(
            await File.ReadAllTextAsync(journalPath));
        var journalEntries = journalDocument.RootElement.EnumerateArray().ToArray();
        journalEntries.Should().ContainSingle();
        var recoveredState = (UndoEntryState)journalEntries[0]
            .GetProperty("state")
            .GetInt32();
        recoveredState.Should().Be(activeState switch
        {
            UndoEntryState.Pending => UndoEntryState.Failed,
            UndoEntryState.Undoing => UndoEntryState.Undone,
            UndoEntryState.RollbackPending => UndoEntryState.RolledBack,
            _ => throw new InvalidOperationException("Unexpected active state.")
        });
        var entries = Directory.EnumerateFiles(
                tempDirectory.RootPath,
                "*",
                SearchOption.TopDirectoryOnly)
            .Where(path => !string.Equals(
                new FileInfo(path).Name,
                "undo.json",
                StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(
                new FileInfo(path).Name,
                "undo.json.lock",
                StringComparison.OrdinalIgnoreCase))
            .Select(path => new FileInfo(path))
            .ToArray();
        entries.Should().ContainSingle();
        string.Equals(
            entries[0].Name,
            "movie.mkv",
            StringComparison.Ordinal).Should().BeTrue();
        (await File.ReadAllBytesAsync(entries[0].FullName)).Should().Equal(payload);
        File.Exists(temporaryPath).Should().BeFalse();
    }

    [Theory]
    [InlineData(RenameAction.Copy)]
    [InlineData(RenameAction.Clone)]
    [InlineData(RenameAction.Hardlink)]
    public async Task PendingCopyLikeDestination_NeverAdoptsForeignArtifact(
        RenameAction action)
    {
        using var tempDirectory = new TempDirectoryFixture();
        var source = Path.Combine(tempDirectory.RootPath, "source.mkv");
        var destination = Path.Combine(tempDirectory.RootPath, "destination.mkv");
        var journalPath = Path.Combine(tempDirectory.RootPath, "undo.json");
        await File.WriteAllTextAsync(source, "source");
        var sessionId = Guid.NewGuid();
        using var owner = new UndoService(new PhysicalFileSystem(), journalPath: journalPath);
        await ((IUndoJournalService)owner).RecordPendingAsync(
            new UndoEntry(
                source,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: action),
            sessionId);
        await File.WriteAllTextAsync(destination, "FOREIGN-USER-DATA");
        owner.Dispose();

        using var recovered = new UndoService(
            new PhysicalFileSystem(),
            journalPath: journalPath);
        var journal = await recovered.GetJournalAsync();

        journal.Should().ContainSingle();
        journal[0].State.Should().Be(UndoEntryState.Failed);
        journal[0].StateReason.Should().Contain("ownership").And.Contain("manual review");
        journal[0].DestinationLength.Should().BeNull();
        journal[0].DestinationLastWriteTimeUtc.Should().BeNull();

        var result = await recovered.UndoSessionAsync(sessionId);

        result.SucceededCount.Should().Be(0);
        (await File.ReadAllTextAsync(destination)).Should().Be("FOREIGN-USER-DATA");
        (await File.ReadAllTextAsync(source)).Should().Be("source");
    }

    [Fact]
    public async Task LivePendingMove_IsNotReconciledUntilOwnerIsDead()
    {
        using var tempDirectory = new TempDirectoryFixture();
        var source = Path.Combine(tempDirectory.RootPath, "source.mkv");
        var destination = Path.Combine(tempDirectory.RootPath, "destination.mkv");
        var journalPath = Path.Combine(tempDirectory.RootPath, "undo.json");
        await File.WriteAllTextAsync(source, "owned");
        var sessionId = Guid.NewGuid();
        using var owner = new UndoService(new PhysicalFileSystem(), journalPath: journalPath);
        await ((IUndoJournalService)owner).RecordPendingAsync(
            new UndoEntry(
                source,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Move),
            sessionId);

        using var observer = new UndoService(
            new PhysicalFileSystem(),
            journalPath: journalPath);
        (await observer.GetJournalAsync()).Should().ContainSingle()
            .Which.State.Should().Be(UndoEntryState.Pending);
        await observer.ClearAsync();
        (await observer.GetJournalAsync()).Should().ContainSingle()
            .Which.State.Should().Be(UndoEntryState.Pending);

        File.Move(source, destination);
        owner.Dispose();

        var recovered = await observer.GetJournalAsync();
        recovered.Should().ContainSingle()
            .Which.State.Should().Be(UndoEntryState.Committed);
        var result = await observer.UndoSessionAsync(sessionId);
        result.SucceededCount.Should().Be(1);
        (await File.ReadAllTextAsync(source)).Should().Be("owned");
        File.Exists(destination).Should().BeFalse();
    }

    [Theory]
    [InlineData(UndoEntryState.Undoing, UndoEntryState.Committed)]
    [InlineData(UndoEntryState.RollbackPending, UndoEntryState.RollbackFailed)]
    public async Task ClearRetainsLeasedTransitions_AndRevisitsAfterOwnerDies(
        UndoEntryState activeState,
        UndoEntryState recoveredState)
    {
        using var tempDirectory = new TempDirectoryFixture();
        var source = Path.Combine(tempDirectory.RootPath, "source.mkv");
        var destination = Path.Combine(tempDirectory.RootPath, "destination.mkv");
        var journalPath = Path.Combine(tempDirectory.RootPath, "undo.json");
        await File.WriteAllTextAsync(destination, "destination");
        using var owner = new UndoService(new PhysicalFileSystem(), journalPath: journalPath);
        var sessionId = Guid.NewGuid();
        await owner.RecordAsync(
            [new UndoEntry(
                source,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                Action: RenameAction.Move)],
            sessionId);
        var entryId = (await owner.GetJournalAsync())[0].EntryId;

        var journal = (IUndoJournalService)owner;
        if (activeState == UndoEntryState.Undoing)
            await journal.MarkUndoingAsync(entryId);
        else
            await journal.MarkRollbackPendingAsync(entryId);

        using var observer = new UndoService(
            new PhysicalFileSystem(),
            journalPath: journalPath);
        await observer.ClearAsync();
        var active = await observer.GetJournalAsync();
        active.Should().ContainSingle();
        active[0].State.Should().Be(activeState);
        active[0].MutationLeaseId.Should().NotBeNull();

        owner.Dispose();

        (await observer.GetJournalAsync()).Should().ContainSingle()
            .Which.State.Should().Be(recoveredState);
    }

    [Fact]
    public async Task ProcessB_DoesNotFinalizeLiveMutation_BeforeOwnerCrashes()
    {
        using var tempDirectory = new TempDirectoryFixture();
        var source = Path.Combine(tempDirectory.RootPath, "source.mkv");
        var destination = Path.Combine(tempDirectory.RootPath, "destination.mkv");
        var journalPath = Path.Combine(tempDirectory.RootPath, "undo.json");
        var ready = Path.Combine(tempDirectory.RootPath, "ready.signal");
        var proceed = Path.Combine(tempDirectory.RootPath, "proceed.signal");
        var mutated = Path.Combine(tempDirectory.RootPath, "mutated.signal");
        var sessionId = Guid.NewGuid();
        await File.WriteAllTextAsync(source, "process-owned");
        var probePath = Path.Combine(
            AppContext.BaseDirectory,
            "UndoJournalProbe",
            "MediaMatch.UndoJournalProbe.dll");
        var dotnetHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        var process = StartProbe(
            dotnetHost,
            probePath,
            journalPath,
            source,
            destination,
            sessionId,
            ready,
            proceed,
            mutated);

        try
        {
            await WaitForSignalAsync(process, ready);
            using var observer = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journalPath);

            var live = await observer.GetJournalAsync();
            live.Should().ContainSingle().Which.State.Should().Be(UndoEntryState.Pending);
            await observer.ClearAsync();
            (await observer.GetJournalAsync()).Should().ContainSingle()
                .Which.State.Should().Be(UndoEntryState.Pending);

            await File.WriteAllTextAsync(proceed, "continue");
            await WaitForSignalAsync(process, mutated);
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();

            var recovered = await observer.GetJournalAsync();
            recovered.Should().ContainSingle().Which.State.Should().Be(
                UndoEntryState.Committed);
            var result = await observer.UndoSessionAsync(sessionId);
            result.SucceededCount.Should().Be(1);
            (await File.ReadAllTextAsync(source)).Should().Be("process-owned");
            File.Exists(destination).Should().BeFalse();
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }

            process.Dispose();
        }
    }

    private static Process StartProbe(
        string dotnetHost,
        string probePath,
        string journalPath,
        string source,
        string destination,
        Guid sessionId,
        string ready,
        string proceed,
        string mutated)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = dotnetHost,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(probePath);
        startInfo.ArgumentList.Add(journalPath);
        startInfo.ArgumentList.Add(source);
        startInfo.ArgumentList.Add(destination);
        startInfo.ArgumentList.Add(sessionId.ToString());
        startInfo.ArgumentList.Add(ready);
        startInfo.ArgumentList.Add(proceed);
        startInfo.ArgumentList.Add(mutated);
        return Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start undo journal probe.");
    }

    private static async Task WaitForSignalAsync(Process process, string path)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!File.Exists(path))
        {
            if (process.HasExited)
            {
                var error = await process.StandardError.ReadToEndAsync();
                throw new InvalidOperationException(
                    $"Undo journal probe exited {process.ExitCode}: {error}");
            }

            await Task.Delay(10, timeout.Token);
        }
    }
}
