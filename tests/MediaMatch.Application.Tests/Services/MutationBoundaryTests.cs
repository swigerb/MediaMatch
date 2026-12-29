using FluentAssertions;
using MediaMatch.Application.Services;

namespace MediaMatch.Application.Tests.Services;

public sealed class MutationBoundaryTests
{
    [Fact]
    public async Task ExecuteAsync_ConcurrentOperations_SerializesExecution()
    {
        using var sut = new MutationBoundary();
        var firstStarted = NewSignal();
        var releaseFirst = NewSignal();
        var activeOperations = 0;
        var maximumActiveOperations = 0;

        var first = sut.ExecuteAsync(async ct =>
        {
            RecordActive(ref activeOperations, ref maximumActiveOperations);
            firstStarted.TrySetResult();
            await releaseFirst.Task.WaitAsync(ct);
            Interlocked.Decrement(ref activeOperations);
            return 1;
        });
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(60));

        var secondStarted = NewSignal();
        var second = sut.ExecuteAsync(async ct =>
        {
            RecordActive(ref activeOperations, ref maximumActiveOperations);
            secondStarted.TrySetResult();
            await Task.CompletedTask.WaitAsync(ct);
            Interlocked.Decrement(ref activeOperations);
            return 2;
        });

        await Task.Yield();
        second.IsCompleted.Should().BeFalse();
        secondStarted.Task.IsCompleted.Should().BeFalse();

        releaseFirst.TrySetResult();
        (await first).Should().Be(1);
        (await second).Should().Be(2);
        maximumActiveOperations.Should().Be(1);
    }

    [Fact]
    public async Task ExecuteAsync_CancelledWhileQueued_DoesNotStartAndReleasesWaiter()
    {
        using var sut = new MutationBoundary();
        var firstStarted = NewSignal();
        var releaseFirst = NewSignal();
        using var cancellation = new CancellationTokenSource();
        var queuedOperationStarted = false;

        var first = sut.ExecuteAsync(async ct =>
        {
            firstStarted.TrySetResult();
            await releaseFirst.Task.WaitAsync(ct);
        });
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(60));

        var queued = sut.ExecuteAsync(
            _ =>
            {
                queuedOperationStarted = true;
                return Task.CompletedTask;
            },
            cancellation.Token);
        cancellation.Cancel();

        var canceled = async () => await queued;
        await canceled.Should().ThrowAsync<OperationCanceledException>();
        queuedOperationStarted.Should().BeFalse();

        releaseFirst.TrySetResult();
        await first;

        var ranAfterCancellation = false;
        await sut.ExecuteAsync(_ =>
        {
            ranAfterCancellation = true;
            return Task.CompletedTask;
        });
        ranAfterCancellation.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_ActiveOperationCancels_ReleasedForNextMutation()
    {
        using var sut = new MutationBoundary();
        using var cancellation = new CancellationTokenSource();
        var firstStarted = NewSignal();

        var first = sut.ExecuteAsync(async ct =>
        {
            firstStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }, cancellation.Token);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(60));

        cancellation.Cancel();
        var canceled = async () => await first;
        await canceled.Should().ThrowAsync<OperationCanceledException>();

        var nextCompleted = false;
        await sut.ExecuteAsync(_ =>
        {
            nextCompleted = true;
            return Task.CompletedTask;
        });
        nextCompleted.Should().BeTrue();
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void RecordActive(ref int active, ref int maximum)
    {
        var current = Interlocked.Increment(ref active);
        int observed;
        do
        {
            observed = maximum;
        }
        while (current > observed &&
            Interlocked.CompareExchange(ref maximum, current, observed) != observed);
    }
}
