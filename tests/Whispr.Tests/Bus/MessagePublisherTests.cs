using System.Runtime.CompilerServices;
using System.Text.Json;
using Whispr.Bus;
using Whispr.Conventions;
using Whispr.Filtering;
using Whispr.Outbox;
using Whispr.Tests.TestInfrastructure;

namespace Whispr.Tests.Bus;

public sealed class MessagePublisherTests
{
    [Fact]
    public async Task Given_NoPublishFilters_When_Publish_Then_SendsMessageDirectly()
    {
        // Arrange
        var testHarness = TestHarness.Create([]);
        var message = new TestMessage("Test content");

        // Act
        await testHarness.Publisher.Publish(message, null, CancellationToken.None);

        // Assert
        testHarness.MessageSender.Verify(
            x => x.Send(
                It.Is<string>(topic => topic == "topic-TestMessage"),
                It.Is<SerializedEnvelope>(env =>
                    env.MessageType == typeof(TestMessage).FullName),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Given_PublishFilters_When_Publish_Then_AppliesFiltersInRegistrationOrder()
    {
        // Arrange
        var filterCallOrder = new List<string>();
        var filter1 = new TestPublishFilter(_ => filterCallOrder.Add("Filter1"));
        var filter2 = new TestPublishFilter(_ => filterCallOrder.Add("Filter2"));

        var testHarness = TestHarness.Create([filter1, filter2]);
        var message = new TestMessage("Test content");

        // Act
        await testHarness.Publisher.Publish(message, null, CancellationToken.None);

        // Assert
        Assert.Equal(["Filter1", "Filter2"], filterCallOrder);
    }

    [Fact]
    public async Task Given_OutboxAvailable_When_Publish_Then_AddsToOutbox()
    {
        // Arrange
        var testHarness = TestHarness.CreateWithOutbox();
        var message = new TestMessage("Test content");

        // Act
        await testHarness.Publisher.Publish(message, null, CancellationToken.None);

        // Assert
        testHarness.Outbox!.Verify(
            x => x.Add(
                It.Is<string>(topic => topic == "topic-TestMessage"),
                It.IsAny<SerializedEnvelope>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        testHarness.VerifyTransportNotUsed();
    }

    [Fact]
    public async Task Given_PublishOptions_When_Publish_Then_AppliesOptions()
    {
        // Arrange
        var testHarness = TestHarness.Create([]);
        var message = new TestMessage("Test content");
        var correlationId = Guid.NewGuid().ToString();
        var deferredUntil = DateTimeOffset.UtcNow.AddHours(1);

        // Act
        await testHarness.Publisher.Publish(message, options =>
        {
            options.Correlate(correlationId);
            options.Defer(deferredUntil);
            options.Headers.Add("CustomHeader", "HeaderValue");
        }, CancellationToken.None);

        // Assert
        testHarness.MessageSender.Verify(
            x => x.Send(
                It.IsAny<string>(),
                It.Is<SerializedEnvelope>(env =>
                    env.CorrelationId == correlationId &&
                    env.DeferredUntil == deferredUntil),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Given_MessagePublishedAsBaseType_When_Publish_Then_UsesRuntimeType()
    {
        // Arrange
        var testHarness = TestHarness.Create([]);
        BaseTestMessage message = new DerivedTestMessage("Base content", "Derived content");
        SerializedEnvelope? sentEnvelope = null;
        testHarness.MessageSender
            .Setup(x => x.Send(It.IsAny<string>(), It.IsAny<SerializedEnvelope>(), It.IsAny<CancellationToken>()))
            .Callback<string, SerializedEnvelope, CancellationToken>((_, envelope, _) => sentEnvelope = envelope);

        // Act
        await testHarness.Publisher.Publish(message, null, CancellationToken.None);

        // Assert
        testHarness.MessageSender.Verify(
            x => x.Send(
                It.Is<string>(topic => topic == "topic-DerivedTestMessage"),
                It.Is<SerializedEnvelope>(env => env.MessageType == typeof(DerivedTestMessage).FullName),
                It.IsAny<CancellationToken>()),
            Times.Once);

        Assert.NotNull(sentEnvelope);
        var envelope = JsonSerializer.Deserialize<Envelope<DerivedTestMessage>>(sentEnvelope.Body);
        Assert.NotNull(envelope);
        Assert.Equal("Base content", envelope.Message.Text);
        Assert.Equal("Derived content", envelope.Message.Extra);
    }

    [Fact]
    public async Task Given_JsonSerializerOptions_When_Publish_Then_SerializesWithOptions()
    {
        // Arrange
        var jsonSerializerOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var testHarness = TestHarness.Create([], jsonSerializerOptions);
        var sentEnvelope = testHarness.CaptureSentEnvelope();

        // Act
        await testHarness.Publisher.Publish(new TestMessage("Test content"), null, CancellationToken.None);

        // Assert
        Assert.NotNull(sentEnvelope.Value);
        using var body = JsonDocument.Parse(sentEnvelope.Value.Body);
        Assert.Equal("Test content", body.RootElement.GetProperty("message").GetProperty("text").GetString());
    }

    [Fact]
    public async Task Given_JsonSerializerOptionsAndMessagePublishedAsBaseType_When_Publish_Then_SerializesRuntimeTypeWithOptions()
    {
        // Arrange
        var jsonSerializerOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var testHarness = TestHarness.Create([], jsonSerializerOptions);
        var sentEnvelope = testHarness.CaptureSentEnvelope();
        BaseTestMessage message = new DerivedTestMessage("Base content", "Derived content");

        // Act
        await testHarness.Publisher.Publish(message, null, CancellationToken.None);

        // Assert
        Assert.NotNull(sentEnvelope.Value);
        using var body = JsonDocument.Parse(sentEnvelope.Value.Body);
        Assert.False(body.RootElement.TryGetProperty("Message", out _));
        var messageElement = body.RootElement.GetProperty("message");
        Assert.Equal("Base content", messageElement.GetProperty("text").GetString());
        Assert.Equal("Derived content", messageElement.GetProperty("extra").GetString());
    }

    [Fact]
    public async Task Given_MessageTypeAlias_When_Publish_Then_UsesFullName()
    {
        // Arrange
        var testHarness = TestHarness.Create([]);
        var sentEnvelope = testHarness.CaptureSentEnvelope();

        // Act
        await testHarness.Publisher.Publish(new AliasedTestMessage("Test content"), null, CancellationToken.None);

        // Assert
        Assert.NotNull(sentEnvelope.Value);
        Assert.Equal(typeof(AliasedTestMessage).FullName, sentEnvelope.Value.MessageType);
    }

    [Fact]
    public async Task Given_PublishAsAlias_When_Publish_Then_UsesAlias()
    {
        // Arrange
        var testHarness = TestHarness.Create([]);
        var sentEnvelope = testHarness.CaptureSentEnvelope();

        // Act
        await testHarness.Publisher.Publish(new PublishedAsAliasTestMessage("Test content"), null, CancellationToken.None);

        // Assert
        Assert.NotNull(sentEnvelope.Value);
        Assert.Equal("Old.Namespace.PublishedAsAliasTestMessage", sentEnvelope.Value.MessageType);

        var envelope = JsonSerializer.Deserialize<Envelope<PublishedAsAliasTestMessage>>(sentEnvelope.Value.Body);
        Assert.NotNull(envelope);
        Assert.Equal("Old.Namespace.PublishedAsAliasTestMessage", envelope.MessageType);
    }

    [Fact]
    public async Task Given_PublishAsAlias_When_Publish_Then_UsesTopicOfMessageType()
    {
        // Arrange
        var testHarness = TestHarness.Create([]);

        // Act
        await testHarness.Publisher.Publish(new PublishedAsAliasTestMessage("Test content"), null, CancellationToken.None);

        // Assert
        testHarness.MessageSender.Verify(
            x => x.Send("topic-PublishedAsAliasTestMessage", It.IsAny<SerializedEnvelope>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Given_BaseTypeWithPublishAsAlias_When_PublishDerivedType_Then_UsesFullNameOfDerivedType()
    {
        // Arrange
        var testHarness = TestHarness.Create([]);
        var sentEnvelope = testHarness.CaptureSentEnvelope();

        // Act
        await testHarness.Publisher.Publish(new DerivedFromPublishedAsAliasTestMessage("Test content"), null, CancellationToken.None);

        // Assert
        Assert.NotNull(sentEnvelope.Value);
        Assert.Equal(typeof(DerivedFromPublishedAsAliasTestMessage).FullName, sentEnvelope.Value.MessageType);
    }

    [Fact]
    public async Task Given_MultiplePublishAsAliases_When_Publish_Then_ThrowsInvalidOperationException()
    {
        // Arrange
        var testHarness = TestHarness.Create([]);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await testHarness.Publisher.Publish(new MultiplePublishAsAliasesTestMessage("Test content"), null, CancellationToken.None));

        testHarness.VerifyTransportNotUsed();
    }

    private sealed class TestHarness
    {
        public static TestHarness Create(IEnumerable<IPublishFilter> filters, JsonSerializerOptions? jsonSerializerOptions = null)
        {
            var messageSenderMock = new Mock<IMessageSender>();
            var topicNamingConvention = CreateTopicNamingConvention();

            var publisher = new MessagePublisher(
                "BusName",
                filters,
                topicNamingConvention,
                messageSenderMock.Object,
                diagnosticEventListener: new NoOpDiagnosticsEventListener(),
                jsonSerializerOptions: jsonSerializerOptions ?? new JsonSerializerOptions());

            return new TestHarness { Publisher = publisher, MessageSender = messageSenderMock, Outbox = null };
        }

        public static TestHarness CreateWithOutbox()
        {
            var messageSenderMock = new Mock<IMessageSender>();
            var outboxMock = new Mock<IOutbox>();
            var topicNamingConvention = CreateTopicNamingConvention();

            var publisher = new MessagePublisher(
                "BusName",
                [],
                topicNamingConvention,
                messageSenderMock.Object,
                outbox: outboxMock.Object,
                diagnosticEventListener: new NoOpDiagnosticsEventListener(),
                jsonSerializerOptions: new JsonSerializerOptions());

            return new TestHarness { Publisher = publisher, MessageSender = messageSenderMock, Outbox = outboxMock };
        }

        public required MessagePublisher Publisher { get; internal init; }
        
        public required Mock<IMessageSender> MessageSender { get; internal init; }
        
        public Mock<IOutbox>? Outbox { get; internal init; }

        public StrongBox<SerializedEnvelope?> CaptureSentEnvelope()
        {
            var sentEnvelope = new StrongBox<SerializedEnvelope?>();
            MessageSender
                .Setup(x => x.Send(It.IsAny<string>(), It.IsAny<SerializedEnvelope>(), It.IsAny<CancellationToken>()))
                .Callback<string, SerializedEnvelope, CancellationToken>((_, envelope, _) => sentEnvelope.Value = envelope);
            return sentEnvelope;
        }

        public void VerifyTransportNotUsed()
        {
            MessageSender.Verify(
                x => x.Send(
                    It.IsAny<string>(),
                    It.IsAny<SerializedEnvelope>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }

        private static ITopicNamingConvention CreateTopicNamingConvention()
        {
            var convention = new Mock<ITopicNamingConvention>();
            convention
                .Setup(x => x.Format(It.IsAny<Type>()))
                .Returns<Type>(messageType => $"topic-{messageType.Name}");
            return convention.Object;
        }
    }

    private sealed class TestPublishFilter(Action<object> publishAction) : IPublishFilter
    {
        public async ValueTask Publish<TMessage>(
            Envelope<TMessage> envelope,
            Func<Envelope<TMessage>, CancellationToken, ValueTask> next,
            CancellationToken cancellationToken)
            where TMessage : class
        {
            publishAction(envelope);
            await next(envelope, cancellationToken);
        }
    }

    private sealed record TestMessage(string Text);

    private record BaseTestMessage(string Text);

    private sealed record DerivedTestMessage(string Text, string Extra) : BaseTestMessage(Text);

    [MessageTypeAlias("Old.Namespace.AliasedTestMessage")]
    private sealed record AliasedTestMessage(string Text);

    [MessageTypeAlias("Old.Namespace.PublishedAsAliasTestMessage", PublishAsAlias = true)]
    private record PublishedAsAliasTestMessage(string Text);

    private sealed record DerivedFromPublishedAsAliasTestMessage(string Text) : PublishedAsAliasTestMessage(Text);

    [MessageTypeAlias("Old.Namespace.MultiplePublishAsAliasesTestMessage", PublishAsAlias = true)]
    [MessageTypeAlias("Older.Namespace.MultiplePublishAsAliasesTestMessage", PublishAsAlias = true)]
    private sealed record MultiplePublishAsAliasesTestMessage(string Text);
}
