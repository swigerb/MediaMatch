using System.Diagnostics;
using System.Reflection;
using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.Tests;
using Xunit.Sdk;

namespace MediaMatch.Infrastructure.Tests.Paths;

[Collection("Global diagnostics")]
public sealed class TestProfileIsolationTests
{
    [Fact]
    public void ResolveLinkTarget_JunctionInIntermediateComponent_IsResolvedBeforeOverlapCheck()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var realProfile = Directory.CreateTempSubdirectory(
            "MediaMatch-real-profile-");
        var realCache = Directory.CreateDirectory(
            Path.Combine(realProfile.FullName, "cache"));
        var linkParent = Directory.CreateTempSubdirectory(
            "MediaMatch-link-parent-");
        var linkPath = Path.Combine(linkParent.FullName, "profile-junction");
        try
        {
            CreateJunction(linkPath, realProfile.FullName);

            Action act = () => TestProfileIsolation.ValidateConfiguredPath(
                TestProfileIsolation.SettingsDirectoryVariable,
                Path.Combine(linkPath, "cache"),
                realProfile.FullName);

            act.Should().Throw<InvalidOperationException>()
                .WithMessage(
                    $"*overlaps the real MediaMatch profile '{realProfile.FullName}'*");
            TestProfileIsolation.ResolveLinkTarget(Path.Combine(linkPath, "cache"))
                .Should()
                .Be(realCache.FullName);
        }
        finally
        {
            if (Directory.Exists(linkPath))
                Directory.Delete(linkPath);
            realProfile.Delete(recursive: true);
            linkParent.Delete(recursive: true);
        }
    }

    [SymlinkFact]
    public void ResolveLinkTarget_SymlinkTarget_IsResolvedBeforeOverlapCheck()
    {
        var realProfile = Directory.CreateTempSubdirectory(
            "MediaMatch-real-profile-");
        var linkParent = Directory.CreateTempSubdirectory(
            "MediaMatch-link-parent-");
        var linkPath = Path.Combine(linkParent.FullName, "profile-link");
        try
        {
            Directory.CreateSymbolicLink(linkPath, realProfile.FullName);
            var resolved = TestProfileIsolation.ResolveLinkTarget(linkPath);

            resolved.Should().Be(
                TestProfileIsolation.ResolveLinkTarget(realProfile.FullName));
            Action act = () => TestProfileIsolation.ValidateConfiguredPath(
                TestProfileIsolation.SettingsDirectoryVariable,
                linkPath,
                realProfile.FullName);
            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*overlaps the real MediaMatch profile*");
        }
        finally
        {
            if (Directory.Exists(linkPath))
                Directory.Delete(linkPath);
            realProfile.Delete(recursive: true);
            linkParent.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ResolveLinkTarget_SymlinkPrivilegeDenied_IsReportedSkipped()
    {
        var outputDirectory = Directory.CreateTempSubdirectory(
            "MediaMatch-symlink-skip-");
        var projectPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "MediaMatch.Infrastructure.Tests.csproj"));
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("test");
        startInfo.ArgumentList.Add(projectPath);
        startInfo.ArgumentList.Add("--no-build");
        startInfo.ArgumentList.Add("--no-restore");
        startInfo.ArgumentList.Add("--configuration");
        startInfo.ArgumentList.Add(configuration);
        startInfo.ArgumentList.Add("--filter");
        startInfo.ArgumentList.Add(
            $"FullyQualifiedName={GetType().FullName}.{nameof(ResolveLinkTarget_SymlinkTarget_IsResolvedBeforeOverlapCheck)}");
        startInfo.ArgumentList.Add("--results-directory");
        startInfo.ArgumentList.Add(outputDirectory.FullName);
        startInfo.ArgumentList.Add("--logger");
        startInfo.ArgumentList.Add("trx;LogFileName=forced-symlink-denial.trx");
        startInfo.Environment[SymlinkFactAttribute.ForceDenialVariable] = "1";

        try
        {
            using var child = Process.Start(startInfo);
            child.Should().NotBeNull();
            var output = child!.StandardOutput.ReadToEndAsync();
            var errors = child.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await child.WaitForExitAsync(timeout.Token);
            var diagnostics = $"{await output}{await errors}";

            child.ExitCode.Should().Be(0, diagnostics);
            var trx = XDocument.Load(
                Path.Combine(outputDirectory.FullName, "forced-symlink-denial.trx"));
            var result = trx.Descendants()
                .Single(element =>
                    element.Name.LocalName == "UnitTestResult" &&
                    (string?)element.Attribute("testName") ==
                    $"{GetType().FullName}.{nameof(ResolveLinkTarget_SymlinkTarget_IsResolvedBeforeOverlapCheck)}");
            ((string?)result.Attribute("outcome")).Should().Be(
                "NotExecuted",
                diagnostics);
            trx.ToString(SaveOptions.DisableFormatting).Should().Contain(
                "forced denial probe",
                diagnostics);
        }
        finally
        {
            outputDirectory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ValidateCurrentEnvironment_AfterChangeToRealProfile_Throws()
    {
        var original = Environment.GetEnvironmentVariable(
            TestProfileIsolation.SettingsDirectoryVariable);
        var realProfile = TestProfileIsolation.GetRealProfileDirectories()[0];
        try
        {
            Environment.SetEnvironmentVariable(
                TestProfileIsolation.SettingsDirectoryVariable,
                realProfile);

            Action act = TestProfileIsolation.ValidateCurrentEnvironment;

            act.Should().Throw<InvalidOperationException>();
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                TestProfileIsolation.SettingsDirectoryVariable,
                original);
        }
    }

    [Fact]
    public void ModuleInitializer_CurrentPinnedEnvironment_PassesPerTestValidation()
    {
        Action act = TestProfileIsolation.ValidateCurrentEnvironment;

        act.Should().NotThrow();
    }

    [Fact]
    public void ValidateCurrentEnvironment_ClearedVariable_Throws()
    {
        var original = Environment.GetEnvironmentVariable(
            TestProfileIsolation.SettingsDirectoryVariable);
        try
        {
            Environment.SetEnvironmentVariable(
                TestProfileIsolation.SettingsDirectoryVariable,
                null);

            Action act = TestProfileIsolation.ValidateCurrentEnvironment;

            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*was cleared after test profile initialization*");
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                TestProfileIsolation.SettingsDirectoryVariable,
                original);
        }
    }

    [Fact]
    public void Initialize_UnsafePinnedEnvironment_Throws()
    {
        var original = Environment.GetEnvironmentVariable(
            TestProfileIsolation.SettingsDirectoryVariable);
        var realProfile = TestProfileIsolation.GetRealProfileDirectories()[0];
        try
        {
            Environment.SetEnvironmentVariable(
                TestProfileIsolation.SettingsDirectoryVariable,
                realProfile);

            Action act = TestProfileIsolation.Initialize;

            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*overlaps the real MediaMatch profile*");
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                TestProfileIsolation.SettingsDirectoryVariable,
                original);
        }
    }

    [Fact]
    public void Assembly_InstallsPerTestProfileValidation()
    {
        var attributes = typeof(TestProfileIsolationTests)
            .Assembly
            .GetCustomAttributes<ValidateTestProfileIsolationAttribute>();

        attributes.Should().ContainSingle();
    }

    [Theory]
    [InlineData(TestProfileIsolation.SettingsDirectoryVariable)]
    [InlineData(TestProfileIsolation.LogDirectoryVariable)]
    public void PerTestHook_BeforeAndAfterRejectClearedVariable(string variableName)
    {
        var original = Environment.GetEnvironmentVariable(variableName);
        var hook = new ValidateTestProfileIsolationAttribute();
        var method = typeof(TestProfileIsolationTests).GetMethod(
            nameof(PerTestHook_BeforeAndAfterRejectClearedVariable))!;
        try
        {
            Environment.SetEnvironmentVariable(variableName, null);

            Action before = () => hook.Before(method);
            Action after = () => hook.After(method);

            before.Should().Throw<InvalidOperationException>()
                .WithMessage($"*{variableName} was cleared*");
            after.Should().Throw<InvalidOperationException>()
                .WithMessage($"*{variableName} was cleared*");
        }
        finally
        {
            Environment.SetEnvironmentVariable(variableName, original);
        }
    }

    [Theory]
    [InlineData(TestProfileIsolation.SettingsDirectoryVariable)]
    [InlineData(TestProfileIsolation.LogDirectoryVariable)]
    public void PerTestHook_BeforeAndAfterRejectUnsafeVariable(string variableName)
    {
        var original = Environment.GetEnvironmentVariable(variableName);
        var hook = new ValidateTestProfileIsolationAttribute();
        var method = typeof(TestProfileIsolationTests).GetMethod(
            nameof(PerTestHook_BeforeAndAfterRejectUnsafeVariable))!;
        try
        {
            Environment.SetEnvironmentVariable(
                variableName,
                TestProfileIsolation.GetRealProfileDirectories()[0]);

            Action before = () => hook.Before(method);
            Action after = () => hook.After(method);

            before.Should().Throw<InvalidOperationException>()
                .WithMessage("*overlaps the real MediaMatch profile*");
            after.Should().Throw<InvalidOperationException>()
                .WithMessage("*overlaps the real MediaMatch profile*");
        }
        finally
        {
            Environment.SetEnvironmentVariable(variableName, original);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/home/test/.config")]
    public void GetXdgProfileDirectory_DefaultAndOverride_RoutesExpectedPath(
        string? xdgConfig)
    {
        var expected = string.IsNullOrWhiteSpace(xdgConfig)
            ? Path.Combine("/home/test", ".config", "MediaMatch")
            : Path.Combine(xdgConfig, "MediaMatch");
        TestProfileIsolation.GetXdgProfileDirectory(
                "/home/test",
                xdgConfig)
            .Should().Be(expected);
    }

    [Fact]
    public void GetMacOsProfileDirectory_UsesLibraryApplicationSupport()
    {
        TestProfileIsolation.GetMacOsProfileDirectory("/Users/test")
            .Should().Be(
                Path.Combine(
                    "/Users/test",
                    "Library",
                    "Application Support",
                    "MediaMatch"));
    }

    [Fact]
    public void GetRealProfileDirectories_Windows_IncludesLocalAndEnvironmentProfiles()
    {
        var folders = TestProfileIsolation.GetRealProfileDirectories(
            isWindows: true,
            isMacOs: false,
            @"C:\Users\test",
            @"C:\Users\test\AppData\Local",
            @"D:\AppData\Local",
            xdgConfigHome: null);

        folders.Should().Equal(
            @"C:\Users\test\AppData\Local\MediaMatch",
            @"D:\AppData\Local\MediaMatch");
    }

    [Fact]
    public void GetRealProfileDirectories_MacOs_IncludesLocalAndApplicationSupportProfiles()
    {
        var folders = TestProfileIsolation.GetRealProfileDirectories(
            isWindows: false,
            isMacOs: true,
            "/Users/test",
            "/Users/test/.local/share",
            environmentLocalApplicationData: null,
            xdgConfigHome: null);

        folders.Should().Equal(
            Path.Combine("/Users/test/.local/share", "MediaMatch"),
            Path.Combine(
                "/Users/test",
                "Library",
                "Application Support",
                "MediaMatch"));
    }

    [Fact]
    public void GetRealProfileDirectories_Linux_IncludesLocalAndXdgProfiles()
    {
        var folders = TestProfileIsolation.GetRealProfileDirectories(
            isWindows: false,
            isMacOs: false,
            "/home/test",
            "/home/test/.local/share",
            environmentLocalApplicationData: null,
            "/config");

        folders.Should().Equal(
            Path.Combine("/home/test/.local/share", "MediaMatch"),
            Path.Combine("/config", "MediaMatch"));
    }

    [Fact]
    public void ModuleInitializer_SetsIsolatedMediaMatchTestProfile()
    {
        var settingsDirectory =
            Environment.GetEnvironmentVariable(TestProfileIsolation.SettingsDirectoryVariable);
        var logDirectory =
            Environment.GetEnvironmentVariable(TestProfileIsolation.LogDirectoryVariable);

        settingsDirectory.Should().NotBeNullOrWhiteSpace();
        logDirectory.Should().NotBeNullOrWhiteSpace();
        settingsDirectory.Should().Contain(
            "MediaMatch",
            Exactly.Once());
        logDirectory.Should().Contain(
            "MediaMatch",
            Exactly.Once());
        Path.GetFullPath(settingsDirectory!).Should().NotStartWith(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) +
            Path.DirectorySeparatorChar +
            "MediaMatch");
        Path.GetFullPath(logDirectory!).Should().NotStartWith(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) +
            Path.DirectorySeparatorChar +
            "MediaMatch");
    }

    [Theory]
    [InlineData("")]
    [InlineData("child")]
    public void ValidateConfiguredPath_EqualOrDescendantRealProfile_Throws(string suffix)
    {
        var realProfile = Path.Combine(Path.GetTempPath(), "MediaMatch", "real");
        var configured = string.IsNullOrEmpty(suffix)
            ? realProfile
            : Path.Combine(realProfile, suffix);

        Action act = () => TestProfileIsolation.ValidateConfiguredPath(
            TestProfileIsolation.SettingsDirectoryVariable,
            configured,
            realProfile);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*overlaps the real MediaMatch profile*");
    }

    [Fact]
    public void ValidateConfiguredPath_AncestorOfRealProfile_Throws()
    {
        var parent = Path.Combine(Path.GetTempPath(), "MediaMatch", "parent");
        var realProfile = Path.Combine(parent, "real");

        Action act = () => TestProfileIsolation.ValidateConfiguredPath(
            TestProfileIsolation.LogDirectoryVariable,
            parent,
            realProfile);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ValidateConfiguredPath_UnrelatedTempPath_IsAllowed()
    {
        var realProfile = Path.Combine(Path.GetTempPath(), "MediaMatch", "real");
        var configured = Path.Combine(Path.GetTempPath(), "MediaMatch-tests", "settings");

        Action act = () => TestProfileIsolation.ValidateConfiguredPath(
            TestProfileIsolation.SettingsDirectoryVariable,
            configured,
            realProfile);

        act.Should().NotThrow();
    }

    private static void CreateJunction(string linkPath, string targetPath)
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
        startInfo.ArgumentList.Add(linkPath);
        startInfo.ArgumentList.Add(targetPath);
        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        process.ExitCode.Should().Be(
            0,
            $"junction creation failed: {output}{error}");
    }

}
