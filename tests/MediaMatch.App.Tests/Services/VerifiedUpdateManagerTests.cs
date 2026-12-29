using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.App.Services;
using Moq;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace MediaMatch.App.Tests.Services;

public sealed class VerifiedUpdateManagerTests : IDisposable
{
    private static readonly Dictionary<string, string> Payload = new()
    {
        ["MediaMatch.App.dll"] = "app 1.3.1",
        ["Assets/AppIcon.ico"] = "icon",
        ["Media Match_ExecutionStub.exe"] = "stub"
    };

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("mediamatch_update_");

    [Fact]
    public void VerifyPayload_PublishedFiles_Accepts() =>
        Verify(Payload).Should().NotThrow();

    [Theory]
    [InlineData("MediaMatch.App.dll", "app 1.3.0")]
    [InlineData("Assets/AppIcon.ico", null)]
    [InlineData("Extra.dll", "left over from a skipped version")]
    public void VerifyPayload_MixOfVersions_Rejects(string path, string? content)
    {
        var files = new Dictionary<string, string>(Payload);
        if (content is null)
            files.Remove(path);
        else
            files[path] = content;

        Verify(files).Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void ReadPayload_AnotherVersion_Rejects()
    {
        var read = () => VerifiedUpdateManager.ReadPayload(Record("1.3.0"), "1.3.1");

        read.Should().Throw<InvalidDataException>();
    }

    [Theory]
    [InlineData("win-x64", "release-verification.json")]
    [InlineData("win-x64-preview", "release-verification.json")]
    [InlineData("win-arm64", "release-verification.win-arm64.json")]
    public void GetRecordName_Channel_MatchesThePackagingScript(string channel, string expected) =>
        VerifiedUpdateManager.GetRecordName(channel).Should().Be(expected);

    [Fact]
    public async Task DownloadUpdatesAsync_Failure_KeepsTheInstalledPackageForTheNextSmallUpdate()
    {
        var packages = _root.CreateSubdirectory("packages").FullName;
        var installed = Path.Combine(packages, "MediaMatch.Desktop-1.3.0-win-x64-full.nupkg");
        var target = Path.Combine(packages, "MediaMatch.Desktop-1.3.1-win-x64-full.nupkg");
        File.WriteAllText(installed, "installed");
        var source = new Mock<IUpdateSource>();
        source.Setup(s => s.DownloadReleaseEntry(
                It.IsAny<IVelopackLogger>(), It.IsAny<VelopackAsset>(), It.IsAny<string>(),
                It.IsAny<Action<int>>(), It.IsAny<CancellationToken>()))
            .Callback((IVelopackLogger _, VelopackAsset _, string file, Action<int> _, CancellationToken _) =>
                File.WriteAllText(file, "half"))
            .ThrowsAsync(new HttpRequestException("connection lost"));
        var locator = new TestVelopackLocator(
            "MediaMatch.Desktop", "1.3.0", packages, null, _root.FullName, null, "win-x64",
            localPackage: Asset("1.3.0", installed));
        var manager = new VerifiedUpdateManager(source.Object, locator);
        manager.CanUpdate.Should().BeTrue();

        var download = () => manager.DownloadUpdatesAsync(new UpdateInfo(Asset("1.3.1", target), isDowngrade: false));

        await download.Should().ThrowAsync<HttpRequestException>();
        Directory.GetFiles(packages, "*.nupkg*").Should().Equal(installed);
    }

    [Fact]
    public void CanUpdate_ReadOnlyFolder_IsFalse()
    {
        // Velopack then keeps packages in the user's profile and would need administrator rights.
        var locator = new TestVelopackLocator(
            "MediaMatch.Desktop", "1.3.0", Path.Combine(_root.FullName, "profile", "packages"), null,
            Path.Combine(_root.FullName, "Program Files"), null, "win-x64");

        new VerifiedUpdateManager(Mock.Of<IUpdateSource>(), locator).CanUpdate.Should().BeFalse();
    }

    public void Dispose() => _root.Delete(recursive: true);

    private Action Verify(Dictionary<string, string> files)
    {
        var package = Path.Combine(_root.FullName, "update.nupkg");
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            archive.CreateEntry("MediaMatch.Desktop.nuspec");
            foreach (var (path, content) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry("lib/app/" + path).Open());
                writer.Write(content);
            }
        }

        var expected = VerifiedUpdateManager.ReadPayload(Record("1.3.1"), "1.3.1");
        return () => VerifiedUpdateManager.VerifyPayload(package, expected);
    }

    private static byte[] Record(string version) =>
        [.. Encoding.UTF8.Preamble, .. JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            version,
            payloadFiles = Payload.Select(file => new
            {
                path = file.Key,
                sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(file.Value))),
                size = file.Value.Length
            })
        })];

    private static VelopackAsset Asset(string version, string path) => new()
    {
        PackageId = "MediaMatch.Desktop",
        Version = SemanticVersion.Parse(version),
        Type = VelopackAssetType.Full,
        FileName = Path.GetFileName(path)
    };
}
