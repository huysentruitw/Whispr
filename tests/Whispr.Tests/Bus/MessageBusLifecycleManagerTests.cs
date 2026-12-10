using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Whispr.Bus;
using Whispr.Conventions;
using Whispr.Descriptors;
using Whispr.Diagnostics;
using Whispr.Tests.TestInfrastructure;
using Whispr.Transport;

namespace Whispr.Tests.Bus;

public sealed class MessageBusLifecycleManagerTests
{
    [Fact]
    public async Task Given_NoHandlerDescriptors_When_Start_Then_DoesntStartListener()
    {
        // Arrange
        var testHarness = TestHarness.Create([]);

        // Act
        await testHarness.LifecycleManager.StartAsync(TestContext.Current.CancellationToken);

        // Assert
        testHarness.Transport.Verify(
            x => x.StartListener(It.IsAny<string>(), It.IsAny<string[]>(), It.IsAny<Func<SerializedEnvelope,CancellationToken,ValueTask>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Given_HandlerDescriptors_When_Start_Then_StartsListeners()
    {
        // Arrange
        var descriptors = new[]
        {
            new MessageHandlerDescriptor { HandlerType = typeof(HandlerOne), MessageTypes = [ typeof(MessageOne) ] },
            new MessageHandlerDescriptor { HandlerType = typeof(HandlerTwo), MessageTypes = [ typeof(MessageOne), typeof(MessageTwo) ] },
        };
        var testHarness = TestHarness.Create(descriptors);

        // Act
        await testHarness.LifecycleManager.StartAsync(TestContext.Current.CancellationToken);

        // Assert
        testHarness.Transport.Verify(
            x => x.StartListener("queue-HandlerOne", new[] { "topic-MessageOne" }, It.IsAny<Func<SerializedEnvelope,CancellationToken,ValueTask>>(), It.IsAny<CancellationToken>()),
            Times.Once);

        testHarness.Transport.Verify(
            x => x.StartListener("queue-HandlerTwo", new[] { "topic-MessageOne", "topic-MessageTwo" }, It.IsAny<Func<SerializedEnvelope,CancellationToken,ValueTask>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Given_UnsupportedMessageType_When_MessageReceived_Then_ThrowsUnsupportedMessageTypeException()
    {
        // Arrange
        var descriptors = new[]
        {
            new MessageHandlerDescriptor { HandlerType = typeof(HandlerOne), MessageTypes = [ typeof(MessageOne) ] },
        };
        var testHarness = TestHarness.Create(descriptors);

        Func<SerializedEnvelope, CancellationToken, ValueTask>? messageCallback = null;
        testHarness.Transport
            .Setup(x => x.StartListener(It.IsAny<string>(), It.IsAny<string[]>(), It.IsAny<Func<SerializedEnvelope, CancellationToken, ValueTask>>(), It.IsAny<CancellationToken>()))
            .Callback<string, string[], Func<SerializedEnvelope, CancellationToken, ValueTask>, CancellationToken>((_, _, callback, _) => messageCallback = callback)
            .Returns(ValueTask.CompletedTask);

        await testHarness.LifecycleManager.StartAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(messageCallback);

        var serializedEnvelope = SerializedEnvelopeFactory.Create(new MessageTwo("Test content"));

        // Act & Assert
        var exception = await Assert.ThrowsAsync<UnsupportedMessageTypeException>(
            async () => await messageCallback(serializedEnvelope, TestContext.Current.CancellationToken));

        Assert.Equal(typeof(HandlerOne), exception.HandlerType);
        Assert.Equal(typeof(MessageTwo).FullName, exception.MessageType);
    }

    [Theory]
    [InlineData("Old.Namespace.AliasedMessage")]
    [InlineData("Older.Namespace.AliasedMessage")]
    public async Task Given_MessageTypeAlias_When_MessageWithAliasReceived_Then_DispatchesToHandler(string alias)
    {
        // Arrange
        var handler = new AliasedMessageHandler();
        var testHarness = TestHarness.Create(
            [new MessageHandlerDescriptor { HandlerType = typeof(AliasedMessageHandler), MessageTypes = [typeof(AliasedMessage)] }],
            services => services.AddKeyedSingleton("BusName", handler));

        var messageCallback = await testHarness.StartAndCaptureMessageCallback();
        var serializedEnvelope = SerializedEnvelopeFactory.Create(new AliasedMessage("Test content")) with { MessageType = alias };

        // Act
        await messageCallback(serializedEnvelope, TestContext.Current.CancellationToken);

        // Assert
        var envelope = Assert.Single(handler.Envelopes);
        Assert.Equal("Test content", envelope.Message.Text);
    }

    [Fact]
    public async Task Given_MessageTypeAlias_When_MessageWithFullNameReceived_Then_DispatchesToHandler()
    {
        // Arrange
        var handler = new AliasedMessageHandler();
        var testHarness = TestHarness.Create(
            [new MessageHandlerDescriptor { HandlerType = typeof(AliasedMessageHandler), MessageTypes = [typeof(AliasedMessage)] }],
            services => services.AddKeyedSingleton("BusName", handler));

        var messageCallback = await testHarness.StartAndCaptureMessageCallback();
        var serializedEnvelope = SerializedEnvelopeFactory.Create(new AliasedMessage("Test content"));

        // Act
        await messageCallback(serializedEnvelope, TestContext.Current.CancellationToken);

        // Assert
        var envelope = Assert.Single(handler.Envelopes);
        Assert.Equal("Test content", envelope.Message.Text);
    }

    [Fact]
    public async Task Given_MessageTypesSharingName_When_Start_Then_ThrowsInvalidOperationExceptionAndStartsNoListener()
    {
        // Arrange
        var descriptors = new[]
        {
            new MessageHandlerDescriptor { HandlerType = typeof(HandlerOne), MessageTypes = [typeof(MessageOne)] },
            new MessageHandlerDescriptor { HandlerType = typeof(HandlerTwo), MessageTypes = [typeof(MessageOne), typeof(MessageOneAlias)] },
        };
        var testHarness = TestHarness.Create(descriptors);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await testHarness.LifecycleManager.StartAsync(TestContext.Current.CancellationToken));

        testHarness.Transport.Verify(
            x => x.StartListener(It.IsAny<string>(), It.IsAny<string[]>(), It.IsAny<Func<SerializedEnvelope,CancellationToken,ValueTask>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Given_MessageTypeWithMultiplePublishAsAliases_When_Start_Then_ThrowsInvalidOperationException()
    {
        // Arrange
        var descriptors = new[]
        {
            new MessageHandlerDescriptor { HandlerType = typeof(HandlerOne), MessageTypes = [typeof(MultiplePublishAsAliasesMessage)] },
        };
        var testHarness = TestHarness.Create(descriptors);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await testHarness.LifecycleManager.StartAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task When_Stop_Then_StopsListeners()
    {
        // Arrange
        var testHarness = TestHarness.Create([]);

        // Act
        await testHarness.LifecycleManager.StopAsync(TestContext.Current.CancellationToken);

        // Assert
        testHarness.Transport.Verify(
            x => x.StopListeners(It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private sealed class TestHarness
    {
        public static TestHarness Create(IEnumerable<MessageHandlerDescriptor> descriptors, Action<IServiceCollection>? configureServices = null)
        {
            var transportMock = new Mock<ITransport>();
            var services = new ServiceCollection()
                .AddOptions()
                .AddSingleton<IDiagnosticEventListener, NoOpDiagnosticsEventListener>();
            configureServices?.Invoke(services);
            var serviceProvider = services.BuildServiceProvider();

            var lifecycleManager = new MessageBusLifecycleManager(
                "BusName",
                descriptors,
                CreateQueueNamingConvention(),
                CreateTopicNamingConvention(),
                transportMock.Object,
                serviceProvider.GetRequiredService<IServiceScopeFactory>(),
                new NoOpDiagnosticsEventListener(),
                Mock.Of<ILogger<MessageBusLifecycleManager>>());

            return new TestHarness { LifecycleManager = lifecycleManager, Transport = transportMock };
        }

        public required MessageBusLifecycleManager LifecycleManager { get; internal init; }

        public required Mock<ITransport> Transport { get; internal init; }

        public async Task<Func<SerializedEnvelope, CancellationToken, ValueTask>> StartAndCaptureMessageCallback()
        {
            Func<SerializedEnvelope, CancellationToken, ValueTask>? messageCallback = null;
            Transport
                .Setup(x => x.StartListener(It.IsAny<string>(), It.IsAny<string[]>(), It.IsAny<Func<SerializedEnvelope, CancellationToken, ValueTask>>(), It.IsAny<CancellationToken>()))
                .Callback<string, string[], Func<SerializedEnvelope, CancellationToken, ValueTask>, CancellationToken>((_, _, callback, _) => messageCallback = callback)
                .Returns(ValueTask.CompletedTask);

            await LifecycleManager.StartAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(messageCallback);
            return messageCallback;
        }

        private static IQueueNamingConvention CreateQueueNamingConvention()
        {
            var queueNamingConventionMock = new Mock<IQueueNamingConvention>();
            queueNamingConventionMock
                .Setup(x => x.Format(It.IsAny<Type>()))
                .Returns<Type>(handlerType => $"queue-{handlerType.Name}");
            return queueNamingConventionMock.Object;
        }

        private static ITopicNamingConvention CreateTopicNamingConvention()
        {
            var topicNamingConventionMock = new Mock<ITopicNamingConvention>();
            topicNamingConventionMock
                .Setup(x => x.Format(It.IsAny<Type>()))
                .Returns<Type>(handlerType => $"topic-{handlerType.Name}");
            return topicNamingConventionMock.Object;
        }
    }

    private sealed class HandlerOne();

    private sealed class HandlerTwo();

    private sealed record MessageOne(string Text);

    private sealed record MessageTwo(string Text);

    [MessageTypeAlias("Old.Namespace.AliasedMessage")]
    [MessageTypeAlias("Older.Namespace.AliasedMessage")]
    private sealed record AliasedMessage(string Text);

    private sealed class AliasedMessageHandler : IMessageHandler<AliasedMessage>
    {
        public List<Envelope<AliasedMessage>> Envelopes { get; } = [];

        public ValueTask Handle(Envelope<AliasedMessage> envelope, CancellationToken cancellationToken)
        {
            Envelopes.Add(envelope);
            return ValueTask.CompletedTask;
        }
    }

    [MessageTypeAlias("Whispr.Tests.Bus.MessageBusLifecycleManagerTests+MessageOne")]
    private sealed record MessageOneAlias(string Text);

    [MessageTypeAlias("Old.Namespace.MultiplePublishAsAliasesMessage", PublishAsAlias = true)]
    [MessageTypeAlias("Older.Namespace.MultiplePublishAsAliasesMessage", PublishAsAlias = true)]
    private sealed record MultiplePublishAsAliasesMessage(string Text);
}
