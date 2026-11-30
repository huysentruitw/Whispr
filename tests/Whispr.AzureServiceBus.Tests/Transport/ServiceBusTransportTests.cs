using Azure;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using Microsoft.Extensions.Logging.Abstractions;
using Whispr.AzureServiceBus.Conventions;
using Whispr.AzureServiceBus.Management;
using Whispr.AzureServiceBus.Transport;

namespace Whispr.AzureServiceBus.Tests.Transport;

public sealed class ServiceBusTransportTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(5, 16)]
    [InlineData(6, 30)]
    [InlineData(1_000, 30)]
    public void Given_DeliveryCount_When_GetRetryDelay_Then_ReturnsExponentialDelayCappedAtMax(int deliveryCount, int expectedSeconds)
    {
        // Act
        var delay = ServiceBusTransport.GetRetryDelay(deliveryCount, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30));

        // Assert
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), delay);
    }

    [Fact]
    public void Given_ZeroBackoffBase_When_GetRetryDelay_Then_ReturnsZero()
    {
        // Act
        var delay = ServiceBusTransport.GetRetryDelay(3, TimeSpan.Zero, TimeSpan.FromSeconds(30));

        // Assert
        Assert.Equal(TimeSpan.Zero, delay);
    }

    [Theory]
    [InlineData(60, false)]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    [InlineData(-6, true)]
    [InlineData(-60, true)]
    public void Given_LockedUntil_When_IsLockExpired_Then_OnlyReturnsTrueBeyondClockSkewTolerance(int lockedUntilOffsetSeconds, bool expected)
    {
        // Arrange
        var now = new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero);
        var lockedUntil = now.AddSeconds(lockedUntilOffsetSeconds);

        // Act
        var expired = ServiceBusTransport.IsLockExpired(lockedUntil, now);

        // Assert
        Assert.Equal(expected, expired);
    }


    [Theory]
    [InlineData(0, false)]
    [InlineData(59, false)]
    [InlineData(60, false)]
    [InlineData(61, true)]
    [InlineData(300, true)]
    public void Given_HoldDuration_When_IsSessionHeldTooLong_Then_OnlyReturnsTrueBeyondOneMinute(int holdDurationSeconds, bool expected)
    {
        // Act
        var heldTooLong = ServiceBusTransport.IsSessionHeldTooLong(TimeSpan.FromSeconds(holdDurationSeconds));

        // Assert
        Assert.Equal(expected, heldTooLong);
    }

    [Fact]
    public void Given_EnvelopeWithSessionId_When_CreateServiceBusMessage_Then_SetsSessionId()
    {
        // Arrange
        var envelope = CreateEnvelope() with { SessionId = "session-1" };

        // Act
        var message = ServiceBusTransport.CreateServiceBusMessage(envelope);

        // Assert
        Assert.Equal("session-1", message.SessionId);
    }

    [Fact]
    public void Given_EnvelopeWithoutSessionId_When_CreateServiceBusMessage_Then_SessionIdIsNull()
    {
        // Act
        var message = ServiceBusTransport.CreateServiceBusMessage(CreateEnvelope());

        // Assert
        Assert.Null(message.SessionId);
    }

    [Fact]
    public async Task Given_HandledMessage_When_ProcessMessage_Then_CompletesMessage()
    {
        // Arrange
        var transport = CreateTransport();
        var settlements = new Settlements();
        SerializedEnvelope? receivedEnvelope = null;

        // Act
        await transport.ProcessMessage(
            settlements.Receive(CreateReceivedMessage(sessionId: "session-1")),
            (envelope, _) =>
            {
                receivedEnvelope = envelope;
                return ValueTask.CompletedTask;
            });

        // Assert
        Assert.Equal(["Complete"], settlements.Actions);
        Assert.NotNull(receivedEnvelope);
        Assert.Equal("session-1", receivedEnvelope.SessionId);
        Assert.Equal("Test.Message", receivedEnvelope.MessageType);
        Assert.Equal("message-1", receivedEnvelope.MessageId);
        Assert.Equal("{}", receivedEnvelope.Body);
    }

    [Fact]
    public async Task Given_MessageWithoutSessionId_When_ProcessMessage_Then_EnvelopeHasNoSessionId()
    {
        // Arrange
        var transport = CreateTransport();
        var settlements = new Settlements();
        SerializedEnvelope? receivedEnvelope = null;

        // Act
        await transport.ProcessMessage(
            settlements.Receive(CreateReceivedMessage()),
            (envelope, _) =>
            {
                receivedEnvelope = envelope;
                return ValueTask.CompletedTask;
            });

        // Assert
        Assert.NotNull(receivedEnvelope);
        Assert.Null(receivedEnvelope.SessionId);
    }

    [Fact]
    public async Task Given_HandlerThrows_When_ProcessMessage_Then_AbandonsMessageWithoutCompleting()
    {
        // Arrange
        var transport = CreateTransport();
        var settlements = new Settlements();

        // Act
        await transport.ProcessMessage(
            settlements.Receive(CreateReceivedMessage(sessionId: "session-1")),
            (_, _) => throw new InvalidOperationException("Failed"));

        // Assert
        Assert.Equal(["Abandon"], settlements.Actions);
        Assert.NotNull(settlements.AbandonProperties);
        Assert.Equal(nameof(InvalidOperationException), settlements.AbandonProperties["ExceptionType"]);
        Assert.Equal("Failed", settlements.AbandonProperties["ExceptionMessage"]);
    }

    [Fact]
    public async Task Given_UnsupportedMessageType_When_ProcessMessage_Then_DeadLettersMessage()
    {
        // Arrange
        var transport = CreateTransport();
        var settlements = new Settlements();
        var exception = new UnsupportedMessageTypeException(typeof(ServiceBusTransportTests), "Test.Message");

        // Act
        await transport.ProcessMessage(
            settlements.Receive(CreateReceivedMessage(sessionId: "session-1")),
            (_, _) => throw exception);

        // Assert
        Assert.Equal(["DeadLetter"], settlements.Actions);
        Assert.Equal("Unsupported message type", settlements.DeadLetterReason);
        Assert.Equal(exception.Message, settlements.DeadLetterDescription);
    }

    [Fact]
    public async Task Given_DeserializationFails_When_ProcessMessage_Then_DeadLettersMessage()
    {
        // Arrange
        var transport = CreateTransport();
        var settlements = new Settlements();
        var exception = new MessageDeserializationException("Test.Message", new InvalidOperationException("Invalid body"));

        // Act
        await transport.ProcessMessage(
            settlements.Receive(CreateReceivedMessage(sessionId: "session-1")),
            (_, _) => throw exception);

        // Assert
        Assert.Equal(["DeadLetter"], settlements.Actions);
        Assert.Equal("Deserialization failed", settlements.DeadLetterReason);
        Assert.Equal("Invalid body", settlements.DeadLetterDescription);
    }

    [Fact]
    public async Task Given_MessageWithoutMessageType_When_ProcessMessage_Then_DeadLettersMessageWithoutHandling()
    {
        // Arrange
        var transport = CreateTransport();
        var settlements = new Settlements();
        var handled = false;

        // Act
        await transport.ProcessMessage(
            settlements.Receive(CreateReceivedMessage(sessionId: "session-1", includeMessageType: false)),
            (_, _) =>
            {
                handled = true;
                return ValueTask.CompletedTask;
            });

        // Assert
        Assert.False(handled);
        Assert.Equal(["DeadLetter"], settlements.Actions);
        Assert.Equal("Missing message type", settlements.DeadLetterReason);
    }


    [Fact]
    public async Task Given_ExistingQueueWithoutSessions_When_StartSessionListener_Then_ThrowsInvalidOperationExceptionWithoutStartingProcessor()
    {
        // Arrange
        var client = new Mock<ServiceBusClient>();
        var administrationClient = new Mock<ServiceBusAdministrationClient>();
        administrationClient
            .Setup(x => x.GetQueueAsync("queue", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(
                ServiceBusModelFactory.QueueProperties(
                    "queue",
                    lockDuration: TimeSpan.FromMinutes(1),
                    requiresSession: false,
                    defaultMessageTimeToLive: TimeSpan.FromHours(1),
                    autoDeleteOnIdle: TimeSpan.FromHours(1),
                    duplicateDetectionHistoryTimeWindow: TimeSpan.FromMinutes(1),
                    maxDeliveryCount: 1,
                    userMetadata: string.Empty,
                    status: EntityStatus.Active),
                Mock.Of<Response>()));

        var transport = CreateTransport(client.Object, administrationClient.Object, new AzureServiceBusOptions());

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await transport.StartSessionListener("queue", [], (_, _) => ValueTask.CompletedTask, TestContext.Current.CancellationToken));

        client.Verify(x => x.CreateSessionProcessor(It.IsAny<string>(), It.IsAny<ServiceBusSessionProcessorOptions>()), Times.Never);
    }

    private static ServiceBusTransport CreateTransport(ServiceBusClient client, ServiceBusAdministrationClient administrationClient, AzureServiceBusOptions options)
        => new(
            new SenderFactory(client),
            new ProcessorFactory(client),
            new EntityManager(administrationClient, new QueueCreationOptions(), new TopicCreationOptions()),
            Mock.Of<ISubscriptionNamingConvention>(),
            options,
            NullLogger<ServiceBusTransport>.Instance);
    private static ServiceBusTransport CreateTransport()
    {
        var client = new Mock<ServiceBusClient>();
        var administrationClient = new Mock<ServiceBusAdministrationClient>();

        return new ServiceBusTransport(
            new SenderFactory(client.Object),
            new ProcessorFactory(client.Object),
            new EntityManager(administrationClient.Object, new QueueCreationOptions(), new TopicCreationOptions()),
            Mock.Of<ISubscriptionNamingConvention>(),
            new AzureServiceBusOptions(),
            NullLogger<ServiceBusTransport>.Instance);
    }

    private static SerializedEnvelope CreateEnvelope()
        => new()
        {
            Body = "{}",
            MessageType = "Test.Message",
            MessageId = "message-1",
            CorrelationId = "correlation-1",
            DeferredUntil = null,
        };

    private static ServiceBusReceivedMessage CreateReceivedMessage(string? sessionId = null, bool includeMessageType = true)
        => ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString("{}"),
            messageId: "message-1",
            sessionId: sessionId,
            correlationId: "correlation-1",
            properties: includeMessageType ? new Dictionary<string, object> { ["MessageType"] = "Test.Message" } : new Dictionary<string, object>(),
            deliveryCount: 1);

    private sealed class Settlements
    {
        public List<string> Actions { get; } = [];

        public IDictionary<string, object>? AbandonProperties { get; private set; }

        public string? DeadLetterReason { get; private set; }

        public string? DeadLetterDescription { get; private set; }

        public ReceivedMessage Receive(ServiceBusReceivedMessage message)
            => new(
                message,
                "queue",
                CancellationToken.None,
                (_, _) =>
                {
                    Actions.Add("Complete");
                    return Task.CompletedTask;
                },
                (_, properties, _) =>
                {
                    Actions.Add("Abandon");
                    AbandonProperties = properties;
                    return Task.CompletedTask;
                },
                (_, reason, description, _) =>
                {
                    Actions.Add("DeadLetter");
                    DeadLetterReason = reason;
                    DeadLetterDescription = description;
                    return Task.CompletedTask;
                });
    }
}
