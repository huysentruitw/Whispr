using System.Text;
using RabbitMQ.Client;
using Whispr.IntegrationTests.TestInfrastructure;
using Whispr.Transport;

namespace Whispr.IntegrationTests;

public sealed class RabbitMqSessionTests
{
    [Fact]
    public async Task Given_QueueDeclaredWithoutSessions_When_StartSessionListener_Then_ThrowsInvalidOperationException()
    {
        // Arrange
        Assert.SkipUnless(TestConfiguration.UseRabbitMq, "Only applies to RabbitMQ");
        await using var transportHost = TransportHost.Create();
        var (queueName, topicName) = NewNames();

        await transportHost.Transport.StartListener(queueName, [topicName], (_, _) => ValueTask.CompletedTask, TestContext.Current.CancellationToken);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await transportHost.Transport.StartSessionListener(queueName, [topicName], (_, _) => ValueTask.CompletedTask, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Given_QueueDeclaredWithSessions_When_StartListener_Then_ThrowsInvalidOperationException()
    {
        // Arrange
        Assert.SkipUnless(TestConfiguration.UseRabbitMq, "Only applies to RabbitMQ");
        await using var transportHost = TransportHost.Create();
        var (queueName, topicName) = NewNames();

        await transportHost.Transport.StartSessionListener(queueName, [topicName], (_, _) => ValueTask.CompletedTask, TestContext.Current.CancellationToken);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await transportHost.Transport.StartListener(queueName, [topicName], (_, _) => ValueTask.CompletedTask, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Given_SessionQueue_When_MessageWithoutSessionIdSent_Then_DeadLettersMessageWithReason()
    {
        // Arrange
        Assert.SkipUnless(TestConfiguration.UseRabbitMq, "Only applies to RabbitMQ");
        await using var transportHost = TransportHost.Create();
        var (queueName, topicName) = NewNames();
        var handledCount = 0;

        await transportHost.Transport.StartSessionListener(
            queueName,
            [topicName],
            (_, _) =>
            {
                Interlocked.Increment(ref handledCount);
                return ValueTask.CompletedTask;
            },
            TestContext.Current.CancellationToken);

        var envelope = new SerializedEnvelope
        {
            Body = "{}",
            MessageType = "Test.Message",
            MessageId = Guid.NewGuid().ToString("N"),
            CorrelationId = null,
            DeferredUntil = null,
        };

        // Act
        await transportHost.Transport.Send(topicName, envelope, TestContext.Current.CancellationToken);

        // Assert
        var deadLetter = await GetDeadLetter($"{queueName}.dead-letter", TimeSpan.FromSeconds(20));
        Assert.NotNull(deadLetter);
        Assert.Equal(envelope.MessageId, deadLetter.BasicProperties.MessageId);
        Assert.Equal("Missing session ID", Encoding.UTF8.GetString((byte[])deadLetter.BasicProperties.Headers!["DeadLetterReason"]!));
        Assert.Equal(0, handledCount);
    }

    private static (string QueueName, string TopicName) NewNames()
    {
        var id = Guid.NewGuid().ToString("N");
        return ($"session-test-queue-{id}", $"session-test-topic-{id}");
    }

    private static async Task<BasicGetResult?> GetDeadLetter(string deadLetterQueueName, TimeSpan timeout)
    {
        var factory = new ConnectionFactory { Uri = new Uri(RabbitMqFixture.ConnectionString) };
        await using var connection = await factory.CreateConnectionAsync(TestContext.Current.CancellationToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: TestContext.Current.CancellationToken);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(timeout);

        try
        {
            while (true)
            {
                var result = await channel.BasicGetAsync(deadLetterQueueName, autoAck: true, cts.Token);
                if (result is not null)
                    return result;

                await Task.Delay(TimeSpan.FromMilliseconds(50), cts.Token);
            }
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private sealed class TransportHost : IAsyncDisposable
    {
        private readonly ServiceProvider _serviceProvider;

        private TransportHost(ServiceProvider serviceProvider, ITransport transport)
        {
            _serviceProvider = serviceProvider;
            Transport = transport;
        }

        public ITransport Transport { get; }

        public static TransportHost Create()
        {
            var busName = $"session-test-bus-{Guid.NewGuid():N}";
            var services = new ServiceCollection().AddLogging();
            services.AddWhispr(busName).AddRabbitMqTransport(options => options.ConnectionString = RabbitMqFixture.ConnectionString);

            var serviceProvider = services.BuildServiceProvider();
            return new TransportHost(serviceProvider, serviceProvider.GetRequiredKeyedService<ITransport>(busName));
        }

        public async ValueTask DisposeAsync()
        {
            await Transport.StopListeners();
            await _serviceProvider.DisposeAsync();
        }
    }
}
