using Whispr.IntegrationTests.TestInfrastructure;

namespace Whispr.IntegrationTests;

public sealed class SessionTests(HostFixture hostFixture)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Given_SessionHandlerRegistered_When_MessagesPublishedInOneSession_Then_HandledOneAtATimeInPublishOrder()
    {
        // Arrange
        var sessionId = NewSessionId();
        const int messageCount = 20;
        var messages = Enumerable.Range(0, messageCount).Select(sequence => (sessionId, new PerchTaken(sequence)));

        // Act
        await Publish(messages);

        // Assert
        Assert.True(await PerchHandler.WaitForHandled(sessionId, messageCount, Timeout, TestContext.Current.CancellationToken));
        Assert.Equal(Enumerable.Range(0, messageCount), PerchHandler.GetHandledSequences(sessionId));
        Assert.Equal(1, PerchHandler.GetMaxInFlight(sessionId));
    }

    [Fact]
    public async Task Given_SessionHandlerRegistered_When_MessagesOfSeveralSessionsPublishedTogether_Then_EverySessionInOrderAndSessionsInParallel()
    {
        // Arrange
        var sessionIds = Enumerable.Range(0, 4).Select(_ => NewSessionId()).ToArray();
        const int messageCount = 5;
        var messages = Enumerable.Range(0, messageCount)
            .SelectMany(sequence => sessionIds.Select(sessionId => (sessionId, new PerchTaken(sequence))));

        // Act
        await Publish(messages);

        // Assert
        foreach (var sessionId in sessionIds)
            Assert.True(await PerchHandler.WaitForHandled(sessionId, messageCount, Timeout, TestContext.Current.CancellationToken));

        foreach (var sessionId in sessionIds)
        {
            Assert.Equal(Enumerable.Range(0, messageCount), PerchHandler.GetHandledSequences(sessionId));
            Assert.Equal(1, PerchHandler.GetMaxInFlight(sessionId));
        }

        Assert.True(SessionsOverlapped(sessionIds), "No two sessions were handled at the same time");
    }

    [Fact]
    public async Task Given_HandlerFailingForMessageOfSession_When_MessagesPublishedInSession_Then_MessageRetriedBeforeLaterMessages()
    {
        // Arrange
        var sessionId = NewSessionId();
        PerchTaken[] messages = [new(0), new(1), new(2, Failures: 2), new(3), new(4)];

        // Act
        await Publish(messages.Select(message => (sessionId, message)));

        // Assert
        Assert.True(await PerchHandler.WaitForHandled(sessionId, messages.Length, Timeout, TestContext.Current.CancellationToken));
        Assert.Equal(["0", "1", "2!", "2!", "2", "3", "4"], PerchHandler.GetLog(sessionId));
        Assert.Equal(1, PerchHandler.GetMaxInFlight(sessionId));
    }

    [Fact]
    public async Task Given_SessionHandlerRegistered_When_DeferredMessagePublishedInSession_Then_MessageHandledAfterDeferral()
    {
        // Arrange
        var sessionId = NewSessionId();
        var deferredUntil = DateTimeOffset.UtcNow.AddSeconds(3);

        // Act
        await Publish([(sessionId, new PerchTaken(0))], options => options.Defer(deferredUntil));

        // Assert
        Assert.True(await PerchHandler.WaitForHandled(sessionId, 1, Timeout, TestContext.Current.CancellationToken));

        // Allow for clock skew with the broker
        var handledAtUtc = PerchHandler.GetHandledAtUtc(sessionId, 0);
        Assert.True(handledAtUtc >= deferredUntil.UtcDateTime.AddSeconds(-1), $"Handled at {handledAtUtc:O}, deferred until {deferredUntil:O}");
    }

    [Fact]
    public async Task Given_SessionHandlerRegistered_When_MessagePublishedWithoutSession_Then_NeverHandledAndLaterSessionMessageStillHandled()
    {
        // Arrange
        var sessionId = NewSessionId();
        var sessionlessCountBefore = PerchHandler.GetSessionlessCount();

        // Act
        await PublishWithoutSession(new PerchTaken(0));
        await Publish([(sessionId, new PerchTaken(1))]);

        // Assert
        Assert.True(await PerchHandler.WaitForHandled(sessionId, 1, Timeout, TestContext.Current.CancellationToken));
        Assert.Equal(sessionlessCountBefore, PerchHandler.GetSessionlessCount());
    }

    private static string NewSessionId() => Guid.NewGuid().ToString("N");

    private static bool SessionsOverlapped(string[] sessionIds)
    {
        var intervals = sessionIds
            .SelectMany(sessionId => PerchHandler.GetIntervals(sessionId).Select(interval => (SessionId: sessionId, interval.Start, interval.End)))
            .ToArray();

        return intervals.Any(a => intervals.Any(b => a.SessionId != b.SessionId && a.Start < b.End && b.Start < a.End));
    }

    private async ValueTask PublishWithoutSession(PerchTaken message)
    {
        using var serviceScope = hostFixture.CreateScope();
        var dbContext = serviceScope.ServiceProvider.GetRequiredService<DataContext>();
        var messagePublisher = serviceScope.ServiceProvider.GetRequiredService<IMessagePublisher>();

        await messagePublisher.Publish(message, cancellationToken: TestContext.Current.CancellationToken);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async ValueTask Publish(IEnumerable<(string SessionId, PerchTaken Message)> messages, Action<PublishOptions>? configure = null)
    {
        using var serviceScope = hostFixture.CreateScope();
        var dbContext = serviceScope.ServiceProvider.GetRequiredService<DataContext>();
        var messagePublisher = serviceScope.ServiceProvider.GetRequiredService<IMessagePublisher>();

        foreach (var (sessionId, message) in messages)
        {
            await messagePublisher.Publish(
                message,
                options =>
                {
                    configure?.Invoke(options);
                    options.InSession(sessionId);
                },
                TestContext.Current.CancellationToken);
        }

        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
