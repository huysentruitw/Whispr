using Azure.Messaging.ServiceBus;
using Whispr.AzureServiceBus.Management;

namespace Whispr.AzureServiceBus.Tests.Management;

public sealed class ProcessorFactoryTests
{
    [Fact]
    public void Given_ConcurrencyLimitAndIdleTimeout_When_GetSessionProcessorOptions_Then_ReturnsOptionsForOrderedSessionHandling()
    {
        // Act
        var options = ProcessorFactory.GetSessionProcessorOptions(4, TimeSpan.FromSeconds(3));

        // Assert
        Assert.Equal(4, options.MaxConcurrentSessions);
        Assert.Equal(1, options.MaxConcurrentCallsPerSession);
        Assert.Equal(0, options.PrefetchCount);
        Assert.Equal(TimeSpan.FromSeconds(3), options.SessionIdleTimeout);
        Assert.False(options.AutoCompleteMessages);
        Assert.Equal(ServiceBusReceiveMode.PeekLock, options.ReceiveMode);
        Assert.Equal(TimeSpan.FromMinutes(5), options.MaxAutoLockRenewalDuration);
    }
}
