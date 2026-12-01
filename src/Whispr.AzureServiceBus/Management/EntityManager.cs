namespace Whispr.AzureServiceBus.Management;

internal sealed class EntityManager(
    ServiceBusAdministrationClient administrationClient,
    QueueCreationOptions queueCreationOptions,
    TopicCreationOptions topicCreationOptions)
{
    public async Task CreateQueueIfNotExists(string queueName, bool requiresSession, CancellationToken cancellationToken = default)
    {
        var queue = await GetQueueOrDefault(queueName, cancellationToken);
        if (queue is null && await TryCreateQueue(queueName, requiresSession, cancellationToken))
            return;

        // Also verifies a queue that another instance created in the meantime
        queue ??= await administrationClient.GetQueueAsync(queueName, cancellationToken);

        if (queue.RequiresSession != requiresSession)
        {
            throw new InvalidOperationException(
                $"Queue '{queueName}' {(queue.RequiresSession ? "requires" : "does not require")} sessions, unlike its message handler. " +
                "This can't be changed for an existing queue, so delete the queue or rename the message handler.");
        }
    }

    private async Task<QueueProperties?> GetQueueOrDefault(string queueName, CancellationToken cancellationToken)
    {
        try
        {
            return await administrationClient.GetQueueAsync(queueName, cancellationToken);
        }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
        {
            return null;
        }
    }

    private async Task<bool> TryCreateQueue(string queueName, bool requiresSession, CancellationToken cancellationToken = default)
    {
        try
        {
            var createOptions = new CreateQueueOptions(queueName)
            {
                AutoDeleteOnIdle = queueCreationOptions.AutoDeleteOnIdle,
                DefaultMessageTimeToLive = queueCreationOptions.DefaultMessageTimeToLive,
                EnableBatchedOperations = true,
                DeadLetteringOnMessageExpiration = true,
                LockDuration = queueCreationOptions.LockDuration,
                MaxDeliveryCount = queueCreationOptions.MaxDeliveryCount,
                RequiresSession = requiresSession,
            };

            var createResponse = await administrationClient.CreateQueueAsync(createOptions, cancellationToken);
            if (createResponse.HasValue && createResponse.Value.Status == EntityStatus.Active)
                return true;
        }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityAlreadyExists)
        {
            return false;
        }

        throw new InvalidOperationException($"Creation of queue '{queueName}' failed");
    }

    public async Task CreateTopicIfNotExists(string topicName, CancellationToken cancellationToken = default)
    {
        if (!await administrationClient.TopicExistsAsync(topicName, cancellationToken))
            await CreateTopic(topicName, cancellationToken);
    }

    private async Task CreateTopic(string topicName, CancellationToken cancellationToken = default)
    {
        try
        {
            var createOptions = new CreateTopicOptions(topicName)
            {
                AutoDeleteOnIdle = topicCreationOptions.AutoDeleteOnIdle,
                DefaultMessageTimeToLive = topicCreationOptions.DefaultMessageTimeToLive,
                EnableBatchedOperations = true,
            };

            var createResponse = await administrationClient.CreateTopicAsync(createOptions, cancellationToken);
            if (createResponse.HasValue && createResponse.Value.Status == EntityStatus.Active)
                return;
        }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityAlreadyExists)
        {
            return;
        }

        throw new InvalidOperationException($"Creation of topic '{topicName}' failed");
    }

    public async Task CreateSubscriptionIfNotExists(string subscriptionName, string topicName, string queueName, CancellationToken cancellationToken = default)
    {
        if (!await administrationClient.SubscriptionExistsAsync(topicName, subscriptionName, cancellationToken))
            await CreateSubscription(subscriptionName, topicName, queueName, cancellationToken);
    }

    private async Task CreateSubscription(string subscriptionName, string topicName, string queueName, CancellationToken cancellationToken = default)
    {
        try
        {
            var createOptions = new CreateSubscriptionOptions(topicName, subscriptionName)
            {
                ForwardTo = queueName,
            };

            var createResponse = await administrationClient.CreateSubscriptionAsync(createOptions, cancellationToken);
            if (createResponse.HasValue && createResponse.Value.Status == EntityStatus.Active)
                return;
        }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityAlreadyExists)
        {
            return;
        }

        throw new InvalidOperationException($"Creation of subscription '{subscriptionName}' failed");
    }
}
