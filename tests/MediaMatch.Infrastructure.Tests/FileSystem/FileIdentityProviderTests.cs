using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.FileSystem;
using Moq;
using Xunit;

namespace MediaMatch.Infrastructure.Tests.FileSystem;

[SupportedOSPlatform("windows")]
public sealed class FileIdentityProviderTests
{
    [WindowsJunctionFact]
    public void DirectoryJunctionAlias_IsSameFile()
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch-identity-junction-");
        try
        {
            var targetDirectory = Directory.CreateDirectory(
                Path.Combine(root.FullName, "LongIdentityTargetDirectory"));
            var filePath = Path.Combine(targetDirectory.FullName, "identity.mkv");
            File.WriteAllText(filePath, "junction");
            var junctionPath = Path.Combine(root.FullName, "junction");
            CreateJunction(junctionPath, targetDirectory.FullName);
            var aliasPath = Path.Combine(junctionPath, "identity.mkv");
            var provider = new FileIdentityProvider();

            provider.AreSameFile(filePath, aliasPath).Should().BeTrue();
            FileOrganizationNoOp.IsSameFileDestination(
                filePath,
                aliasPath,
                RenameAction.Copy,
                provider).Should().BeTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [WindowsSymlinkFact]
    public void SymlinkAlias_IsSameFile()
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch-identity-symlink-");
        try
        {
            var filePath = Path.Combine(root.FullName, "identity.mkv");
            File.WriteAllText(filePath, "symlink");
            var linkPath = Path.Combine(root.FullName, "identity-link.mkv");
            File.CreateSymbolicLink(linkPath, filePath);
            var provider = new FileIdentityProvider();

            provider.AreSameFile(filePath, linkPath).Should().BeTrue();
            FileOrganizationNoOp.IsSameFileDestination(
                filePath,
                linkPath,
                RenameAction.Symlink,
                provider).Should().BeFalse();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [WindowsAdminShareFact]
    public void DriveLetterAndUncAlias_IsSameFile()
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch-identity-unc-");
        try
        {
            var filePath = Path.Combine(root.FullName, "identity.mkv");
            File.WriteAllText(filePath, "unc");
            var uncPath = ToAdminSharePath(filePath);
            var provider = new FileIdentityProvider();

            File.Exists(uncPath).Should().BeTrue(
                "the capability probe verified that the loopback admin share is available");
            provider.AreSameFile(filePath, uncPath).Should().BeTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [WindowsShortNameFact]
    public void EightDotThreeAlias_IsSameFile()
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch-identity-short-");
        try
        {
            var directory = Directory.CreateDirectory(
                Path.Combine(root.FullName, "LongIdentityDirectoryName"));
            var filePath = Path.Combine(directory.FullName, "LongIdentityFileName.mkv");
            File.WriteAllText(filePath, "short");
            var shortPath = GetShortPath(filePath);
            var provider = new FileIdentityProvider();

            shortPath.Should().NotBe(filePath);
            provider.AreSameFile(filePath, shortPath).Should().BeTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [WindowsFact]
    public void HardLinkAlias_IsSameFile()
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch-identity-hardlink-");
        try
        {
            var filePath = Path.Combine(root.FullName, "identity.mkv");
            File.WriteAllText(filePath, "hardlink");
            var hardLinkPath = Path.Combine(root.FullName, "identity-hardlink.mkv");
            File.CreateHardLink(hardLinkPath, filePath);
            var provider = new FileIdentityProvider();

            provider.AreSameFile(filePath, hardLinkPath).Should().BeTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [WindowsFact]
    public async Task Batch_Hardlink_WithAndWithoutIdentityProvider_CountsSuccess()
    {
        foreach (var useIdentityProvider in new[] { false, true })
        {
            var root = Directory.CreateTempSubdirectory(
                $"MediaMatch-identity-batch-{useIdentityProvider}-");
            try
            {
                var source = Path.Combine(root.FullName, "identity.mkv");
                var destination = Path.Combine(root.FullName, "identity-link.mkv");
                var journalPath = Path.Combine(root.FullName, "undo.json");
                await File.WriteAllTextAsync(source, "hardlink");
                var fileSystem = new PhysicalFileSystem(new HardLinkHandler());
                var provider = useIdentityProvider ? new FileIdentityProvider() : null;
                using var undo = new UndoService(
                    fileSystem,
                    journalPath: journalPath,
                    fileIdentityProvider: provider);
                var organization = new FileOrganizationService(
                    Mock.Of<IRenamePreviewService>(),
                    fileSystem,
                    undoJournal: undo,
                    fileIdentityProvider: provider);
                var batch = new BatchOperationService(
                    organization,
                    undoService: undo,
                    fileIdentityProvider: provider);
                var plan = new FileOrganizationPlan(
                    Guid.NewGuid(),
                    root.FullName,
                    RenameAction.Hardlink,
                    [
                        new FileOrganizationResult(
                            source,
                            destination,
                            1,
                            MediaType.Movie,
                            [],
                            true)
                    ]);

                var result = await batch.ExecuteAsync(plan);

                result.CompletedCount.Should().Be(
                    1,
                    "the identity provider does not change successful hardlink semantics");
                result.FailedCount.Should().Be(0);
                result.Files.Should().ContainSingle()
                    .Which.Status.Should().Be(BatchFileStatus.Success);
                (await undo.GetJournalAsync()).Should().ContainSingle()
                    .Which.State.Should().Be(UndoEntryState.Committed);
                new FileIdentityProvider().AreSameFile(source, destination).Should().BeTrue();
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }
    }

    [WindowsFact]
    public async Task RecordAsync_Hardlink_JournalsCommittedEntry()
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch-identity-record-link-");
        try
        {
            var source = Path.Combine(root.FullName, "identity.mkv");
            var destination = Path.Combine(root.FullName, "identity-link.mkv");
            await File.WriteAllTextAsync(source, "hardlink");
            File.CreateHardLink(destination, source);
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: Path.Combine(root.FullName, "undo.json"),
                fileIdentityProvider: new FileIdentityProvider());

            await undo.RecordAsync(
            [
                new UndoEntry(
                    source,
                    destination,
                    DateTimeOffset.UtcNow,
                    MediaType.Movie,
                    Action: RenameAction.Hardlink)
            ]);

            (await undo.GetJournalAsync()).Should().ContainSingle()
                .Which.Action.Should().Be(RenameAction.Hardlink);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [WindowsFact]
    public Task UndoSessionAsync_CommittedHardlink_RemovesLinkAndPreservesSource() =>
        UndoCommittedLinkAsync(RenameAction.Hardlink);

    [WindowsSymlinkFact]
    public Task UndoSessionAsync_CommittedSymlink_RemovesLinkAndPreservesSource() =>
        UndoCommittedLinkAsync(RenameAction.Symlink);

    [WindowsFact]
    public void DifferentFilesWithMatchingMetadata_AreDifferentFiles()
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch-identity-different-");
        try
        {
            var left = Path.Combine(root.FullName, "left.mkv");
            var right = Path.Combine(root.FullName, "right.mkv");
            File.WriteAllText(left, "same");
            File.Copy(left, right);
            File.SetCreationTimeUtc(right, File.GetCreationTimeUtc(left));
            File.SetLastWriteTimeUtc(right, File.GetLastWriteTimeUtc(left));
            var provider = new FileIdentityProvider();

            provider.AreSameFile(left, right).Should().BeFalse();
            FileOrganizationNoOp.IsSameFileDestination(
                left,
                right,
                RenameAction.Copy,
                provider).Should().BeFalse();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [WindowsFact]
    public void MissingPath_DoesNotQueryIdentityAndUsesNormalizedFallback()
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch-identity-fallback-");
        try
        {
            var left = Path.Combine(root.FullName, "missing.mkv");
            var right = Path.Combine(root.FullName, "MISSING.MKV");
            var provider = new TrackingIdentityProvider();

            FileOrganizationNoOp.IsSameFileDestination(
                left,
                right,
                RenameAction.Copy,
                provider).Should().BeTrue();
            provider.WasCalled.Should().BeFalse();
            provider.AreSameFile(left, right).Should().BeNull();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [WindowsFact]
    public void IdentityProviderFailure_DoesNotThrowAndUsesNormalizedFallback()
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch-identity-failure-");
        try
        {
            var left = Path.Combine(root.FullName, "left.mkv");
            var right = Path.Combine(root.FullName, "right.mkv");
            File.WriteAllText(left, "left");
            File.WriteAllText(right, "right");
            var act = () => FileOrganizationNoOp.IsSameFileDestination(
                left,
                right,
                RenameAction.Copy,
                new ThrowingIdentityProvider());

            act.Should().NotThrow().Which.Should().BeFalse();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [WindowsFact]
    public async Task UndoService_SelectedJunctionAliasRefusesAndPreservesFile()
        => await UndoServiceJunctionAliasRefusesAndPreservesFileAsync(selectedScope: true);

    [WindowsFact]
    public async Task UndoService_WholeSessionJunctionAliasRefusesAndPreservesFile()
        => await UndoServiceJunctionAliasRefusesAndPreservesFileAsync(selectedScope: false);

    private static async Task UndoServiceJunctionAliasRefusesAndPreservesFileAsync(
        bool selectedScope)
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch-identity-undo-");
        try
        {
            var targetDirectory = Directory.CreateDirectory(
                Path.Combine(root.FullName, "target"));
            var source = Path.Combine(targetDirectory.FullName, "identity.mkv");
            await File.WriteAllTextAsync(source, "keep");
            var junction = Path.Combine(root.FullName, "junction");
            CreateJunction(junction, targetDirectory.FullName);
            var destination = Path.Combine(junction, "identity.mkv");
            var info = new FileInfo(source);
            var sessionId = Guid.NewGuid();
            var entry = new UndoEntry(
                source,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                EntryId: Guid.NewGuid(),
                SessionId: sessionId,
                Action: RenameAction.Copy,
                DestinationLength: info.Length,
                DestinationCreationTimeUtc: info.CreationTimeUtc,
                DestinationLastWriteTimeUtc: info.LastWriteTimeUtc,
                State: UndoEntryState.Committed);
            var journal = Path.Combine(root.FullName, "undo.json");
            await File.WriteAllTextAsync(
                journal,
                JsonSerializer.Serialize(
                    new List<UndoEntry> { entry },
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            var provider = new FileIdentityProvider();
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journal,
                fileIdentityProvider: provider);

            var result = selectedScope
                ? await undo.UndoSessionAsync(sessionId, [entry.EntryId])
                : await undo.UndoSessionAsync(sessionId);

            result.SucceededCount.Should().Be(0);
            result.Entries.Should().ContainSingle().Which.Reason
                .Should().Contain("same file");
            (await File.ReadAllTextAsync(source)).Should().Be("keep");
            File.Exists(destination).Should().BeTrue();
            (await undo.GetJournalAsync()).Should().ContainSingle()
                .Which.State.Should().Be(UndoEntryState.Failed);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [WindowsFact]
    public void CaseOnlyMoveAndTest_RemainMutationsWithIdentityProvider()
    {
        var root = Directory.CreateTempSubdirectory("MediaMatch-identity-case-");
        try
        {
            var source = Path.Combine(root.FullName, "identity.mkv");
            File.WriteAllText(source, "case");
            var destination = Path.Combine(root.FullName, "IDENTITY.MKV");
            var provider = new FileIdentityProvider();

            FileOrganizationNoOp.IsSameFileDestination(
                source,
                destination,
                RenameAction.Move,
                provider).Should().BeFalse();
            FileOrganizationNoOp.IsSameFileDestination(
                source,
                destination,
                RenameAction.Test,
                provider).Should().BeFalse();
            FileOrganizationNoOp.IsSameFileDestination(
                source,
                destination,
                RenameAction.Copy,
                provider).Should().BeTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static async Task UndoCommittedLinkAsync(RenameAction action)
    {
        var root = Directory.CreateTempSubdirectory(
            $"MediaMatch-identity-undo-{action}-");
        try
        {
            var source = Path.Combine(root.FullName, "identity.mkv");
            var destination = Path.Combine(root.FullName, "identity-link.mkv");
            await File.WriteAllTextAsync(source, "keep");
            if (action == RenameAction.Hardlink)
                File.CreateHardLink(destination, source);
            else
                File.CreateSymbolicLink(destination, source);

            var identity = new FileInfo(destination);
            var sessionId = Guid.NewGuid();
            var entry = new UndoEntry(
                source,
                destination,
                DateTimeOffset.UtcNow,
                MediaType.Movie,
                EntryId: Guid.NewGuid(),
                SessionId: sessionId,
                Action: action,
                DestinationLength: identity.Length,
                DestinationCreationTimeUtc: identity.CreationTimeUtc,
                DestinationLastWriteTimeUtc: identity.LastWriteTimeUtc,
                State: UndoEntryState.Committed);
            var journal = Path.Combine(root.FullName, "undo.json");
            await File.WriteAllTextAsync(
                journal,
                JsonSerializer.Serialize(
                    new List<UndoEntry> { entry },
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            using var undo = new UndoService(
                new PhysicalFileSystem(),
                journalPath: journal,
                fileIdentityProvider: new FileIdentityProvider());

            var result = await undo.UndoSessionAsync(sessionId);

            result.SucceededCount.Should().Be(1);
            result.Entries.Should().ContainSingle().Which.Success.Should().BeTrue();
            (await File.ReadAllTextAsync(source)).Should().Be("keep");
            File.Exists(destination).Should().BeFalse();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    internal static void CreateJunction(string junction, string target)
    {
        var startInfo = new ProcessStartInfo("cmd.exe")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("/d");
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(junction);
        startInfo.ArgumentList.Add(target);
        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        process.ExitCode.Should().Be(0, $"junction creation failed: {output}{error}");
    }

    internal static string ToAdminSharePath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return $"\\\\localhost\\{fullPath[0]}$\\{fullPath[3..]}";
    }

    internal static string GetShortPath(string path) =>
        WindowsShortPath.Get(path);

    private sealed class TrackingIdentityProvider : IFileIdentityProvider
    {
        public bool WasCalled { get; private set; }

        public bool? AreSameFile(string left, string right)
        {
            WasCalled = true;
            return null;
        }
    }

    private sealed class ThrowingIdentityProvider : IFileIdentityProvider
    {
        public bool? AreSameFile(string left, string right) =>
            throw new IOException("Injected identity failure.");
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Windows file identity is only available on Windows.";
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class WindowsJunctionFactAttribute : FactAttribute
{
    public WindowsJunctionFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Directory junctions require Windows.";
            return;
        }

        var root = Directory.CreateTempSubdirectory("MediaMatch-junction-probe-");
        try
        {
            var target = Directory.CreateDirectory(Path.Combine(root.FullName, "target"));
            var junction = Path.Combine(root.FullName, "junction");
            FileIdentityProviderTests.CreateJunction(junction, target.FullName);
        }
        catch (Exception exception)
        {
            Skip = $"The host cannot create a directory junction: {exception.Message}";
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class WindowsSymlinkFactAttribute : FactAttribute
{
    public WindowsSymlinkFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "The Windows symlink identity test requires Windows.";
            return;
        }

        var root = Directory.CreateTempSubdirectory("MediaMatch-identity-symlink-probe-");
        try
        {
            var target = Path.Combine(root.FullName, "target");
            var link = Path.Combine(root.FullName, "link");
            File.WriteAllText(target, "probe");
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception exception)
        {
            Skip = $"The host cannot create a symbolic link: {exception.Message}";
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class WindowsAdminShareFactAttribute : FactAttribute
{
    public WindowsAdminShareFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "UNC admin-share alias testing requires Windows.";
            return;
        }

        try
        {
            var path = Path.GetFullPath(Path.GetTempPath());
            if (path.Length < 4 || path[1] != ':' || !Directory.Exists(
                    FileIdentityProviderTests.ToAdminSharePath(path)))
            {
                Skip =
                    "The loopback drive admin share (for example, \\\\localhost\\C$) is unavailable.";
            }
        }
        catch (Exception exception)
        {
            Skip = $"The loopback drive admin share is unavailable: {exception.Message}";
        }
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class WindowsShortNameFactAttribute : FactAttribute
{
    public WindowsShortNameFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "8.3 short-name alias testing requires Windows.";
            return;
        }

        var root = Directory.CreateTempSubdirectory("MediaMatch-short-name-probe-");
        try
        {
            var path = Path.Combine(root.FullName, "LongIdentityProbeFileName.mkv");
            File.WriteAllText(path, "probe");
            var shortPath = WindowsShortPath.Get(path);
            if (string.Equals(
                    Path.GetFullPath(path),
                    Path.GetFullPath(shortPath),
                    StringComparison.OrdinalIgnoreCase) ||
                !shortPath.Contains('~', StringComparison.Ordinal))
            {
                Skip = "8.3 short-name creation is disabled for the temporary volume.";
            }
        }
        catch (Exception exception)
        {
            Skip = $"An 8.3 short-name alias is unavailable: {exception.Message}";
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}

internal static partial class WindowsShortPath
{
    public static string Get(string path)
    {
        var buffer = new char[512];
        var length = NativeMethods.GetShortPathName(path, buffer, (uint)buffer.Length);
        if (length == 0)
            throw new IOException(
                $"GetShortPathNameW failed with error {Marshal.GetLastWin32Error()}.");

        if (length >= buffer.Length)
            throw new PathTooLongException("The 8.3 path did not fit the probe buffer.");

        return new string(buffer, 0, (int)length);
    }

    private static partial class NativeMethods
    {
        [LibraryImport(
            "kernel32.dll",
            EntryPoint = "GetShortPathNameW",
            SetLastError = true,
            StringMarshalling = StringMarshalling.Utf16)]
        internal static partial uint GetShortPathName(
            string longPath,
            [Out] char[] shortPath,
            uint bufferLength);
    }
}
