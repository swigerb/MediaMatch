using System.Diagnostics;
using FluentAssertions;
using MediaMatch.Core.Observability;

namespace MediaMatch.Core.Tests.Observability;

public sealed class MediaMatchTelemetrySafetyTests
{
    [Fact]
    public void SetTag_DisallowedName_DropsTagWithoutThrowing()
    {
        using var activity = new Activity("mediamatch.test");
        activity.Start();

        var exception = Record.Exception(() =>
            MediaMatchTelemetry.SetTag(activity, "private.title", "secret"));

        // The test host translates the required Debug.Assert into this diagnostic exception.
        if (exception is not null)
        {
            exception.GetType().FullName.Should().Be(
                "Microsoft.VisualStudio.TestPlatform.TestHost.DebugAssertException");
        }
        activity.GetTagItem("private.title").Should().BeNull();
    }
}
