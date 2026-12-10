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
        // Resolve the message type names of all handlers first, so a conflicting alias fails before any listener starts.
        var listeners = messageHandlerDescriptors
            .Select(descriptor => (Descriptor: descriptor, MessageTypes: MessageTypeNames.CreateLookup(descriptor.HandlerType, descriptor.MessageTypes)))
            .ToArray();

        var tasks = listeners
            .Select(listener =>
            {
                var (descriptor, messageTypes) = listener;
                var queueName = queueNamingConvention.Format(descriptor.HandlerType);
                var topicNames = descriptor.MessageTypes.Select(topicNamingConvention.Format).ToArray();
                logger.LogInformation("Starting listener for bus: {BusName}, queue: {QueueName} and topics: {TopicNames}", busName, queueName, topicNames);
                return transport.StartListener(queueName, topicNames, (se, ct) => MessageCallback(descriptor, messageTypes, queueName, se, ct), cancellationToken).AsTask();
            });

        await Task.WhenAll(tasks);
    }

    private async ValueTask MessageCallback(
        MessageHandlerDescriptor descriptor,
        IReadOnlyDictionary<string, Type> messageTypes,
        string queueName,
        SerializedEnvelope serializedEnvelope,
        CancellationToken cancellationToken = default)
    {
        // Resolve the message type by its full name or one of its aliases
        if (!messageTypes.TryGetValue(serializedEnvelope.MessageType, out var messageType))
            throw new UnsupportedMessageTypeException(descriptor.HandlerType, serializedEnvelope.MessageType);

        // Create a scoped message processor and forward the envelope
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
