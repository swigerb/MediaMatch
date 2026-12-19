using FluentAssertions;
using MediaMatch.App.Dialogs;
using Serilog.Events;
using System.Reflection;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class LogViewerEntriesTests
{
    private static readonly DateTimeOffset Timestamp = new(2026, 5, 1, 11, 56, 23, TimeSpan.Zero);
    private static readonly DiagnosticsSystemInfo SystemInfo =
        new("1.0.0+0123456789", "Windows 11", ".NET 11", "X64", "X64", "en-US");

    [Fact]
    public void Create_UsesTheInformationalVersionIncludingBuildMetadata()
    {
        var expected = typeof(LogViewerViewModel).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion;

        DiagnosticsSystemInfo.Create().AppVersion.Should().Be(expected);
    }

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

    [Fact]
    public void SearchAndLevelFilters_DatasetsAreIndependentAndSurviveSwitching()
    {
        var viewModel = new LogViewerViewModel();
        viewModel.LoadLogs(Enumerable.Range(1, 10)
            .Select(index => LogEntryViewModel.Create(
                Timestamp,
                index % 2 == 0 ? LogEventLevel.Warning : LogEventLevel.Information,
                $"log-{index} provider")));
        for (var index = 1; index <= 6; index++)
        {
            viewModel.AddTrace(Trace(
                $"trace-{index}",
                $"provider={index % 2 == 0}, item={index}"));
        }

        viewModel.SetSearchText("log-1");
        viewModel.SetLogLevelFilter(LogEventLevel.Information);
        viewModel.SelectDataset(LogViewerDataset.Traces);
        viewModel.SetSearchText("provider=True");

        viewModel.TraceEntries.Should().HaveCount(3);
        viewModel.SearchPlaceholder.Should().Be("Search traces...");
        viewModel.SearchAutomationName.Should().Be("Search traces");
        viewModel.ClearButtonText.Should().Be("Clear traces");
        viewModel.FooterText.Should().Be("3 of 6 trace entries");
        viewModel.EmptyTraceMessage.Should().BeEmpty();
        viewModel.SetSearchText("unmatched");
        viewModel.EmptyTraceMessage.Should().Contain("match your search");

        viewModel.SelectDataset(LogViewerDataset.Logs);

        viewModel.SearchText.Should().Be("log-1");
        viewModel.EmptyTraceMessage.Should().BeEmpty();
        viewModel.LogEntries.Should().ContainSingle()
            .Which.Message.Should().Be("log-1 provider");
        viewModel.FooterText.Should().Be("1 of 10 log entries");
    }

    [Fact]
    public void ClearSelected_ClearsOnlyTheActiveDataset()
    {
        var viewModel = new LogViewerViewModel();
        viewModel.LoadLogs([LogEntryViewModel.Create(
            Timestamp, LogEventLevel.Information, "keep log")]);
        viewModel.AddTrace(Trace("temporary"));
        viewModel.SelectDataset(LogViewerDataset.Traces);

        viewModel.ClearSelected();

        viewModel.TraceEntries.Should().BeEmpty();
        viewModel.AllTraces.Should().BeEmpty();
        viewModel.LogEntries.Should().ContainSingle();
        viewModel.AllLogs.Should().ContainSingle();
    }

    [Fact]
    public void LoadLogs_RefreshWithNoEvents_ResetsCountsAndVisibleEntries()
    {
        var viewModel = new LogViewerViewModel();
        viewModel.LoadLogs([LogEntryViewModel.Create(
            Timestamp, LogEventLevel.Information, "stale entry")]);

        viewModel.LoadLogs([]);

        viewModel.AllLogs.Should().BeEmpty();
        viewModel.LogEntries.Should().BeEmpty();
        viewModel.FooterText.Should().Be("0 of 0 log entries");
    }

    [Fact]
    public async Task ExportAsync_CancelledPicker_DoesNotWrite()
    {
        var target = new StubExportTarget { PickedPath = null };
        var viewModel = new LogViewerViewModel();

        var result = await viewModel.ExportAsync(target, SystemInfo);

        result.Status.Should().Be(DiagnosticsExportStatus.Cancelled);
        target.WriteCount.Should().Be(0);
        viewModel.CanOpenExportedFile.Should().BeFalse();
        viewModel.LastExportedPath.Should().BeNull();
    }

    [Fact]
    public async Task ExportAsync_EmptyPath_ReportsValidationFailure()
    {
        var target = new StubExportTarget { PickedPath = "  " };

        var result = await new LogViewerViewModel().ExportAsync(target, SystemInfo);

        result.Status.Should().Be(DiagnosticsExportStatus.Failed);
        result.Exception.Should().BeOfType<InvalidOperationException>()
            .Which.Message.Should().Contain("empty");
        target.WriteCount.Should().Be(0);
    }

    [Fact]
    public async Task ExportAsync_WriteFails_ReportsErrorWithoutClaimingSuccess()
    {
        var failure = new IOException("disk unavailable");
        var target = new StubExportTarget
        {
            PickedPath = "diagnostics.txt",
            WriteFailure = failure
        };
        var viewModel = new LogViewerViewModel();

        var result = await viewModel.ExportAsync(target, SystemInfo);

        result.Status.Should().Be(DiagnosticsExportStatus.Failed);
        result.Exception.Should().BeSameAs(failure);
        result.Path.Should().BeNull();
        viewModel.CanOpenExportedFile.Should().BeFalse();
    }

    [Fact]
    public async Task ExportAsync_FailedAttemptAfterSuccess_ClearsPreviousExport()
    {
        var viewModel = new LogViewerViewModel();
        var successfulTarget = new StubExportTarget { PickedPath = "first.txt" };
        await viewModel.ExportAsync(successfulTarget, SystemInfo);
        viewModel.CanOpenExportedFile.Should().BeTrue();

        var failure = new IOException("disk unavailable");
        var failedTarget = new StubExportTarget
        {
            PickedPath = "second.txt",
            WriteFailure = failure
        };
        var result = await viewModel.ExportAsync(failedTarget, SystemInfo);

        result.Status.Should().Be(DiagnosticsExportStatus.Failed);
        result.Exception.Should().BeSameAs(failure);
        viewModel.LastExportedPath.Should().BeNull();
        viewModel.CanOpenExportedFile.Should().BeFalse();
    }

    [Fact]
    public async Task ExportAsync_CancellationDuringWrite_ReportsCancellation()
    {
        var cancellation = new CancellationToken(canceled: true);
        var target = new StubExportTarget
        {
            PickedPath = "diagnostics.txt",
            WriteFailure = new OperationCanceledException(cancellation)
        };

        var result = await new LogViewerViewModel().ExportAsync(
            target, SystemInfo, cancellationToken: cancellation);

        result.Status.Should().Be(DiagnosticsExportStatus.Cancelled);
    }

    [Fact]
    public async Task ExportAsync_IncludesUnfilteredLogsTracesAndSystemInfo()
    {
        var viewModel = new LogViewerViewModel();
        viewModel.LoadLogs([
            LogEntryViewModel.Create(Timestamp, LogEventLevel.Information, "visible"),
            LogEntryViewModel.Create(Timestamp, LogEventLevel.Error, "hidden by search")
        ]);
        viewModel.AddTrace(Trace("tmdb.search", "status=200"));
        viewModel.SetSearchText("visible");
        var target = new StubExportTarget { PickedPath = @"D:\exports\MediaMatch.txt" };

        var result = await viewModel.ExportAsync(target, SystemInfo, Timestamp);

        result.Status.Should().Be(DiagnosticsExportStatus.Succeeded);
        result.Path.Should().Be(target.PickedPath);
        target.Content.Should().Contain("System");
        target.Content.Should().Contain("Application: 1.0.0+0123456789");
        target.Content.Should().Contain("Logs (2)");
        target.Content.Should().Contain("hidden by search");
        target.Content.Should().Contain("Traces (1)");
        target.Content.Should().Contain("tmdb.search");
        viewModel.LastExportedPath.Should().Be(target.PickedPath);
        viewModel.CanOpenExportedFile.Should().BeTrue();
    }

    [Fact]
    public void Format_RedactsCredentialFormsAndNormalizesRows()
    {
        var logs = new[]
        {
            LogEntryViewModel.Create(
                Timestamp,
                LogEventLevel.Warning,
                """
                Authorization: Bearer abc.def
                api_key=super-secret
                password: "hunter2"
                https://user:private@example.test/resource?access_token=query-secret
                """)
        };

        var export = DiagnosticsExportFormatter.Format(
            Timestamp,
            SystemInfo,
            logs,
            [Trace("provider.request", "credential=\"trace-secret\"")]);

        export.Should().NotContainAny(
            "abc.def",
            "super-secret",
            "hunter2",
            "private",
            "query-secret",
            "trace-secret");
        export.Should().Contain("[REDACTED]");
        export.Should().Contain("Authorization: [REDACTED]");
        export.Should().NotContain("Authorization: Bearer \n");
    }

    [Fact]
    public void Format_MissingApplicationVersion_IsRejected()
    {
        var invalid = SystemInfo with { AppVersion = " " };

        var action = () => DiagnosticsExportFormatter.Format(
            Timestamp, invalid, [], []);

        action.Should().Throw<ArgumentException>()
            .WithParameterName("systemInfo");
    }

    private static TraceEntryViewModel Trace(string operation, string tags = "") => new()
    {
        Timestamp = "11:56:23",
        OperationName = operation,
        Duration = "125ms",
        Tags = tags
    };

    private sealed class StubExportTarget : IDiagnosticsExportTarget
    {
        public string? PickedPath { get; init; }
        public string? Content { get; private set; }
        public Exception? WriteFailure { get; init; }
        public int WriteCount { get; private set; }

        public Task<string?> PickSavePathAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(PickedPath);
        }

        public Task WriteAllTextAsync(
            string path,
            string content,
            CancellationToken cancellationToken = default)
        {
            WriteCount++;
            if (WriteFailure is not null)
                throw WriteFailure;
            Content = content;
            return Task.CompletedTask;
        }
    }
}
