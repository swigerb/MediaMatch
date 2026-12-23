using System.Text.Json;
using FluentAssertions;
using MediaMatch.Commands;

namespace MediaMatch.CLI.Tests.E2E;

/// <summary>
/// Process-level exit-code matrix: every action-bearing command and every new flag gets a JSON
/// envelope that matches the schema, the documented exit code, and no network traffic when offline.
/// </summary>
/// <remarks>
/// Process-level 130 is covered by a declined confirmation (<c>index-remove-declined</c>). Exit 130
/// from Ctrl+C needs a terminal signal, which this harness cannot send portably; it is covered
/// in-process by <c>MediaMatchCommandLineTests</c>.
/// </remarks>
public sealed class CliExitCodeMatrixTests
{
    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var testCase in E2ECatalog.Cases)
            data.Add(testCase.Name);
        return data;
    }

    [Fact]
    public void Catalog_CoversEveryCommandPathAndFlag()
    {
        var cases = E2ECatalog.Cases;
        cases.Select(testCase => testCase.Name).Should().OnlyHaveUniqueItems();
        var gaps = new List<string>();
        foreach (var feature in MediaMatchCommandLine.GetCommandPaths().Concat(E2ECatalog.Flags))
        {
            var forFeature = cases.Where(testCase => testCase.Feature == feature).ToArray();
            if (!E2ECatalog.NetworkOnlySuccess.ContainsKey(feature) && !forFeature.Any(testCase => testCase.ExitCode == 0))
                gaps.Add($"{feature}: no success case");
            if (!forFeature.Any(testCase => testCase.ExitCode is 1 or 2))
                gaps.Add($"{feature}: no failure case");
        }

        gaps.Should().BeEmpty("every command path and new flag needs success and failure coverage");
        E2ECatalog.NetworkOnlySuccess.Keys.Should().BeSubsetOf(
            MediaMatchCommandLine.GetCommandPaths(),
            "exemptions must name real command paths");
        E2EContract.SnapshotKeys().Should().BeSubsetOf(
            cases.Select(testCase => testCase.Name),
            "snapshots for removed cases must be deleted");
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task Command_ReturnsDocumentedExitCodeAndEnvelope(string name)
    {
        var testCase = E2ECatalog.Cases.Single(candidate => candidate.Name == name);
        using var host = new CliE2EHost();
        await host.SeedAsync();
        if (testCase.Arrange is not null)
            await testCase.Arrange(host);
        var arguments = host.Expand(testCase.Arguments).ToList();
        if (testCase.Json)
            arguments.AddRange(["-o", "json"]);

        var run = await host.RunAsync(arguments, testCase.Environment);

        run.ExitCode.Should().Be(testCase.ExitCode, run.ToString());
        if (!testCase.Network)
            host.NetworkAttempts.Should().Be(0, $"{name} runs offline");

        if (!ProducesEnvelope(testCase))
        {
            if (testCase.ExitCode == 0)
            {
                run.StandardOutput.Should().NotBeNullOrWhiteSpace();
            }
            else
            {
                run.StandardError.Should().NotBeNullOrWhiteSpace("table-mode failures explain themselves on stderr");
                if (testCase.Snapshot)
                    E2EContract.ShouldMatchErrorSnapshot(name, host.Normalize(FirstLine(run.StandardError)));
            }

            return;
        }

        if (testCase.Arguments.Contains("json-compact"))
            run.StandardOutput.TrimEnd().Should().NotContain("\n", "json-compact is a single line");

        var envelope = E2EContract.Envelope(run, name);
        envelope.GetProperty("command").GetString().Should().Be(testCase.EnvelopeCommand ?? testCase.Feature);
        if (name is "lookup-series-cached" or "lookup-episodes-cached")
        {
            var row = envelope.GetProperty("items").EnumerateArray().Should().ContainSingle().Which;
            if (name == "lookup-series-cached")
            {
                row.GetProperty("id").GetString().Should().Be("169");
                row.GetProperty("title").GetString().Should().Be("Offline Show");
            }
            else
            {
                row.GetProperty("season").GetInt32().Should().Be(2);
                row.GetProperty("title").GetString().Should().Be("Return");
            }
        }
        if (testCase.ItemsSchema is not null)
        {
            var items = envelope.GetProperty("items");
            foreach (var item in items.ValueKind == JsonValueKind.Array ? items.EnumerateArray().ToArray() : [items])
                E2EContract.ShouldMatchSchema(item, testCase.ItemsSchema, name);
        }

        if (testCase.ExitCode is 1 or 2 && testCase.Snapshot)
        {
            E2EContract.ShouldMatchErrorSnapshot(
                name,
                host.Normalize(envelope.GetProperty("errors")[0].GetString()!));
        }
    }

    private static bool ProducesEnvelope(E2ECase testCase) =>
        testCase.Json ||
        testCase.Arguments.Contains("--json") ||
        testCase.Arguments.Any(argument => argument.StartsWith("json", StringComparison.Ordinal)) ||
        testCase.Environment?.GetValueOrDefault("MEDIAMATCH_OUTPUT")?.StartsWith("json", StringComparison.Ordinal) == true;

    private static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
}
