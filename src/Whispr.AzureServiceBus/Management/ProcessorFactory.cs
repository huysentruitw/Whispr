using System.Collections.Concurrent;

namespace Whispr.AzureServiceBus.Management;

internal sealed class ProcessorFactory(ServiceBusClient client) : IAsyncDisposable
{
    private static readonly TimeSpan MaxAutoLockRenewalDuration = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, ServiceBusProcessor> _processors = new();
    private readonly ConcurrentDictionary<string, ServiceBusSessionProcessor> _sessionProcessors = new();

    public ServiceBusProcessor GetOrCreateProcessor(string queueName, int concurrencyLimit = 1)
        => _processors.GetOrAdd(queueName, _ => client.CreateProcessor(queueName, GetProcessorOptions(concurrencyLimit)));

    public ServiceBusSessionProcessor GetOrCreateSessionProcessor(string queueName, int concurrencyLimit, TimeSpan sessionIdleTimeout)
        => _sessionProcessors.GetOrAdd(queueName, _ => client.CreateSessionProcessor(queueName, GetSessionProcessorOptions(concurrencyLimit, sessionIdleTimeout)));

    private static ServiceBusProcessorOptions GetProcessorOptions(int concurrencyLimit)
    {
        return new ServiceBusProcessorOptions
        {
            AutoCompleteMessages = false,
            PrefetchCount = concurrencyLimit,
            MaxAutoLockRenewalDuration = MaxAutoLockRenewalDuration,
            ReceiveMode = ServiceBusReceiveMode.PeekLock,
            MaxConcurrentCalls = concurrencyLimit,
        };
    }

    internal static ServiceBusSessionProcessorOptions GetSessionProcessorOptions(int concurrencyLimit, TimeSpan sessionIdleTimeout)
    {
        return new ServiceBusSessionProcessorOptions
        {
            AutoCompleteMessages = false,
            // Without prefetch, as a prefetched message would be handled before an abandoned message that precedes it
            PrefetchCount = 0,
            MaxAutoLockRenewalDuration = MaxAutoLockRenewalDuration,
            ReceiveMode = ServiceBusReceiveMode.PeekLock,
            MaxConcurrentSessions = concurrencyLimit,
            MaxConcurrentCallsPerSession = 1,
            SessionIdleTimeout = sessionIdleTimeout,
        };
    }

    public async ValueTask StopAllProcessors(CancellationToken cancellationToken = default)
    {
        await Task.WhenAll(
        [
            .. _processors.Values.Select(processor => processor.StopProcessingAsync(cancellationToken)),
            .. _sessionProcessors.Values.Select(processor => processor.StopProcessingAsync(cancellationToken)),
        ]);
    }

    public async ValueTask DisposeAsync()
    {
        await Task.WhenAll(
        [
            .. _processors.Values.Select(processor => processor.DisposeAsync().AsTask()),
            .. _sessionProcessors.Values.Select(processor => processor.DisposeAsync().AsTask()),
        ]);
    }
}
