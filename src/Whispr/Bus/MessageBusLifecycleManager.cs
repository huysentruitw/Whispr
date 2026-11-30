using System.Collections.Concurrent;
using System.Reflection;

namespace Whispr.Bus;

internal sealed class MessageBusLifecycleManager(
    string busName,
    IEnumerable<MessageHandlerDescriptor> messageHandlerDescriptors,
    IQueueNamingConvention queueNamingConvention,
    ITopicNamingConvention topicNamingConvention,
    ITransport transport,
    IServiceScopeFactory serviceScopeFactory,
    IDiagnosticEventListener diagnosticEventListener,
    ILogger<MessageBusLifecycleManager> logger) : IHostedService
{
    private static readonly ConcurrentDictionary<(Type HandlerType, Type MessageType), MethodInfo?> MessageProcessorFactoryCache = new();
    
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var _ = diagnosticEventListener.Start(busName);

        logger.LogInformation("Starting message bus '{BusName}'...", busName);

        await StartListeners(cancellationToken);

        logger.LogInformation("Message bus '{BusName}' started!", busName);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Stopping message bus '{BusName}'...", busName);

        await transport.StopListeners(cancellationToken);

        logger.LogInformation("Message bus '{BusName}' stopped!", busName);
    }

    private async ValueTask StartListeners(CancellationToken cancellationToken = default)
    {
        var tasks = messageHandlerDescriptors
            .Select(descriptor =>
            {
                var queueName = queueNamingConvention.Format(descriptor.HandlerType);
                var topicNames = descriptor.MessageTypes.Select(topicNamingConvention.Format).ToArray();
                logger.LogInformation(
                    "Starting listener for bus: {BusName}, queue: {QueueName}, topics: {TopicNames} and sessions: {RequiresSession}",
                    busName,
                    queueName,
                    topicNames,
                    descriptor.RequiresSession);

                return StartListener(descriptor, queueName, topicNames, cancellationToken).AsTask();
            });

        await Task.WhenAll(tasks);
    }

    private ValueTask StartListener(MessageHandlerDescriptor descriptor, string queueName, string[] topicNames, CancellationToken cancellationToken)
    {
        Func<SerializedEnvelope, CancellationToken, ValueTask> messageCallback = (se, ct) => MessageCallback(descriptor, queueName, se, ct);

        return descriptor.RequiresSession
            ? transport.StartSessionListener(queueName, topicNames, messageCallback, cancellationToken)
            : transport.StartListener(queueName, topicNames, messageCallback, cancellationToken);
    }

    private async ValueTask MessageCallback(
        MessageHandlerDescriptor descriptor,
        string queueName,
        SerializedEnvelope serializedEnvelope,
        CancellationToken cancellationToken = default)
    {
        // Create a scoped message processor and forward the envelope
        var messageType = descriptor.MessageTypes.SingleOrDefault(type => type.FullName == serializedEnvelope.MessageType)
            ?? throw new UnsupportedMessageTypeException(descriptor.HandlerType, serializedEnvelope.MessageType);
        
        await using var scope = serviceScopeFactory.CreateAsyncScope();
        var processor = CreateMessageProcessor(descriptor.HandlerType, messageType, scope.ServiceProvider);
        await processor.Process(queueName, serializedEnvelope, cancellationToken);
    }

    private IMessageProcessor CreateMessageProcessor(Type handlerType, Type messageType, IServiceProvider serviceProvider)
    {
        // Construct a type-safe factory method for creating message processors, and cache it for future use.
        var factory = MessageProcessorFactoryCache.GetOrAdd(
            (handlerType, messageType),
            static key => typeof(MessageBusLifecycleManager)
                .GetMethod(nameof(CreateMessageProcessor), BindingFlags.NonPublic | BindingFlags.Static)
                ?.MakeGenericMethod(key.HandlerType, key.MessageType));
        
        if (factory is null)
            throw new InvalidOperationException($"Failed to get method: {nameof(CreateMessageProcessor)} for handler type: {handlerType} and message type: {messageType}");

        return (IMessageProcessor)factory.Invoke(null, [serviceProvider, busName])!;
    }
    
    // Type-safe helper method to create a message processor for a specific handler and message type.
    private static IMessageProcessor CreateMessageProcessor<TMessageHandler, TMessage>(IServiceProvider serviceProvider, string busName)
        where TMessageHandler : IMessageHandler<TMessage> where TMessage : class
        => new MessageProcessor<TMessageHandler, TMessage>(
            busName,
            serviceProvider.GetKeyedServices<IConsumeFilter>(busName),
            serviceProvider.GetRequiredKeyedService<TMessageHandler>(busName),
            serviceProvider.GetRequiredService<IDiagnosticEventListener>(),
            serviceProvider.GetJsonSerializerOptions(busName));
}
