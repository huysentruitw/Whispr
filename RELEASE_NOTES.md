# Release notes

## Unreleased

### Features

- PostgreSQL support for the EF Core outbox. Set `OutboxOptions.SqlDialect` to `SqlDialect.PostgreSql` and pass the same dialect to `AddOutboxMessageEntity`. The default stays `SqlDialect.MsSql`.
- Sessions. Messages published with `options.InSession(sessionId)` are handled one at a time, in order, by message handlers marked with `[RequiresSession]`, while different sessions are handled in parallel. Supported natively by the Azure Service Bus transport (`SessionConcurrencyLimit`, `SessionIdleTimeout`) and emulated by the RabbitMQ and in-memory transports. See the README for the guarantees per transport.
- The EF Core outbox stores the session ID of a message when sessions are enabled with `AddOutboxMessageEntity(enableSessions: true)`, which requires a migration for the new `SessionId` column. An outbox without sessions needs no migration.
- `ITransport.StartSessionListener` and `SessionSequencer` for custom transports. An existing custom transport keeps working, and throws a `NotSupportedException` for a message handler that requires sessions until it implements the new method.

### Fixes

- The filter of the pending messages index uses the column names as mapped in the model, e.g. by a naming convention, instead of the default names.

## 4.2.0

### Features

- New RabbitMQ transport in the `Whispr.RabbitMq` package (`AddRabbitMqTransport`), e.g. for integration tests in a container setup.

### Fixes

- Outbox processors on several instances that share one outbox table no longer deadlock while marking messages as processed, which made the losing instance send its whole batch again.

## 4.1.0

### Features

- Messages that fail to deserialize are dead-lettered immediately with reason `Deserialization failed`, instead of being redelivered until the max delivery count.

### Fixes

- Prefetched messages whose lock expired while waiting in the buffer are skipped instead of being processed twice.

## 4.0.0

### ⚠️ Breaking changes

- Dropped .NET 8 support, .NET 10 with EF Core 10 is required.
- The outbox table requires a migration. Add an EF Core migration and apply it **before** deploying this version. Older versions keep working with the new schema, so a rolling deployment is safe.
  - New columns: `AttemptCount`, `NextAttemptAtUtc`, `ParkedAtUtc` and `LastError`.
  - New filtered index on pending messages.
  - Increased max length of `MessageType` (500) and `DestinationTopicName` (260).

### Features

- Failed send attempts are retried with exponential backoff (`RetryBackoffBase`, `RetryBackoffMax`), so a message that keeps failing no longer blocks the outbox.
- Optionally park messages after `MaxSendAttempts` failed send attempts. By default, messages are never parked.
- Optional exponential back-off for redelivering messages that fail to be handled (`RetryBackoffBase`, `RetryBackoffMax`). By default, failed messages are still redelivered immediately.
- Configurable `JsonSerializerOptions` for message serialization (`ConfigureJsonSerializerOptions`). The defaults are unchanged.
- Configurable settings for queues and topics created by the Azure Service Bus transport (`QueueCreation`, `TopicCreation`), e.g. for use with the Azure Service Bus emulator.

## 3.2.0

### Features

- Messages with a type that isn't handled by the receiving handler are dead-lettered immediately with reason `Unsupported message type`.
- Using the same `DbContext` for the outbox of multiple buses now throws, as each bus requires its own `DbContext`.

### Fixes

- Messages published through a base type or interface are routed and serialized by their runtime type.
- Thread-safe listener registration in the in-memory transport.
- Processor error logs show the queue name instead of the namespace.
