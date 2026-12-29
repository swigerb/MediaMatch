using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.Tests.Packaging;
using Microsoft.Win32;

namespace MediaMatch.App.Tests.Services;

public sealed class RunKeyStartupTests
{
    [Fact]
    public async Task SetAsync_OnAndOff_ChangesOnlyItsOwnEntry()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var root = $@"Software\MediaMatchTests\{Guid.NewGuid():N}";
        try
        {
            var startup = new RunKeyStartup(@"C:\Apps\MediaMatch.App.exe", root);
            (await startup.GetAsync()).Should().Be(StartupState.Off);
            (await startup.SetAsync(true)).Should().Be(StartupState.On);
            using var run = Registry.CurrentUser.OpenSubKey($@"{root}\Microsoft\Windows\CurrentVersion\Run")!;
            run.GetValue("MediaMatch").Should().Be("\"C:\\Apps\\MediaMatch.App.exe\" --minimized");

            using (var approved = Registry.CurrentUser.CreateSubKey(
                       $@"{root}\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"))
                approved.SetValue("MediaMatch", new byte[] { 3, 0, 0, 0 });
            (await startup.GetAsync()).Should().Be(StartupState.TurnedOffInWindows);

            var other = new RunKeyStartup(@"D:\Portable\MediaMatch.App.exe", root);
            (await other.GetAsync()).Should().Be(StartupState.Off);
            other.Remove();
            run.GetValue("MediaMatch").Should().NotBeNull("it starts another copy of the app");

            (await startup.SetAsync(false)).Should().Be(StartupState.Off);
            run.GetValue("MediaMatch").Should().BeNull();
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void StoreManifest_DeclaresStartupAndNotifications()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "MediaMatch.slnx")) && !File.Exists(Path.Combine(root, "MediaMatch.sln")))
            root = Path.GetDirectoryName(root)!;
        var extensions = ExplorerPackageFixture.Extensions(root);

        var task = Single(extensions, "StartupTask");
        task.Attribute("TaskId")!.Value.Should().Be("MediaMatchStartup");
        task.Attribute("Enabled")!.Value.Should().Be("false", "starting with Windows is the user's choice");
        File.ReadAllText(Path.Combine(root, "src", "MediaMatch.App", "Services", "StoreStartupTask.cs"))
            .Should().Contain("\"MediaMatchStartup\"");

        var server = Single(extensions, "ExeServer");
        server.ElementsAfterSelf().Should().ContainSingle(
            element => element.Name.LocalName == "SurrogateServer", "MakeAppx refuses the other order");
        server.Attribute("Arguments")!.Value.Should().Be("----AppNotificationActivated:");
        Single(server, "Class").Attribute("Id")!.Value.Should().Be(
            Single(extensions, "ToastNotificationActivation").Attribute("ToastActivatorCLSID")!.Value);

        var app = File.ReadAllText(Path.Combine(root, "src", "MediaMatch.App", "App.xaml.cs"));
        app.Should().Contain("argument.StartsWith(\"----AppNotificationActivated\"");
        var check = app[app.IndexOf("private static bool IsStartedByWindows()", StringComparison.Ordinal)..];
        check.IndexOf("if (IsOpenedByNotification())", StringComparison.Ordinal).Should().BeInRange(
            0, check.IndexOf(".GetActivatedEventArgs()", StringComparison.Ordinal),
            "asking first ends the app when a notification opened it");
    }

    private static XElement Single(XElement parent, string name) =>
        parent.Descendants().Single(element => element.Name.LocalName == name);
}
