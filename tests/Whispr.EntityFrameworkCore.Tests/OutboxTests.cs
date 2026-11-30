using Whispr.EntityFrameworkCore.Entities;
using Whispr.EntityFrameworkCore.Processing;

namespace Whispr.EntityFrameworkCore.Tests;

public sealed class OutboxTests
{
    [Fact]
    public async Task Given_SessionsNotEnabledAndEnvelopeWithSessionId_When_Add_Then_ThrowsInvalidOperationException()
    {
        // Arrange
        await using var dbContext = new OutboxDbContext<WithoutSessions>(CreateOptions<WithoutSessions>());
        var outbox = new Outbox<OutboxDbContext<WithoutSessions>>(dbContext, new OutboxProcessorTrigger<OutboxDbContext<WithoutSessions>>());

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await outbox.Add("topic", CreateEnvelope() with { SessionId = "session-1" }, TestContext.Current.CancellationToken));

        Assert.Empty(dbContext.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Given_SessionsNotEnabledAndEnvelopeWithoutSessionId_When_Add_Then_AddsMessage()
    {
        // Arrange
        await using var dbContext = new OutboxDbContext<WithoutSessions>(CreateOptions<WithoutSessions>());
        var outbox = new Outbox<OutboxDbContext<WithoutSessions>>(dbContext, new OutboxProcessorTrigger<OutboxDbContext<WithoutSessions>>());

        // Act
        await outbox.Add("topic", CreateEnvelope(), TestContext.Current.CancellationToken);

        // Assert
        var entry = Assert.Single(dbContext.ChangeTracker.Entries<OutboxMessage>());
        Assert.Null(entry.Entity.SessionId);
    }

    [Fact]
    public async Task Given_SessionsEnabledAndEnvelopeWithSessionId_When_Add_Then_AddsMessageWithSessionId()
    {
        // Arrange
        await using var dbContext = new OutboxDbContext<WithSessions>(CreateOptions<WithSessions>());
        var outbox = new Outbox<OutboxDbContext<WithSessions>>(dbContext, new OutboxProcessorTrigger<OutboxDbContext<WithSessions>>());

        // Act
        await outbox.Add("topic", CreateEnvelope() with { SessionId = "session-1" }, TestContext.Current.CancellationToken);

        // Assert
        var entry = Assert.Single(dbContext.ChangeTracker.Entries<OutboxMessage>());
        Assert.Equal("session-1", entry.Entity.SessionId);
    }

    private static DbContextOptions<OutboxDbContext<TSessions>> CreateOptions<TSessions>()
        where TSessions : ISessionsSetting
        => new DbContextOptionsBuilder<OutboxDbContext<TSessions>>()
            .UseSqlServer("Server=unused")
            .Options;

    private static SerializedEnvelope CreateEnvelope()
        => new()
        {
            Body = "{}",
            MessageType = "Test.Message",
            MessageId = "message-1",
            CorrelationId = "correlation-1",
            DeferredUntil = null,
        };

    private interface ISessionsSetting
    {
        static abstract bool Enabled { get; }
    }

    private sealed class WithSessions : ISessionsSetting
    {
        public static bool Enabled => true;
    }

    private sealed class WithoutSessions : ISessionsSetting
    {
        public static bool Enabled => false;
    }

    private sealed class OutboxDbContext<TSessions>(DbContextOptions<OutboxDbContext<TSessions>> options) : DbContext(options)
        where TSessions : ISessionsSetting
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.AddOutboxMessageEntity(enableSessions: TSessions.Enabled);
    }
}
