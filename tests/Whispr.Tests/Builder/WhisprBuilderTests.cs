using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Whispr.Builder;
using Whispr.Descriptors;

namespace Whispr.Tests.Builder;

public sealed class WhisprBuilderTests
{
    [Fact]
    public void Given_Construct_Then_RegistersMessageHandlerDescriptors()
    {
        // Arrange
        var services = new ServiceCollection();
        var builder = new WhisprBuilder(services, "BusName");
        var serviceProvider = services.BuildServiceProvider();

        // Act
        var descriptors = serviceProvider.GetServices<MessageHandlerDescriptor>();

        // Assert
        Assert.NotNull(descriptors);
        Assert.Equal(builder.MessageHandlerDescriptors, descriptors);
        Assert.Equal(builder.Services, services);
    }

    [Fact]
    public void Given_JsonSerializerOptionsConfiguredForOneBus_When_GetJsonSerializerOptions_Then_OnlyThatBusUsesThem()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddWhispr("BusA").ConfigureJsonSerializerOptions(options => options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
        services.AddWhispr("BusB");
        var serviceProvider = services.BuildServiceProvider();

        // Act
        var busAOptions = serviceProvider.GetJsonSerializerOptions("BusA");
        var busBOptions = serviceProvider.GetJsonSerializerOptions("BusB");

        // Assert
        Assert.Equal(JsonNamingPolicy.CamelCase, busAOptions.PropertyNamingPolicy);
        Assert.Null(busBOptions.PropertyNamingPolicy);
    }

    [Fact]
    public void Given_HandlerMarkedWithRequiresSession_When_AddMessageHandlersFromAssembly_Then_DescriptorRequiresSession()
    {
        // Arrange
        var builder = new WhisprBuilder(new ServiceCollection(), "BusName");

        // Act
        builder.AddMessageHandlersFromAssembly(typeof(WhisprBuilderTests).Assembly);

        // Assert
        var descriptor = Assert.Single(builder.MessageHandlerDescriptors, x => x.HandlerType == typeof(SessionHandler));
        Assert.True(descriptor.RequiresSession);
    }

    [Fact]
    public void Given_HandlerWithoutRequiresSession_When_AddMessageHandlersFromAssembly_Then_DescriptorDoesNotRequireSession()
    {
        // Arrange
        var builder = new WhisprBuilder(new ServiceCollection(), "BusName");

        // Act
        builder.AddMessageHandlersFromAssembly(typeof(WhisprBuilderTests).Assembly);

        // Assert
        var descriptor = Assert.Single(builder.MessageHandlerDescriptors, x => x.HandlerType == typeof(PlainHandler));
        Assert.False(descriptor.RequiresSession);
    }

    [RequiresSession]
    private sealed class SessionHandler : IMessageHandler<SessionMessage>
    {
        public ValueTask Handle(Envelope<SessionMessage> envelope, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class PlainHandler : IMessageHandler<PlainMessage>
    {
        public ValueTask Handle(Envelope<PlainMessage> envelope, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed record SessionMessage(string Text);

    private sealed record PlainMessage(string Text);
}
