namespace Whispr.EntityFrameworkCore;

internal sealed class Outbox<TDbContext>(TDbContext dbContext, OutboxProcessorTrigger<TDbContext> trigger) : IOutbox
    where TDbContext : DbContext
{
    public async ValueTask Add(string topicName, SerializedEnvelope envelope, CancellationToken cancellationToken = default)
    {
        // Without the column, the message would silently leave its session
        if (envelope.SessionId is not null && !StoresSessionId())
        {
            throw new InvalidOperationException(
                $"The outbox of {typeof(TDbContext).Name} does not store the session ID of a message. " +
                $"Enable sessions when calling {nameof(ModelBuilderExtensions.AddOutboxMessageEntity)} and add a migration.");
        }

        var traceParent = Activity.Current?.Id;

        var outboxMessage = new OutboxMessage
        {
            Body = envelope.Body,
            MessageType = envelope.MessageType,
            MessageId = envelope.MessageId,
            CorrelationId = envelope.CorrelationId,
            TraceParent = traceParent,
            DeferredUntil = envelope.DeferredUntil?.ToUniversalTime(),
            SessionId = envelope.SessionId,
            DestinationTopicName = topicName,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };

        await dbContext.Set<OutboxMessage>()
            .AddAsync(outboxMessage, cancellationToken);
    }

    private bool StoresSessionId()
        => dbContext.Model.FindEntityType(typeof(OutboxMessage))?.FindProperty(nameof(OutboxMessage.SessionId)) is not null;

    public void Dispose()
    {
        // When this instance is disposed, everything should be saved to the database,
        // so the trigger should be released to allow the outbox processor to run.
        trigger.Release();
    }

    public ValueTask DisposeAsync()
    {
        // When this instance is disposed, everything should be saved to the database,
        // so the trigger should be released to allow the outbox processor to run.
        trigger.Release();
        return ValueTask.CompletedTask;
    }
}
