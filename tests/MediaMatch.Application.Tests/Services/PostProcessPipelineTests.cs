using FluentAssertions;
using MediaMatch.Application.Commands;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class PostProcessPipelineTests
{
    private static FileOrganizationResult SuccessResult => new(
        @"C:\media\movie.mkv", @"C:\media\Movie (2024)\Movie (2024).mkv",
        0.95f, MediaType.Movie, Array.Empty<string>(), true);

    private static Mock<IPostProcessAction> CreateAction(
        string name = "test-action", bool available = true, bool throws = false)
    {
        var mock = new Mock<IPostProcessAction>();
        mock.Setup(a => a.Name).Returns(name);
        mock.Setup(a => a.IsAvailable).Returns(available);

        if (throws)
        {
            mock.Setup(a => a.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("Action failed"));
        }
        else
        {
            mock.Setup(a => a.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
        }

        return mock;
    }

    [Fact]
    public async Task ExecuteAsync_RunsAllAvailableActions()
    {
        var a1 = CreateAction("action1");
        var a2 = CreateAction("action2");
        var pipeline = new PostProcessPipeline(new[] { a1.Object, a2.Object });

        await pipeline.ExecuteAsync(SuccessResult);

        a1.Verify(a => a.ExecuteAsync(SuccessResult, It.IsAny<CancellationToken>()), Times.Once);
        a2.Verify(a => a.ExecuteAsync(SuccessResult, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_SkipsUnavailableActions()
    {
        var available = CreateAction("available", available: true);
        var unavailable = CreateAction("unavailable", available: false);
        var pipeline = new PostProcessPipeline(new[] { available.Object, unavailable.Object });

        await pipeline.ExecuteAsync(SuccessResult);

        available.Verify(a => a.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()), Times.Once);
        unavailable.Verify(a => a.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_FailureIsolation_ContinuesOnError()
    {
        var failing = CreateAction("failing", throws: true);
        var succeeding = CreateAction("succeeding");
        var pipeline = new PostProcessPipeline(new[] { failing.Object, succeeding.Object });

        var outcomes = await pipeline.ExecuteAsync(SuccessResult);

        outcomes.Should().Equal(
            new PostProcessActionOutcome("failing", false),
            new PostProcessActionOutcome("succeeding", true));
        succeeding.Verify(a => a.ExecuteAsync(SuccessResult, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_PreservesExecutionOrder()
    {
        var order = new List<string>();
        var a1 = CreateAction("first");
        a1.Setup(a => a.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("first"))
            .Returns(Task.CompletedTask);
        var a2 = CreateAction("second");
        a2.Setup(a => a.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("second"))
            .Returns(Task.CompletedTask);
        var a3 = CreateAction("third");
        a3.Setup(a => a.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("third"))
            .Returns(Task.CompletedTask);

        var pipeline = new PostProcessPipeline(new[] { a1.Object, a2.Object, a3.Object });
        await pipeline.ExecuteAsync(SuccessResult);

        order.Should().Equal("first", "second", "third");
    }

    [Fact]
    public async Task ExecuteAsync_WithFilter_RunsOnlyNamedActions()
    {
        var a1 = CreateAction("plex-refresh");
        var a2 = CreateAction("jellyfin-refresh");
        var a3 = CreateAction("thumbnail");
        var pipeline = new PostProcessPipeline(new[] { a1.Object, a2.Object, a3.Object });

        var filter = new HashSet<string> { "plex-refresh", "thumbnail" };
        await pipeline.ExecuteAsync(SuccessResult, filter);

        a1.Verify(a => a.ExecuteAsync(SuccessResult, It.IsAny<CancellationToken>()), Times.Once);
        a2.Verify(a => a.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()), Times.Never);
        a3.Verify(a => a.ExecuteAsync(SuccessResult, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_EmptyActions_DoesNothing()
    {
        var pipeline = new PostProcessPipeline(Array.Empty<IPostProcessAction>());
        await pipeline.Invoking(p => p.ExecuteAsync(SuccessResult))
            .Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExecuteAsync_Cancellation_StopsPipeline()
    {
        var cts = new CancellationTokenSource();
        var a1 = CreateAction("first");
        a1.Setup(a => a.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()))
            .Callback(() => cts.Cancel())
            .Returns(Task.CompletedTask);
        var a2 = CreateAction("second");

        var pipeline = new PostProcessPipeline(new[] { a1.Object, a2.Object });

        await pipeline.Invoking(p => p.ExecuteAsync(SuccessResult, null, cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        a2.Verify(a => a.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExecuteAfterApplyAsync_CancellationPropagatesAndStopsLaterActions()
    {
        using var cts = new CancellationTokenSource();
        var first = CreateAction("first");
        first.Setup(value => value.ExecuteAsync(
                It.IsAny<FileOrganizationResult>(),
                It.IsAny<CancellationToken>()))
            .Callback(() => cts.Cancel())
            .Returns(Task.CompletedTask);
        var later = CreateAction("later");
        var pipeline = new PostProcessPipeline([first.Object, later.Object]);
        var selected = new HashSet<string>(["first", "later"], StringComparer.OrdinalIgnoreCase);

        var act = () => RenamePostActionService.ExecuteAfterApplyAsync(
            [SuccessResult],
            selected,
            pipeline,
            cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        first.Verify(
            value => value.ExecuteAsync(SuccessResult, It.IsAny<CancellationToken>()),
            Times.Once);
        later.Verify(
            value => value.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ExecuteAfterApplyAsync_RunsOnceOnlyForSuccessfulCommittedItems()
    {
        var action = CreateAction("recording");
        var pipeline = new PostProcessPipeline([action.Object]);
        var successful = new FileOrganizationResult(
            @"C:\media\source-success.mkv",
            @"C:\media\success.mkv",
            0.95f,
            MediaType.Movie,
            [],
            true);
        var failed = new FileOrganizationResult(
            @"C:\media\source-failed.mkv",
            null,
            0.5f,
            MediaType.Movie,
            ["rename failed"],
            false);
        var skipped = new FileOrganizationResult(
            @"C:\media\source-skipped.mkv",
            null,
            0.5f,
            MediaType.Movie,
            ["item skipped"],
            false);

        var executions = await RenamePostActionService.ExecuteAfterApplyAsync(
            [successful, failed, skipped],
            new HashSet<string>(["recording"], StringComparer.OrdinalIgnoreCase),
            pipeline);

        action.Verify(
            value => value.ExecuteAsync(successful, It.IsAny<CancellationToken>()),
            Times.Once);
        action.Verify(
            value => value.ExecuteAsync(failed, It.IsAny<CancellationToken>()),
            Times.Never);
        action.Verify(
            value => value.ExecuteAsync(skipped, It.IsAny<CancellationToken>()),
            Times.Never);
        executions.Should().HaveCount(3);
        executions[0].OverallSuccess.Should().BeTrue();
        executions[1].Organization.Success.Should().BeFalse();
        executions[2].Organization.Success.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAfterApplyAsync_FailingAction_KeepsCommittedDestinationAndReturnsFailure()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_post_action_failure_");
        var destination = Path.Combine(root.FullName, "renamed.mkv");
        await File.WriteAllBytesAsync(destination, [0x4e, 0x45, 0x57]);
        var destinationBytes = await File.ReadAllBytesAsync(destination);
        var action = CreateAction("recording", throws: true);
        var pipeline = new PostProcessPipeline([action.Object]);
        var successful = new FileOrganizationResult(
            Path.Combine(root.FullName, "source.mkv"),
            destination,
            0.95f,
            MediaType.Movie,
            [],
            true);

        try
        {
            var executions = await RenamePostActionService.ExecuteAfterApplyAsync(
                [successful],
                new HashSet<string>(["recording"], StringComparer.OrdinalIgnoreCase),
                pipeline);

            executions.Should().ContainSingle();
            executions[0].Organization.NewPath.Should().Be(destination);
            executions[0].OverallSuccess.Should().BeFalse();
            File.Exists(destination).Should().BeTrue();
            (await File.ReadAllBytesAsync(destination)).Should().Equal(destinationBytes);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAfterApplyAsync_500Files_RunsBatchActionOnceAfterEveryFile()
    {
        var order = new List<string>();
        IReadOnlyList<FileOrganizationResult>? received = null;
        var refresh = CreateBatchAction("refresh");
        refresh.Setup(a => a.ExecuteBatchAsync(
                It.IsAny<IReadOnlyList<FileOrganizationResult>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<FileOrganizationResult>, CancellationToken>((results, _) =>
            {
                order.Add("refresh");
                received = results;
            })
            .Returns(Task.CompletedTask);
        var perFile = CreateAction("per-file");
        perFile.Setup(a => a.ExecuteAsync(It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("file"))
            .Returns(Task.CompletedTask);
        var failed = SuccessResult with { Success = false, NewPath = null };

        var executions = await RenamePostActionService.ExecuteAfterApplyAsync(
            [failed, .. Enumerable.Repeat(SuccessResult, 500)],
            new HashSet<string>(["refresh", "per-file"], StringComparer.OrdinalIgnoreCase),
            new PostProcessPipeline([refresh.Object, perFile.Object]));

        order.Should().HaveCount(501);
        order[^1].Should().Be("refresh");
        order.Count(entry => entry == "refresh").Should().Be(1);
        received.Should().HaveCount(500).And.OnlyContain(result => result.Success);
        refresh.Verify(a => a.ExecuteAsync(
            It.IsAny<FileOrganizationResult>(), It.IsAny<CancellationToken>()), Times.Never);
        executions.Should().HaveCount(501);
        executions[0].PostActionsSucceeded.Should().BeNull();
        executions.Skip(1).Should().OnlyContain(execution => execution.OverallSuccess);
    }

    [Fact]
    public async Task ExecuteAfterApplyAsync_BatchActionFails_ReportsTheReason()
    {
        var refresh = CreateBatchAction("refresh");
        refresh.Setup(a => a.ExecuteBatchAsync(
                It.IsAny<IReadOnlyList<FileOrganizationResult>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new PostProcessActionException("The server refused the sign-in."));

        var executions = await RenamePostActionService.ExecuteAfterApplyAsync(
            [SuccessResult, SuccessResult],
            new HashSet<string>(["refresh"], StringComparer.OrdinalIgnoreCase),
            new PostProcessPipeline([refresh.Object]));

        executions.Should().HaveCount(2).And.OnlyContain(execution =>
            execution.Organization.Success && !execution.OverallSuccess);
        executions[0].EffectivePostActionWarnings.Should().Equal(
            "Post-action 'refresh' failed: The server refused the sign-in.");
    }

    [Fact]
    public async Task ExecuteBatchAsync_NoSuccessfulResult_DoesNotRunBatchAction()
    {
        var refresh = CreateBatchAction("refresh");
        var pipeline = new PostProcessPipeline([refresh.Object]);

        var outcomes = await pipeline.ExecuteBatchAsync([SuccessResult with { Success = false }]);

        outcomes.Should().ContainSingle().Which.Should().BeEmpty();
        refresh.Verify(a => a.ExecuteBatchAsync(
            It.IsAny<IReadOnlyList<FileOrganizationResult>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static Mock<IBatchPostProcessAction> CreateBatchAction(string name)
    {
        var mock = new Mock<IBatchPostProcessAction>();
        mock.Setup(a => a.Name).Returns(name);
        mock.Setup(a => a.IsAvailable).Returns(true);
        return mock;
    }

    [Fact]
    public async Task ExecuteAsync_NullFilter_RunsAll()
    {
        var a1 = CreateAction("action1");
        var a2 = CreateAction("action2");
        var pipeline = new PostProcessPipeline(new[] { a1.Object, a2.Object });

        await pipeline.ExecuteAsync(SuccessResult, actionFilter: null);

        a1.Verify(a => a.ExecuteAsync(SuccessResult, It.IsAny<CancellationToken>()), Times.Once);
        a2.Verify(a => a.ExecuteAsync(SuccessResult, It.IsAny<CancellationToken>()), Times.Once);
    }
}
