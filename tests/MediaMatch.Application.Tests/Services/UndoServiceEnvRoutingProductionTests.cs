using System.Reflection;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Paths;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Services;

[Collection("Global diagnostics")]
public sealed class UndoServiceEnvRoutingProductionTests
{
    [Fact]
    public void Constructor_NoJournalPath_RoutesToMediaMatchSettingsOverride()
    {
        var sentinel = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch-UndoService-sentinel",
            "settings");
        var original = Environment.GetEnvironmentVariable(
            MediaMatchPaths.SettingsDirectoryVariable);
        try
        {
            Environment.SetEnvironmentVariable(
                MediaMatchPaths.SettingsDirectoryVariable,
                sentinel);

            using var sut = new UndoService(Mock.Of<IFileSystem>());
            var field = typeof(UndoService).GetField(
                "_journalPath",
                BindingFlags.Instance | BindingFlags.NonPublic);

            field.Should().NotBeNull();
            field!.GetValue(sut).Should().Be(
                Path.Combine(
                    Path.GetFullPath(sentinel),
                    "undo.json"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                MediaMatchPaths.SettingsDirectoryVariable,
                original);
        }
    }

}

[CollectionDefinition("Global diagnostics", DisableParallelization = true)]
public sealed class GlobalDiagnosticsCollection;
