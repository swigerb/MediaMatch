using FluentAssertions;

namespace MediaMatch.CLI.Tests.E2E;

public sealed class CliMissingEpisodesE2ETests
{
    [Fact]
    public async Task Missing_LibraryWithGap_ListsItAndExportsWithoutOverwriting()
    {
        using var host = new CliE2EHost();
        await host.SeedAsync();
        await host.CacheSeriesAsync();
        var shows = host.Expand(["{shows}"])[0];
        var csv = Path.Combine(host.Root, "gaps.csv");

        var json = await host.RunAsync("missing", shows, "--provider", "tvmaze", "--to", csv, "-o", "json");
        var table = await host.RunAsync("missing", shows, "--provider", "tvmaze");
        var again = await host.RunAsync("missing", shows, "--provider", "tvmaze", "--to", csv, "-o", "json");

        json.ExitCode.Should().Be(0, json.ToString());
        var show = E2EContract.Envelope(json, "missing").GetProperty("items").GetProperty("shows")[0];
        show.GetProperty("status").GetString().Should().Be("hasGaps");
        show.GetProperty("seasons")[0].GetProperty("wholeSeason").GetBoolean().Should().BeTrue();
        (await File.ReadAllTextAsync(csv)).Should().EndWith("Offline Show,2,1,,Return,2020-01-01,true\r\n");
        table.StandardOutput.Should().Contain("Offline Show (tvmaze:169): 1 missing")
            .And.Contain("Season 2: whole season, 1 episode(s)")
            .And.Contain("1 missing episode(s) in 1 of 1 show(s).");
        again.ExitCode.Should().Be(1, again.ToString());
        host.NetworkAttempts.Should().Be(0);
    }
}
