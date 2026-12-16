using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;

namespace MediaMatch.Application.Tests.ReleaseGate;

public sealed class ThirdPartyLicenseInventoryTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();
    private static readonly string LicenseDirectory =
        Path.Combine(RepositoryRoot, "THIRD_PARTY_LICENSES");

    [Fact]
    public void LicenseInventory_FileSetAndHashes_MatchCommittedArtifacts()
    {
        AssertInventoryIsValid(LicenseDirectory);
    }

    [Fact]
    public void LicenseInventory_OrphanArtifact_FailsGate()
    {
        using var copy = CopyLicenseDirectory();
        AssertInventoryIsValid(copy.Path);

        File.WriteAllText(Path.Combine(copy.Path, "orphan-notice.txt"), "orphan");

        var failure = Record.Exception(() => AssertInventoryIsValid(copy.Path));

        failure.Should().NotBeNull();
    }

    [Fact]
    public void LicenseInventory_ModifiedArtifact_FailsGate()
    {
        using var copy = CopyLicenseDirectory();
        AssertInventoryIsValid(copy.Path);

        var notice = GetInventoryFiles(copy.Path).First();
        var bytes = File.ReadAllBytes(Path.Combine(copy.Path, notice.File));
        bytes[0] ^= 0x01;
        File.WriteAllBytes(Path.Combine(copy.Path, notice.File), bytes);

        var failure = Record.Exception(() => AssertInventoryIsValid(copy.Path));

        failure.Should().NotBeNull();
    }

    [Fact]
    public void LicenseInventory_MissingInventoryEntry_FailsGate()
    {
        using var copy = CopyLicenseDirectory();
        AssertInventoryIsValid(copy.Path);

        var inventoryPath = Path.Combine(copy.Path, "package-inventory.json");
        var inventory = JsonNode.Parse(File.ReadAllText(inventoryPath))!.AsArray();
        var fileNodes = inventory
            .SelectMany(package => package!["files"]!.AsArray())
            .Select(node => node!)
            .GroupBy(node => node["file"]!.GetValue<string>(), StringComparer.Ordinal)
            .First(group => group.Count() == 1)
            .Single();
        fileNodes.Parent!.AsArray().Remove(fileNodes);
        File.WriteAllText(inventoryPath, inventory.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true
        }), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var failure = Record.Exception(() => AssertInventoryIsValid(copy.Path));

        failure.Should().NotBeNull();
    }

    private static void AssertInventoryIsValid(string licenseDirectory)
    {
        Directory.Exists(licenseDirectory).Should().BeTrue(
            "the third-party license directory must exist.");

        var inventoryFiles = GetInventoryFiles(licenseDirectory);
        var expectedFiles = inventoryFiles
            .Select(entry => NormalizeRelativePath(entry.File))
            .ToHashSet(StringComparer.Ordinal);
        var actualFiles = Directory
            .EnumerateFiles(licenseDirectory, "*", SearchOption.AllDirectories)
            .Select(path => NormalizeRelativePath(Path.GetRelativePath(licenseDirectory, path)))
            .Where(path =>
                path is not "package-inventory.json" and not "DIRECT_PACKAGE_POLICY.md")
            .ToHashSet(StringComparer.Ordinal);

        actualFiles.Should().BeEquivalentTo(
            expectedFiles,
            "every committed third-party notice must be represented by the package inventory.");

        actualFiles.Except(expectedFiles, StringComparer.Ordinal).Should().BeEmpty(
            "orphan third-party notices must not exist.");

        foreach (var inventoryFile in inventoryFiles)
        {
            var relativePath = NormalizeRelativePath(inventoryFile.File);
            var path = Path.Combine(
                licenseDirectory,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            File.Exists(path).Should().BeTrue(
                $"the inventory references {relativePath}, which must exist.");

            var actualHash = Convert.ToHexString(
                SHA256.HashData(File.ReadAllBytes(path)));
            actualHash.Should().Be(
                inventoryFile.Sha256,
                $"the committed bytes for {relativePath} must match package-inventory.json.");
        }
    }

    private static IReadOnlyList<InventoryFile> GetInventoryFiles(string licenseDirectory)
    {
        var inventoryPath = Path.Combine(licenseDirectory, "package-inventory.json");
        using var document = JsonDocument.Parse(File.ReadAllText(inventoryPath));
        var files = new List<InventoryFile>();

        foreach (var package in document.RootElement.EnumerateArray())
        {
            foreach (var file in package.GetProperty("files").EnumerateArray())
            {
                files.Add(new InventoryFile(
                    file.GetProperty("file").GetString()!,
                    file.GetProperty("sha256").GetString()!));
            }
        }

        return files;
    }

    private static TemporaryLicenseCopy CopyLicenseDirectory()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            $"MediaMatch-license-inventory-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        foreach (var source in Directory.EnumerateFiles(
                     LicenseDirectory, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(LicenseDirectory, source);
            var destination = Path.Combine(directory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination);
        }

        return new TemporaryLicenseCopy(directory);
    }

    private static string NormalizeRelativePath(string path) =>
        path.Replace('\\', '/');

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var gitMarker = Path.Combine(directory.FullName, ".git");
            if ((Directory.Exists(gitMarker) || File.Exists(gitMarker)) &&
                File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate the MediaMatch repository root.");
    }

    private sealed record InventoryFile(string File, string Sha256);

    private sealed class TemporaryLicenseCopy(string path) : IDisposable
    {
        public string Path { get; } = path;

        public void Dispose() =>
            Directory.Delete(Path, recursive: true);
    }
}
