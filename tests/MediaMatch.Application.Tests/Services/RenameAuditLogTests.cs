using System.Text.Json;
using FluentAssertions;
using MediaMatch.Application.Services;

namespace MediaMatch.Application.Tests.Services;

public sealed class RenameAuditLogTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("MediaMatch-audit-").FullName;

    [Fact]
    public async Task AppendAsync_WritesOneSchemaV1LinePerRecord()
    {
        var sut = new RenameAuditLog(_directory);
        var batch = Guid.NewGuid();

        await sut.AppendAsync(Record(batch, RenameAuditEvents.Plan));
        await sut.AppendAsync(Record(batch, RenameAuditEvents.Apply));

        var lines = await File.ReadAllLinesAsync(sut.FilePath);
        lines.Should().HaveCount(2);
        using var document = JsonDocument.Parse(lines[1]);
        var root = document.RootElement;
        root.EnumerateObject().Select(property => property.Name).Should().Equal(
            "schema", "ts", "batchId", "event", "host", "cliVersion", "items", "exitCode");
        root.GetProperty("schema").GetInt32().Should().Be(1);
        root.GetProperty("batchId").GetGuid().Should().Be(batch);
        root.GetProperty("event").GetString().Should().Be("apply");
        root.GetProperty("host").GetString().Should().Be("cli");
        var item = root.GetProperty("items").EnumerateArray().Single();
        item.EnumerateObject().Select(property => property.Name).Should().Equal(
            "from", "to", "action", "result");
        item.GetProperty("to").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task AppendAsync_ExceedingLimit_RotatesAndKeepsBoundedGenerations()
    {
        var sut = new RenameAuditLog(_directory, maxBytes: 1024, retainedGenerations: 2);
        var batches = Enumerable.Range(0, 30).Select(_ => Guid.NewGuid()).ToArray();

        foreach (var batch in batches)
            await sut.AppendAsync(Record(batch, RenameAuditEvents.Apply));

        Directory.GetFiles(_directory).Select(Path.GetFileName).Should().BeEquivalentTo(
            "rename-audit.jsonl",
            "rename-audit.1.jsonl",
            "rename-audit.2.jsonl");
        foreach (var file in Directory.GetFiles(_directory))
        {
            new FileInfo(file).Length.Should().BeLessThanOrEqualTo(1024);
            foreach (var line in await File.ReadAllLinesAsync(file))
                JsonDocument.Parse(line).Dispose();
        }

        var newest = await File.ReadAllLinesAsync(sut.FilePath);
        newest[^1].Should().Contain(batches[^1].ToString());
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static RenameAuditRecord Record(Guid batch, string auditEvent) =>
        new(
            DateTimeOffset.UtcNow,
            batch,
            auditEvent,
            RenameAuditHosts.Cli,
            "1.0.0",
            [new RenameAuditItem("C:\\in\\a.mkv", null, "move", "planned")],
            0);
}
