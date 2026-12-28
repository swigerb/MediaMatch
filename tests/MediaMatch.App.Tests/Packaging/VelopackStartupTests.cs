using FluentAssertions;
using MediaMatch.Infrastructure.Observability;

namespace MediaMatch.App.Tests.Packaging;

public sealed class VelopackStartupTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Fact]
    public void Program_Main_DispatchesVelopackBeforeApplicationStartup()
    {
        var program = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "src",
            "MediaMatch.App",
            "Program.cs"));
        var mainStart = program.IndexOf(
            "private static int Main(string[] args)", StringComparison.Ordinal);
        var applicationStart = program.IndexOf(
            "private static int RunApplication()", StringComparison.Ordinal);

        mainStart.Should().BeGreaterThanOrEqualTo(0);
        applicationStart.Should().BeGreaterThan(mainStart);
        var main = program[mainStart..applicationStart];
        var dispatch = main.IndexOf(
            "VelopackApp.Build()", StringComparison.Ordinal);
        var continuation = main.IndexOf(
            "VelopackStartup.ContinueAfterDispatch", StringComparison.Ordinal);
        dispatch.Should().BeGreaterThanOrEqualTo(0);
        main[dispatch..continuation].Should().Contain(".Run();")
            .And.Contain("OnAfterInstallFastCallback")
            .And.Contain("OnBeforeUninstallFastCallback");
        continuation.Should().BeGreaterThan(dispatch);
        main.Should().NotContain("SerilogConfig");
        main.Should().NotContain("MediaMatchPaths");
    }

    [Theory]
    [InlineData("--veloapp-install")]
    [InlineData("--veloapp-updated")]
    [InlineData("--veloapp-obsolete")]
    [InlineData("--veloapp-uninstall")]
    public void LifecycleHook_AbsentProfile_RemainsAbsent(string hook)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_velopack_hook_");
        var defaultProfile = Path.Combine(root.FullName, "MediaMatch");

        try
        {
            var exitCode = VelopackStartup.ContinueAfterDispatch(
                [hook, "1.0.0"],
                () =>
                {
                    Directory.CreateDirectory(defaultProfile);
                    File.WriteAllBytes(
                        Path.Combine(defaultProfile, "settings.json"),
                        [1, 2, 3]);
                    return 27;
                });

            exitCode.Should().Be(0);
            Directory.Exists(defaultProfile).Should().BeFalse();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("--veloapp-install")]
    [InlineData("--veloapp-updated")]
    [InlineData("--veloapp-obsolete")]
    [InlineData("--veloapp-uninstall")]
    public void LifecycleHook_SeededProfile_PreservesBytesAndTimestamps(string hook)
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_velopack_seeded_");
        var defaultProfile = Path.Combine(root.FullName, "MediaMatch");
        var sentinel = Path.Combine(defaultProfile, "sentinel.bin");
        var expectedBytes = new byte[] { 9, 8, 7, 6 };
        var expectedTime = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        Directory.CreateDirectory(defaultProfile);
        File.WriteAllBytes(sentinel, expectedBytes);
        File.SetCreationTimeUtc(sentinel, expectedTime);
        File.SetLastWriteTimeUtc(sentinel, expectedTime);
        Directory.SetCreationTimeUtc(defaultProfile, expectedTime);
        Directory.SetLastWriteTimeUtc(defaultProfile, expectedTime);

        try
        {
            var exitCode = VelopackStartup.ContinueAfterDispatch(
                [hook, "1.0.0"],
                () =>
                {
                    File.WriteAllBytes(sentinel, [1]);
                    File.SetLastWriteTimeUtc(sentinel, DateTime.UtcNow);
                    return 27;
                });

            exitCode.Should().Be(0);
            File.ReadAllBytes(sentinel).Should().Equal(expectedBytes);
            File.GetCreationTimeUtc(sentinel).Should().Be(expectedTime);
            File.GetLastWriteTimeUtc(sentinel).Should().Be(expectedTime);
            Directory.GetCreationTimeUtc(defaultProfile).Should().Be(expectedTime);
            Directory.GetLastWriteTimeUtc(defaultProfile).Should().Be(expectedTime);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void NormalLaunch_ContinuesApplicationStartup()
    {
        var startupCalls = 0;

        var exitCode = VelopackStartup.ContinueAfterDispatch(
            [],
            () =>
            {
                startupCalls++;
                return 27;
            });

        exitCode.Should().Be(27);
        startupCalls.Should().Be(1);
    }

    [Fact]
    public void NormalStartupLogging_CreatesMissingLogDirectory()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_velopack_logging_");
        var logDirectory = Path.Combine(root.FullName, "profile", "logs");

        try
        {
            using (var logger = SerilogConfig.CreateConfiguration(
                       enableConsole: false,
                       logDirectory: logDirectory).CreateLogger())
            {
                logger.Information("Normal application startup");
            }

            Directory.Exists(logDirectory).Should().BeTrue();
            Directory.GetFiles(logDirectory, "*.log").Should().ContainSingle();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")) &&
                Directory.Exists(Path.Combine(directory.FullName, "scripts", "release")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the MediaMatch repository root.");
    }
}
