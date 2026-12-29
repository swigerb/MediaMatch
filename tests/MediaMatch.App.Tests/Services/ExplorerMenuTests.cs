using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using Microsoft.Win32;
using Moq;

namespace MediaMatch.App.Tests.Services;

public sealed class ExplorerMenuTests
{
    [Fact]
    public void EnableAndDisable_CurrentUser_RegisterAndRemoveEverything()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fixture = new Fixture();
        var menu = fixture.Create("installed.exe");
        menu.IsEnabled.Should().BeFalse();

        menu.Enable();

        menu.IsEnabled.Should().BeTrue();
        fixture.Dlls().Should().ContainSingle();
        fixture.Create("other.exe").IsEnabled.Should().BeFalse("the menu opens a different copy of the app");

        File.WriteAllText(fixture.SourceDll, "newer build");
        menu.OnInstalledOrUpdated();
        menu.IsEnabled.Should().BeTrue();
        fixture.Dlls().Should().ContainSingle().Which.Should().Match<string>(path => File.ReadAllText(path) == "newer build");

        menu.Disable();
        menu.IsEnabled.Should().BeFalse();
        Directory.Exists(fixture.DllDirectory).Should().BeFalse();
    }

    [Fact]
    public void OnInstalledOrUpdated_TurnedOffInSettings_StaysOffUntilUninstall()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fixture = new Fixture();
        var menu = fixture.Create("installed.exe");
        menu.OnInstalledOrUpdated();
        menu.Disable();

        menu.OnInstalledOrUpdated();
        menu.IsEnabled.Should().BeFalse();

        menu.OnUninstalling();
        menu.OnInstalledOrUpdated();
        menu.IsEnabled.Should().BeTrue("a new installation starts with the menu on");
    }

    [Fact]
    public void OnUninstalling_AnotherCopyOwnsTheMenu_KeepsIt()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fixture = new Fixture();
        var installed = fixture.Create("installed.exe");
        var portable = fixture.Create("portable.exe");
        installed.OnInstalledOrUpdated();
        portable.Enable();

        installed.OnUninstalling();

        portable.IsEnabled.Should().BeTrue();
    }

    [Fact]
    public void OnUpdated_PortableCopy_RefreshesOnlyAMenuThatWasTurnedOn()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fixture = new Fixture();
        var portable = fixture.Create("portable.exe");
        portable.OnUpdated(isPortable: true);
        portable.IsEnabled.Should().BeFalse("nobody turned the menu on");

        portable.Enable();
        File.WriteAllText(fixture.SourceDll, "newer build");
        portable.OnUpdated(isPortable: true);
        fixture.Dlls().Should().ContainSingle().Which.Should().Match<string>(path => File.ReadAllText(path) == "newer build");

        var installed = fixture.Create("installed.exe");
        installed.OnUpdated(isPortable: false);
        installed.IsEnabled.Should().BeTrue();
    }

    [Fact]
    public void NativeCommand_MatchesTheRegistrarAndTheAppTranslations()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(root, "src", "MediaMatch.ShellExtension", "ExplorerCommand.cpp"));
#pragma warning disable CA1416 // Constants only
        source.Should().Contain($"#define EXPLORER_COMMAND_ID \"{ExplorerMenu.ClassId.Trim('{', '}')}\"");
#pragma warning restore CA1416
        var native = Regex.Unescape(source);
        foreach (var file in Directory.GetFiles(
                     Path.Combine(root, "src", "MediaMatch.App", "Strings"), "*.resw", SearchOption.AllDirectories))
        {
            var strings = XDocument.Load(file).Root!.Elements("data")
                .ToDictionary(item => item.Attribute("name")!.Value, item => item.Element("value")!.Value);
            native.Should().Contain($"L\"{strings["ExplorerTitle"]}\"", file);
            native.Should().Contain($"L\"{strings["ExplorerTip"]}\"", file);
        }
    }

    [Fact]
    public void Settings_Switch_ChangesTheMenuAndShowsTheRealStateAfterAFailure()
    {
        var menu = new Mock<IExplorerMenu>();
        menu.SetupGet(item => item.IsAvailable).Returns(true);
        var viewModel = CreateSettings(menu.Object);
        viewModel.ShowsExplorerMenu.Should().BeTrue();
        viewModel.ExplorerMenuEnabled.Should().BeFalse();
        menu.Verify(item => item.Disable(), Times.Never);

        viewModel.ExplorerMenuEnabled = true;
        menu.Verify(item => item.Enable(), Times.Once);
        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Success);

        menu.SetupGet(item => item.IsEnabled).Returns(true);
        menu.Setup(item => item.Disable()).Throws<UnauthorizedAccessException>();
        viewModel.ExplorerMenuEnabled = false;
        viewModel.ExplorerMenuEnabled.Should().BeTrue();
        viewModel.StatusSeverity.Should().Be(SettingsStatusSeverity.Error);
        menu.Verify(item => item.Enable(), Times.Once);
    }

    [Fact]
    public void Settings_BuildWithoutTheMenu_HidesTheSwitch()
    {
        CreateSettings(null).ShowsExplorerMenu.Should().BeFalse();
        CreateSettings(Mock.Of<IExplorerMenu>()).ShowsExplorerMenu.Should().BeFalse();
    }

    private static SettingsViewModel CreateSettings(IExplorerMenu? menu) =>
        new(Mock.Of<ISettingsRepository>(), explorerMenu: menu);

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")))
                return directory.FullName;
        throw new DirectoryNotFoundException("Could not locate MediaMatch.slnx.");
    }

    [SupportedOSPlatform("windows")]
    private sealed class Fixture : IDisposable
    {
        private readonly string _registryRoot = $@"Software\MediaMatch.Tests.{Guid.NewGuid():N}";
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("mediamatch_explorer_menu_");

        public Fixture() => File.WriteAllText(SourceDll, "first build");

        public string SourceDll => Path.Combine(_root.FullName, "source.dll");

        public string DllDirectory => Path.Combine(_root.FullName, "menu");

        public ExplorerMenu Create(string app) =>
            new(Path.Combine(_root.FullName, app), SourceDll, DllDirectory, _registryRoot);

        public string[] Dlls() => Directory.GetFiles(DllDirectory, "*.dll", SearchOption.AllDirectories);

        public void Dispose()
        {
            Registry.CurrentUser.DeleteSubKeyTree(_registryRoot, throwOnMissingSubKey: false);
            _root.Delete(recursive: true);
        }
    }
}
