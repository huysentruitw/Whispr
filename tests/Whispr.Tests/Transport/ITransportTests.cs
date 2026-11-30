using Whispr.Transport;

namespace Whispr.Tests.Transport;

public sealed class ITransportTests
{
    [Fact]
    public void Given_TransportWithoutSessionSupport_When_StartSessionListener_Then_ThrowsNotSupportedException()
    {
        // Arrange
        ITransport transport = new TransportWithoutSessions();

        // Act & Assert
        var exception = Assert.Throws<NotSupportedException>(
            () => transport.StartSessionListener("queue", ["topic"], (_, _) => ValueTask.CompletedTask, TestContext.Current.CancellationToken));

        Assert.Contains(nameof(TransportWithoutSessions), exception.Message);
    }

    private sealed class TransportWithoutSessions : ITransport
    {
        public ValueTask Send(string topicName, SerializedEnvelope envelope, CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;

        public ValueTask StartListener(string queueName, string[] topicNames, Func<SerializedEnvelope, CancellationToken, ValueTask> messageCallback, CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;

        public ValueTask StopListeners(CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;
    }
}
