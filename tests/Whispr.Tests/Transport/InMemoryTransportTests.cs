using Microsoft.Extensions.Logging;
using Whispr.Tests.TestInfrastructure;
using Whispr.Transport;

namespace Whispr.Tests.Transport;

public sealed class InMemoryTransportTests
{
    [Fact]
    public async Task Given_SenderCancellationTokenCancelled_When_Send_Then_ListenerReceivesUncancelledToken()
    {
        // Arrange
        var transport = new InMemoryTransport(Mock.Of<ILogger<InMemoryTransport>>());
        var receivedToken = new TaskCompletionSource<CancellationToken>();

        await transport.StartListener(
            "queue",
            ["topic"],
            (_, cancellationToken) =>
            {
                receivedToken.SetResult(cancellationToken);
                return ValueTask.CompletedTask;
            },
            TestContext.Current.CancellationToken);

        using var senderCancellation = new CancellationTokenSource();
        await senderCancellation.CancelAsync();

        // Act
        await transport.Send("topic", SerializedEnvelopeFactory.Create(new TestMessage("Test")), senderCancellation.Token);

        // Assert
        var cancellationToken = await receivedToken.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(cancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task Given_SessionListener_When_MessagesOfOneSessionSent_Then_HandlesThemOneAtATimeInOrder()
    {
        // Arrange
        var transport = new InMemoryTransport(Mock.Of<ILogger<InMemoryTransport>>());
        var handledIds = new List<string>();
        var inFlight = 0;
        var maxInFlight = 0;
        var allHandled = new TaskCompletionSource();
        const int messageCount = 10;

        await transport.StartSessionListener(
            "queue",
            ["topic"],
            async (envelope, _) =>
            {
                var current = Interlocked.Increment(ref inFlight);
                InterlockedMax(ref maxInFlight, current);

                for (var i = 0; i < 5; i++)
                    await Task.Yield();

                handledIds.Add(envelope.MessageId);
                Interlocked.Decrement(ref inFlight);

                if (handledIds.Count == messageCount)
                    allHandled.SetResult();
            },
            TestContext.Current.CancellationToken);

        var envelopes = Enumerable.Range(0, messageCount)
            .Select(i => SerializedEnvelopeFactory.Create(new TestMessage(i.ToString())) with { SessionId = "session" })
            .ToArray();

        // Act
        foreach (var envelope in envelopes)
            await transport.Send("topic", envelope, TestContext.Current.CancellationToken);

        // Assert
        await allHandled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(envelopes.Select(x => x.MessageId), handledIds);
        Assert.Equal(1, maxInFlight);
    }

    [Fact]
    public async Task Given_SessionListener_When_MessagesOfDifferentSessionsSent_Then_HandlesSessionsInParallel()
    {
        // Arrange
        var transport = new InMemoryTransport(Mock.Of<ILogger<InMemoryTransport>>());
        var firstStarted = new TaskCompletionSource();
        var secondStarted = new TaskCompletionSource();
        var firstFinished = new TaskCompletionSource();
        var secondFinished = new TaskCompletionSource();

        await transport.StartSessionListener(
            "queue",
            ["topic"],
            async (envelope, _) =>
            {
                if (envelope.SessionId == "first")
                {
                    firstStarted.SetResult();
                    await secondStarted.Task;
                    firstFinished.SetResult();
                }
                else
                {
                    secondStarted.SetResult();
                    await firstStarted.Task;
                    secondFinished.SetResult();
                }
            },
            TestContext.Current.CancellationToken);

        // Act
        await transport.Send("topic", SerializedEnvelopeFactory.Create(new TestMessage("1")) with { SessionId = "first" }, TestContext.Current.CancellationToken);
        await transport.Send("topic", SerializedEnvelopeFactory.Create(new TestMessage("2")) with { SessionId = "second" }, TestContext.Current.CancellationToken);

        // Assert
        await Task.WhenAll(firstFinished.Task, secondFinished.Task).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Given_SessionListener_When_MessageWithoutSessionIdSent_Then_DoesntDeliverItAndLogsError()
    {
        // Arrange
        var logger = new Mock<ILogger<InMemoryTransport>>();
        var transport = new InMemoryTransport(logger.Object);
        var handledIds = new List<string>();
        var handled = new TaskCompletionSource();

        await transport.StartSessionListener(
            "queue",
            ["topic"],
            (envelope, _) =>
            {
                handledIds.Add(envelope.MessageId);
                handled.SetResult();
                return ValueTask.CompletedTask;
            },
            TestContext.Current.CancellationToken);

        var withoutSession = SerializedEnvelopeFactory.Create(new TestMessage("without"));
        var withSession = SerializedEnvelopeFactory.Create(new TestMessage("with")) with { SessionId = "session" };

        // Act
        await transport.Send("topic", withoutSession, TestContext.Current.CancellationToken);
        await transport.Send("topic", withSession, TestContext.Current.CancellationToken);

        // Assert
        await handled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal([withSession.MessageId], handledIds);
        logger.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task Given_SessionListenerAndListenerWithoutSessions_When_MessageWithoutSessionIdSent_Then_OnlyListenerWithoutSessionsReceivesIt()
    {
        // Arrange
        var transport = new InMemoryTransport(Mock.Of<ILogger<InMemoryTransport>>());
        var sessionListenerHandled = new List<string>();
        var plainListenerHandled = new TaskCompletionSource<string>();

        await transport.StartSessionListener(
            "session-queue",
            ["topic"],
            (envelope, _) =>
            {
                sessionListenerHandled.Add(envelope.MessageId);
                return ValueTask.CompletedTask;
            },
            TestContext.Current.CancellationToken);

        await transport.StartListener(
            "plain-queue",
            ["topic"],
            (envelope, _) =>
            {
                plainListenerHandled.SetResult(envelope.MessageId);
                return ValueTask.CompletedTask;
            },
            TestContext.Current.CancellationToken);

        var sentEnvelope = SerializedEnvelopeFactory.Create(new TestMessage("Test"));

        // Act
        await transport.Send("topic", sentEnvelope, TestContext.Current.CancellationToken);

        // Assert
        var handledId = await plainListenerHandled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(sentEnvelope.MessageId, handledId);
        Assert.Empty(sessionListenerHandled);
    }

    [Fact]
    public async Task Given_SessionListenerFailingOnFirstMessage_When_MessagesOfOneSessionSent_Then_HandlesTheNextMessage()
    {
        // Arrange
        var transport = new InMemoryTransport(Mock.Of<ILogger<InMemoryTransport>>());
        var secondHandled = new TaskCompletionSource();
        var first = SerializedEnvelopeFactory.Create(new TestMessage("first")) with { SessionId = "session" };
        var second = SerializedEnvelopeFactory.Create(new TestMessage("second")) with { SessionId = "session" };

        await transport.StartSessionListener(
            "queue",
            ["topic"],
            (envelope, _) =>
            {
                if (envelope.MessageId == first.MessageId)
                    throw new InvalidOperationException("Failed");

                secondHandled.SetResult();
                return ValueTask.CompletedTask;
            },
            TestContext.Current.CancellationToken);

        // Act
        await transport.Send("topic", first, TestContext.Current.CancellationToken);
        await transport.Send("topic", second, TestContext.Current.CancellationToken);

        // Assert
        await secondHandled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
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

    private sealed record TestMessage(string Text);
}
