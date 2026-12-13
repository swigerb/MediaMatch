using System.Text.Json;
using FluentAssertions;
using MediaMatch.Infrastructure.Observability;
using Serilog;
using Serilog.Events;

namespace MediaMatch.Infrastructure.Tests.Observability;

[CollectionDefinition("Global diagnostics", DisableParallelization = true)]
public sealed class GlobalDiagnosticsCollection;

[Collection("Global diagnostics")]
public sealed class SerilogConfigTests
{
    [Fact]
    public void LogUnhandledException_WritesCorrelatedFatalAndTaskErrorsWithoutCredentialValues()
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_diagnostics_");
        var previousLogger = Log.Logger;
        try
        {
            using (var logger = SerilogConfig.CreateConfiguration(
                       enableConsole: false, logDirectory: directory.FullName).CreateLogger())
            {
                Log.Logger = logger;
                var error = new InvalidOperationException(
                    "Startup failed api_key=private-key",
                    new IOException("Provider rejected token=\"private-token\""));

                SerilogConfig.LogUnhandledException(error, "XAML");
                SerilogConfig.LogUnhandledException(error, "UnobservedTask", terminating: false);
            }

            var lines = File.ReadAllLines(Directory.GetFiles(directory.FullName, "*.log").Single());
            lines.Should().HaveCount(2);
            using var fatal = JsonDocument.Parse(lines[0]);
            using var task = JsonDocument.Parse(lines[1]);
            fatal.RootElement.GetProperty("Level").GetString().Should().Be("Fatal");
            task.RootElement.GetProperty("Level").GetString().Should().Be("Error");
            var properties = fatal.RootElement.GetProperty("Properties");
            properties.GetProperty("ProcessId").GetInt32().Should().Be(Environment.ProcessId);
            properties.GetProperty("RunId").GetString().Should().NotBeNullOrWhiteSpace();
            task.RootElement.GetProperty("Properties").GetProperty("RunId").GetString()
                .Should().Be(properties.GetProperty("RunId").GetString());
            properties.GetProperty("Version").GetString().Should().NotBeNullOrWhiteSpace();
            properties.GetProperty("FailureSource").GetString().Should().Be("XAML");
            properties.GetProperty("ExceptionDetail").GetString().Should()
                .Contain(nameof(InvalidOperationException)).And.Contain(nameof(IOException))
                .And.NotContain("private-key").And.NotContain("private-token");
        }
        finally
        {
            Log.Logger = previousLogger;
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(LogEventLevel.Information, 1)]
    [InlineData(LogEventLevel.Debug, 2)]
    public void CreateConfiguration_DebugLevel_PreservesOptInDiagnostics(
        LogEventLevel level, int expectedEvents)
    {
        var directory = Directory.CreateTempSubdirectory("mediamatch_debug_logs_");
        try
        {
            using (var logger = SerilogConfig.CreateConfiguration(
                       enableConsole: false, minimumLevel: level, logDirectory: directory.FullName).CreateLogger())
            {
                logger.Debug("Detailed startup diagnostic");
                logger.Information("Startup navigation completed");
            }

            File.ReadAllLines(Directory.GetFiles(directory.FullName, "*.log").Single())
                .Should().HaveCount(expectedEvents);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
