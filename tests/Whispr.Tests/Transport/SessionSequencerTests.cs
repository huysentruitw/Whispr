using Whispr.Transport;

namespace Whispr.Tests.Transport;

public sealed class SessionSequencerTests
{
    [Fact]
    public async Task Given_WorkQueuedForOneSession_When_Enqueue_Then_RunsInQueueOrder()
    {
        // Arrange
        var sequencer = new SessionSequencer();
        var gate = new TaskCompletionSource();
        var handled = new List<int>();

        // Act
        var tasks = new[]
        {
            sequencer.Enqueue("session", async () =>
            {
                await gate.Task;
                handled.Add(1);
            }),
            sequencer.Enqueue("session", () =>
            {
                handled.Add(2);
                return Task.CompletedTask;
            }),
            sequencer.Enqueue("session", () =>
            {
                handled.Add(3);
                return Task.CompletedTask;
            }),
        };
        gate.SetResult();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal([1, 2, 3], handled);
    }

    [Fact]
    public async Task Given_ManyWorkItemsForOneSession_When_Enqueue_Then_NeverRunsTwoAtOnce()
    {
        // Arrange
        var sequencer = new SessionSequencer();
        var inFlight = 0;
        var maxInFlight = 0;

        async Task Work()
        {
            var current = Interlocked.Increment(ref inFlight);
            InterlockedMax(ref maxInFlight, current);

            for (var i = 0; i < 5; i++)
                await Task.Yield();

            Interlocked.Decrement(ref inFlight);
        }

        // Act
        var tasks = Enumerable.Range(0, 20).Select(_ => sequencer.Enqueue("session", Work)).ToArray();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(1, maxInFlight);
    }

    [Fact]
    public async Task Given_WorkQueuedForTwoSessions_When_Enqueue_Then_RunsSessionsInParallel()
    {
        // Arrange
        var sequencer = new SessionSequencer();
        var firstStarted = new TaskCompletionSource();
        var secondStarted = new TaskCompletionSource();

        // Act
        var first = sequencer.Enqueue("first", async () =>
        {
            firstStarted.SetResult();
            await secondStarted.Task;
        });
        var second = sequencer.Enqueue("second", async () =>
        {
            secondStarted.SetResult();
            await firstStarted.Task;
        });

        // Assert
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Given_WorkFailed_When_Enqueue_Then_RunsNextWorkOfSessionAndReturnsFailure()
    {
        // Arrange
        var sequencer = new SessionSequencer();
        var gate = new TaskCompletionSource();
        var secondRan = false;

        // Act
        var first = sequencer.Enqueue("session", async () =>
        {
            await gate.Task;
            throw new InvalidOperationException("Failed");
        });
        var second = sequencer.Enqueue("session", () =>
        {
            secondRan = true;
            return Task.CompletedTask;
        });
        gate.SetResult();
        await second.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Assert
        Assert.True(secondRan);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        Assert.Equal("Failed", exception.Message);
    }

    [Fact]
    public async Task Given_WorkOfSessionFinished_When_Enqueue_Then_RunsNewWork()
    {
        // Arrange
        var sequencer = new SessionSequencer();
        await sequencer.Enqueue("session", () => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var ran = false;

        // Act
        await sequencer.Enqueue(
            "session",
            () =>
            {
                ran = true;
                return Task.CompletedTask;
            }).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Assert
        Assert.True(ran);
    }

    [Fact]
    public async Task Given_IdleSession_When_Enqueue_Then_ReturnsBeforeWorkStarts()
    {
        // Arrange
        var sequencer = new SessionSequencer();
        var enqueueLock = new object();
        var startedInsideEnqueue = false;
        Task task;

        // Act
        lock (enqueueLock)
        {
            // The lock is reentrant, so only work that runs inline in Enqueue sees it as entered
            task = sequencer.Enqueue(
                "session",
                () =>
                {
                    startedInsideEnqueue = Monitor.IsEntered(enqueueLock);
                    return Task.CompletedTask;
                });
        }

        await task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Assert
        Assert.False(startedInsideEnqueue);
    }

    private static void InterlockedMax(ref int location, int value)
    {
        int current;
        do
        {
            current = Volatile.Read(ref location);
            if (current >= value)
                return;
        }
        while (Interlocked.CompareExchange(ref location, value, current) != current);
    }
}
