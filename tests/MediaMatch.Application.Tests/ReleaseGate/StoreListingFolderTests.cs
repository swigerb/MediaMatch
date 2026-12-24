using System.Diagnostics;
using FluentAssertions;

namespace MediaMatch.Application.Tests.ReleaseGate;

public sealed class StoreListingFolderTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();
    private static readonly string ValidatorPath =
        Path.Combine(RepositoryRoot, "scripts", "release", "Test-StoreListingFolder.ps1");

    [Fact]
    public void CommittedListingFolders_PassThePartnerCenterImportValidator()
    {
        var folders = FindListingFolders();

        folders.Should().NotBeEmpty("the Store listing import folder ships with the release");
        foreach (var folder in folders)
        {
            var result = RunValidator(folder);
            result.ExitCode.Should().Be(0, "{0}: {1}", folder, result.Output);
            result.Output.Should().Contain("is valid");
        }
    }

    [Fact]
    public void Validator_RejectsMissingCaptionInJapaneseEvenWithEnglishCaption()
    {
        using var copy = ListingCopy.Create(FindListingFolders().Single(path =>
            Path.GetFileName(path) == "MediaMatch-1.1.1-store-listing"));
        copy.ReplaceInCsv("組み込みのコマンド コンソールからスキャンを実行します。", "");

        var result = RunValidator(copy.Folder);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("Missing ja-jp translation for DesktopScreenshotCaption10");
    }

    [Fact]
    public void Validator_RejectsAScreenshotPathThatDoesNotStartWithTheRootFolder()
    {
        using var copy = ListingCopy.Create(FindListingFolders()[0]);
        var rootName = Path.GetFileName(copy.Folder);
        copy.ReplaceInCsv($"{rootName}/screenshots/", "screenshots/");

        var result = RunValidator(copy.Folder);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain($"must be a relative path that begins with '{rootName}/'");
    }

    [Fact]
    public void Validator_RejectsAnImageTheCsvDoesNotReference()
    {
        using var copy = ListingCopy.Create(FindListingFolders()[0]);
        var screenshot = Directory.EnumerateFiles(copy.Folder, "*.png", SearchOption.AllDirectories).First();
        File.Copy(screenshot, Path.Combine(Path.GetDirectoryName(screenshot)!, "unlisted.png"));

        var result = RunValidator(copy.Folder);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("PNG is not referenced by the CSV");
    }

    [Fact]
    public void Validator_RejectsFilesThatPartnerCenterDoesNotImport()
    {
        using var copy = ListingCopy.Create(FindListingFolders()[0]);
        File.WriteAllText(Path.Combine(copy.Folder, "notes.txt"), "not an import asset");

        var result = RunValidator(copy.Folder);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("Only the CSV and PNG assets may be in the import folder");
    }

    private static string[] FindListingFolders()
    {
        var root = Path.Combine(RepositoryRoot, "store-submission", "listing-imports");
        return Directory.Exists(root)
            ? Directory.GetDirectories(root, "MediaMatch-*-store-listing", SearchOption.AllDirectories)
            : [];
    }

    private static (int ExitCode, string Output) RunValidator(string folder)
    {
        var start = new ProcessStartInfo
        {
            FileName = "pwsh",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("-NoLogo");
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-File");
        start.ArgumentList.Add(ValidatorPath);
        start.ArgumentList.Add("-Folder");
        start.ArgumentList.Add(folder);

        using var process = Process.Start(start) ??
            throw new InvalidOperationException("Unable to start pwsh.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout + stderr);
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Unable to find the MediaMatch repository root.");
    }

    private sealed class ListingCopy : IDisposable
    {
        private readonly string _root;

        private ListingCopy(string root, string folder)
        {
            _root = root;
            Folder = folder;
        }

        public string Folder { get; }

        public static ListingCopy Create(string source)
        {
            var root = Path.Combine(Path.GetTempPath(), $"mediamatch-listing-{Guid.NewGuid():N}");
            var folder = Path.Combine(root, Path.GetFileName(source));
            foreach (var directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.Combine(folder, Path.GetRelativePath(source, directory)));
            }

            Directory.CreateDirectory(folder);
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                File.Copy(file, Path.Combine(folder, Path.GetRelativePath(source, file)));
            }

            return new ListingCopy(root, folder);
        }

        public void ReplaceInCsv(string oldValue, string newValue)
        {
            var csv = Directory.GetFiles(Folder, "*.csv").Single();
            File.WriteAllText(csv, File.ReadAllText(csv).Replace(oldValue, newValue, StringComparison.Ordinal));
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
