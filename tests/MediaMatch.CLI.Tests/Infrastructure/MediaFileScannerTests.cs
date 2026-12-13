using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.CLI.Infrastructure;
using MediaMatch.Core.Configuration;

namespace MediaMatch.CLI.Tests.Infrastructure;

public sealed class MediaFileScannerTests
{
    [Fact]
    public void Scan_EmptyDirectory_ReturnsEmpty()
    {
        var tempDir = Directory.CreateTempSubdirectory("MediaMatch_test_");
        try
        {
            var result = MediaFileScanner.Scan(tempDir.FullName, recursive: false);

            result.Should().BeEmpty();
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Scan_DirectoryWithMediaFiles_ReturnsMediaPaths()
    {
        var tempDir = Directory.CreateTempSubdirectory("MediaMatch_test_");
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir.FullName, "movie.mkv"), []);
            File.WriteAllBytes(Path.Combine(tempDir.FullName, "clip.mp4"), []);

            var result = MediaFileScanner.Scan(tempDir.FullName, recursive: false);

            result.Should().HaveCount(2);
            result.Should().Contain(f => f.EndsWith("movie.mkv"));
            result.Should().Contain(f => f.EndsWith("clip.mp4"));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Scan_NonRecursive_IgnoresSubdirectories()
    {
        var tempDir = Directory.CreateTempSubdirectory("MediaMatch_test_");
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir.FullName, "root.mkv"), []);
            var sub = Directory.CreateDirectory(Path.Combine(tempDir.FullName, "sub"));
            File.WriteAllBytes(Path.Combine(sub.FullName, "nested.mkv"), []);

            var result = MediaFileScanner.Scan(tempDir.FullName, recursive: false);

            result.Should().ContainSingle()
                .Which.Should().EndWith("root.mkv");
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Scan_Recursive_IncludesSubdirectories()
    {
        var tempDir = Directory.CreateTempSubdirectory("MediaMatch_test_");
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir.FullName, "root.mkv"), []);
            var sub = Directory.CreateDirectory(Path.Combine(tempDir.FullName, "sub"));
            File.WriteAllBytes(Path.Combine(sub.FullName, "nested.mp4"), []);

            var result = MediaFileScanner.Scan(tempDir.FullName, recursive: true);

            result.Should().HaveCount(2);
            result.Should().Contain(f => f.EndsWith("root.mkv"));
            result.Should().Contain(f => f.EndsWith("nested.mp4"));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Scan_SingleFile_ReturnsThatFile()
    {
        var tempDir = Directory.CreateTempSubdirectory("MediaMatch_test_");
        try
        {
            var filePath = Path.Combine(tempDir.FullName, "single.avi");
            File.WriteAllBytes(filePath, []);

            var result = MediaFileScanner.Scan(filePath, recursive: false);

            result.Should().ContainSingle()
                .Which.Should().Be(filePath);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Scan_NonMediaFiles_AreExcluded()
    {
        var tempDir = Directory.CreateTempSubdirectory("MediaMatch_test_");
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir.FullName, "readme.txt"), []);
            File.WriteAllBytes(Path.Combine(tempDir.FullName, "data.csv"), []);
            File.WriteAllBytes(Path.Combine(tempDir.FullName, "image.png"), []);

            var result = MediaFileScanner.Scan(tempDir.FullName, recursive: false);

            result.Should().BeEmpty();
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Scan_PresetIncludeFilter_AppliesToRecursiveNestedFiles()
    {
        var tempDir = Directory.CreateTempSubdirectory("MediaMatch_filter_");
        try
        {
            var nested = Directory.CreateDirectory(Path.Combine(tempDir.FullName, "nested"));
            var movie = Path.Combine(nested.FullName, "movie.mkv");
            File.WriteAllBytes(movie, []);
            File.WriteAllBytes(Path.Combine(nested.FullName, "clip.mp4"), []);
            var preset = new PresetDefinitionSettings { IncludeFilter = "*.mkv" };

            var result = MediaFileScanner.Scan(
                tempDir.FullName,
                recursive: true,
                ProductionWorkflowSettings.CreateFilterOptions(tempDir.FullName, preset));

            result.Should().Equal(movie);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Scan_ExcludedDirectoryUsesExactSegmentBoundary()
    {
        var tempDir = Directory.CreateTempSubdirectory("MediaMatch_filter_");
        try
        {
            var excluded = Directory.CreateDirectory(Path.Combine(tempDir.FullName, "Sample"));
            var similarlyNamed = Directory.CreateDirectory(
                Path.Combine(tempDir.FullName, "Samples"));
            var excludedFile = Path.Combine(excluded.FullName, "excluded.mkv");
            var includedFile = Path.Combine(similarlyNamed.FullName, "included.mkv");
            File.WriteAllBytes(excludedFile, []);
            File.WriteAllBytes(includedFile, []);
            var options = ProductionWorkflowSettings.CreateFilterOptions(
                tempDir.FullName,
                excludeDirectories: ["Sample"]);

            var result = MediaFileScanner.Scan(
                tempDir.FullName,
                recursive: true,
                options);

            result.Should().Equal(includedFile);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Scan_RootAncestorNamedExcludedDirectory_StillPrunesChild()
    {
        var tempDir = Directory.CreateTempSubdirectory("MediaMatch_filter_");
        try
        {
            var root = Directory.CreateDirectory(
                Path.Combine(tempDir.FullName, "Samples", "Library"));
            var regular = Directory.CreateDirectory(
                Path.Combine(root.FullName, "Show"));
            var excluded = Directory.CreateDirectory(
                Path.Combine(regular.FullName, "Samples"));
            var includedFile = Path.Combine(regular.FullName, "episode.mkv");
            var excludedFile = Path.Combine(excluded.FullName, "episode.sample.mkv");
            File.WriteAllBytes(includedFile, []);
            File.WriteAllBytes(excludedFile, []);
            var preset = new PresetDefinitionSettings
            {
                ExcludeDirectories = ["Samples"]
            };
            var options = ProductionWorkflowSettings.CreateFilterOptions(
                root.FullName,
                preset);

            MediaFileScanner.Scan(root.FullName, recursive: true, options)
                .Should().Equal(includedFile);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }
}
