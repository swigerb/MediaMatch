using FluentAssertions;
using MediaMatch.App.Dialogs;
using Serilog.Events;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class LogViewerEntriesTests
{
    private static readonly DateTimeOffset Timestamp = new(2026, 5, 1, 11, 56, 23, TimeSpan.Zero);

    [Theory]
    [InlineData(LogEventLevel.Verbose, "VRB", "Verbose", LogLevelBadgeKind.Neutral)]
    [InlineData(LogEventLevel.Debug, "DBG", "Debug", LogLevelBadgeKind.Neutral)]
    [InlineData(LogEventLevel.Information, "INF", "Information", LogLevelBadgeKind.Attention)]
    [InlineData(LogEventLevel.Warning, "WRN", "Warning", LogLevelBadgeKind.Caution)]
    [InlineData(LogEventLevel.Error, "ERR", "Error", LogLevelBadgeKind.Critical)]
    [InlineData(LogEventLevel.Fatal, "FTL", "Fatal", LogLevelBadgeKind.Critical)]
    public void Create_EachLevel_ShowsAbbreviationButAnnouncesFullLevelAndThemeBadge(
        LogEventLevel level, string abbreviation, string spoken, LogLevelBadgeKind badge)
    {
        var entry = LogEntryViewModel.Create(Timestamp, level, "Scan complete");

        entry.Level.Should().Be(abbreviation);
        entry.BadgeKind.Should().Be(badge);
        entry.AutomationName.Should().Be($"{spoken}, 11:56:23, Scan complete");
        entry.ToString().Should().Be(entry.AutomationName);
        new[] { entry.IsNeutral, entry.IsAttention, entry.IsCaution, entry.IsCritical }
            .Count(visible => visible).Should().Be(1, "exactly one themed badge is visible per row");
    }

    [Fact]
    public void AutomationName_MultilineMessage_IsSingleLineAndNeverTheClrTypeName()
    {
        var entry = LogEntryViewModel.Create(
            Timestamp,
            LogEventLevel.Warning,
            "Provider timed out\r\n   retrying  with\tfallback");

        entry.AutomationName.Should().Be("Warning, 11:56:23, Provider timed out retrying with fallback");
        entry.ToString().Should().NotContain(typeof(LogEntryViewModel).FullName!);
    }

    [Fact]
    public void TraceAutomationName_IncludesOperationDurationTimeAndTags()
    {
        var entry = new TraceEntryViewModel
        {
            OperationName = "tmdb.search",
            Duration = TraceEntryViewModel.FormatDuration(TimeSpan.FromMilliseconds(245)),
            Timestamp = "11:56:23",
            Tags = "query=Alien, year=1979"
        };

        entry.AutomationName.Should().Be("tmdb.search, 245ms, 11:56:23, query=Alien, year=1979");
        entry.ToString().Should().Be(entry.AutomationName);
    }

    [Fact]
    public void TraceAutomationName_NoTags_OmitsEmptySegment()
    {
        var entry = new TraceEntryViewModel
        {
            OperationName = "rename.apply",
            Duration = TraceEntryViewModel.FormatDuration(TimeSpan.FromSeconds(2.34)),
            Timestamp = "11:56:24"
        };

        entry.AutomationName.Should().Be("rename.apply, 2.3s, 11:56:24");
    }
}
