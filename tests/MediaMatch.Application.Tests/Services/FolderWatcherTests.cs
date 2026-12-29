using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Tests.Services;

public sealed class FolderWatcherTests : IDisposable
{
    private static readonly IReadOnlyDictionary<string, long?> None = new Dictionary<string, long?>();

    private readonly string _root = Directory.CreateTempSubdirectory("mediamatch_watch_").FullName;
    private readonly string _folder;
    private readonly string _statePath;
    private readonly Clock _clock = new();
    private FolderWatcher _watcher;

    public FolderWatcherTests()
    {
        _folder = Directory.CreateDirectory(Path.Combine(_root, "downloads")).FullName;
        _statePath = Path.Combine(_root, "data", "folder-watch.json");
        _watcher = new FolderWatcher(_statePath, _clock);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Scan_FilesFromBeforeWatching_AreNeverNew()
    {
        Write("Old.mkv");

        LookFor(TimeSpan.FromMinutes(5)).Should().BeEmpty();
    }

    [Fact]
    public void Scan_NewFile_IsReadyOnlyAfterItStayedTheSame()
    {
        Look();
        var path = Write("sub/New.mkv");
        Write("sub/notes.txt");

        Look().Should().BeEmpty("it was seen for the first time");
        Look().Should().BeEmpty("it has been the same for 30 seconds");
        Look().Should().ContainSingle().Which.Should().Match<WatchedFile>(
            file => file.Path == path && file.Length == 4 && !file.NeedsReview);
        Look().Should().ContainSingle("it waits until it is handled");
    }

    [Fact]
    public void Scan_GrowingFile_StartsOver()
    {
        Look();
        Write("New.mkv", "1");
        Look();
        Look();
        Write("New.mkv", "12");

        Look().Should().BeEmpty();
        Look().Should().BeEmpty();
        Look().Should().ContainSingle();
    }

    [Theory]
    [InlineData("New.mkv.part")]
    [InlineData("New.part")]
    [InlineData("New.mkv.aria2")]
    [InlineData("New.mkv.crdownload")]
    [InlineData("New.mkv.!qB")]
    public void Scan_PartialMarkerBesideTheFile_KeepsWaiting(string marker)
    {
        Look();
        Write("New.mkv");
        var partial = Write(marker);
        LookFor(TimeSpan.FromMinutes(10)).Should().BeEmpty();

        File.Delete(partial);

        LookFor(FolderWatcher.SettleTime + FolderWatcher.ScanInterval).Should().ContainSingle();
    }

    [Theory]
    [InlineData("_UNPACK_New/New.mkv")]
    [InlineData("_FAILED_New/New.mkv")]
    [InlineData("New/Sample/New.mkv")]
    [InlineData("New/new-sample.mkv")]
    [InlineData("New.mkv.crdownload")]
    public void Scan_UnpackingSampleAndPartialFiles_AreIgnored(string name)
    {
        Look();
        Write(name);

        LookFor(TimeSpan.FromMinutes(5)).Should().BeEmpty();
    }

    [Fact]
    public void Scan_EmptyFile_KeepsWaiting()
    {
        Look();
        Write("New.mkv", string.Empty);

        LookFor(TimeSpan.FromMinutes(5)).Should().BeEmpty();
    }

    [Fact]
    public void Scan_FileOpenForWriting_KeepsWaiting()
    {
        Look();
        var path = Write("New.mkv");
        using (new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            // Other systems let two programs open a file this way without telling them.
            if (OperatingSystem.IsWindows())
                LookFor(TimeSpan.FromMinutes(5)).Should().BeEmpty();
        }

        LookFor(FolderWatcher.SettleTime + FolderWatcher.ScanInterval).Should().ContainSingle();
    }

    [Fact]
    public void Scan_ReservedButUnfilledSpace_NeedsReview()
    {
        Look();
        var content = new byte[1_000_000];
        Array.Fill(content, (byte)1, 0, 600_000);
        File.WriteAllBytes(Path.Combine(_folder, "New.mkv"), content);

        LookFor(TimeSpan.FromMinutes(2)).Should().ContainSingle().Which.NeedsReview.Should().BeTrue();
    }

    [Fact]
    public void Scan_TimeAsleep_DoesNotCount()
    {
        Look();
        Write("New.mkv");
        Look();
        Look();
        _clock.Now += TimeSpan.FromHours(8);

        Look().Should().BeEmpty("the download may only have paused with the computer");
        Look().Should().BeEmpty();
        Look().Should().ContainSingle();
    }

    [Fact]
    public void Scan_DisconnectedDrive_ContinuesWhenItIsBack()
    {
        Write("Old.mkv");
        Look();
        Write("New.mkv");
        LookFor(TimeSpan.FromMinutes(2)).Should().ContainSingle();
        var away = _folder + "-away";
        Directory.Move(_folder, away);

        var scan = _watcher.Scan(_folder, None);
        scan.IsAvailable.Should().BeFalse();
        scan.Files.Should().BeEmpty();

        Directory.Move(away, _folder);
        Look().Should().BeEmpty("a download may have been cut off");
        LookFor(TimeSpan.FromMinutes(2)).Should().ContainSingle().Which.Path.Should().EndWith("New.mkv");
    }

    [Fact]
    public void Scan_AfterRestart_KnowsHandledFilesAndFindsNewOnes()
    {
        Look();
        Write("Handled.mkv");
        Write("Waiting.mkv");
        _watcher.MarkHandled(LookFor(TimeSpan.FromMinutes(2)).Where(file => file.Path.EndsWith("Handled.mkv")));
        Restart();
        Write("While closed.mkv");

        LookFor(TimeSpan.FromMinutes(2)).Select(file => Path.GetFileName(file.Path))
            .Should().BeEquivalentTo("Waiting.mkv", "While closed.mkv");
    }

    [Fact]
    public void Scan_HandledFileChanges_NeedsReview()
    {
        Look();
        Write("New.mkv");
        _watcher.MarkHandled(LookFor(TimeSpan.FromMinutes(2)));
        LookFor(TimeSpan.FromMinutes(2)).Should().BeEmpty();

        Write("New.mkv", "a better version");

        LookFor(TimeSpan.FromMinutes(2)).Should().ContainSingle().Which.NeedsReview.Should().BeTrue();
    }

    [Fact]
    public void Scan_DamagedState_StartsOver()
    {
        Look();
        File.WriteAllText(_statePath, "{ damaged");
        Write("New.mkv");
        _watcher = new FolderWatcher(_statePath, _clock);

        LookFor(TimeSpan.FromMinutes(2)).Should().BeEmpty();
    }

    [Fact]
    public void Scan_OtherFolder_StartsOver()
    {
        Look();
        var other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        File.WriteAllText(Path.Combine(other, "Old.mkv"), "data");

        for (var look = 0; look < 5; look++)
        {
            _clock.Now += FolderWatcher.ScanInterval;
            _watcher.Scan(other, None).Files.Should().BeEmpty();
        }
    }

    [Fact]
    public void Reset_FilesThatArrivedMeanwhile_AreNotNew()
    {
        Look();
        _watcher.Reset();
        Write("While off.mkv");

        LookFor(TimeSpan.FromMinutes(2)).Should().BeEmpty();
    }

    [Fact]
    public void GetRenamedPaths_OwnRenamesAndReverts_AreNotNew()
    {
        Look();
        var renamed = Write("Movie (2020).mkv");
        var reverted = Write("Reverted.mkv");
        var downloadedAgain = Write("movie.2020.mkv", "a longer file");
        var replaced = Write("Replaced.mkv", "another file");
        var journal = FolderWatcher.GetRenamedPaths(
        [
            new UndoEntry(downloadedAgain, Path.Combine(_folder, ".", Path.GetFileName(renamed)), _clock.Now, MediaType.Movie, DestinationLength: 4),
            new UndoEntry(reverted, "elsewhere.mkv", _clock.Now, MediaType.Movie, DestinationLength: 4,
                State: UndoEntryState.Undone),
            new UndoEntry("old.mkv", replaced, _clock.Now, MediaType.Movie, DestinationLength: 4)
        ]);

        LookFor(TimeSpan.FromMinutes(2), journal).Select(file => Path.GetFileName(file.Path))
            .Should().BeEquivalentTo("movie.2020.mkv", "Replaced.mkv");
    }

    [Fact]
    public void IsStillFinished_ChangedOrPartial_IsFalse()
    {
        Look();
        var path = Write("New.mkv");
        var file = LookFor(TimeSpan.FromMinutes(2)).Single();
        FolderWatcher.IsStillFinished(file).Should().BeTrue();

        var partial = Write("New.mkv.part");
        FolderWatcher.IsStillFinished(file).Should().BeFalse();

        File.Delete(partial);
        File.AppendAllText(path, "more");
        FolderWatcher.IsStillFinished(file).Should().BeFalse();
        File.Delete(path);
        FolderWatcher.IsStillFinished(file).Should().BeFalse();
    }

    private string Write(string name, string content = "data")
    {
        var path = Path.Combine(_folder, name.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private void Restart()
    {
        _watcher = new FolderWatcher(_statePath, _clock);
        _clock.Now += TimeSpan.FromHours(1);
    }

    private IReadOnlyList<WatchedFile> Look(IReadOnlyDictionary<string, long?>? renamed = null)
    {
        _clock.Now += FolderWatcher.ScanInterval;
        var scan = _watcher.Scan(_folder, renamed ?? None);
        scan.IsAvailable.Should().BeTrue();
        return scan.Files;
    }

    private IReadOnlyList<WatchedFile> LookFor(
        TimeSpan duration, IReadOnlyDictionary<string, long?>? renamed = null)
    {
        IReadOnlyList<WatchedFile> files = [];
        for (var end = _clock.Now + duration; _clock.Now <= end;)
            files = Look(renamed);
        return files;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
