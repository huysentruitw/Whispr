using Azure;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using Whispr.AzureServiceBus.Management;

namespace Whispr.AzureServiceBus.Tests.Management;

public sealed class EntityManagerTests
{
    [Fact]
    public async Task Given_QueueCreationOptions_When_CreateQueueIfNotExists_Then_CreatesQueueWithOptions()
    {
        // Arrange
        var administrationClient = new Mock<ServiceBusAdministrationClient>();
        SetupQueueNotFound(administrationClient, "queue");

        CreateQueueOptions? createOptions = null;
        administrationClient
            .Setup(x => x.CreateQueueAsync(It.IsAny<CreateQueueOptions>(), It.IsAny<CancellationToken>()))
            .Callback<CreateQueueOptions, CancellationToken>((options, _) => createOptions = options)
            .ReturnsAsync(CreateQueueResponse("queue"));

        var queueCreationOptions = new QueueCreationOptions
        {
            AutoDeleteOnIdle = TimeSpan.FromHours(1),
            DefaultMessageTimeToLive = TimeSpan.FromMinutes(30),
            LockDuration = TimeSpan.FromMinutes(1),
            MaxDeliveryCount = 3,
        };
        var entityManager = new EntityManager(administrationClient.Object, queueCreationOptions, new TopicCreationOptions());

        // Act
        await entityManager.CreateQueueIfNotExists("queue", requiresSession: false, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(createOptions);
        Assert.Equal(TimeSpan.FromHours(1), createOptions.AutoDeleteOnIdle);
        Assert.Equal(TimeSpan.FromMinutes(30), createOptions.DefaultMessageTimeToLive);
        Assert.Equal(TimeSpan.FromMinutes(1), createOptions.LockDuration);
        Assert.Equal(3, createOptions.MaxDeliveryCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Given_QueueDoesNotExist_When_CreateQueueIfNotExists_Then_CreatesQueueWithRequiresSession(bool requiresSession)
    {
        // Arrange
        var administrationClient = new Mock<ServiceBusAdministrationClient>();
        SetupQueueNotFound(administrationClient, "queue");

        CreateQueueOptions? createOptions = null;
        administrationClient
            .Setup(x => x.CreateQueueAsync(It.IsAny<CreateQueueOptions>(), It.IsAny<CancellationToken>()))
            .Callback<CreateQueueOptions, CancellationToken>((options, _) => createOptions = options)
            .ReturnsAsync(CreateQueueResponse("queue", requiresSession));

        var entityManager = new EntityManager(administrationClient.Object, new QueueCreationOptions(), new TopicCreationOptions());

        // Act
        await entityManager.CreateQueueIfNotExists("queue", requiresSession, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(createOptions);
        Assert.Equal(requiresSession, createOptions.RequiresSession);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Given_QueueExistsWithSameRequiresSession_When_CreateQueueIfNotExists_Then_DoesNotCreateQueue(bool requiresSession)
    {
        // Arrange
        var administrationClient = new Mock<ServiceBusAdministrationClient>();
        administrationClient
            .Setup(x => x.GetQueueAsync("queue", It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateQueueResponse("queue", requiresSession));

        var entityManager = new EntityManager(administrationClient.Object, new QueueCreationOptions(), new TopicCreationOptions());

        // Act
        await entityManager.CreateQueueIfNotExists("queue", requiresSession, TestContext.Current.CancellationToken);

        // Assert
        administrationClient.Verify(
            x => x.CreateQueueAsync(It.IsAny<CreateQueueOptions>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Given_QueueExistsWithOtherRequiresSession_When_CreateQueueIfNotExists_Then_ThrowsInvalidOperationException(bool existingRequiresSession, bool requiresSession)
    {
        // Arrange
        var administrationClient = new Mock<ServiceBusAdministrationClient>();
        administrationClient
            .Setup(x => x.GetQueueAsync("queue", It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateQueueResponse("queue", existingRequiresSession));

        var entityManager = new EntityManager(administrationClient.Object, new QueueCreationOptions(), new TopicCreationOptions());

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await entityManager.CreateQueueIfNotExists("queue", requiresSession, TestContext.Current.CancellationToken));

        Assert.Contains("queue", exception.Message);
        administrationClient.Verify(
            x => x.CreateQueueAsync(It.IsAny<CreateQueueOptions>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Given_GetQueueFailsOtherwiseThanNotFound_When_CreateQueueIfNotExists_Then_PropagatesException()
    {
        // Arrange
        var administrationClient = new Mock<ServiceBusAdministrationClient>();
        administrationClient
            .Setup(x => x.GetQueueAsync("queue", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("unauthorized", ServiceBusFailureReason.ServiceCommunicationProblem));

        var entityManager = new EntityManager(administrationClient.Object, new QueueCreationOptions(), new TopicCreationOptions());

        // Act & Assert
        await Assert.ThrowsAsync<ServiceBusException>(
            async () => await entityManager.CreateQueueIfNotExists("queue", requiresSession: true, TestContext.Current.CancellationToken));

        administrationClient.Verify(
            x => x.CreateQueueAsync(It.IsAny<CreateQueueOptions>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public async Task Given_QueueCreatedByOtherInstanceMeanwhile_When_CreateQueueIfNotExists_Then_VerifiesRequiresSessionOfExistingQueue(bool requiresSession, bool existingRequiresSession, bool expectedToThrow)
    {
        // Arrange
        var administrationClient = new Mock<ServiceBusAdministrationClient>();
        administrationClient
            .SetupSequence(x => x.GetQueueAsync("queue", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("not found", ServiceBusFailureReason.MessagingEntityNotFound))
            .ReturnsAsync(CreateQueueResponse("queue", existingRequiresSession));
        administrationClient
            .Setup(x => x.CreateQueueAsync(It.IsAny<CreateQueueOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("exists", ServiceBusFailureReason.MessagingEntityAlreadyExists));

        var entityManager = new EntityManager(administrationClient.Object, new QueueCreationOptions(), new TopicCreationOptions());

        // Act
        var act = async () => await entityManager.CreateQueueIfNotExists("queue", requiresSession, TestContext.Current.CancellationToken);

        // Assert
        if (expectedToThrow)
            await Assert.ThrowsAsync<InvalidOperationException>(act);
        else
            await act();

        administrationClient.Verify(x => x.GetQueueAsync("queue", It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Given_TopicCreationOptions_When_CreateTopicIfNotExists_Then_CreatesTopicWithOptions()
    {
        // Arrange
        var administrationClient = new Mock<ServiceBusAdministrationClient>();
        administrationClient
            .Setup(x => x.TopicExistsAsync("topic", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(false, Mock.Of<Response>()));

        CreateTopicOptions? createOptions = null;
        administrationClient
            .Setup(x => x.CreateTopicAsync(It.IsAny<CreateTopicOptions>(), It.IsAny<CancellationToken>()))
            .Callback<CreateTopicOptions, CancellationToken>((options, _) => createOptions = options)
            .ReturnsAsync(CreateTopicResponse("topic"));

        var topicCreationOptions = new TopicCreationOptions
        {
            AutoDeleteOnIdle = TimeSpan.FromHours(1),
            DefaultMessageTimeToLive = TimeSpan.FromMinutes(30),
        };
        var entityManager = new EntityManager(administrationClient.Object, new QueueCreationOptions(), topicCreationOptions);

        // Act
        await entityManager.CreateTopicIfNotExists("topic", TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(createOptions);
        Assert.Equal(TimeSpan.FromHours(1), createOptions.AutoDeleteOnIdle);
        Assert.Equal(TimeSpan.FromMinutes(30), createOptions.DefaultMessageTimeToLive);
    }

    // The model factory validates its arguments, so valid values are required even though they're not asserted
    private static void SetupQueueNotFound(Mock<ServiceBusAdministrationClient> administrationClient, string queueName)
        => administrationClient
            .Setup(x => x.GetQueueAsync(queueName, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("not found", ServiceBusFailureReason.MessagingEntityNotFound));

    private static Response<QueueProperties> CreateQueueResponse(string queueName, bool requiresSession = false)
        => Response.FromValue(
            ServiceBusModelFactory.QueueProperties(
                queueName,
                lockDuration: TimeSpan.FromMinutes(1),
                requiresSession: requiresSession,
                defaultMessageTimeToLive: TimeSpan.FromHours(1),
                autoDeleteOnIdle: TimeSpan.FromHours(1),
                duplicateDetectionHistoryTimeWindow: TimeSpan.FromMinutes(1),
                maxDeliveryCount: 1,
                userMetadata: string.Empty,
                status: EntityStatus.Active),
            Mock.Of<Response>());

    private static Response<TopicProperties> CreateTopicResponse(string topicName)
        => Response.FromValue(
            ServiceBusModelFactory.TopicProperties(
                topicName,
                defaultMessageTimeToLive: TimeSpan.FromHours(1),
                autoDeleteOnIdle: TimeSpan.FromHours(1),
                duplicateDetectionHistoryTimeWindow: TimeSpan.FromMinutes(1),
                status: EntityStatus.Active),
            Mock.Of<Response>());
}
