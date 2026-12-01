namespace Whispr.Transport;

/// <summary>
/// Represents a transport that sends and receives messages.
/// </summary>
public interface ITransport
{
    /// <summary>
    /// Sends a message.
    /// </summary>
    /// <param name="topicName">The name of the topic to send the message to.</param>
    /// <param name="envelope">The serialized message envelope.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    ValueTask Send(
        string topicName,
        SerializedEnvelope envelope,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts listening for messages on the specified queue.
    /// </summary>
    /// <param name="queueName">The name of the queue to listen on.</param>
    /// <param name="topicNames">The names of the topics to subscribe to.</param>
    /// <param name="messageCallback">The callback that is invoked when a message is received on the queue.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    ValueTask StartListener(
        string queueName,
        string[] topicNames,
        Func<SerializedEnvelope, CancellationToken, ValueTask> messageCallback,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts listening for messages on the specified queue, handling the messages of a session one at a time and in
    /// the order they were received.
    /// </summary>
    /// <param name="queueName">The name of the queue to listen on.</param>
    /// <param name="topicNames">The names of the topics to subscribe to.</param>
    /// <param name="messageCallback">The callback that is invoked when a message is received on the queue.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <exception cref="NotSupportedException">The transport does not support sessions.</exception>
    ValueTask StartSessionListener(
        string queueName,
        string[] topicNames,
        Func<SerializedEnvelope, CancellationToken, ValueTask> messageCallback,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"The transport {GetType().Name} does not support sessions.");

    /// <summary>
    /// Stops all listeners for this transport.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    ValueTask StopListeners(CancellationToken cancellationToken = default);
}
