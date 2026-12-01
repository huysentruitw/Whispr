# Whispr Messaging Library

[![Build, Test, Publish](https://github.com/huysentruitw/Whispr/actions/workflows/build-test-publish.yml/badge.svg?branch=main)](https://github.com/huysentruitw/Whispr/actions/workflows/build-test-publish.yml)

⚡A lightweight message bus implementation for Azure Service Bus with EF Core outbox.

Supports .NET 10 with EF Core 10.

See the [release notes](RELEASE_NOTES.md) for changes and upgrade instructions.

## 🚀 Example usage

```csharp
services
    .AddWhispr()
        .AddAzureServiceBusTransport(options =>
        {
            // Option 1: Use connection string authentication
            options.ConnectionString = "Endpoint=sb://your-namespace.servicebus.windows.net/;SharedAccessKeyName=...;SharedAccessKey=...";
            
            // OR
            
            // Option 2: Use host name with managed identity authentication
            options.HostName = "your-namespace.servicebus.windows.net";
        })
        .AddTopicNamingConvention<DefaultTopicNamingConvention>()
        .AddQueueNamingConvention<DefaultQueueNamingConvention>()
        .AddSubscriptionNamingConvention<MySubscriptionNamingConvention>()
        .AddMessageHandlersFromAssembly(Assembly.GetExecutingAssembly());
```

☝️ There is no default subscription naming convention, see [Azure Service Bus](#azure-service-bus) for an example implementation.

Whispr automatically starts listening for messages when the host starts, and gracefully stops during shutdown - no manual initialization required.

### Publishing a message

```csharp
public sealed class MyService(IMessagePublisher publisher)
{
    public async Task DoSomethingAsync(CancellationToken cancellationToken)
    {
        var message = new SomethingHappened
        {
            Id = Guid.NewGuid(),
            Timestamp = DateTime.UtcNow
        };

        await publisher.Publish(message, cancellationToken: cancellationToken);
        
        // When using the transactional outbox, save changes to the DbContext to ensure the message is added to the outbox
        // await dbContext.SaveChangesAsync(cancellationToken);
    }
}
```

☝️ Messages are routed and serialized by their runtime type, so a message published through a base type or interface (e.g. `Publish<IDomainEvent>(domainEvent)`) is delivered to the topic and handlers of its concrete type.

## 🏷️ Naming conventions

This library auto-generates topics and queues by using the given naming conventions. The default naming conventions are:

- `DefaultTopicNamingConvention`: `MyNamespace.SomethingHappened` -> `my-namespace--something-happened`
- `DefaultQueueNamingConvention`: `MyNamespace.SomethingHappenedHandler` -> `my-namespace--something-happened-handler`

To customize the naming conventions, implement the following interfaces:

```csharp
public sealed class MyTopicNamingConvention : ITopicNamingConvention
{
    public string Format(Type messageType) => $"topic-{messageType.Name}";
}
```

```csharp
public sealed class MyQueueNamingConvention : IQueueNamingConvention
{
    public string Format(Type handlerType) => $"queue-{handlerType.Name}";
}
```

and register them using:

```csharp
services
    .AddWhispr()
        .AddTopicNamingConvention<MyTopicNamingConvention>()
        .AddQueueNamingConvention<MyQueueNamingConvention>();
```

## 🧬 Serialization

Messages are serialized with `System.Text.Json`, using the default `JsonSerializerOptions`. To customize the options, e.g. to serialize enums as strings:

```csharp
services
    .AddWhispr()
        .ConfigureJsonSerializerOptions(options => options.Converters.Add(new JsonStringEnumConverter()));
```

> ⚠️ Publishers and consumers of a message must use compatible options, e.g. the same property naming policy. Changing the options also affects messages that are already in transit or in the outbox.

## 🚌 Transports

### In-memory

The in-memory transport is implemented in the base library and is used for testing purposes.

⚠️ It is not recommended for production use, this is not a MediatR replacement.

```csharp
services
    .AddWhispr()
        .AddInMemoryTransport();
```

☝️It is possible to combine the in-memory transport with the transactional outbox.

### Azure Service Bus

The Azure Service Bus transport is implemented using the `Azure.Messaging.ServiceBus` package. The transport can be configured using the `AddAzureServiceBusTransport` method:

```csharp
services
    .AddWhispr()
        .AddAzureServiceBusTransport(options =>
        {
            options.ConnectionString = "Endpoint=sb://...";
        });
```

Since this transport also creates subscriptions to forward messages from topics to queues, the subscription naming convention can be customized as well:

```csharp
public sealed class MySubscriptionNamingConvention : ISubscriptionNamingConvention
{
    public string Format(string queueName) => $"subscription-{queueName}";
}
```

and registered using:

```csharp
services
    .AddWhispr()
        .AddSubscriptionNamingConvention<MySubscriptionNamingConvention>();
```

The settings of the queues and topics created by Whispr can be customized as well, e.g. to use a shorter `AutoDeleteOnIdle` with the Azure Service Bus emulator. These settings are only applied when creating an entity, existing queues and topics are not updated.

```csharp
services
    .AddWhispr()
        .AddAzureServiceBusTransport(options =>
        {
            options.QueueCreation.AutoDeleteOnIdle = TimeSpan.FromHours(1);
            options.QueueCreation.DefaultMessageTimeToLive = TimeSpan.FromHours(1);
            options.TopicCreation.AutoDeleteOnIdle = TimeSpan.FromHours(1);
            options.TopicCreation.DefaultMessageTimeToLive = TimeSpan.FromHours(1);
        });
```

When a message handler throws, the message is abandoned and redelivered immediately, until `QueueCreation.MaxDeliveryCount` is reached and the message is dead-lettered. To prevent a short outage of an external dependency from dead-lettering messages right away, enable an exponential back-off by setting `RetryBackoffBase`. The delay then doubles with each delivery, capped at `RetryBackoffMax` (30 seconds by default).

```csharp
services
    .AddWhispr()
        .AddAzureServiceBusTransport(options =>
        {
            options.RetryBackoffBase = TimeSpan.FromSeconds(1);
            options.RetryBackoffMax = TimeSpan.FromSeconds(30);
        });
```

> ⚠️ While waiting, the message stays locked and occupies a `QueueConcurrencyLimit` slot of its queue.

☝️ A message with a type that isn't handled by the receiving handler is dead-lettered immediately with reason `Unsupported message type`. This typically happens when a handler no longer handles a message type, while its subscription on that topic still exists. Delete the stale subscription to stop these messages from arriving.

### RabbitMQ

The RabbitMQ transport is implemented using the `RabbitMQ.Client` package, and is a good fit for integration tests in a container setup. The transport can be configured using the `AddRabbitMqTransport` method:

```csharp
services
    .AddWhispr()
        .AddRabbitMqTransport(options =>
        {
            options.ConnectionString = "amqp://guest:guest@localhost:5672/";
            options.QueueConcurrencyLimit = 4;
            options.MaxDeliveryCount = 5;
            options.RetryBackoffBase = TimeSpan.FromSeconds(1);
            options.RetryBackoffMax = TimeSpan.FromSeconds(30);
        });
```

The transport creates the following topology:

- A durable fanout exchange per topic.
- A durable quorum queue per message handler, bound to the exchanges of the topics it handles.
- A dead-letter queue per message handler queue, named `<queue name>.dead-letter`.

Like with Azure Service Bus, a message that fails to be handled is redelivered, with an optional back-off, until `MaxDeliveryCount` is reached. A message that can't be handled at all, e.g. because of an unsupported message type, is dead-lettered immediately. The reason is stored in the `DeadLetterReason` and `DeadLetterErrorDescription` headers of the dead-lettered message.

Deferred messages are supported without the delayed message exchange plugin, by routing them through 28 delay levels (`whispr.delay-level-00` to `whispr.delay-level-27`), where level N delays a message for 2^N seconds. This allows deferring a message up to 8.5 years, with a precision of one second. A deferred message is never delivered early.

☝️ Requires RabbitMQ 3.10 or newer for quorum queues with a message TTL. Queues created by Whispr are not converted, so delete an existing classic queue with the same name before switching to this transport.

## 🧵 Sessions

Messages that are published in the same session are handled one at a time, in the order the transport received them, while different sessions are handled in parallel. Use this when messages about the same thing, e.g. the same order, must never be handled concurrently.

Publish a message in a session:

```csharp
await publisher.Publish(message, options => options.InSession(orderId.ToString()), cancellationToken);
```

and mark the message handler as requiring sessions:

```csharp
[RequiresSession]
public sealed class OrderHandler : IMessageHandler<OrderPlaced>, IMessageHandler<OrderPaid>
{
    ...
}
```

☝️ A message handler has a single queue, so a session spans all message types of the handler. Handle message types that share a session in the same handler.

> ⚠️ Every message for a handler that requires sessions must be published in a session. A message without a session ID never reaches the handler.

> ⚠️ Whether a queue uses sessions can't be changed afterward. Adding or removing `[RequiresSession]` on a handler with an existing queue fails at startup, until the queue is deleted or the handler is renamed.

### Order within a session

The messages of a session are handled in the order the transport received them:

- A message that fails to be handled is retried before the next message of its session. Once it's dead-lettered, the session continues with the next message.
- A deferred message takes its place in the session when its deferral ends.
- With the transactional outbox, the messages of a session are sent one by one in the order they were published, as long as they're part of the same batch. A failed send attempt, or several instances that process the same outbox, can change the order.

### Sessions with the transactional outbox

The outbox only stores the session ID of a message when sessions are enabled, as this requires an extra column:

```csharp
modelBuilder.AddOutboxMessageEntity(schemaName: "Application", enableSessions: true);
```

Add an EF Core migration for the new `SessionId` column and apply it **before** deploying. Publishing a message in a session through an outbox without sessions throws an `InvalidOperationException`.

### Sessions per transport

**Azure Service Bus** supports sessions natively. The queue of the handler is created with sessions enabled, and the instances of an application share its sessions: each session is locked by one instance at a time.

```csharp
services
    .AddWhispr()
        .AddAzureServiceBusTransport(options =>
        {
            options.SessionConcurrencyLimit = 16; // Defaults to QueueConcurrencyLimit
            options.SessionIdleTimeout = TimeSpan.FromSeconds(1);
        });
```

- `SessionConcurrencyLimit` is the number of sessions handled concurrently from the same queue, per instance.
- After its last message, a session keeps its slot for at most `SessionIdleTimeout`, waiting for a next message. With many sessions that only have a few messages each, keep this timeout short.
- A session that is handled for more than a minute in a row is released, so it gives way to other sessions.

> ⚠️ When the lock of a session is lost, e.g. because a handler runs longer than the lock renewal duration of 5 minutes, the session is picked up again, possibly by another instance. The cancellation token of the running handler is signaled, so honor it in handlers that must never run concurrently for the same session.

**RabbitMQ** has no sessions, so they are emulated. The queue of the handler is declared with a single active consumer, which means one instance at a time consumes the queue, handling up to `SessionConcurrencyLimit` sessions concurrently. A message that fails to be handled is retried in place instead of being requeued, to keep its position in the session. At most `SessionConcurrencyLimit` messages are received ahead, so a burst of messages for one session holds up the other sessions until it is handled.

**In-memory** sessions are handled one at a time within the process. Like other messages on this transport, a message that fails to be handled is not retried.

## 🪄 Filters

### Pipeline

```mermaid
flowchart LR
    A[Message Publish] --> B[Publish Filters] --> C[Send Filters] --> D[Transport]
    
    E[Transport] --> F[Consume Filters] --> G[Message Handler]
```

Three types of filters can be applied to the messaging pipeline:

- `IPublishFilter`: Filters that are applied when a message is published.
- `ISendFilter`: Filters that are applied before a message is sent to the transport.
- `IConsumeFilter`: Filters that are applied before the message is handled by the message handler.

### Dependency injection

Publish filters are executed from the same scope as from where the message is published.

Send filters are executed from a temporary scope and have no access to the original scope. This is by design to have a similar behavior with or without the transactional outbox.

Consume filters are executed from a temporary scope in which also the message handler is executed.

## 📬 Transactional Outbox

The transactional outbox pattern is implemented using EF Core and consists of:

- A scoped outbox that captures messages and adds them to the scoped DbContext.
- A background service that polls the outbox and sends messages to the transport.
- [OPTIONAL] A background service that removes processed messages from the outbox after a given retention period.

There is also a trigger mechanism that forces the outbox to be processed as soon as possible. This is useful when you want to ensure that messages are sent immediately after the transaction is committed.

The outbox supports Microsoft SQL Server (default) and PostgreSQL, selected with the `SqlDialect` option. Other databases are not supported.

Enabling the outbox is a three step process:

1. Add and configure the outbox using the `AddOutbox` extension method:

```csharp
services
    .AddWhispr()
        .AddOutbox<MyDbContext>(options =>
        {
            options.SqlDialect = SqlDialect.MsSql; // Or SqlDialect.PostgreSql
            options.IdleQueryDelay = TimeSpan.FromSeconds(10);
            options.MaxMessageBatchSize = 100;
            options.EnableMessageRetention = true;
            options.ProcessedMessageRetentionPeriod = TimeSpan.FromDays(1);
            options.ProcessedMessageCleanupDelay = TimeSpan.FromHours(1);
            options.ProcessedMessageCleanupBatchSize = 100;
            options.MaxSendAttempts = null; // Never park messages
            options.RetryBackoffBase = TimeSpan.FromSeconds(1);
            options.RetryBackoffMax = TimeSpan.FromMinutes(5);
        });
```

2. Add the outbox to the DbContext:

```csharp
public class MyDbContext : DbContext
{
    public MyDbContext(DbContextOptions<MyDbContext> options) : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddOutboxMessageEntity(schemaName: "Application");
    }
}
```

For PostgreSQL, pass the same dialect, which is used for the filtered index on pending messages:

```csharp
modelBuilder.AddOutboxMessageEntity(schemaName: "application", sqlDialect: SqlDialect.PostgreSql);
```

3. Add an EF Core migration to create the outbox table.

### Retries and parked messages

When a send attempt fails, the message is retried with exponential backoff, starting at `RetryBackoffBase` and capped at `RetryBackoffMax`. Other messages are sent in the meantime, so a message that keeps failing never blocks the outbox. The number of failed send attempts and the last error are stored in the `AttemptCount` and `LastError` columns.

By default, a message is retried until it's sent. When `MaxSendAttempts` is set, a message is parked after that many failed send attempts, by setting `ParkedAtUtc`. Parked messages are no longer retried and are not removed by the cleanup service.

> ⚠️ A transport outage causes all send attempts to fail, so a low `MaxSendAttempts` can park a lot of messages.

To find parked messages and retry them:

```sql
SELECT * FROM [Application].[OutboxMessage] WHERE [ParkedAtUtc] IS NOT NULL;

UPDATE [Application].[OutboxMessage]
SET [ParkedAtUtc] = NULL, [AttemptCount] = 0, [NextAttemptAtUtc] = NULL
WHERE [ParkedAtUtc] IS NOT NULL;
```

On PostgreSQL, quote the names with double quotes instead, e.g. `"Application"."OutboxMessage"`.

### Pipeline with outbox

```mermaid
flowchart LR
    A[Message Publish] --> B[Publish Filters] --> C[Outbox]

    D[Outbox Processor] --> E[Send Filters] --> F[Transport]
    
    G[Transport] --> H[Consume Filters] --> I[Message Handler]
```

## Multi-bus support

It is possible to configure multiple named buses in the same application.

Configuration example:

```csharp
services
    .AddWhispr("ModuleA")
    ...

services
    .AddWhispr("ModuleB")
    ...
```

Each bus runs as its own hosted service and starts/stops automatically with the host.

> ⚠️ When using the transactional outbox, each bus requires its own `DbContext`. Registering the outbox with the same `DbContext` on multiple buses throws an `InvalidOperationException`.

Publish a message to a specific bus:

```csharp
public sealed class MyService([FromKeyedServices("ModuleA")] IMessagePublisher publisher)
{
    public async Task DoSomethingAsync(CancellationToken cancellationToken)
    {
        var message = new SomethingHappened
        {
            Id = Guid.NewGuid(),
            Timestamp = DateTime.UtcNow
        };

        await publisher.Publish(message, cancellationToken: cancellationToken);
        
        // When using the transactional outbox, save changes to the DbContext to ensure the message is added to the outbox
        // await dbContext.SaveChangesAsync(cancellationToken);
    }
}
```

> ☝️️ To avoid having to type `[FromKeyedServices("...")]` everywhere, create a wrapper publisher for each bus.
