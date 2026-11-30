using System.Collections.Concurrent;

namespace Whispr.Transport;

internal sealed class InMemoryTransport(ILogger<InMemoryTransport> logger) : ITransport
{
    // Listener arrays are never mutated, but replaced, so Send can safely iterate a snapshot
    private readonly ConcurrentDictionary<string, Listener[]> _listeners = new();

    public ValueTask StartListener(string queueName, string[] topicNames, Func<SerializedEnvelope, CancellationToken, ValueTask> messageCallback, CancellationToken cancellationToken = default)
        => AddListener(topicNames, new Listener(queueName, messageCallback, SessionSequencer: null));

    public ValueTask StartSessionListener(string queueName, string[] topicNames, Func<SerializedEnvelope, CancellationToken, ValueTask> messageCallback, CancellationToken cancellationToken = default)
        => AddListener(topicNames, new Listener(queueName, messageCallback, new SessionSequencer()));

    private ValueTask AddListener(string[] topicNames, Listener listener)
    {
        foreach (var topicName in topicNames)
        {
            _listeners.AddOrUpdate(
                topicName,
                _ => [listener],
                (_, existingListeners) => [.. existingListeners, listener]);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask Send(string topicName, SerializedEnvelope envelope, CancellationToken cancellationToken = default)
    {
        if (!_listeners.TryGetValue(topicName, out var listeners))
            return ValueTask.CompletedTask; // No listeners for this topic

        foreach (var listener in listeners)
        {
            if (listener.SessionSequencer is null)
            {
                // Execute callbacks from a fire-and-forget task to simulate async message bus behavior
                Task.Run(() => Process(listener, envelope), CancellationToken.None);
            }
            else if (envelope.SessionId is null)
            {
                logger.LogError(
                    "Dropping message with ID {MessageId} and correlation ID {CorrelationId}: queue {QueueName} requires sessions, but the message has no session ID",
                    envelope.MessageId,
                    envelope.CorrelationId,
                    listener.QueueName);
            }
            else
            {
                _ = listener.SessionSequencer.Enqueue(envelope.SessionId, () => Process(listener, envelope));
            }
        }

        return ValueTask.CompletedTask;
    }

    private async Task Process(Listener listener, SerializedEnvelope envelope)
    {
        try
        {
            await listener.MessageCallback(envelope, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to process message with ID {MessageId} and correlation ID {CorrelationId}",
                envelope.MessageId,
                envelope.CorrelationId);
        }
    }

    public ValueTask StopListeners(CancellationToken cancellationToken = default)
    {
        _listeners.Clear();
        return ValueTask.CompletedTask;
    }

    private sealed record Listener(
        string QueueName,
        Func<SerializedEnvelope, CancellationToken, ValueTask> MessageCallback,
        SessionSequencer? SessionSequencer);
}
