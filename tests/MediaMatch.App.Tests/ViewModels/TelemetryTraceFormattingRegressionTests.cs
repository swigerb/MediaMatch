using System.Diagnostics;
using System.Globalization;
using FluentAssertions;
using MediaMatch.App.Dialogs;
using MediaMatch.Core.Observability;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class TelemetryTraceFormattingRegressionTests
{
    [Fact]
    public void FromActivity_TagObjects_RendersTypedTagsWithInvariantCulture()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            using var source = new ActivitySource("MediaMatch.TraceFormattingTest");
            using var listener = new ActivityListener
            {
                ShouldListenTo = candidate => candidate.Name == source.Name,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                    ActivitySamplingResult.AllData
            };
            ActivitySource.AddActivityListener(listener);
            using var activity = source.StartActivity("mediamatch.formatting.test");
            activity.Should().NotBeNull();
            activity!.SetTag("cache.hit", true);
            activity.SetTag("ratelimit.wait_ms", 12.5);
            activity.SetTag("result.count", 7);
            activity.SetTag("http.status_code", 200);

            var entry = TraceEntryViewModel.FromActivity(activity);
            var formatted = MediaMatchTelemetry.FormatTags(activity);

            entry.Tags.Should().Contain("cache.hit=True");
            entry.Tags.Should().Contain("ratelimit.wait_ms=12.5");
            entry.Tags.Should().Contain("result.count=7");
            entry.Tags.Should().Contain("http.status_code=200");
            entry.Tags.Should().NotContain("12,5");
            formatted.Should().Contain("cache.hit=True");
            formatted.Should().Contain("ratelimit.wait_ms=12.5");
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void FourTraceHeads_UseTagObjectsOrASharedFormatter()
    {
        var root = FindRepositoryRoot();
        var paths = new[]
        {
            "src/MediaMatch.App/Dialogs/LogViewerEntries.cs",
            "src/MediaMatch.App.Linux/Dialogs/LogViewerDialog.xaml.cs",
            "src/MediaMatch.App.macOS/Dialogs/LogViewerDialog.xaml.cs",
            "src/MediaMatch.App.Web/Dialogs/LogViewerDialog.xaml.cs"
        };

        foreach (var relativePath in paths)
        {
            var text = File.ReadAllText(Path.Combine(root, relativePath));
            (text.Contains("TagObjects", StringComparison.Ordinal) ||
             text.Contains("FromActivity", StringComparison.Ordinal))
                .Should().BeTrue(
                    $"{relativePath} must format TagObjects or delegate to FromActivity");
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src")) &&
                Directory.Exists(Path.Combine(directory.FullName, "tests")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }
}
